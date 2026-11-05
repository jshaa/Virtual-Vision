namespace VirtualVision.Abstractions;

/// <summary>Identifies a scheduled callback so it can be cancelled.</summary>
/// <param name="Id">Engine-assigned identifier. Zero means "nothing scheduled".</param>
public readonly record struct ScheduleHandle(long Id)
{
    /// <summary>A handle that refers to nothing.</summary>
    public static readonly ScheduleHandle None = new(0);
}

/// <summary>
/// The only way a device model may observe or wait on time. Models must never use the wall clock, because
/// that would make runs non-repeatable (enforced at build time by BannedApiAnalyzers).
/// </summary>
public interface ISimScheduler
{
    /// <summary>Current simulation time.</summary>
    SimTime Now { get; }

    /// <summary>Runs <paramref name="callback"/> on the engine thread after <paramref name="delay"/>.</summary>
    /// <param name="delay">Simulation time to wait. Negative values are treated as zero.</param>
    /// <param name="callback">Work to run.</param>
    /// <param name="traceTag">Optional label used in diagnostics.</param>
    /// <returns>A handle for <see cref="Cancel"/>.</returns>
    ScheduleHandle After(SimDuration delay, Action callback, string? traceTag = null);

    /// <summary>Cancels a pending callback. Cancelling one that already ran has no effect.</summary>
    /// <param name="handle">The handle returned by <see cref="After"/>.</param>
    void Cancel(ScheduleHandle handle);
}

/// <summary>A seeded random source, private to one device so that devices cannot disturb each other's sequences.</summary>
public interface IDeterministicRandom
{
    /// <summary>Returns the next value in the range [0, 1).</summary>
    /// <returns>A uniformly distributed value.</returns>
    double NextDouble();

    /// <summary>Returns the next raw 64-bit value.</summary>
    /// <returns>A uniformly distributed value.</returns>
    ulong NextUInt64();
}

/// <summary>Severity of a simulation event.</summary>
public enum SimEventSeverity
{
    /// <summary>Normal activity.</summary>
    Info,

    /// <summary>Unexpected but handled, such as an injected fault firing.</summary>
    Warning,

    /// <summary>A failure, such as a device alarm or a model exception.</summary>
    Error,
}

/// <summary>One entry in the simulation trace.</summary>
/// <param name="Time">Simulation time the event occurred.</param>
/// <param name="Sequence">Position in the trace. Unique and increasing.</param>
/// <param name="Source">Device id, or "engine" / "scenario".</param>
/// <param name="Kind">Machine-readable type, such as "camera.frame".</param>
/// <param name="Detail">Human-readable detail. Must be deterministic: it is part of the trace hash.</param>
/// <param name="Severity">Severity of the event.</param>
public sealed record SimEvent(SimTime Time, long Sequence, string Source, string Kind, string Detail, SimEventSeverity Severity);

/// <summary>Publishes trace events on behalf of one source.</summary>
public interface IEventPublisher
{
    /// <summary>Appends an event to the trace.</summary>
    /// <param name="kind">Machine-readable type.</param>
    /// <param name="detail">Human-readable, deterministic detail.</param>
    /// <param name="severity">Severity of the event.</param>
    void Publish(string kind, string detail = "", SimEventSeverity severity = SimEventSeverity.Info);
}

/// <summary>Describes a fault to inject into a device.</summary>
/// <param name="Kind">Device-defined fault name, such as "drop-frame".</param>
/// <param name="Probability">Chance of firing per opportunity, from 0 to 1.</param>
/// <param name="Count">Number of firings before the fault disarms itself. Null means unlimited.</param>
/// <param name="Magnitude">Fault-specific number, such as an added delay in milliseconds.</param>
/// <param name="Text">Fault-specific text, such as a replacement value.</param>
public sealed record FaultSpec(string Kind, double Probability = 1.0, int? Count = null, double Magnitude = 0, string? Text = null);

/// <summary>The faults armed on one device. Decisions use the device's seeded random source, so they are repeatable.</summary>
public interface IFaultPlan
{
    /// <summary>Arms a fault, replacing any armed fault of the same kind.</summary>
    /// <param name="fault">The fault to arm.</param>
    void Arm(FaultSpec fault);

    /// <summary>Disarms one fault kind, or every fault when <paramref name="kind"/> is null.</summary>
    /// <param name="kind">The fault kind to disarm.</param>
    void Clear(string? kind = null);

    /// <summary>Asks whether a fault fires at this opportunity, consuming one count when it does.</summary>
    /// <param name="kind">The fault kind to check.</param>
    /// <param name="fault">The armed fault when this returns true.</param>
    /// <returns>True when the fault fires now.</returns>
    bool TryFire(string kind, out FaultSpec? fault);

    /// <summary>The currently armed faults.</summary>
    IReadOnlyCollection<FaultSpec> Armed { get; }
}

/// <summary>The services the engine gives a device. Everything a model needs from outside comes through here.</summary>
public interface IDeviceContext
{
    /// <summary>Time and timers.</summary>
    ISimScheduler Scheduler { get; }

    /// <summary>The device's private random source.</summary>
    IDeterministicRandom Random { get; }

    /// <summary>The trace, with this device as the source.</summary>
    IEventPublisher Events { get; }

    /// <summary>The faults armed on this device.</summary>
    IFaultPlan Faults { get; }
}

/// <summary>
/// Thread-safe entry into the engine for I/O threads (protocol faces, gRPC, UI). Work runs on the engine thread,
/// so models never need locks.
/// </summary>
public interface IEngineGateway
{
    /// <summary>Queues work for the engine thread without waiting for it.</summary>
    /// <param name="work">The work to run.</param>
    void Post(Action work);

    /// <summary>Runs a function on the engine thread and returns its result.</summary>
    /// <typeparam name="T">Result type.</typeparam>
    /// <param name="work">The function to run.</param>
    /// <param name="cancellationToken">Stops waiting for the result.</param>
    /// <returns>The function's result.</returns>
    Task<T> InvokeAsync<T>(Func<T> work, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts an operation on the engine thread that finishes later in simulation time, such as a delayed protocol
    /// response. The operation completes the supplied source when it is done.
    /// </summary>
    /// <typeparam name="T">Result type.</typeparam>
    /// <param name="start">Starts the operation. May complete the source immediately or from a scheduled callback.</param>
    /// <param name="cancellationToken">Stops waiting for the result.</param>
    /// <returns>The operation's result.</returns>
    Task<T> InvokeDeferredAsync<T>(Action<TaskCompletionSource<T>> start, CancellationToken cancellationToken = default);
}
