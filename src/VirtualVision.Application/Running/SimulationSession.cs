using System.Text.Json;
using VirtualVision.Abstractions;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Rules;
using VirtualVision.Application.Scenarios;
using VirtualVision.Engine;
using VirtualVision.Infrastructure.Plugins;
using VirtualVision.Infrastructure.Localization;
using VirtualVision.Infrastructure.Mx;
using VirtualVision.Infrastructure.Programs;

namespace VirtualVision.Application.Running;

/// <summary>The outcome of a scenario run.</summary>
/// <param name="ScenarioName">The scenario's name.</param>
/// <param name="Statistics">The cycle statistics.</param>
/// <param name="StoppedEarly">Why the run ended before its last cycle, if it did.</param>
/// <param name="TraceHash">The trace hash. Equal hashes mean identical runs.</param>
/// <param name="SimulatedSeconds">Simulation time covered.</param>
/// <param name="Failures">Details of the first failed cycles.</param>
/// <param name="Pacing">Wall-clock tracking quality, in real-time mode.</param>
public sealed record ScenarioRunResult(
    string ScenarioName,
    RunStatistics Statistics,
    string? StoppedEarly,
    string TraceHash,
    double SimulatedSeconds,
    IReadOnlyList<CycleResult> Failures,
    PacingStatistics Pacing);

/// <summary>
/// One loaded project ready to run: the engine, the devices built by their drivers and their faces. Both the UI and the
/// command line use this, so they cannot behave differently.
/// </summary>
public sealed class SimulationSession : IAsyncDisposable
{
    private SimulationSession(ProjectDefinition project, SimulationEngine engine, DeviceHost host)
    {
        Project = project;
        Engine = engine;
        Host = host;
    }

    /// <summary>The project being simulated.</summary>
    public ProjectDefinition Project { get; }

    /// <summary>The engine.</summary>
    public SimulationEngine Engine { get; }

    /// <summary>The devices.</summary>
    public DeviceHost Host { get; }

    /// <summary>The scenario currently or most recently run.</summary>
    public ScenarioRunner? CurrentRunner { get; private set; }

    /// <summary>The project's rules, running from creation until disposal; null when the project has none.</summary>
    public RuleRunner? Rules { get; private set; }

    /// <summary>
    /// Operates the program under test for launch, ui, waitLog and stopProgram steps. Set only where the engine runs in
    /// real time; left null, scenarios with those steps are refused.
    /// </summary>
    public IProgramHost? Programs { get; set; }

    /// <summary>
    /// Why MX Component programs are not routed to this run's virtual MELSEC PLC, or null when they are or the run serves
    /// none. While it is set, a launch step refuses to start a program that uses MX Component: that program would reach
    /// whatever MX Component is set up for, which can be a real PLC. Set by the host when it connects MX Component
    /// (<see cref="MxConnection.NoteNotRouted"/>).
    /// </summary>
    public string? MxNotRouted { get; set; }

    /// <summary>Builds the devices of a project.</summary>
    /// <param name="project">The project.</param>
    /// <param name="registry">The available drivers.</param>
    /// <param name="seed">Overrides the project's seed.</param>
    /// <param name="baseDirectory">Directory for resolving relative paths in device settings.</param>
    /// <returns>The session, with devices started but faces not.</returns>
    /// <exception cref="DefinitionException">A device references a missing plugin or has invalid settings.</exception>
    public static SimulationSession Create(ProjectDefinition project, DriverRegistry registry, ulong? seed = null, string? baseDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(registry);
        var errors = new List<string>(ProjectStore.Validate(project));
        var engine = new SimulationEngine(seed ?? project.Seed);
        var host = new DeviceHost(engine);
        foreach (var definition in project.Devices)
        {
            try
            {
                var driver = registry.GetDriver(definition.Type);
                var config = ToConfig(definition, baseDirectory);
                var device = driver.CreateDevice(definition.Type, config);
                host.Add(device, driver.CreateFaces(device, config));
            }
            catch (Exception ex) when (ex is KeyNotFoundException or ArgumentException or JsonException or IOException or UnauthorizedAccessException)
            {
                errors.Add(Loc.F("디바이스 '{0}': {1}", definition.Id, ex.Message));
            }
        }

        if (errors.Count == 0 && project.Rules is { Count: > 0 } rules)
        {
            errors.AddRange(RuleRunner.Validate(rules, host));
        }

        if (errors.Count > 0)
        {
            engine.Dispose();
            throw new DefinitionException(project.Name, errors);
        }

        host.StartDevices();
        var session = new SimulationSession(project, engine, host);
        if (project.Rules is { Count: > 0 })
        {
            session.Rules = new RuleRunner(engine, host, project.Rules);
            session.Rules.Start();
        }

        return session;
    }

    /// <summary>Starts a scenario. Call on the engine thread, or while the engine is not yet running.</summary>
    /// <param name="scenario">The scenario.</param>
    /// <param name="cycleCount">Overrides the scenario's cycle count.</param>
    /// <param name="configure">Subscribes to the runner before it starts. A scenario may finish its first cycle during this call.</param>
    /// <returns>The running scenario.</returns>
    /// <exception cref="DefinitionException">The scenario does not fit this project.</exception>
    public ScenarioRunner StartScenario(ScenarioDefinition scenario, int? cycleCount = null, Action<ScenarioRunner>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        var errors = ScenarioValidator.Validate(scenario, Host, Programs);
        if (errors.Count > 0)
        {
            throw new DefinitionException(scenario.Name, errors);
        }

        CurrentRunner = new ScenarioRunner(Engine, Host, scenario, cycleCount, Programs, RefuseLaunch);
        configure?.Invoke(CurrentRunner);
        CurrentRunner.Start();
        return CurrentRunner;
    }

    // Recorded as the step's failure, so like the runner's other failures it is Korean here and translated where shown.
    private string? RefuseLaunch(string program, string path) =>
        MxNotRouted is { } why && MxUsage.UsesMxComponent(path)
            ? $"{program}: MX Component를 쓰는 프로그램이지만 이번 실행에서 MX Component 호출이 가상 PLC로 연결되지 않아 시작하지 않았습니다. 그대로 시작하면 실제 PLC에 접속할 수 있습니다. 원인: {why}"
            : null;

    /// <summary>
    /// Runs a scenario to completion on the calling thread in pure simulation time. Deterministic: the same project,
    /// scenario and seed always give the same trace hash, and hours of line time take seconds.
    /// </summary>
    /// <param name="scenario">The scenario.</param>
    /// <param name="cycleCount">Overrides the scenario's cycle count.</param>
    /// <param name="onCycle">Called after each cycle, such as for progress or soak sampling.</param>
    /// <returns>The result.</returns>
    public ScenarioRunResult RunToCompletion(ScenarioDefinition scenario, int? cycleCount = null, Action<CycleResult>? onCycle = null)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        var collector = new StatisticsCollector(scenario.Cycle.TargetMs);
        string? stoppedEarly = null;
        ScenarioRunner? runner = null;

        Engine.Post(() =>
        {
            runner = StartScenario(scenario, cycleCount, r =>
            {
                r.CycleCompleted += cycle =>
                {
                    collector.Add(cycle);
                    onCycle?.Invoke(cycle);
                };
                r.Finished += reason => stoppedEarly = reason;
            });
        });

        Exception? startupFailure = null;
        Engine.UnhandledModelException += OnFailure;
        try
        {
            Engine.RunUntil(() => runner?.IsFinished == true || startupFailure is not null);
        }
        finally
        {
            Engine.UnhandledModelException -= OnFailure;
        }

        if (startupFailure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(startupFailure).Throw();
        }

        if (runner is { IsFinished: false })
        {
            // Nothing left to happen, yet the scenario is still waiting: nobody can ever satisfy what it waits for.
            var stalledOn = runner.CurrentActivity;
            Engine.Post(() => runner.Abort($"진행 불가: '{stalledOn}' 단계를 끝낼 이벤트가 없습니다."));
            Engine.RunUntil(() => runner.IsFinished);
        }

        return new ScenarioRunResult(scenario.Name, collector.Compute(), stoppedEarly, Engine.GetTraceHash(), new SimDuration(Engine.Now.Nanoseconds).TotalSeconds, collector.RetainedFailures, Engine.Pacing);

        void OnFailure(Exception ex) => startupFailure = ex;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await Engine.StopAsync().ConfigureAwait(false);
        await Host.DisposeAsync().ConfigureAwait(false);
        Engine.Dispose();
    }

    private static DeviceConfig ToConfig(DeviceDefinition definition, string? baseDirectory)
    {
        var faces = definition.Faces.ConvertAll(f => new FaceConfig(f.Protocol, ToElement(f.Settings)));
        return new DeviceConfig(definition.Id, definition.DisplayName, ToElement(definition.Settings), faces, baseDirectory);
    }

    private static JsonElement ToElement(System.Text.Json.Nodes.JsonObject? settings) =>
        JsonSerializer.SerializeToElement(settings ?? [], DefinitionJson.Options);
}
