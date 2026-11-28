namespace WorkTrace.App.Runtime;

/// <summary>
/// Drives <see cref="CaptureEngine"/> in the real app: one loop per collector on its own interval, and the capture
/// tick every <c>TickSeconds</c>. On shutdown the open spans are stopped and stored.
/// </summary>
public sealed class CaptureService(CaptureEngine engine, ILogger<CaptureService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Yield so host start-up (dashboard, tray) is not held up by the first collector runs.
        await Task.Yield();
        var loops = engine.Runners.Select(runner => RunCollectorLoopAsync(runner, stoppingToken)).ToList();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var started = DateTimeOffset.UtcNow;
                try
                {
                    await engine.TickAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.Log(LogLevel.Warning, new EventId(200, "TickFailed:" + ex.GetType().Name), "Capture tick failed: {Error}", ex.GetType().Name);
                }

                var tick = TimeSpan.FromSeconds(Math.Clamp(engine.CurrentSettings.TickSeconds, 1, 60));
                var wait = tick - (DateTimeOffset.UtcNow - started);
                if (wait > TimeSpan.Zero)
                {
                    try
                    {
                        await Task.Delay(wait, stoppingToken);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }
        finally
        {
            try
            {
                await Task.WhenAll(loops).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                // A collector that ignores cancellation must not delay shutdown.
            }

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await engine.StopAsync(cts.Token);
            }
            catch (Exception ex)
            {
                logger.Log(LogLevel.Warning, new EventId(201, "StopFailed:" + ex.GetType().Name), "Stopping the capture failed: {Error}", ex.GetType().Name);
            }
        }
    }

    private async Task RunCollectorLoopAsync(CollectorRunner runner, CancellationToken ct)
    {
        await Task.Yield();
        while (!ct.IsCancellationRequested)
        {
            if (runner.Enabled)
            {
                // RunAsync never throws for collector failures; only shutdown cancels it.
                try
                {
                    await runner.RunAsync(SafeForeground(), ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
            }

            try
            {
                await Task.Delay(runner.Interval, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private nint SafeForeground()
    {
        try
        {
            return engine.ForegroundProbe.GetForegroundWindow();
        }
        catch (Exception)
        {
            return 0;
        }
    }
}
