using VirtualVision.Abstractions;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Scenarios;
using VirtualVision.Engine;
using VirtualVision.Infrastructure.Plugins;
using VirtualVision.Infrastructure.Programs;

namespace VirtualVision.Application.Running;

/// <summary>What happened when a run started.</summary>
/// <param name="FaceFailures">Protocol faces that could not start, such as on a port conflict. The run continues without them.</param>
/// <param name="BridgeAddress">Where external programs connect, if the bridge started.</param>
/// <param name="BridgeError">Why the bridge did not start, if it did not.</param>
public sealed record RunStartResult(IReadOnlyList<FaceStartFailure> FaceFailures, string? BridgeAddress, string? BridgeError);

/// <summary>The live state of a run at one moment.</summary>
/// <param name="Now">Simulation time.</param>
/// <param name="EngineState">State of the engine.</param>
/// <param name="Devices">State of each device.</param>
/// <param name="Pacing">Wall-clock tracking quality.</param>
public sealed record RunSnapshot(SimTime Now, EngineState EngineState, IReadOnlyList<DeviceSnapshot> Devices, PacingStatistics Pacing);

/// <summary>
/// Starts and stops runs for an interactive host. Everything crossing into the engine goes through its gateway, so the
/// host's UI thread never touches a model and never waits on the simulation for long.
/// </summary>
public sealed class RunController : IAsyncDisposable
{
    private readonly DriverRegistry _registry;
    private readonly Func<SimulationSession, Task<(IAsyncDisposable Bridge, string Address)>>? _bridgeFactory;
    private readonly Func<IProgramHost>? _programsFactory;
    private readonly Func<SimulationSession, IDisposable?>? _attach;
    private IAsyncDisposable? _bridge;
    private IProgramHost? _programs;
    private IDisposable? _attached;

    /// <summary>Creates a controller.</summary>
    /// <param name="registry">The available drivers.</param>
    /// <param name="bridgeFactory">Starts the external program API for a session. Null runs without it.</param>
    /// <param name="programsFactory">Creates what operates the program under test in real-time runs. Null refuses program steps.</param>
    /// <param name="attach">
    /// Sets up something outside the simulation once the run's faces listen, such as connecting MX Component programs to
    /// the virtual PLC; what it returns is disposed when the run has stopped and its programs are closed.
    /// </param>
    public RunController(
        DriverRegistry registry,
        Func<SimulationSession, Task<(IAsyncDisposable Bridge, string Address)>>? bridgeFactory = null,
        Func<IProgramHost>? programsFactory = null,
        Func<SimulationSession, IDisposable?>? attach = null)
    {
        _registry = registry;
        _bridgeFactory = bridgeFactory;
        _programsFactory = programsFactory;
        _attach = attach;
    }

    /// <summary>The current session, while a run is active.</summary>
    public SimulationSession? Session { get; private set; }

    /// <summary>True while a run is active.</summary>
    public bool IsRunning => Session is not null;

    /// <summary>Starts a run. In as-fast-as-possible mode protocol faces and the bridge stay off, because nothing external can keep up with it.</summary>
    /// <param name="project">The project to run.</param>
    /// <param name="baseDirectory">Directory for relative paths in device settings.</param>
    /// <param name="mode">How time advances.</param>
    /// <param name="rate">Speed multiple in real-time mode.</param>
    /// <param name="seed">Overrides the project's seed.</param>
    /// <returns>Anything that went wrong while starting.</returns>
    /// <exception cref="DefinitionException">The project cannot be built.</exception>
    public async Task<RunStartResult> StartAsync(ProjectDefinition project, string? baseDirectory, ClockMode mode, double rate = 1.0, ulong? seed = null)
    {
        if (IsRunning)
        {
            throw new InvalidOperationException("A run is already active.");
        }

        var session = SimulationSession.Create(project, _registry, seed, baseDirectory);
        IReadOnlyList<FaceStartFailure> failures = [];
        if (mode != ClockMode.AsFastAsPossible)
        {
            failures = await session.Host.StartFacesAsync().ConfigureAwait(false);
            _attached = _attach?.Invoke(session);
        }

        if (mode == ClockMode.RealTime && _programsFactory is not null)
        {
            _programs = _programsFactory();
            session.Programs = _programs;
        }

        session.Engine.Start(mode, rate);
        Session = session;

        string? address = null;
        string? bridgeError = null;
        if (_bridgeFactory is not null && mode != ClockMode.AsFastAsPossible)
        {
            try
            {
                (_bridge, address) = await _bridgeFactory(session).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.Net.Sockets.SocketException)
            {
                bridgeError = ex.Message;
            }
        }

        return new RunStartResult(failures, address, bridgeError);
    }

    /// <summary>Ends the run and releases its ports.</summary>
    /// <returns>A task that completes when everything has stopped.</returns>
    public async Task StopAsync()
    {
        if (_bridge is { } bridge)
        {
            _bridge = null;
            await bridge.DisposeAsync().ConfigureAwait(false);
        }

        if (Session is { } session)
        {
            Session = null;
            await session.DisposeAsync().ConfigureAwait(false);
        }

        // Programs a scenario started are closed with the run, so none is left behind.
        _programs?.Dispose();
        _programs = null;

        // Last, once no program of the run is left to use it.
        _attached?.Dispose();
        _attached = null;
    }

    /// <summary>Holds simulation time.</summary>
    public void Pause() => Session?.Engine.Pause();

    /// <summary>Resumes simulation time.</summary>
    public void Resume() => Session?.Engine.Resume();

    /// <summary>Starts a scenario in the active run.</summary>
    /// <param name="scenario">The scenario.</param>
    /// <param name="cycleCount">Overrides the scenario's cycle count.</param>
    /// <param name="onCycle">Called on the engine thread after each cycle. Must be fast.</param>
    /// <param name="onFinished">Called on the engine thread when the scenario ends.</param>
    /// <returns>A task that completes when the scenario has started.</returns>
    /// <exception cref="DefinitionException">The scenario does not fit this project.</exception>
    public Task StartScenarioAsync(ScenarioDefinition scenario, int? cycleCount, Action<CycleResult> onCycle, Action<string?> onFinished)
    {
        var session = RequireSession();
        return session.Engine.InvokeAsync(() => session.StartScenario(scenario, cycleCount, runner =>
        {
            runner.CycleCompleted += onCycle;
            runner.Finished += onFinished;
        }));
    }

    /// <summary>Aborts the running scenario.</summary>
    /// <param name="reason">Why.</param>
    public void AbortScenario(string reason)
    {
        if (Session is { } session)
        {
            session.Engine.Post(() => session.CurrentRunner?.Abort(reason));
        }
    }

    /// <summary>Reads the live state of the run.</summary>
    /// <returns>The state.</returns>
    public Task<RunSnapshot> SnapshotAsync()
    {
        var session = RequireSession();
        return session.Engine.InvokeAsync(() => new RunSnapshot(
            session.Engine.Now,
            session.Engine.State,
            session.Host.Devices.Select(d => d.CaptureSnapshot()).ToList(),
            session.Engine.Pacing));
    }

    /// <summary>Runs a manual command on a device.</summary>
    /// <param name="deviceId">The device.</param>
    /// <param name="commandId">The command.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <returns>The result text.</returns>
    public Task<string> ExecuteManualAsync(string deviceId, string commandId, IReadOnlyDictionary<string, string> arguments)
    {
        var session = RequireSession();
        return session.Engine.InvokeAsync(() => session.Host.GetCapability<IManualControl>(deviceId).Execute(commandId, arguments));
    }

    /// <summary>Arms a fault on a device.</summary>
    /// <param name="deviceId">The device.</param>
    /// <param name="fault">The fault.</param>
    /// <returns>A task that completes when the fault is armed.</returns>
    public Task ArmFaultAsync(string deviceId, FaultSpec fault)
    {
        var session = RequireSession();
        return session.Engine.InvokeAsync(() =>
        {
            session.Host.Faults(deviceId).Arm(fault);
            return true;
        });
    }

    /// <summary>Disarms every fault on a device.</summary>
    /// <param name="deviceId">The device.</param>
    /// <returns>A task that completes when the faults are disarmed.</returns>
    public Task ClearFaultsAsync(string deviceId)
    {
        var session = RequireSession();
        return session.Engine.InvokeAsync(() =>
        {
            session.Host.Faults(deviceId).Clear();
            return true;
        });
    }

    /// <summary>Resets a device, clearing its alarms.</summary>
    /// <param name="deviceId">The device.</param>
    /// <returns>A task that completes when the device is reset.</returns>
    public Task ResetDeviceAsync(string deviceId)
    {
        var session = RequireSession();
        return session.Engine.InvokeAsync(() =>
        {
            session.Host.Get(deviceId).Reset();
            return true;
        });
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private SimulationSession RequireSession() => Session ?? throw new InvalidOperationException("No run is active.");
}
