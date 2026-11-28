using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using WorkTrace.App.Runtime;
using WorkTrace.Core.Model;

namespace WorkTrace.App.Tests.Runtime;

public sealed class CaptureServiceTests
{
    [Fact]
    public async Task Service_captures_on_its_own_timers_and_closes_every_span_on_shutdown()
    {
        var windows = new FakeCollector("windows", () => [RuntimeHarness.Window(1, "notepad", "acme-plan.txt - Notatnik")],
            interval: TimeSpan.FromMilliseconds(300));
        using var h = new RuntimeHarness(windows);
        h.Probe.Foreground = 1;
        using var service = new CaptureService(h.Engine, NullLogger<CaptureService>.Instance);
        using var clockCts = new CancellationTokenSource();
        var clock = Task.Run(async () =>
        {
            while (!clockCts.IsCancellationRequested)
            {
                h.Clock.Advance(TimeSpan.FromMilliseconds(500));
                await Task.Delay(100);
            }
        });

        await service.StartAsync(CancellationToken.None);
        await Task.Delay(TimeSpan.FromSeconds(2.5));
        await service.StopAsync(CancellationToken.None);
        clockCts.Cancel();
        await clock;

        Assert.True(windows.Calls >= 3, $"collector ran {windows.Calls} times");
        Assert.NotEmpty(await h.AllSpansAsync());
        using var connection = new SqliteConnection($"Data Source={h.App.Paths.DatabasePath};Pooling=False");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM span WHERE is_open = 1";
        Assert.Equal(0L, (long)cmd.ExecuteScalar()!);
        var states = await h.App.Tracking.GetSessionStatesAsync(RuntimeHarness.T0, h.Clock.UtcNow.AddMinutes(1));
        Assert.Equal(SessionState.Active, Assert.Single(states).State);
    }
}
