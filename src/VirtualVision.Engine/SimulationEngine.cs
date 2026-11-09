using System.Security.Cryptography;
using System.Text;
using VirtualVision.Abstractions;

namespace VirtualVision.Engine;

/// <summary>How simulation time relates to wall-clock time while the engine runs in the background.</summary>
public enum ClockMode
{
    /// <summary>Jump straight to the next event. Fully deterministic. For runs without external programs.</summary>
    AsFastAsPossible,

    /// <summary>Follow the wall clock times a rate. For external programs that keep their own time.</summary>
    RealTime,

    /// <summary>Advance one quantum at a time, waiting for every joined participant between quanta.</summary>
    Lockstep,
}

/// <summary>Lifecycle of the background loop.</summary>
public enum EngineState
{
    /// <summary>The loop is not running.</summary>
    Stopped,

    /// <summary>Time is advancing.</summary>
    Running,

    /// <summary>The loop is running but time is held. Queued work still executes.</summary>
    Paused,
}

/// <summary>
/// Single-threaded discrete-event simulation core. All model code runs on one thread at a time, in (time, sequence)
/// order, which is what makes runs repeatable and lets models go without locks.
/// </summary>
/// <remarks>
/// Run it either synchronously with <see cref="RunUntil"/> (the caller becomes the engine thread) or in the
/// background with <see cref="Start"/>. Other threads enter only through <see cref="IEngineGateway"/>.
/// </remarks>
public sealed class SimulationEngine : IEngineGateway, IDisposable
{
    /// <summary>Source name used for the engine's own trace events.</summary>
    public const string EngineSource = "engine";

    private readonly PriorityQueue<ScheduledItem, (long Time, long Sequence)> _queue = new();
    private readonly HashSet<long> _cancelled = [];
    private readonly Queue<QueuedWork> _inbox = new();
    private readonly object _inboxLock = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly IncrementalHash _traceHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly PacingClock _pacing = new();

    private long _nextHandle = 1;
    private long _nextSequence = 1;
    private long _nextEventSequence = 1;
    private int _engineThreadId = -1;
    private Thread? _thread;
    private volatile bool _stopRequested;
    private volatile EngineState _state = EngineState.Stopped;
    private ClockMode _mode = ClockMode.AsFastAsPossible;
    private double _rate = 1.0;
    private SimDuration _quantum = SimDuration.FromMilliseconds(1);
    private bool _disposed;

    /// <summary>Creates an engine.</summary>
    /// <param name="seed">Master seed. Every device's random source derives from it.</param>
    public SimulationEngine(ulong seed = 1)
    {
        Seed = seed;
        Lockstep = new LockstepCoordinator(this);
    }

    /// <summary>Master seed of this run.</summary>
    public ulong Seed { get; }

    /// <summary>Current simulation time. Read it on the engine thread for an exact value.</summary>
    public SimTime Now { get; private set; } = SimTime.Zero;

    /// <summary>State of the background loop.</summary>
    public EngineState State => _state;

    /// <summary>The clock mode of the background loop.</summary>
    public ClockMode Mode => _mode;

    /// <summary>Number of scheduled callbacks executed so far.</summary>
    public long EventsExecuted { get; private set; }

    /// <summary>Number of trace events published so far.</summary>
    public long TraceEventCount { get; private set; }

    /// <summary>How late callbacks ran against the wall clock in real-time mode.</summary>
    public PacingStatistics Pacing => _pacing.Statistics;

    /// <summary>Coordinates participants in lockstep mode.</summary>
    public LockstepCoordinator Lockstep { get; }

    /// <summary>Raised on the engine thread for every trace event. Handlers must be fast and must not block.</summary>
    public event Action<SimEvent>? EventPublished;

    /// <summary>Raised on the engine thread when a callback without an owning device throws.</summary>
    public event Action<Exception>? UnhandledModelException;

    /// <summary>The SHA-256 of the trace so far. Two runs of the same scenario and seed must produce the same value.</summary>
    /// <returns>The hash in lowercase hexadecimal.</returns>
    public string GetTraceHash() => Convert.ToHexStringLower(_traceHash.GetCurrentHash());

    /// <summary>Schedules a callback. Call on the engine thread, or before the engine starts.</summary>
    /// <param name="delay">Simulation time to wait.</param>
    /// <param name="callback">The work.</param>
    /// <param name="owner">The device to blame if the callback throws.</param>
    /// <returns>A handle for <see cref="Cancel"/>.</returns>
    public ScheduleHandle Schedule(SimDuration delay, Action callback, IVirtualDevice? owner = null)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var at = Now.Nanoseconds + Math.Max(0, delay.Nanoseconds);
        var id = _nextHandle++;
        _queue.Enqueue(new ScheduledItem(id, at, callback, owner), (at, _nextSequence++));
        return new ScheduleHandle(id);
    }

    /// <summary>Cancels a scheduled callback. Call on the engine thread.</summary>
    /// <param name="handle">The handle from <see cref="Schedule"/>.</param>
    public void Cancel(ScheduleHandle handle)
    {
        if (handle.Id != 0)
        {
            _cancelled.Add(handle.Id);
        }
    }

    /// <summary>Appends an event to the trace. Call on the engine thread.</summary>
    /// <param name="source">Who is reporting.</param>
    /// <param name="kind">Machine-readable type.</param>
    /// <param name="detail">Deterministic detail text.</param>
    /// <param name="severity">Severity of the event.</param>
    public void Publish(string source, string kind, string detail = "", SimEventSeverity severity = SimEventSeverity.Info)
    {
        var e = new SimEvent(Now, _nextEventSequence++, source, kind, detail, severity);
        TraceEventCount++;
        _traceHash.AppendData(Encoding.UTF8.GetBytes($"{e.Time.Nanoseconds}|{e.Sequence}|{source}|{kind}|{detail}\n"));
        EventPublished?.Invoke(e);
    }

    /// <inheritdoc />
    public void Post(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        Enqueue(new QueuedWork(work, static _ => { }));
    }

    /// <inheritdoc />
    public Task<T> InvokeAsync<T>(Func<T> work, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return InvokeDeferredAsync<T>(tcs => tcs.TrySetResult(work()), cancellationToken);
    }

    /// <inheritdoc />
    public Task<T> InvokeDeferredAsync<T>(Action<TaskCompletionSource<T>> start, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(start);

        // RunContinuationsAsynchronously keeps callers' continuations off the engine thread.
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (cancellationToken.CanBeCanceled)
        {
            // Released as soon as the call finishes. Callers such as protocol faces pass one token for their whole
            // lifetime, and every undisposed registration would keep its call alive until that token's source is gone:
            // memory grew by about 450 bytes per Modbus request.
            var registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            tcs.Task.ContinueWith(static (_, state) => ((CancellationTokenRegistration)state!).Dispose(), registration, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        Enqueue(new QueuedWork(
            () =>
            {
                try
                {
                    start(tcs);
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            },
            ex => tcs.TrySetException(ex)));
        return tcs.Task;
    }

    /// <summary>
    /// Runs on the calling thread until the predicate holds, the limit is reached or no work remains. Only valid while
    /// the background loop is stopped. Deterministic.
    /// </summary>
    /// <param name="stop">Checked between callbacks. Null means run until idle or the limit.</param>
    /// <param name="limit">Simulation time not to pass. Null means no limit.</param>
    public void RunUntil(Func<bool>? stop = null, SimTime? limit = null)
    {
        if (_state != EngineState.Stopped)
        {
            throw new InvalidOperationException("RunUntil cannot be used while the background loop is running.");
        }

        _engineThreadId = Environment.CurrentManagedThreadId;
        try
        {
            while (true)
            {
                DrainInbox();
                if (stop?.Invoke() == true)
                {
                    return;
                }

                if (!TryPeekDue(out var nextTime))
                {
                    return;
                }

                if (limit is { } max && nextTime > max.Nanoseconds)
                {
                    Now = max;
                    return;
                }

                ExecuteNext(nextTime);
            }
        }
        finally
        {
            _engineThreadId = -1;
        }
    }

    /// <summary>Starts the background loop.</summary>
    /// <param name="mode">How time advances.</param>
    /// <param name="rate">Multiple of wall-clock speed in real-time mode.</param>
    /// <param name="lockstepQuantum">Time advanced per step in lockstep mode.</param>
    public void Start(ClockMode mode, double rate = 1.0, SimDuration? lockstepQuantum = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_state != EngineState.Stopped)
        {
            throw new InvalidOperationException("The engine is already running.");
        }

        if (rate <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(rate), rate, "The rate must be positive.");
        }

        _mode = mode;
        _rate = rate;
        _quantum = lockstepQuantum ?? SimDuration.FromMilliseconds(1);
        _stopRequested = false;
        _state = EngineState.Running;
        _pacing.Rebase(Now);
        _thread = new Thread(Loop) { IsBackground = true, Name = "VirtualVision.Engine" };
        _thread.Start();
    }

    /// <summary>Holds simulation time. Queued work still runs.</summary>
    public void Pause()
    {
        if (_state == EngineState.Running)
        {
            _state = EngineState.Paused;
            _wake.Release();
        }
    }

    /// <summary>Resumes after <see cref="Pause"/>.</summary>
    public void Resume()
    {
        if (_state == EngineState.Paused)
        {
            Post(() => _pacing.Rebase(Now));
            _state = EngineState.Running;
            _wake.Release();
        }
    }

    /// <summary>Stops the background loop and waits for it to exit. Queued work that never ran fails its callers.</summary>
    /// <returns>A task that completes when the loop has exited.</returns>
    public async Task StopAsync()
    {
        var thread = _thread;
        if (thread is null)
        {
            return;
        }

        _stopRequested = true;
        _wake.Release();
        Lockstep.ReleaseAll();
        await Task.Run(thread.Join).ConfigureAwait(false);
        _thread = null;
        _state = EngineState.Stopped;
        FailPendingWork();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        StopAsync().GetAwaiter().GetResult();
        lock (_inboxLock)
        {
            _disposed = true;
        }

        FailPendingWork();
        _traceHash.Dispose();
        _wake.Dispose();
    }

    private void Enqueue(QueuedWork work)
    {
        // Synchronous code on the engine thread still goes through the inbox, which keeps ordering uniform.
        lock (_inboxLock)
        {
            if (_disposed)
            {
                work.Fail(new InvalidOperationException("The simulation has been disposed."));
                return;
            }

            _inbox.Enqueue(work);
            _wake.Release();
        }
    }

    private void DrainInbox()
    {
        while (true)
        {
            QueuedWork work;
            lock (_inboxLock)
            {
                if (_inbox.Count == 0)
                {
                    return;
                }

                work = _inbox.Dequeue();
            }

            RunGuarded(work.Run, owner: null);
        }
    }

    private void FailPendingWork()
    {
        lock (_inboxLock)
        {
            while (_inbox.Count > 0)
            {
                _inbox.Dequeue().Fail(new InvalidOperationException("The simulation stopped before this request ran."));
            }
        }
    }

    private bool TryPeekDue(out long time)
    {
        while (_queue.TryPeek(out var item, out var priority))
        {
            if (_cancelled.Remove(item.Id))
            {
                _queue.Dequeue();
                continue;
            }

            time = priority.Time;
            return true;
        }

        time = 0;
        return false;
    }

    private void ExecuteNext(long time)
    {
        var item = _queue.Dequeue();
        if (time > Now.Nanoseconds)
        {
            Now = new SimTime(time);
        }

        EventsExecuted++;
        RunGuarded(item.Callback, item.Owner);
    }

    private void RunGuarded(Action callback, IVirtualDevice? owner)
    {
        try
        {
            callback();
        }
        catch (Exception ex)
        {
            if (owner is not null)
            {
                Publish(owner.Id, "device.exception", ex.GetType().Name + ": " + ex.Message, SimEventSeverity.Error);
                owner.OnModelFault(ex);
            }
            else
            {
                Publish(EngineSource, "engine.exception", ex.GetType().Name + ": " + ex.Message, SimEventSeverity.Error);
                UnhandledModelException?.Invoke(ex);
            }
        }
    }

    private void Loop()
    {
        _engineThreadId = Environment.CurrentManagedThreadId;
        while (!_stopRequested)
        {
            DrainInbox();
            if (_state == EngineState.Paused)
            {
                _wake.Wait(50);
                continue;
            }

            switch (_mode)
            {
                case ClockMode.AsFastAsPossible:
                    StepAsFastAsPossible();
                    break;
                case ClockMode.RealTime:
                    StepRealTime();
                    break;
                case ClockMode.Lockstep:
                    StepLockstep();
                    break;
            }
        }

        _engineThreadId = -1;
    }

    private void StepAsFastAsPossible()
    {
        if (TryPeekDue(out var time))
        {
            ExecuteNext(time);
        }
        else
        {
            _wake.Wait(50);
        }
    }

    private void StepRealTime()
    {
        var wallNow = _pacing.CurrentSimTime(_rate);
        while (TryPeekDue(out var time) && time <= wallNow.Nanoseconds && !_stopRequested)
        {
            _pacing.RecordLateness(new SimDuration(wallNow.Nanoseconds - time), _rate);
            ExecuteNext(time);
            DrainInbox();
        }

        if (wallNow > Now)
        {
            Now = wallNow;
        }

        DrainInbox();
        var wait = TryPeekDue(out var next)
            ? new SimDuration(next - Now.Nanoseconds).TotalMilliseconds / _rate
            : 50.0;
        _pacing.WaitFor(wait, _wake);
    }

    private void StepLockstep()
    {
        if (Lockstep.ParticipantCount == 0)
        {
            _wake.Wait(50);
            return;
        }

        var target = Now + _quantum;
        while (TryPeekDue(out var time) && time <= target.Nanoseconds)
        {
            ExecuteNext(time);
            DrainInbox();
        }

        Now = target;
        Lockstep.Tick(Now, () => _stopRequested);
        DrainInbox();
    }

    private sealed record ScheduledItem(long Id, long Time, Action Callback, IVirtualDevice? Owner);

    private sealed record QueuedWork(Action Run, Action<Exception> Fail);
}
