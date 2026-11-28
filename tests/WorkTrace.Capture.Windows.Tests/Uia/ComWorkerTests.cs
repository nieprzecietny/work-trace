using WorkTrace.Capture.Windows.Uia;

namespace WorkTrace.Capture.Windows.Tests.Uia;

public class ComWorkerTests
{
    private sealed class State : IDisposable
    {
        public int ThreadId { get; } = Environment.CurrentManagedThreadId;
        public ApartmentState Apartment { get; } = Thread.CurrentThread.GetApartmentState();
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }

    [Theory]
    [InlineData(ApartmentState.STA)]
    [InlineData(ApartmentState.MTA)]
    public async Task Runs_OnDedicatedThreadWithApartment(ApartmentState apartment)
    {
        using var worker = new ComWorker<State>("test", apartment, () => new State());

        var result = await worker.RunAsync(state => (state.ThreadId, state.Apartment, Environment.CurrentManagedThreadId), TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.True(result.Ok);
        Assert.Equal(apartment, result.Value.Apartment);
        Assert.Equal(result.Value.ThreadId, result.Value.Item3);
        Assert.NotEqual(Environment.CurrentManagedThreadId, result.Value.Item3);
    }

    [Fact]
    public async Task HungCall_TimesOut_AndLaterCallsRunOnFreshThread()
    {
        using var worker = new ComWorker<State>("test", ApartmentState.MTA, () => new State());
        using var release = new ManualResetEventSlim();
        var first = await worker.RunAsync(state => state.ThreadId, TimeSpan.FromSeconds(5), CancellationToken.None);

        var hung = await worker.RunAsync(state => { release.Wait(); return 1; }, TimeSpan.FromMilliseconds(100), CancellationToken.None);
        var after = await worker.RunAsync(state => state.ThreadId, TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.False(hung.Ok);
        Assert.True(after.Ok);
        Assert.NotEqual(first.Value, after.Value);
        Assert.Equal(1, worker.StuckThreads);
        Assert.Equal(1, worker.Generation);

        release.Set();
        for (var i = 0; i < 100 && worker.StuckThreads != 0; i++)
        {
            await Task.Delay(20);
        }

        Assert.Equal(0, worker.StuckThreads);
    }

    [Fact]
    public async Task TooManyStuckThreads_FailFast()
    {
        using var worker = new ComWorker<State>("test", ApartmentState.MTA, () => new State());
        using var release = new ManualResetEventSlim();
        for (var i = 0; i < 3; i++)
        {
            await worker.RunAsync(_ => { release.Wait(); return 0; }, TimeSpan.FromMilliseconds(50), CancellationToken.None);
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await worker.RunAsync(_ => 1, TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.False(result.Ok);
        Assert.True(watch.ElapsedMilliseconds < 1000);
        release.Set();
    }

    [Fact]
    public async Task Exceptions_AreReportedAsFailure()
    {
        using var worker = new ComWorker<State>("test", ApartmentState.STA, () => new State());

        var failed = await worker.RunAsync<int>(_ => throw new InvalidOperationException("boom"), TimeSpan.FromSeconds(5), CancellationToken.None);
        var ok = await worker.RunAsync(_ => 2, TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.False(failed.Ok);
        Assert.True(ok.Ok);
        Assert.Equal(2, ok.Value);
    }

    [Fact]
    public async Task Cancellation_ReturnsFailure()
    {
        using var worker = new ComWorker<State>("test", ApartmentState.MTA, () => new State());
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var result = await worker.RunAsync(_ => 1, TimeSpan.FromSeconds(5), cts.Token);

        Assert.False(result.Ok);
    }
}
