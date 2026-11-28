using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using WorkTrace.Core.Abstractions;
using WorkTrace.Core.Model;

// Live diagnostics for collectors.
//
// PRIVACY: this tool runs on the user's real desktop. It prints counts, process names and attribute KEYS only.
// Titles, URLs, paths, hosts and attribute VALUES are printed solely for signals that contain the fixture
// marker passed with --fixture (test windows opened on purpose). Do not add any other content output.
//
// Usage:
//   WorkTrace.Diag [--only <collector>] [--fixture <MARKER>] [--repeat <n>]
//   WorkTrace.Diag --db-stats <database path>
// Exit code: 0 ok, 1 a collector failed or timed out, 2 no collectors registered,
//            3 --fixture given but no signal contained the marker, 4 the database could not be read.
//
// --db-stats opens the database read-only and prints row counts per table and signal counts per source and per
// privacy class. Nothing else: no row content, no names, no paths.

if (Option(args, "--db-stats") is { } databasePath)
{
    return WorkTrace.Diag.DbStats.Print(databasePath);
}

var only = Option(args, "--only");
var marker = Option(args, "--fixture");
var repeat = int.TryParse(Option(args, "--repeat"), out var parsed) && parsed > 0 ? parsed : 1;

var services = new ServiceCollection();
services.AddSingleton<IClock, SystemClock>();
services.AddLogging();

var captureAssembly = Assembly.Load("WorkTrace.Capture.Windows");
var registrations = captureAssembly.GetExportedTypes()
    .Where(type => type is { IsAbstract: true, IsSealed: true })
    .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static))
    .Where(method => method.Name.StartsWith("AddWorkTraceCapture", StringComparison.Ordinal)
        && method.GetParameters() is [{ } first] && first.ParameterType == typeof(IServiceCollection))
    .OrderBy(method => method.Name, StringComparer.Ordinal)
    .ToList();

foreach (var registration in registrations)
{
    registration.Invoke(null, [services]);
    Console.WriteLine($"registered: {registration.Name}");
}

await using var provider = services.BuildServiceProvider();
var collectors = provider.GetServices<ICollector>()
    .Where(collector => only is null || collector.Name.Equals(only, StringComparison.OrdinalIgnoreCase))
    .OrderBy(collector => collector.Name, StringComparer.Ordinal)
    .ToList();

if (collectors.Count == 0)
{
    Console.WriteLine("no collectors registered");
    return 2;
}

var foreground = provider.GetService<IForegroundProbe>()?.GetForegroundWindow() ?? 0;
Console.WriteLine($"foreground probe: {(provider.GetService<IForegroundProbe>() is null ? "missing" : foreground != 0 ? "ok" : "no window")}");

if (provider.GetService<ISessionMonitor>() is { } monitor)
{
    Console.WriteLine($"session: {monitor.GetState(TimeSpan.FromMinutes(5))}, idle {monitor.IdleTime.TotalSeconds:F0} s");
}

var failed = false;
var fixtureHits = 0;

for (var round = 1; round <= repeat; round++)
{
    foreach (var collector in collectors)
    {
        var context = new CollectContext(DateTimeOffset.UtcNow, foreground);
        using var cts = new CancellationTokenSource(collector.Timeout);
        var watch = Stopwatch.StartNew();
        IReadOnlyList<RawSignal> signals;
        try
        {
            signals = await collector.CollectAsync(context, cts.Token).WaitAsync(collector.Timeout + TimeSpan.FromSeconds(1));
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            failed = true;
            Console.WriteLine($"[{collector.Name}] TIMEOUT after {watch.ElapsedMilliseconds} ms (limit {collector.Timeout.TotalMilliseconds:F0} ms)");
            continue;
        }
        catch (Exception ex)
        {
            failed = true;
            // Exception messages may quote window content; print the type only.
            Console.WriteLine($"[{collector.Name}] FAILED: {ex.GetType().Name}");
            continue;
        }

        watch.Stop();
        Console.WriteLine($"[{collector.Name}] {signals.Count} signals in {watch.ElapsedMilliseconds} ms (limit {collector.Timeout.TotalMilliseconds:F0} ms, interval {collector.Interval.TotalSeconds:F0} s)");
        Console.WriteLine($"    sources:   {Histogram(signals.Select(signal => signal.Source.ToString()))}");
        Console.WriteLine($"    processes: {Histogram(signals.Select(signal => signal.Process.Length == 0 ? "-" : signal.Process))}");
        Console.WriteLine($"    attr keys: {Histogram(signals.SelectMany(signal => signal.Attributes.Keys))}");
        Console.WriteLine($"    with window: {signals.Count(signal => signal.WindowHandle != 0)}, active in window: {signals.Count(signal => signal.IsActiveInWindow)}, private windows: {signals.Count(signal => signal.IsPrivateWindow)}, on foreground: {signals.Count(signal => signal.WindowHandle != 0 && signal.WindowHandle == foreground)}");

        if (marker is not null)
        {
            foreach (var signal in signals.Where(signal => ContainsMarker(signal, marker)))
            {
                fixtureHits++;
                Console.WriteLine($"    FIXTURE {signal.Source} process={signal.Process} active={signal.IsActiveInWindow} private={signal.IsPrivateWindow}");
                Console.WriteLine($"        title: {signal.Title}");
                foreach (var (key, value) in signal.Attributes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    Console.WriteLine($"        {key}: {value}");
                }
            }
        }
    }
}

if (failed)
{
    return 1;
}

if (marker is not null && fixtureHits == 0)
{
    Console.WriteLine($"no signal contained the fixture marker '{marker}'");
    return 3;
}

return 0;

static string? Option(string[] args, string name)
{
    var index = Array.IndexOf(args, name);
    return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
}

static string Histogram(IEnumerable<string> values)
{
    var groups = values
        .GroupBy(value => value, StringComparer.OrdinalIgnoreCase)
        .OrderByDescending(group => group.Count())
        .ThenBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
        .Select(group => $"{group.Key}={group.Count()}")
        .ToList();
    return groups.Count == 0 ? "-" : string.Join(", ", groups);
}

static bool ContainsMarker(RawSignal signal, string marker) =>
    signal.Title.Contains(marker, StringComparison.OrdinalIgnoreCase)
    || signal.Attributes.Values.Any(value => value.Contains(marker, StringComparison.OrdinalIgnoreCase));
