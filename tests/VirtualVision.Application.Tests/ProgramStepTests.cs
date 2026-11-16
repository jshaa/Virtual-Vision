using VirtualVision.Application.Projects;
using VirtualVision.Application.Running;
using VirtualVision.Application.Scenarios;
using VirtualVision.Infrastructure.Programs;
using Xunit;

namespace VirtualVision.Application.Tests;

/// <summary>The launch, ui, waitLog and stopProgram steps, against a program double that answers at once.</summary>
public sealed class ProgramStepTests
{
    /// <summary>A program under test: shows its window after a few looks, writes a log line per button, may refuse to close.</summary>
    private sealed class FakePrograms : IProgramHost
    {
        public List<string> Calls { get; } = [];

        public Dictionary<string, List<string>> Logs { get; } = [];

        public int LooksBeforeWindow { get; set; } = 3;

        public bool RefusesToClose { get; set; }

        public string? LaunchedPath { get; private set; }

        private int _looks;
        private bool _running;
        private bool _exited;

        public bool CallsMayBlock => false;

        public IReadOnlyList<ProgramInfo> Running => _running ? [new ProgramInfo("app", 42, "app.exe")] : [];

        public event Action<string, int>? ExitedUnexpectedly;

        public event Action<string, string, string>? DialogAnswered;

        public IReadOnlyList<DialogRule> Rules { get; private set; } = [];

        public void AnswerDialogs(string name, IReadOnlyList<DialogRule> rules)
        {
            Rules = rules;
            DialogAnswered?.Invoke(name, "Camera SDK: no frame grabber", rules[0].Click);
        }

        public IReadOnlyDictionary<string, string?>? LaunchedEnvironment { get; private set; }

        public int Launch(string name, string path, string? arguments, string? workingDirectory, IReadOnlyDictionary<string, string?>? environment = null)
        {
            Calls.Add($"launch {name}");
            LaunchedPath = path;
            LaunchedEnvironment = environment;
            _running = true;
            _exited = false;
            _looks = 0;
            return 42;
        }

        public ProgramState GetState(string name) =>
            new(42, _running && ++_looks > LooksBeforeWindow, _exited, _exited ? 3 : null);

        public void Click(string name, string control)
        {
            Calls.Add($"click {control}");
            switch (control)
            {
                case "Missing":
                    throw new ProgramControlException("컨트롤을 찾을 수 없습니다: Missing");
                case "Crash":
                    _running = false;
                    _exited = true;
                    ExitedUnexpectedly?.Invoke(name, 3);
                    return;
                default:
                    Log("name:txtLog").Add($"[UI] {control} pressed");
                    return;
            }
        }

        public void SetText(string name, string control, string text) => Calls.Add($"set {control}={text}");

        public IReadOnlyList<string> ReadNewLogLines(string name, LogSource source)
        {
            var lines = Log(source.Control ?? source.File!);
            var copy = lines.ToList();
            lines.Clear();
            return copy;
        }

        public bool Stop(string name, bool force, int waitMs)
        {
            Calls.Add($"stop force={force}");
            if (RefusesToClose && !force)
            {
                return false;
            }

            _running = false;
            return !RefusesToClose;
        }

        public void Dispose()
        {
        }

        public List<string> Log(string key)
        {
            if (!Logs.TryGetValue(key, out var lines))
            {
                lines = [];
                Logs[key] = lines;
            }

            return lines;
        }
    }

    private static ProjectDefinition Empty() => new() { Name = "p", Devices = [] };

    private static ScenarioDefinition Scenario(List<ScenarioStep> setup, params ScenarioStep[] steps) => new()
    {
        Name = "programs",
        Cycle = new CycleOptions { Count = 1, StepTimeoutMs = 5000, TimeoutMs = 20000, OnFailure = "stop" },
        Setup = setup,
        Steps = [.. steps],
    };

    private static (ScenarioRunResult Result, List<string> Trace) Run(ScenarioDefinition scenario, FakePrograms programs, string? mxNotRouted = null)
    {
        var session = SimulationSession.Create(Empty(), ScenarioTests.Registry());
        session.Programs = programs;
        session.MxNotRouted = mxNotRouted;
        var trace = new List<string>();
        session.Engine.EventPublished += e => trace.Add($"{e.Kind} {e.Detail}");
        try
        {
            return (session.RunToCompletion(scenario), trace);
        }
        finally
        {
            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static LaunchStep Launch() => new() { Program = "app", Path = "app.exe" };

    [Fact]
    public void Launch_WaitsForTheWindow_ThenUiAndLogAndStopWork()
    {
        var programs = new FakePrograms();
        var scenario = Scenario(
            [Launch(), new UiStep { Program = "app", Action = "setText", Control = "name:txtIp", Text = "127.0.0.1" }],
            new UiStep { Program = "app", Control = "Connect" },
            new WaitLogStep { Program = "app", Control = "name:txtLog", Contains = "Connect pressed" },
            new StopProgramStep { Program = "app" });

        var (result, trace) = Run(scenario, programs);

        Assert.Equal(1, result.Statistics.OkCycles);
        Assert.Equal(["launch app", "set name:txtIp=127.0.0.1", "click Connect", "stop force=False"], programs.Calls);
        Assert.Contains("program.ready app", trace);
        Assert.Contains("program.log app [UI] Connect pressed", trace);
        Assert.Contains("program.stop app closed", trace);
    }

    [Fact]
    public void WaitLog_ConsumesLines_SoTheSameTextIsNeededTwiceForTwoSteps()
    {
        var programs = new FakePrograms();
        programs.Log("app.log").AddRange(["start", "READY", "other"]);
        var scenario = Scenario(
            [Launch()],
            new WaitLogStep { Program = "app", File = "app.log", Contains = "READY" },
            new WaitLogStep { Program = "app", File = "app.log", Contains = "READY", TimeoutMs = 1000 });

        var (result, _) = Run(scenario, programs);

        Assert.Equal(0, result.Statistics.OkCycles);
        Assert.Contains("1000ms", result.Failures[0].Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void StopProgram_FailsWhenTheProgramDoesNotCloseByItself()
    {
        var programs = new FakePrograms { RefusesToClose = true };
        var (result, trace) = Run(Scenario([Launch()], new StopProgramStep { Program = "app", WaitMs = 2000 }), programs);

        Assert.Equal("app: 2000ms 안에 닫히지 않았습니다.", result.Failures[0].Failure);
        Assert.Contains("program.stop app still-running", trace);
    }

    [Fact]
    public void ForcedStop_Succeeds_EvenWhenTheProcessHadToBeEnded()
    {
        var programs = new FakePrograms { RefusesToClose = true };
        var (result, _) = Run(Scenario([Launch()], new StopProgramStep { Program = "app", Force = true }), programs);

        Assert.Equal(1, result.Statistics.OkCycles);
    }

    [Fact]
    public void ProgramExitingDuringACycle_FailsThatCycle()
    {
        var programs = new FakePrograms();
        var scenario = Scenario(
            [Launch()],
            new UiStep { Program = "app", Control = "Crash" },
            new DelayStep { Ms = 1000 });

        var (result, trace) = Run(scenario, programs);

        Assert.Equal("대상 프로그램 'app'이 예기치 않게 종료됨 (종료 코드 3)", result.Failures[0].Failure);
        Assert.Contains("program.exited app 3", trace);
    }

    [Fact]
    public void AControlThatCannotBeFound_FailsTheStepWithTheHostsMessage()
    {
        var (result, _) = Run(Scenario([Launch()], new UiStep { Program = "app", Control = "Missing" }), new FakePrograms());

        Assert.Equal("컨트롤을 찾을 수 없습니다: Missing", result.Failures[0].Failure);
    }

    [Fact]
    public void ProgramThatNeverShowsAWindow_TimesOutTheLaunch()
    {
        var programs = new FakePrograms { LooksBeforeWindow = int.MaxValue };
        var launch = Launch();
        launch.TimeoutMs = 3000;
        var (result, _) = Run(Scenario([launch], new DelayStep { Ms = 1 }), programs);

        Assert.StartsWith("초기화 실패", result.StoppedEarly, StringComparison.Ordinal);
    }

    [Fact]
    public void AnMxComponentProgram_IsNotStarted_WhenMxComponentDoesNotReachTheRun()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"vv-mxlaunch-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var mxProgram = Path.Combine(folder, "mx.exe");
            File.WriteAllText(mxProgram, "MZ ActUtlType.ActUtlType");
            var plainProgram = Path.Combine(folder, "plain", "plain.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(plainProgram)!);
            File.WriteAllText(plainProgram, "MZ Modbus");
            LaunchStep LaunchOf(string path) => new() { Program = "app", Path = path };

            // Not routed: the MX Component program is refused before anything starts, with the reason.
            var refused = new FakePrograms();
            var (result, _) = Run(Scenario([LaunchOf(mxProgram)], new DelayStep { Ms = 1 }), refused, "MX 대체 DLL을 찾을 수 없음");
            Assert.Empty(refused.Calls);
            Assert.StartsWith("초기화 실패", result.StoppedEarly, StringComparison.Ordinal);
            Assert.Contains("app: MX Component를 쓰는 프로그램이지만", result.StoppedEarly, StringComparison.Ordinal);
            Assert.Contains("원인: MX 대체 DLL을 찾을 수 없음", result.StoppedEarly, StringComparison.Ordinal);

            // Not routed, but the program does not use MX Component: it starts.
            var plain = new FakePrograms();
            Assert.Equal(1, Run(Scenario([LaunchOf(plainProgram)], new DelayStep { Ms = 1 }), plain, "MX 대체 DLL을 찾을 수 없음").Result.Statistics.OkCycles);
            Assert.Equal(["launch app"], plain.Calls);

            // Routed: the MX Component program starts.
            var routed = new FakePrograms();
            Assert.Equal(1, Run(Scenario([LaunchOf(mxProgram)], new DelayStep { Ms = 1 }), routed).Result.Statistics.OkCycles);
            Assert.Equal(["launch app"], routed.Calls);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void LaunchPath_IsRelativeToTheScenarioFile()
    {
        var programs = new FakePrograms();
        var scenario = Scenario([Launch()], new DelayStep { Ms = 1 });
        scenario.BaseDirectory = Path.Combine(Path.GetTempPath(), "scenarios");

        Run(scenario, programs);

        Assert.Equal(Path.Combine(Path.GetTempPath(), "scenarios", "app.exe"), programs.LaunchedPath);
    }

    [Fact]
    public void AbsentLog_PassesWhenTheLineStaysAway_AndFailsWhenItAppears()
    {
        var quiet = new FakePrograms();
        var (passed, _) = Run(Scenario([Launch()], new WaitLogStep { Program = "app", Control = "name:txtLog", Contains = "PICKING_READY", AbsentForMs = 3000 }), quiet);
        Assert.Equal(1, passed.Statistics.OkCycles);

        var noisy = new FakePrograms();
        var (failed, _) = Run(Scenario(
            [Launch()],
            new UiStep { Program = "app", Control = "PICKING_READY" },
            new WaitLogStep { Program = "app", Control = "name:txtLog", Contains = "PICKING_READY", AbsentForMs = 3000 }), noisy);
        Assert.Equal("app: 나오면 안 되는 로그가 나왔습니다: [UI] PICKING_READY pressed", failed.Failures[0].Failure);
    }

    [Fact]
    public void AbsentLog_LongerThanTheStepLimit_IsNotCutShort()
    {
        var scenario = Scenario([Launch()], new WaitLogStep { Program = "app", Control = "name:txtLog", Contains = "x", AbsentForMs = 12000 });

        var (result, _) = Run(scenario, new FakePrograms());

        Assert.Equal(1, result.Statistics.OkCycles);
    }

    [Fact]
    public void AProgramWithoutAWindow_IsReadyOnceStarted_AndDialogRulesReachTheHost()
    {
        var programs = new FakePrograms { LooksBeforeWindow = int.MaxValue };
        var launch = Launch();
        launch.WaitForWindow = false;
        launch.Dialogs = [new DialogRule { Contains = "frame grabber", Click = "No" }];

        var (result, trace) = Run(Scenario([launch], new DelayStep { Ms = 10 }), programs);

        Assert.Equal(1, result.Statistics.OkCycles);
        Assert.Equal("frame grabber", Assert.Single(programs.Rules).Contains);
        Assert.Contains("program.dialog app [Camera SDK: no frame grabber] No", trace);
    }

    [Fact]
    public void WaitMessage_StartsWith_TakesAMessageCarryingValues()
    {
        var project = new ProjectDefinition { Name = "p", Devices = [new DeviceDefinition { Id = "cmd", Type = "tcp.text" }] };
        var session = SimulationSession.Create(project, ScenarioTests.Registry());
        try
        {
            var scenario = Scenario(
                [],
                new InjectStep { Device = "cmd", Payload = "CALC_DATA,12.500,-3.250,0.000,90.000" },
                new WaitMessageStep { Device = "cmd", StartsWith = "CALC_DATA" });

            Assert.Equal(1, session.RunToCompletion(scenario).Statistics.OkCycles);
        }
        finally
        {
            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    [Fact]
    public void Validator_RefusesProgramSteps_WithoutAProgramHost_AndChecksTheirFields()
    {
        var session = SimulationSession.Create(Empty(), ScenarioTests.Registry());
        try
        {
            var scenario = Scenario(
                [],
                new UiStep { Program = "ghost", Action = "type", Control = "" },
                new WaitLogStep { Program = "ghost", Contains = "x", Control = "a", File = "b" });

            var errors = ScenarioValidator.Validate(scenario, session.Host);

            Assert.Contains(errors, e => e.Contains("실시간", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.Contains("click 또는 setText", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.Contains("control(", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.Contains("하나만", StringComparison.Ordinal));
            Assert.Equal(2, errors.Count(e => e.Contains("'ghost'", StringComparison.Ordinal)));
            Assert.DoesNotContain(ScenarioValidator.Validate(Scenario([Launch()], new StopProgramStep { Program = "app" }), session.Host, new FakePrograms()), e => e.Length > 0);
        }
        finally
        {
            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    [Fact]
    public void LaunchEnvironment_IsReadFromTheScenario_AndReachesTheHost()
    {
        const string json = """
            {
              "schema": "vv.scenario/1",
              "name": "p",
              "setup": [ { "type": "launch", "program": "app", "path": "app.exe", "environment": { "PYLON_CAMEMU": "1", "OLD_SDK": null } } ],
              "steps": [ { "type": "delay", "ms": 1 } ]
            }
            """;
        var scenario = ScenarioDefinition.Parse(json, "p.json");
        scenario.Cycle = new CycleOptions { Count = 1, StepTimeoutMs = 5000, TimeoutMs = 20000, OnFailure = "stop" };
        var programs = new FakePrograms();

        var (result, _) = Run(scenario, programs);

        Assert.Null(result.StoppedEarly);
        Assert.NotNull(programs.LaunchedEnvironment);
        Assert.Equal("1", programs.LaunchedEnvironment["PYLON_CAMEMU"]);
        Assert.True(programs.LaunchedEnvironment.ContainsKey("OLD_SDK"));
        Assert.Null(programs.LaunchedEnvironment["OLD_SDK"]);

        var written = ScenarioDefinition.Parse(System.Text.Json.JsonSerializer.Serialize(scenario, DefinitionJson.Options), "p.json");
        Assert.Equal(programs.LaunchedEnvironment.OrderBy(p => p.Key), Assert.IsType<LaunchStep>(written.Setup[0]).Environment!.OrderBy(p => p.Key));
    }

    [Fact]
    public void Validator_RefusesEnvironmentVariableNames_ThatWindowsCannotHold()
    {
        var session = SimulationSession.Create(Empty(), ScenarioTests.Registry());
        try
        {
            var launch = Launch();
            launch.Environment = new() { ["GOOD"] = "1", ["A=B"] = "x", [" "] = "y" };

            var errors = ScenarioValidator.Validate(Scenario([launch], new DelayStep { Ms = 1 }), session.Host, new FakePrograms());

            Assert.Equal(2, errors.Count(e => e.Contains("환경 변수 이름", StringComparison.Ordinal)));
            Assert.Contains(errors, e => e.Contains("'A=B'", StringComparison.Ordinal));
        }
        finally
        {
            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task ARealProgram_GetsTheLaunchEnvironment_ExpandedAndWithRemovedVariables()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"vv-env-{Environment.ProcessId}-{Environment.TickCount64}");
        Directory.CreateDirectory(folder);
        var output = Path.Combine(folder, "env.txt");
        Environment.SetEnvironmentVariable("VV_TEST_ENV_BASE", "base");
        Environment.SetEnvironmentVariable("VV_TEST_ENV_GONE", "present");
        var host = new Win32ProgramHost();
        try
        {
            host.Launch(
                "env",
                Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                "/c echo [%VV_TEST_ENV_SET%][%VV_TEST_ENV_GONE%]> env.txt",
                folder,
                new Dictionary<string, string?> { ["VV_TEST_ENV_SET"] = "%VV_TEST_ENV_BASE%-1", ["VV_TEST_ENV_GONE"] = null });
            for (var i = 0; i < 200 && !host.GetState("env").Exited; i++)
            {
                await Task.Delay(50);
            }

            Assert.True(host.GetState("env").Exited);
            Assert.Equal("[base-1][%VV_TEST_ENV_GONE%]", File.ReadAllText(output).Trim());
            Assert.Equal("present", Environment.GetEnvironmentVariable("VV_TEST_ENV_GONE"));
        }
        finally
        {
            host.Dispose();
            Environment.SetEnvironmentVariable("VV_TEST_ENV_BASE", null);
            Environment.SetEnvironmentVariable("VV_TEST_ENV_GONE", null);
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void ProgramSteps_RoundTripThroughTheScenarioFormat()
    {
        const string json = """
            {
              "schema": "vv.scenario/1",
              "name": "p",
              "setup": [ { "type": "launch", "program": "app", "path": "app.exe", "arguments": "/auto" } ],
              "steps": [
                { "type": "ui", "program": "app", "action": "setText", "control": "name:txtIp", "text": "127.0.0.1" },
                { "type": "waitLog", "program": "app", "file": "log.txt", "encoding": "ks_c_5601-1987", "contains": "OK" },
                { "type": "stopProgram", "program": "app", "force": true }
              ]
            }
            """;

        var scenario = ScenarioDefinition.Parse(json, "p.json");

        var launch = Assert.IsType<LaunchStep>(scenario.Setup[0]);
        Assert.Equal("/auto", launch.Arguments);
        Assert.Equal("127.0.0.1", Assert.IsType<UiStep>(scenario.Steps[0]).Text);
        Assert.Equal("ks_c_5601-1987", Assert.IsType<WaitLogStep>(scenario.Steps[1]).Encoding);
        Assert.True(Assert.IsType<StopProgramStep>(scenario.Steps[2]).Force);
    }
}
