using System.Text.Json.Nodes;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Running;
using VirtualVision.Application.Scenarios;
using Xunit;

namespace VirtualVision.Application.Tests;

/// <summary>String tags and the comparison settings of waitTag and waitMessage.</summary>
public sealed class TagConditionTests
{
    private static ProjectDefinition Line() => new()
    {
        Name = "tags",
        Devices =
        [
            new DeviceDefinition
            {
                Id = "plc",
                Type = "plc.modbus",
                Settings = JsonNode.Parse("""
                    { "tags": [
                        { "name": "Count", "address": "holding:10", "type": "int16" },
                        { "name": "Status", "address": "holding:11", "type": "uint16" },
                        { "name": "Level", "address": "holding:30", "type": "float32" },
                        { "name": "Code", "address": "holding:20", "type": "string", "length": 8 }
                    ] }
                    """)!.AsObject(),
            },
            new DeviceDefinition { Id = "cmd", Type = "tcp.text" },
        ],
    };

    private static ScenarioDefinition Scenario(params ScenarioStep[] steps) => new()
    {
        Name = "t",
        Cycle = new CycleOptions { Count = 1, StepTimeoutMs = 5000, TimeoutMs = 20000 },
        Steps = [.. steps],
    };

    private static (ScenarioRunResult Result, List<string> Trace) Run(ScenarioDefinition scenario)
    {
        var session = SimulationSession.Create(Line(), ScenarioTests.Registry());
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

    private static List<string> Validate(ScenarioDefinition scenario)
    {
        var session = SimulationSession.Create(Line(), ScenarioTests.Registry());
        try
        {
            return [.. ScenarioValidator.Validate(scenario, session.Host)];
        }
        finally
        {
            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static ParallelStep Together(List<ScenarioStep> first, List<ScenarioStep> second) => new() { Branches = [first, second] };

    [Fact]
    public void WaitTag_AtLeastAndAtMost_WaitsUntilTheValueIsInTheRange()
    {
        var (result, _) = Run(Scenario(Together(
            [new DelayStep { Ms = 50 }, new SetTagStep { Device = "plc", Tag = "Count", Value = 3 }, new DelayStep { Ms = 50 }, new SetTagStep { Device = "plc", Tag = "Count", Value = 8 }],
            [new WaitTagStep { Id = "range", Device = "plc", Tag = "Count", AtLeast = 5, AtMost = 10 }])));

        Assert.Equal(1, result.Statistics.OkCycles);
        Assert.Equal(100.0, result.Statistics.CycleTime.Mean, 6);
    }

    [Fact]
    public void WaitTag_BitsAndNotEquals_CheckTheValue()
    {
        var (passed, _) = Run(Scenario(
            new SetTagStep { Device = "plc", Tag = "Status", Value = 0b0101 },
            new WaitTagStep { Device = "plc", Tag = "Status", BitsSet = 0b0100, BitsClear = 0b0010 },
            new WaitTagStep { Device = "plc", Tag = "Status", NotEquals = 0 }));
        var (failed, _) = Run(Scenario(
            new SetTagStep { Device = "plc", Tag = "Status", Value = 0b0101 },
            new WaitTagStep { Id = "bit1", Device = "plc", Tag = "Status", BitsSet = 0b0010, TimeoutMs = 100 }));

        Assert.Equal(1, passed.Statistics.OkCycles);
        Assert.Equal(0, failed.Statistics.OkCycles);
        Assert.Equal("bit1", Assert.Single(failed.Failures).FailedStep);
    }

    [Fact]
    public void WaitTag_WithoutAComparison_StillWaitsForEqualsValue()
    {
        var (result, _) = Run(Scenario(
            new SetTagStep { Device = "plc", Tag = "Count", Value = 4 },
            new WaitTagStep { Id = "four", Device = "plc", Tag = "Count", EqualsValue = 5, TimeoutMs = 100 }));

        Assert.Equal("four", Assert.Single(result.Failures).FailedStep);
    }

    [Fact]
    public void WaitTag_EqualsValueWithAnotherComparison_MustHoldBoth()
    {
        // At most 10 alone would pass at 4; equalsValue 5 must not be dropped once another comparison is given.
        var (result, _) = Run(Scenario(
            new SetTagStep { Device = "plc", Tag = "Count", Value = 4 },
            new WaitTagStep { Id = "five", Device = "plc", Tag = "Count", EqualsValue = 5, AtMost = 10, TimeoutMs = 100 }));

        Assert.Equal("five", Assert.Single(result.Failures).FailedStep);
    }

    [Fact]
    public void WaitTag_OnAFloat32Tag_MatchesTheDecimalThatWasWritten()
    {
        var (result, _) = Run(Scenario(
            new SetTagStep { Device = "plc", Tag = "Level", Value = 0.1 },
            new WaitTagStep { Device = "plc", Tag = "Level", EqualsValue = 0.1, TimeoutMs = 100 }));

        Assert.Empty(result.Failures);
    }

    [Fact]
    public void AFailedSetup_StopsTheOtherBranchesOfAParallelStep()
    {
        var scenario = Scenario(new DelayStep { Ms = 1 });
        scenario.Setup =
        [
            Together(
                [new WaitTagStep { Device = "plc", Tag = "Count", EqualsValue = 1, TimeoutMs = 100 }],
                [new DelayStep { Ms = 500 }, new SetTagStep { Device = "plc", Tag = "Status", Value = 7 }]),
        ];
        var session = SimulationSession.Create(Line(), ScenarioTests.Registry());
        try
        {
            var result = session.RunToCompletion(scenario);
            session.Engine.RunUntil(); // The engine runs on after a run in vv serve and in the app.

            Assert.StartsWith("초기화 실패", result.StoppedEarly, StringComparison.Ordinal);
            Assert.Equal(0, session.Host.GetCapability<VirtualVision.Abstractions.IPlcMemory>("plc").ReadTag("Status"));
        }
        finally
        {
            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    [Fact]
    public void WaitTag_WithoutAnyCondition_IsRejected_NotTreatedAsWaitingForZero()
    {
        var errors = Validate(Scenario(new WaitTagStep { Id = "nothing", Device = "plc", Tag = "Count" }));

        Assert.Contains("nothing: 기다릴 조건이 없습니다. equalsValue, atLeast, equalsText 등을 하나 이상 쓰세요.", errors);
    }

    [Fact]
    public void AMisspelledSetting_IsAnError_NotSilentlyIgnored()
    {
        const string json = """
            { "schema": "vv.scenario/1", "name": "t",
              "steps": [ { "type": "waitTag", "device": "plc", "tag": "Count", "equalValue": 1 } ] }
            """;

        var ex = Assert.Throws<DefinitionException>(() => ScenarioDefinition.Parse(json, "typo.json"));

        Assert.Contains("equalValue", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void StringTag_IsWrittenAndAwaitedAsText_AndTraced()
    {
        var (result, trace) = Run(Scenario(
            Together(
                [new DelayStep { Ms = 50 }, new SetTagStep { Device = "plc", Tag = "Code", Text = "AB-123" }],
                [new WaitTagStep { Device = "plc", Tag = "Code", StartsWith = "AB-", Contains = "12" }]),
            new WaitTagStep { Device = "plc", Tag = "Code", EqualsText = "AB-123" }));

        Assert.Equal(1, result.Statistics.OkCycles);
        Assert.Equal(50.0, result.Statistics.CycleTime.Mean, 6);
        Assert.Contains("plc.tag Code=\"AB-123\"", trace);
    }

    [Fact]
    public void WaitMessage_ContainsAndMatches_TakeMessagesByPattern()
    {
        var (result, _) = Run(Scenario(
            new InjectStep { Device = "cmd", Payload = "RESULT,OK,12.5" },
            new WaitMessageStep { Device = "cmd", Contains = ",OK," },
            new InjectStep { Device = "cmd", Payload = "LOT=A1234" },
            new WaitMessageStep { Device = "cmd", Matches = @"^LOT=[A-Z]\d{4}$" }));

        Assert.Equal(1, result.Statistics.OkCycles);
    }

    [Fact]
    public void WaitMessage_AbsentPattern_FailsWhenAMatchingMessageArrives()
    {
        var (result, _) = Run(Scenario(
            new InjectStep { Device = "cmd", Payload = "RESULT,NG,3" },
            new WaitMessageStep { Device = "cmd", Matches = ",NG,", AbsentForMs = 50 }));

        Assert.Contains("/,NG,/", Assert.Single(result.Failures).Failure, StringComparison.Ordinal);
    }

    [Fact]
    public void Validator_ChecksTagKinds_ConflictingConditions_AndPatterns()
    {
        var errors = Validate(Scenario(
            new SetTagStep { Id = "a", Device = "plc", Tag = "Code", Value = 1 },
            new SetTagStep { Id = "b", Device = "plc", Tag = "Count", Text = "x" },
            new WaitTagStep { Id = "c", Device = "plc", Tag = "Code", EqualsText = "x", AtLeast = 1 },
            new WaitTagStep { Id = "d", Device = "plc", Tag = "Count", AtLeast = 5, AtMost = 1 },
            new WaitMessageStep { Id = "e", Device = "cmd", StartsWith = "A", Contains = "B" },
            new WaitMessageStep { Id = "f", Device = "cmd", Matches = "(" }));

        Assert.Contains(errors, e => e.StartsWith("a: ", StringComparison.Ordinal) && e.Contains("문자열 태그입니다", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("b: ", StringComparison.Ordinal) && e.Contains("문자열 태그가 아닙니다", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("c: ", StringComparison.Ordinal) && e.Contains("함께 쓸 수 없습니다", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("d: ", StringComparison.Ordinal) && e.Contains("atLeast", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("e: ", StringComparison.Ordinal) && e.Contains("하나만", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.StartsWith("f: ", StringComparison.Ordinal) && e.Contains("정규식", StringComparison.Ordinal));
        Assert.Empty(Validate(Scenario(
            new SetTagStep { Device = "plc", Tag = "Code", Text = "x" },
            new WaitTagStep { Device = "plc", Tag = "Count", AtLeast = 1, AtMost = 5 },
            new WaitMessageStep { Device = "cmd", Matches = "^OK" })));
    }

    [Fact]
    public void NewSettings_RoundTripThroughTheScenarioFormat()
    {
        const string json = """
            {
              "schema": "vv.scenario/1",
              "name": "p",
              "steps": [
                { "type": "setTag", "device": "plc", "tag": "Code", "text": "AB" },
                { "type": "waitTag", "device": "plc", "tag": "Count", "atLeast": 1, "atMost": 5, "notEquals": 3, "bitsSet": 1, "bitsClear": 8 },
                { "type": "waitTag", "device": "plc", "tag": "Code", "equalsText": "AB", "startsWith": "A", "contains": "B" },
                { "type": "waitMessage", "device": "cmd", "contains": "OK" },
                { "type": "waitMessage", "device": "cmd", "matches": "^LOT=" }
              ]
            }
            """;

        var scenario = ScenarioDefinition.Parse(json, "p.json");
        var again = ScenarioDefinition.Parse(System.Text.Json.JsonSerializer.Serialize(scenario, DefinitionJson.Options), "p.json");

        Assert.Equal("AB", Assert.IsType<SetTagStep>(again.Steps[0]).Text);
        var numeric = Assert.IsType<WaitTagStep>(again.Steps[1]);
        Assert.Equal((1.0, 5.0, 3.0, 1, 8), (numeric.AtLeast!.Value, numeric.AtMost!.Value, numeric.NotEquals!.Value, numeric.BitsSet!.Value, numeric.BitsClear!.Value));
        var text = Assert.IsType<WaitTagStep>(again.Steps[2]);
        Assert.Equal(("AB", "A", "B"), (text.EqualsText, text.StartsWith, text.Contains));
        Assert.Equal("OK", Assert.IsType<WaitMessageStep>(again.Steps[3]).Contains);
        Assert.Equal("^LOT=", Assert.IsType<WaitMessageStep>(again.Steps[4]).Matches);
        Assert.DoesNotContain("hasNumericCondition", System.Text.Json.JsonSerializer.Serialize(scenario, DefinitionJson.Options), StringComparison.OrdinalIgnoreCase);
    }
}
