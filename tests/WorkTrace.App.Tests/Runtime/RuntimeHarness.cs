using System.Text;
using Microsoft.Extensions.DependencyInjection;
using WorkTrace.App.Runtime;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tests.Runtime;

internal sealed class FakeCollector(
    string name,
    Func<CollectContext, CancellationToken, Task<IReadOnlyList<RawSignal>>> collect,
    TimeSpan? interval = null,
    TimeSpan? timeout = null) : ICollector
{
    public FakeCollector(string name, Func<IReadOnlyList<RawSignal>> signals, TimeSpan? interval = null, TimeSpan? timeout = null)
        : this(name, (_, _) => Task.FromResult(signals()), interval, timeout)
    {
    }

    public string Name { get; } = name;

    public TimeSpan Interval { get; } = interval ?? TimeSpan.FromSeconds(2);

    public TimeSpan Timeout { get; } = timeout ?? TimeSpan.FromSeconds(1);

    public int Calls;

    public Task<IReadOnlyList<RawSignal>> CollectAsync(CollectContext context, CancellationToken ct)
    {
        Interlocked.Increment(ref Calls);
        return collect(context, ct);
    }
}

internal sealed class FakeProbe : IForegroundProbe
{
    public nint Foreground { get; set; }

    public nint GetForegroundWindow() => Foreground;
}

internal sealed class FakeMonitor : ISessionMonitor
{
    public SessionState State { get; set; } = SessionState.Active;

    public TimeSpan IdleTime => TimeSpan.Zero;

    public SessionState GetState(TimeSpan idleThreshold) => State;

    public void Dispose()
    {
    }
}

/// <summary>
/// The real capture engine, normalizer, tracker and SQLite stores on a temp database, with fake collectors,
/// foreground probe, session monitor and clock. Synthetic data only.
/// </summary>
internal sealed class RuntimeHarness : IDisposable
{
    public static readonly DateTimeOffset T0 = new(2026, 11, 23, 8, 0, 0, TimeSpan.Zero);

    public RuntimeHarness(params ICollector[] collectors)
    {
        App = new TestApp(T0, services =>
        {
            foreach (var collector in collectors)
            {
                services.AddSingleton(collector);
            }

            services.AddSingleton<IForegroundProbe>(Probe);
            services.AddSingleton<ISessionMonitor>(Monitor);
            services.AddSingleton<CaptureEngine>();
        });
        Engine = App.Services.GetRequiredService<CaptureEngine>();
    }

    public TestApp App { get; }

    public FakeProbe Probe { get; } = new();

    public FakeMonitor Monitor { get; } = new();

    public CaptureEngine Engine { get; }

    public FakeClock Clock => App.Clock;

    /// <summary>Advances the clock by one tick (2 s by default), runs every collector once, then ticks.</summary>
    public async Task<SpanDelta> StepAsync(TimeSpan? by = null)
    {
        Clock.Advance(by ?? TimeSpan.FromSeconds(2));
        await Engine.RunCollectorsAsync();
        return await Engine.TickAsync();
    }

    public async Task StepsAsync(int count)
    {
        for (var i = 0; i < count; i++)
        {
            await StepAsync();
        }
    }

    public Task<IReadOnlyList<Span>> AllSpansAsync() =>
        App.Tracking.GetSpansAsync(T0.AddDays(-1), T0.AddDays(2));

    /// <summary>True when <paramref name="marker"/> occurs (UTF-8 or UTF-16) in the database file or its WAL / journal.</summary>
    public bool DatabaseFilesContain(string marker)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var utf8 = Encoding.UTF8.GetBytes(marker);
        var utf16 = Encoding.Unicode.GetBytes(marker);
        foreach (var path in Directory.EnumerateFiles(App.Paths.Directory, DataPaths.DatabaseFileName + "*"))
        {
            byte[] bytes;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var memory = new MemoryStream())
            {
                stream.CopyTo(memory);
                bytes = memory.ToArray();
            }

            if (bytes.AsSpan().IndexOf(utf8) >= 0 || bytes.AsSpan().IndexOf(utf16) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    public void Dispose()
    {
        Engine.Dispose();
        App.Dispose();
    }

    public static RawSignal Window(nint handle, string process, string title) => new()
    {
        Source = SignalSource.Window,
        Process = process,
        Title = title,
        WindowHandle = handle,
    };
}
