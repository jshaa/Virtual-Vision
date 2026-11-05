using System.Text.Json;
using System.Text.Json.Nodes;
using VirtualVision.Abstractions;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Running;
using VirtualVision.Application.Scenarios;
using VirtualVision.Drivers;
using VirtualVision.Infrastructure.Plugins;
using Xunit;

namespace VirtualVision.Application.Tests;

public sealed class ScenarioTests
{
    internal static DriverRegistry Registry() =>
        new([new ModbusPlcDriver(), new VirtualMotionDriver(), new VirtualCameraDriver(), new VirtualIoDriver(), new GenericTcpDriver(), new StaticEquipmentDriver()]);

    internal static string SamplePath(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "VirtualVision.sln")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory!.FullName, "samples", "line-a", name);
    }

    private static DeviceDefinition Device(string id, string type, string? settings = null) => new()
    {
        Id = id,
        Type = type,
        Settings = settings is null ? null : JsonNode.Parse(settings)!.AsObject(),
    };

    private static ProjectDefinition Line() => new()
    {
        Name = "test",
        Devices =
        [
            Device("cam", "camera.virtual", """{ "exposureMs": 10, "processingMs": 40, "width": 8, "height": 8 }"""),
            Device("m", "motion.virtual", """{ "axes": [ { "name": "X", "minMm": 0, "maxMm": 1000 } ] }"""),
            Device("plc", "plc.modbus", """{ "tags": [ { "name": "Go", "address": "coil:0", "type": "bool" } ] }"""),
            Device("io", "io.virtual"),
            Device("tcp", "tcp.text"),
        ],
    };

    private static ScenarioRunResult Run(ScenarioDefinition scenario, int? cycles = null, ulong seed = 1)
    {
        var session = SimulationSession.Create(Line(), Registry(), seed);
        try
        {
            return session.RunToCompletion(scenario, cycles);
        }
        finally
        {
            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static ScenarioDefinition Scenario(params ScenarioStep[] steps) => new()
    {
        Name = "t",
        Cycle = new CycleOptions { Count = 1, StepTimeoutMs = 5000, TimeoutMs = 20000 },
        Steps = [.. steps],
    };

    [Fact]
    public void CycleTime_IsMeasuredInSimulationTime()
    {
        var result = Run(Scenario(new DelayStep { Id = "a", Ms = 100 }, new DelayStep { Id = "b", Ms = 250 }), cycles: 3);

        Assert.Equal(3, result.Statistics.OkCycles);
        Assert.Equal(350.0, result.Statistics.CycleTime.Mean, 6);
        Assert.Equal("b", result.Statistics.Bottleneck);
        Assert.Equal(250.0, result.Statistics.Steps.Single(s => s.Id == "b").Duration.Mean, 6);
    }

    [Fact]
    public void Trigger_WaitsForFrame_AndChecksResult()
    {
        var ok = Run(Scenario(new TriggerStep { Id = "t", Device = "cam", Expect = "ok" }));
        var ng = Run(Scenario(new TriggerStep { Id = "t", Device = "cam", Expect = "ng" }));

        Assert.Equal(50.0, ok.Statistics.CycleTime.Mean, 6);
        Assert.Equal(1, ng.Statistics.CountsByStatus[CycleStatus.Ng]);
        Assert.Equal("t", ng.Failures[0].FailedStep);
    }

    [Fact]
    public void DroppedFrame_TimesOut_NamingTheStep()
    {
        var scenario = Scenario(
            new FaultStep { Device = "cam", Kind = "drop-frame", Count = 1 },
            new TriggerStep { Id = "shot", Device = "cam", TimeoutMs = 300 });

        var result = Run(scenario);

        Assert.Equal(1, result.Statistics.CountsByStatus[CycleStatus.Timeout]);
        Assert.Equal("shot", result.Failures[0].FailedStep);
        Assert.Contains("300", result.Failures[0].Failure);
        Assert.Equal(300.0, result.Failures[0].DurationMs, 6);
    }

    [Fact]
    public void MotionAlarm_FailsCycle_AndRecoversForTheNext()
    {
        var scenario = new ScenarioDefinition
        {
            Name = "t",
            Cycle = new CycleOptions { Count = 3 },
            Steps =
            [
                new FaultStep { Device = "m", Kind = "servo-alarm", Count = 1, OnlyInCycle = 2 },
                new MoveStep { Id = "go", Device = "m", Targets = new() { ["X"] = 100 }, VelocityMmPerS = 500, AccelerationMmPerS2 = 5000 },
                new MoveStep { Id = "back", Device = "m", Targets = new() { ["X"] = 0 }, VelocityMmPerS = 500, AccelerationMmPerS2 = 5000 },
            ],
        };

        var result = Run(scenario);

        Assert.Equal(2, result.Statistics.OkCycles);
        Assert.Equal(1, result.Statistics.CountsByStatus[CycleStatus.Failed]);
        Assert.Equal(2, result.Failures[0].Index);
        Assert.Contains("SERVO", result.Failures[0].Failure);
        Assert.Equal(3, result.Statistics.TotalCycles);
    }

    [Fact]
    public void OnFailureStop_EndsTheRun()
    {
        var scenario = Scenario(new TriggerStep { Device = "cam", Expect = "ng" });
        scenario.Cycle.Count = 5;
        scenario.Cycle.OnFailure = "stop";

        var result = Run(scenario);

        Assert.Equal(1, result.Statistics.TotalCycles);
        Assert.Contains("실패로 중단", result.StoppedEarly);
    }

    [Fact]
    public void CycleTimeout_EndsCycle_EvenWhenStepWouldTakeLonger()
    {
        var scenario = Scenario(new DelayStep { Id = "long", Ms = 5000, TimeoutMs = 100000 });
        scenario.Cycle.TimeoutMs = 1000;

        var result = Run(scenario);

        Assert.Equal(1, result.Statistics.CountsByStatus[CycleStatus.Timeout]);
        Assert.Equal(1000.0, result.Failures[0].DurationMs, 6);
    }

    [Fact]
    public void Parallel_TakesTheLongestBranch()
    {
        var scenario = Scenario(new ParallelStep
        {
            Id = "both",
            Branches =
            [
                [new DelayStep { Ms = 100 }],
                [new DelayStep { Ms = 300 }, new DelayStep { Ms = 50 }],
            ],
        });

        Assert.Equal(350.0, Run(scenario).Statistics.CycleTime.Mean, 6);
    }

    [Fact]
    public void Parallel_FirstFailure_CancelsOtherBranches()
    {
        var scenario = Scenario(new ParallelStep
        {
            Branches =
            [
                [new TriggerStep { Device = "cam", Expect = "ng" }],
                [new DelayStep { Ms = 10000 }],
            ],
        });

        var result = Run(scenario);

        Assert.Equal(1, result.Statistics.CountsByStatus[CycleStatus.Ng]);
        Assert.Equal(50.0, result.Failures[0].DurationMs, 6);
    }

    [Fact]
    public void StartsCycle_ExcludesIdleWait_FromCycleTime()
    {
        var scenario = Scenario(
            new ParallelStep
            {
                Id = "wait-for-part",
                StartsCycle = true,
                Branches =
                [
                    [new DelayStep { Ms = 5000 }, new InjectStep { Device = "tcp", Payload = "PART" }],
                    [new WaitMessageStep { Device = "tcp", EqualsText = "PART" }],
                ],
            },
            new DelayStep { Id = "work", Ms = 200 });

        var result = Run(scenario);

        Assert.Equal(200.0, result.Statistics.CycleTime.Mean, 6);
        Assert.DoesNotContain(result.Statistics.Steps, s => s.Id == "wait-for-part");
    }

    [Fact]
    public void WaitMessage_KeepsEarlyMessages_SoFastRepliesAreNotLost()
    {
        // Legacy defect R4: a reply arriving during a delay used to be dropped, stalling the cycle until the watchdog fired.
        var scenario = Scenario(
            new InjectStep { Device = "tcp", Payload = "REPLY" },
            new DelayStep { Ms = 500 },
            new WaitMessageStep { Id = "w", Device = "tcp", EqualsText = "REPLY" });

        var result = Run(scenario);

        Assert.Equal(1, result.Statistics.OkCycles);
        Assert.Equal(500.0, result.Statistics.CycleTime.Mean, 6);
    }

    [Fact]
    public void WaitMessage_AlsoCompletedBy_BackfillsSkippedIntermediateReply()
    {
        // The legacy "implicit success" rule: PLACE_DONE without TRACKING_DONE completes both steps.
        var scenario = Scenario(
            new InjectStep { Device = "tcp", Payload = "PLACE_DONE" },
            new WaitMessageStep { Id = "tracking", Device = "tcp", EqualsText = "TRACKING_DONE", AlsoCompletedBy = "PLACE_DONE" },
            new WaitMessageStep { Id = "place", Device = "tcp", EqualsText = "PLACE_DONE" });

        Assert.Equal(1, Run(scenario).Statistics.OkCycles);
    }

    [Fact]
    public void B3_AbortMessage_EndsCycle_AndNothingFromThatCycleSurvives()
    {
        var scenario = Scenario(
            new ParallelStep
            {
                Branches =
                [
                    [new DelayStep { Ms = 100 }, new InjectStep { Device = "tcp", Payload = "ABORT" }],
                    [new DelayStep { Ms = 500 }, new SetTagStep { Device = "plc", Tag = "Go", Value = 1 }],
                ],
            });
        scenario.AbortOn = new AbortCondition { Device = "tcp", EqualsText = "ABORT" };
        var session = SimulationSession.Create(Line(), Registry());
        try
        {
            var result = session.RunToCompletion(scenario);
            session.Engine.RunUntil();

            Assert.Equal(1, result.Statistics.CountsByStatus[CycleStatus.Aborted]);
            Assert.Equal(100.0, result.Failures[0].DurationMs, 6);
            Assert.Equal(0.0, session.Host.GetCapability<IPlcMemory>("plc").ReadTag("Go"));
        }
        finally
        {
            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    [Fact]
    public void WaitTag_And_WaitIo_ReactToChanges()
    {
        var scenario = Scenario(new ParallelStep
        {
            Branches =
            [
                [new DelayStep { Ms = 50 }, new SetTagStep { Device = "plc", Tag = "Go", Value = 1 }, new DelayStep { Ms = 50 }, new SetIoStep { Device = "io", Channel = 2, Output = false, Level = true }],
                [new WaitTagStep { Device = "plc", Tag = "Go", EqualsValue = 1 }, new WaitIoStep { Device = "io", Channel = 2, Output = false, Level = true }],
            ],
        });

        Assert.Equal(100.0, Run(scenario).Statistics.CycleTime.Mean, 6);
    }

    [Fact]
    public void Signal_FromExternalProgram_CompletesWaitSignal()
    {
        var session = SimulationSession.Create(Line(), Registry());
        try
        {
            var scenario = Scenario(new WaitSignalStep { Id = "ext", Name = "done", StartsCycle = true });
            ScenarioRunner? runner = null;
            session.Engine.Post(() => runner = session.StartScenario(scenario));
            session.Engine.RunUntil();
            Assert.False(runner!.IsFinished);

            session.Engine.Post(() => runner.Signal("done"));
            session.Engine.RunUntil();

            Assert.True(runner.IsFinished);
        }
        finally
        {
            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    [Fact]
    public void Stall_IsReported_NotHung()
    {
        var scenario = Scenario(new WaitMessageStep { Id = "never", Device = "tcp", EqualsText = "X", StartsCycle = true });

        var result = Run(scenario);

        Assert.Contains("never", result.StoppedEarly);
        Assert.Equal(1, result.Statistics.CountsByStatus[CycleStatus.Aborted]);
    }

    [Fact]
    public void Validator_NamesEveryProblem_BeforeAnythingRuns()
    {
        var scenario = Scenario(
            new SetTagStep { Id = "s1", Device = "plc", Tag = "Nope" },
            new TriggerStep { Id = "s2", Device = "plc" },
            new HomeStep { Id = "s3", Device = "m", Axis = "Q" },
            new SetIoStep { Id = "s4", Device = "io", Channel = 99 },
            new SendStep { Id = "s5", Device = "ghost" });
        var session = SimulationSession.Create(Line(), Registry());
        try
        {
            var errors = ScenarioValidator.Validate(scenario, session.Host);

            Assert.Equal(5, errors.Count);
            Assert.Contains(errors, e => e.Contains("Nope", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.Contains("ICamera", StringComparison.Ordinal));
            Assert.Contains(errors, e => e.Contains("ghost", StringComparison.Ordinal));
        }
        finally
        {
            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    [Fact]
    public void Statistics_Percentiles_UseNearestRank()
    {
        var summary = DurationSummary.From(Enumerable.Range(1, 100).Select(i => (double)i).ToList());

        Assert.Equal(50, summary.P50);
        Assert.Equal(95, summary.P95);
        Assert.Equal(99, summary.P99);
        Assert.Equal(100, summary.Max);
        Assert.Equal(50.5, summary.Mean);
    }

    [Fact]
    public void Statistics_TargetRate_CountsOnlySuccessfulCycles()
    {
        var collector = new StatisticsCollector(targetMs: 100);
        collector.Add(new CycleResult(1, CycleStatus.Ok, 90, default, null, null, []));
        collector.Add(new CycleResult(2, CycleStatus.Ok, 110, default, null, null, []));
        collector.Add(new CycleResult(3, CycleStatus.Timeout, 5, default, "x", "y", []));

        var stats = collector.Compute();

        Assert.Equal(0.5, stats.WithinTargetRate);
        Assert.Equal(1 / 3.0, stats.FailureRate, 6);
        Assert.Equal(2, stats.CycleTime.Count);
    }

    [Fact]
    public void Samples_Run_AndAreRepeatable()
    {
        foreach (var scenarioFile in new[] { "pick-and-place.scenario.json", "robot-sequence.scenario.json" })
        {
            string RunSample()
            {
                var project = ProjectStore.Load(SamplePath("line-a.vvproj"));
                var session = SimulationSession.Create(project, Registry());
                try
                {
                    var result = session.RunToCompletion(ScenarioDefinition.Load(SamplePath(scenarioFile)));
                    Assert.Null(result.StoppedEarly);
                    Assert.Equal(0, result.Statistics.FailureRate);
                    Assert.True(result.Statistics.OkCycles > 0);
                    return result.TraceHash;
                }
                finally
                {
                    session.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
            }

            Assert.Equal(RunSample(), RunSample());
        }
    }

    [Fact]
    public void Soak_Passes_WithCleanScenario_AndFails_OnFailureRate()
    {
        var project = ProjectStore.Load(SamplePath("line-a.vvproj"));
        var scenario = ScenarioDefinition.Load(SamplePath("pick-and-place.scenario.json"));
        var clean = SimulationSession.Create(project, Registry());
        SoakReport passed;
        try
        {
            passed = SoakRunner.Run(clean, scenario, new SoakOptions { Cycles = 300, TraceTailLength = 20 });
        }
        finally
        {
            clean.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        Assert.True(passed.Passed, string.Join(" / ", passed.Violations));
        Assert.Equal(300, passed.Run.Statistics.OkCycles);
        Assert.True(passed.Samples.Count > 2);

        scenario.Steps.Insert(0, new FaultStep { Device = "cam1", Kind = "drop-frame", Probability = 0.1 });
        scenario.Steps.Single(s => s.Id == "검사").TimeoutMs = 200;
        var faulty = SimulationSession.Create(ProjectStore.Load(SamplePath("line-a.vvproj")), Registry());
        try
        {
            var failed = SoakRunner.Run(faulty, scenario, new SoakOptions { Cycles = 100, TraceTailLength = 20 });

            Assert.False(failed.Passed);
            Assert.Contains(failed.Violations, v => v.Contains("실패율", StringComparison.Ordinal));
            Assert.NotEmpty(failed.Failures);
            Assert.NotEmpty(failed.Failures[0].TraceTail);
        }
        finally
        {
            faulty.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    [Fact]
    public void Reports_AreWritten_AndEscapeUserText()
    {
        var directory = Directory.CreateTempSubdirectory("vv-report").FullName;
        try
        {
            var result = Run(Scenario(new TriggerStep { Id = "<script>", Device = "cam", Expect = "ng" }));
            var html = Path.Combine(directory, "r.html");
            var json = Path.Combine(directory, "r.json");

            ReportWriter.WriteHtml(html, result);
            ReportWriter.WriteJson(json, result);

            Assert.Contains("&lt;script&gt;", File.ReadAllText(html));
            Assert.DoesNotContain("<script>", File.ReadAllText(html));
            using var parsed = JsonDocument.Parse(File.ReadAllText(json));
            Assert.Equal(1, parsed.RootElement.GetProperty("statistics").GetProperty("totalCycles").GetInt32());
            Assert.Contains("사이클", ReportWriter.Summarize(result));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
