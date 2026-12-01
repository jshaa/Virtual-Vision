using System.Text.Json.Nodes;
using VirtualVision.Abstractions;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Rules;
using VirtualVision.Application.Running;
using VirtualVision.Application.Scenarios;
using Xunit;

namespace VirtualVision.Application.Tests;

/// <summary>Project rules: reactions that run by themselves alongside any scenario.</summary>
public sealed class RuleTests
{
    private static ProjectDefinition Line(params RuleDefinition[] rules) => new()
    {
        Name = "rules",
        Devices =
        [
            new DeviceDefinition
            {
                Id = "plc",
                Type = "plc.modbus",
                Settings = JsonNode.Parse("""
                    { "tags": [
                        { "name": "Req", "address": "coil:0", "type": "bool" },
                        { "name": "Done", "address": "coil:1", "type": "bool" },
                        { "name": "MoveReq", "address": "coil:2", "type": "bool" },
                        { "name": "MoveDone", "address": "coil:3", "type": "bool" },
                        { "name": "Heart", "address": "holding:0", "type": "int16" },
                        { "name": "Code", "address": "holding:1", "type": "int16" },
                        { "name": "Echo", "address": "holding:2", "type": "int16" },
                        { "name": "TargetX", "address": "holding:3", "type": "int16" },
                        { "name": "Model", "address": "holding:10", "type": "string", "length": 8 }
                    ] }
                    """)!.AsObject(),
            },
            new DeviceDefinition { Id = "cmd", Type = "tcp.text" },
            new DeviceDefinition { Id = "io", Type = "io.virtual" },
            new DeviceDefinition { Id = "m", Type = "motion.virtual", Settings = JsonNode.Parse("""{ "axes": [ { "name": "X", "minMm": 0, "maxMm": 1000 } ] }""")!.AsObject() },
            new DeviceDefinition { Id = "cam", Type = "camera.virtual", Settings = JsonNode.Parse("""{ "exposureMs": 10, "processingMs": 40, "width": 8, "height": 8 }""")!.AsObject() },
        ],
        Rules = rules.Length == 0 ? null : [.. rules],
    };

    private static ScenarioDefinition Scenario(params ScenarioStep[] steps) => new()
    {
        Name = "t",
        Cycle = new CycleOptions { Count = 1, StepTimeoutMs = 5000, TimeoutMs = 20000 },
        Steps = [.. steps],
    };

    private sealed record Outcome(ScenarioRunResult Result, List<string> Trace, IPlcMemory Plc, IMotionController Motion);

    private static Outcome Run(ProjectDefinition project, ScenarioDefinition scenario)
    {
        var session = SimulationSession.Create(project, ScenarioTests.Registry());
        var trace = new List<string>();
        session.Engine.EventPublished += e => trace.Add($"{e.Kind} {e.Detail}");
        try
        {
            var result = session.RunToCompletion(scenario);
            return new Outcome(result, trace, session.Host.GetCapability<IPlcMemory>("plc"), session.Host.GetCapability<IMotionController>("m"));
        }
        finally
        {
            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static RuleDefinition Rule(string id, RuleTrigger when, params RuleAction[] then) => new() { Id = id, When = when, Then = [.. then] };

    [Fact]
    public void ARequestBit_IsAnsweredWithADoneBit_AfterTheDelay()
    {
        var handshake = Rule("handshake", new TagTrigger { Device = "plc", Tag = "Req", EqualsValue = 1 }, new SetTagAction { Device = "plc", Tag = "Done", Value = 1 });
        handshake.DelayMs = 200;

        var run = Run(Line(handshake), Scenario(
            new SetTagStep { Device = "plc", Tag = "Req", Value = 1 },
            new WaitTagStep { Device = "plc", Tag = "Done", EqualsValue = 1 }));

        Assert.Equal(1, run.Result.Statistics.OkCycles);
        Assert.Equal(200.0, run.Result.Statistics.CycleTime.Mean, 6);
        Assert.Single(run.Trace, "rule.fire handshake");
    }

    [Fact]
    public void ATagRule_FiresWhenItsConditionBecomesTrue_NotWhileItStaysTrue()
    {
        var count = Rule("count", new TagTrigger { Device = "plc", Tag = "Req", EqualsValue = 1 }, new AddTagAction { Device = "plc", Tag = "Heart" });

        var run = Run(Line(count), Scenario(
            new SetTagStep { Device = "plc", Tag = "Req", Value = 1 },
            new SetTagStep { Device = "plc", Tag = "Req", Value = 1 },
            new SetTagStep { Device = "plc", Tag = "Req", Value = 0 },
            new SetTagStep { Device = "plc", Tag = "Req", Value = 1 }));

        Assert.Equal(2, run.Trace.Count(t => t == "rule.fire count"));
        Assert.Equal(2, run.Plc.ReadTag("Heart"));
    }

    [Fact]
    public void AnEveryRule_KeepsAHeartbeat_WrappingAtItsModulo()
    {
        var heartbeat = Rule("heartbeat", new EveryTrigger { Ms = 100 }, new AddTagAction { Device = "plc", Tag = "Heart", Value = 1, Modulo = 3 });

        var run = Run(Line(heartbeat), Scenario(new DelayStep { Ms = 1050 }));

        Assert.Equal(10, run.Trace.Count(t => t == "rule.fire heartbeat"));
        Assert.Equal(1, run.Plc.ReadTag("Heart"));
    }

    [Fact]
    public void ACopyRule_EchoesARequestCode()
    {
        var echo = Rule("echo", new TagTrigger { Device = "plc", Tag = "Code", NotEquals = 0 }, new CopyTagAction { Device = "plc", Tag = "Echo", FromTag = "Code" });

        var run = Run(Line(echo), Scenario(
            new SetTagStep { Device = "plc", Tag = "Code", Value = 7 },
            new WaitTagStep { Device = "plc", Tag = "Echo", EqualsValue = 7 }));

        Assert.Equal(1, run.Result.Statistics.OkCycles);
    }

    [Fact]
    public void AMessageRule_AnswersAMessage_AndAStringTagRule_FiresOnText()
    {
        var pong = Rule("pong", new MessageTrigger { Device = "cmd", StartsWith = "PING" }, new InjectAction { Device = "cmd", Payload = "PONG" });
        var model = Rule("model", new TagTrigger { Device = "plc", Tag = "Model", StartsWith = "AB" }, new SetTagAction { Device = "plc", Tag = "Done", Value = 1 });

        var run = Run(Line(pong, model), Scenario(
            new InjectStep { Device = "cmd", Payload = "PING,1" },
            new WaitMessageStep { Device = "cmd", EqualsText = "PONG" },
            new SetTagStep { Device = "plc", Tag = "Model", Text = "AB-1" },
            new WaitTagStep { Device = "plc", Tag = "Done", EqualsValue = 1 }));

        Assert.Equal(1, run.Result.Statistics.OkCycles);
    }

    [Fact]
    public void PlcRegisters_DriveAnAxis_AndTheDoneBitFollowsArrival()
    {
        // A positioning module's handshake: the PC writes a target and a start bit; the module moves and reports done.
        var positioning = Rule(
            "positioning",
            new TagTrigger { Device = "plc", Tag = "MoveReq", EqualsValue = 1 },
            new MoveAction { Device = "m", TargetsFromTags = new() { ["X"] = "plc:TargetX" }, VelocityMmPerS = 500, AccelerationMmPerS2 = 5000 },
            new SetTagAction { Device = "plc", Tag = "MoveDone", Value = 1 });

        var run = Run(Line(positioning), Scenario(
            new SetTagStep { Device = "plc", Tag = "TargetX", Value = 250 },
            new SetTagStep { Device = "plc", Tag = "MoveReq", Value = 1 },
            new WaitTagStep { Device = "plc", Tag = "MoveDone", EqualsValue = 1 }));

        Assert.Equal(1, run.Result.Statistics.OkCycles);
        Assert.Equal(250, run.Motion.GetState("X").PositionMm, 6);
        Assert.True(run.Result.Statistics.CycleTime.Mean > 500, "the done bit must wait for the move");
    }

    [Fact]
    public void AnIoInput_TriggersTheCamera_AndAnOutputFollowsTheFrame()
    {
        var inspect = Rule(
            "inspect",
            new IoTrigger { Device = "io", Channel = 2 },
            new TriggerAction { Device = "cam" },
            new SetIoAction { Device = "io", Channel = 3 });

        var run = Run(Line(inspect), Scenario(
            new SetIoStep { Device = "io", Channel = 2, Output = false, Level = true },
            new WaitIoStep { Device = "io", Channel = 3, Output = true, Level = true }));

        Assert.Equal(1, run.Result.Statistics.OkCycles);
        Assert.Equal(50.0, run.Result.Statistics.CycleTime.Mean, 6);
    }

    [Fact]
    public void AFailedAction_IsReported_AndStopsThatRule()
    {
        var tooFar = Rule(
            "tooFar",
            new TagTrigger { Device = "plc", Tag = "MoveReq", EqualsValue = 1 },
            new MoveAction { Device = "m", Targets = new() { ["X"] = 5000 } },
            new SetTagAction { Device = "plc", Tag = "MoveDone", Value = 1 });

        var run = Run(Line(tooFar), Scenario(new SetTagStep { Device = "plc", Tag = "MoveReq", Value = 1 }, new DelayStep { Ms = 10 }));

        Assert.Contains(run.Trace, t => t.StartsWith("rule.error 규칙 'tooFar': m X: Rejected", StringComparison.Ordinal));
        Assert.Equal(0, run.Plc.ReadTag("MoveDone"));
    }

    [Fact]
    public void ARuleThatFiresItselfWithoutADelay_IsStopped()
    {
        var loop = Rule("loop", new MessageTrigger { Device = "cmd", EqualsText = "A" }, new InjectAction { Device = "cmd", Payload = "A" });

        var run = Run(Line(loop), Scenario(new InjectStep { Device = "cmd", Payload = "A" }, new DelayStep { Ms = 10 }));

        Assert.Equal(1, run.Result.Statistics.OkCycles);
        Assert.Contains(run.Trace, t => t.StartsWith("rule.error 규칙 'loop': 지연 없이", StringComparison.Ordinal));
        Assert.Equal(RuleRunner.MaxChainDepth, run.Trace.Count(t => t == "rule.fire loop"));
    }

    [Fact]
    public void ALoopThroughAZeroDelay_IsStopped_AndTheRunEnds()
    {
        // The zero delay ends each synchronous chain, so only the same-instant limit can stop this; without it the clock
        // never moves and no time limit ends the run.
        var loop = Rule(
            "loop",
            new TagTrigger { Device = "plc", Tag = "Req", EqualsValue = 1 },
            new SetTagAction { Device = "plc", Tag = "Req", Value = 0 },
            new DelayAction { Ms = 0 },
            new SetTagAction { Device = "plc", Tag = "Req", Value = 1 });

        var run = Run(Line(loop), Scenario(new SetTagStep { Device = "plc", Tag = "Req", Value = 1 }, new DelayStep { Ms = 10 }));

        Assert.Equal(1, run.Result.Statistics.OkCycles);
        Assert.Contains(run.Trace, t => t.StartsWith("rule.error 규칙 'loop': 같은 시각에", StringComparison.Ordinal));
        Assert.Equal(RuleRunner.MaxFiresPerInstant, run.Trace.Count(t => t == "rule.fire loop"));
    }

    [Fact]
    public void APeriodThatRoundsToNoTime_IsRejected()
    {
        var project = Line(Rule("fast", new EveryTrigger { Ms = 0.0000004 }, new AddTagAction { Device = "plc", Tag = "Heart" }));

        var ex = Assert.Throws<DefinitionException>(() => SimulationSession.Create(project, ScenarioTests.Registry()));

        Assert.Contains("규칙 'fast': every의 ms가 너무 작습니다. 0.000001(1ns) 이상이어야 합니다.", ex.Errors);
    }

    [Fact]
    public void RulesWritingTheSameTag_FollowWhatItHoldsNow()
    {
        // "on" clears Req as soon as it is set, so "off" sees Req at 0 again, never a change to 0: it must not fire.
        var on = Rule("on", new TagTrigger { Device = "plc", Tag = "Req", EqualsValue = 1 }, new SetTagAction { Device = "plc", Tag = "Req", Value = 0 });
        var off = Rule("off", new TagTrigger { Device = "plc", Tag = "Req", EqualsValue = 0 }, new AddTagAction { Device = "plc", Tag = "Heart" });

        var run = Run(Line(on, off), Scenario(new SetTagStep { Device = "plc", Tag = "Req", Value = 1 }, new DelayStep { Ms = 10 }));

        Assert.Single(run.Trace, "rule.fire on");
        Assert.Equal(0, run.Plc.ReadTag("Req"));
        Assert.Equal(0, run.Plc.ReadTag("Heart"));
    }

    [Fact]
    public void Validation_ReportsEveryProblem_BeforeTheRunStarts()
    {
        var project = Line(
            Rule("a", new TagTrigger { Device = "plc", Tag = "Nope", EqualsValue = 1 }, new SetTagAction { Device = "plc", Tag = "Done", Value = 1 }),
            Rule("a", new EveryTrigger { Ms = 0 }, new SetTagAction { Device = "plc", Tag = "Model", Value = 1 }),
            new RuleDefinition { Id = "b", Then = [] },
            Rule("c", new MessageTrigger { Device = "cmd", StartsWith = "x", Contains = "y" }, new MoveAction { Device = "m", TargetsFromTags = new() { ["X"] = "TargetX" } }),
            Rule("d", new TagTrigger { Device = "plc", Tag = "Model", EqualsValue = 1 }, new CopyTagAction { Device = "plc", Tag = "Echo", FromTag = "Model" }));

        var ex = Assert.Throws<DefinitionException>(() => SimulationSession.Create(project, ScenarioTests.Registry()));
        var errors = string.Join("\n", ex.Errors);

        Assert.Contains("규칙 'a': 태그 'Nope'가 plc에 없습니다.", ex.Errors);
        Assert.Contains("규칙 'a': 같은 id의 규칙이 이미 있습니다.", ex.Errors);
        Assert.Contains("규칙 'a': every의 ms는 0보다 커야 합니다.", ex.Errors);
        Assert.Contains("규칙 'a': 태그 'Model'는 문자열 태그입니다. 문자열 값(text, equalsText, startsWith, contains)을 쓰세요.", ex.Errors);
        Assert.Contains("규칙 'b': when(조건)이 없습니다.", ex.Errors);
        Assert.Contains("규칙 'b': then(동작)이 없습니다.", ex.Errors);
        Assert.Contains("규칙 'c': 메시지 조건에는 equals, startsWith, contains, matches 중 하나만 쓰세요.", ex.Errors);
        Assert.Contains("규칙 'c': targetsFromTags의 'TargetX'는 \"장비:태그\" 형식이어야 합니다.", ex.Errors);
        Assert.Contains("'Model'와 'Echo'는 둘 다 숫자이거나 둘 다 문자열이어야 합니다.", errors, StringComparison.Ordinal);
    }

    [Fact]
    public void ADisabledRule_IsNeitherCheckedNorRun()
    {
        var off = Rule("off", new TagTrigger { Device = "plc", Tag = "Nope", EqualsValue = 1 }, new SetTagAction { Device = "plc", Tag = "Done", Value = 1 });
        off.Enabled = false;

        var run = Run(Line(off), Scenario(new DelayStep { Ms = 10 }));

        Assert.Equal(1, run.Result.Statistics.OkCycles);
        Assert.DoesNotContain(run.Trace, t => t.StartsWith("rule.", StringComparison.Ordinal));
    }

    [Fact]
    public void Rules_RoundTripThroughTheProjectFile_AndAProjectWithoutRulesIsWrittenAsBefore()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vv-rules-{Environment.ProcessId}-{Environment.TickCount64}.vvproj");
        try
        {
            var project = Line(
                Rule("positioning", new TagTrigger { Device = "plc", Tag = "MoveReq", EqualsValue = 1 }, new MoveAction { Device = "m", TargetsFromTags = new() { ["X"] = "plc:TargetX" } }, new SetTagAction { Device = "plc", Tag = "MoveDone", Value = 1 }),
                Rule("pong", new MessageTrigger { Device = "cmd", Matches = "^PING" }, new DelayAction { Ms = 5 }, new SendAction { Device = "cmd", Payload = "PONG" }));
            ProjectStore.Save(path, project);
            var text = File.ReadAllText(path);
            var loaded = ProjectStore.Load(path);

            Assert.Contains("\"type\": \"tag\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("isText", text, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(2, loaded.Rules!.Count);
            var move = Assert.IsType<MoveAction>(loaded.Rules[0].Then[0]);
            Assert.Equal("plc:TargetX", move.TargetsFromTags["X"]);
            Assert.Equal("^PING", Assert.IsType<MessageTrigger>(loaded.Rules[1].When).Matches);
            Assert.Equal(5, Assert.IsType<DelayAction>(loaded.Rules[1].Then[0]).Ms);

            ProjectStore.Save(path, Line());
            Assert.DoesNotContain("\"rules\":", File.ReadAllText(path), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void RunsWithRules_AreDeterministic_AndNoRulesLeavesTheTraceAsBefore()
    {
        var heartbeat = Rule("heartbeat", new EveryTrigger { Ms = 30 }, new AddTagAction { Device = "plc", Tag = "Heart", Modulo = 100 });
        var scenario = Scenario(new SetTagStep { Device = "plc", Tag = "Code", Value = 3 }, new DelayStep { Ms = 500 });
        var empty = Line();
        empty.Rules = [];

        Assert.Equal(Run(Line(heartbeat), scenario).Result.TraceHash, Run(Line(heartbeat), scenario).Result.TraceHash);
        Assert.Equal(Run(Line(), scenario).Result.TraceHash, Run(empty, scenario).Result.TraceHash);
        Assert.NotEqual(Run(Line(), scenario).Result.TraceHash, Run(Line(heartbeat), scenario).Result.TraceHash);
    }
}
