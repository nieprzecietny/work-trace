using System.Collections.Concurrent;

namespace WorkTrace.Capture.Windows.Uia;

/// <summary>Outcome of one call on a <see cref="ComWorker{TState}"/>.</summary>
internal readonly record struct WorkResult<T>(bool Ok, T? Value)
{
    public static WorkResult<T> Failed => new(false, default);
}

/// <summary>
/// Runs COM / UI Automation work on a dedicated thread with a chosen apartment and a per-thread state object
/// (for example the UIA3Automation instance) created on that thread.
/// A call that exceeds its timeout abandons the whole thread: later calls get a fresh thread, so one hung
/// application cannot block later runs. The abandoned thread exits (and disposes its state) once the hung call
/// returns. When too many abandoned threads are still stuck, calls fail fast instead of piling up threads.
/// Never throws for work failures; returns <see cref="WorkResult{T}.Failed"/>.
/// </summary>
internal sealed class ComWorker<TState> : IDisposable where TState : class
{
    private const int MaxStuckThreads = 3;

    private readonly string _name;
    private readonly ApartmentState _apartment;
    private readonly Func<TState> _stateFactory;
    private readonly Lock _gate = new();
    private Lane? _lane;
    private int _stuckThreads;
    private int _generation;
    private bool _disposed;

    public ComWorker(string name, ApartmentState apartment, Func<TState> stateFactory)
    {
        _name = name;
        _apartment = apartment;
        _stateFactory = stateFactory;
    }

    /// <summary>Increments whenever a thread is replaced; lets callers drop caches tied to the old thread.</summary>
    public int Generation => Volatile.Read(ref _generation);

    internal int StuckThreads => Volatile.Read(ref _stuckThreads);

    public async Task<WorkResult<T>> RunAsync<T>(Func<TState, T> work, TimeSpan timeout, CancellationToken ct)
    {
        if (timeout <= TimeSpan.Zero || ct.IsCancellationRequested)
        {
            return WorkResult<T>.Failed;
        }

        Lane? lane;
        var item = new WorkItem(state => work(state));
        lock (_gate)
        {
            if (_disposed)
            {
                return WorkResult<T>.Failed;
            }

            lane = _lane;
            if (lane is null)
            {
                if (_stuckThreads >= MaxStuckThreads)
                {
                    return WorkResult<T>.Failed;
                }

                lane = _lane = StartLane();
            }

            if (!lane.TryAdd(item))
            {
                return WorkResult<T>.Failed;
            }
        }

        Task completed;
        using (var delay = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            completed = await Task.WhenAny(item.Completion.Task, Task.Delay(timeout, delay.Token)).ConfigureAwait(false);
            await delay.CancelAsync().ConfigureAwait(false);
        }

        if (completed == item.Completion.Task)
        {
            var (ok, value) = item.Completion.Task.Result;
            return ok && value is T typed ? new WorkResult<T>(true, typed) : ok && value is null ? new WorkResult<T>(true, default) : WorkResult<T>.Failed;
        }

        // Timed out or cancelled. If the item is still waiting in the queue it is simply skipped; if it is running,
        // the thread may be hung: abandon it so the next call starts on a fresh thread.
        if (item.TryCancel())
        {
            return WorkResult<T>.Failed;
        }

        lock (_gate)
        {
            if (ReferenceEquals(_lane, lane))
            {
                _lane = null;
                Interlocked.Increment(ref _generation);
                if (lane.Abandon())
                {
                    Interlocked.Increment(ref _stuckThreads);
                }
            }
        }

        return WorkResult<T>.Failed;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _lane?.Stop();
            _lane = null;
        }
    }

    private Lane StartLane()
    {
        var lane = new Lane(this);
        var thread = new Thread(lane.Run)
        {
            IsBackground = true,
            Name = $"WorkTrace {_name} worker",
        };
        thread.SetApartmentState(_apartment);
        thread.Start();
        return lane;
    }

    private void OnAbandonedLaneExited() => Interlocked.Decrement(ref _stuckThreads);

    private sealed class WorkItem(Func<TState, object?> work)
    {
        private const int Queued = 0;
        private const int Running = 1;
        private const int Cancelled = 2;
        private int _state;

        public TaskCompletionSource<(bool Ok, object? Value)> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Succeeds only while the item has not started.</summary>
        public bool TryCancel() => Interlocked.CompareExchange(ref _state, Cancelled, Queued) == Queued;

        public void Execute(TState? state)
        {
            if (Interlocked.CompareExchange(ref _state, Running, Queued) != Queued)
            {
                return;
            }

            if (state is null)
            {
                Completion.TrySetResult((false, null));
                return;
            }

            try
            {
                Completion.TrySetResult((true, work(state)));
            }
            catch (Exception)
            {
                // Ordinary failures of the observed application (window closed, COM errors, UIA timeouts).
                Completion.TrySetResult((false, null));
            }
        }

        public void Fail() => Completion.TrySetResult((false, null));
    }

    private sealed class Lane(ComWorker<TState> owner)
    {
        private readonly BlockingCollection<WorkItem> _queue = new();
        private int _abandoned;

        public bool TryAdd(WorkItem item)
        {
            try
            {
                return _queue.TryAdd(item);
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        /// <summary>Returns true when the lane was live and is now abandoned.</summary>
        public bool Abandon()
        {
            if (Interlocked.Exchange(ref _abandoned, 1) != 0)
            {
                return false;
            }

            Stop();
            return true;
        }

        public void Stop()
        {
            try
            {
                _queue.CompleteAdding();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Run()
        {
            TState? state = null;
            try
            {
                try
                {
                    state = owner._stateFactory();
                }
                catch (Exception)
                {
                    state = null;
                }

                foreach (var item in _queue.GetConsumingEnumerable())
                {
                    item.Execute(state);
                }
            }
            finally
            {
                foreach (var pending in _queue)
                {
                    pending.Fail();
                }

                if (state is IDisposable disposable)
                {
                    try
                    {
                        disposable.Dispose();
                    }
                    catch (Exception)
                    {
                    }
                }

                if (Volatile.Read(ref _abandoned) != 0)
                {
                    owner.OnAbandonedLaneExited();
                }
            }
        }
    }
}
