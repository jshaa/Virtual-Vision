using System.Net;
using System.Net.Sockets;
using System.Text;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Running;
using VirtualVision.Application.Scenarios;
using VirtualVision.Engine;
using Xunit;

namespace VirtualVision.Application.Tests;

public sealed class ProjectTests
{
    private static string TempFile(string name) => Path.Combine(Directory.CreateTempSubdirectory("vv-project").FullName, name);

    [Fact]
    public void Project_RoundTrips_ThroughAFile()
    {
        var project = ProjectStore.Load(ScenarioTests.SamplePath("line-a.vvproj"));
        var path = TempFile("copy.vvproj");

        ProjectStore.Save(path, project);
        var reloaded = ProjectStore.Load(path);

        Assert.Equal(project.Name, reloaded.Name);
        Assert.Equal(project.Devices.Count, reloaded.Devices.Count);
        Assert.Equal(project.Devices[1].Pose.X, reloaded.Devices[1].Pose.X);
        Assert.Equal(project.Devices[0].Settings!.ToJsonString(), reloaded.Devices[0].Settings!.ToJsonString());
        Assert.Contains("라인 PLC", File.ReadAllText(path));
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void Project_FileErrors_AreSpecific()
    {
        var path = TempFile("bad.vvproj");

        File.WriteAllText(path, "{ not json");
        Assert.Contains("JSON", Assert.Throws<DefinitionException>(() => ProjectStore.Load(path)).Message);

        File.WriteAllText(path, """{ "schema": "vv.project/99" }""");
        Assert.Contains("99", Assert.Throws<DefinitionException>(() => ProjectStore.Load(path)).Message);

        File.WriteAllText(path, """{ "devices": [ { "id": "a", "type": "x" }, { "id": "a", "type": "x" }, { "id": "", "type": "" } ] }""");
        var duplicate = Assert.Throws<DefinitionException>(() => ProjectStore.Load(path));
        Assert.Contains(duplicate.Errors, e => e.Contains("중복", StringComparison.Ordinal));
        Assert.True(duplicate.Errors.Count >= 2);
    }

    [Fact]
    public void Session_MissingPlugin_NamesTheDevice_AndType()
    {
        var project = new ProjectDefinition { Devices = [new DeviceDefinition { Id = "d1", Type = "vendor.unknown" }] };

        var ex = Assert.Throws<DefinitionException>(() => SimulationSession.Create(project, ScenarioTests.Registry()));

        Assert.Contains("d1", ex.Message);
        Assert.Contains("vendor.unknown", ex.Message);
    }

    [Fact]
    public void Scenario_SampleFiles_ParseEveryStepType()
    {
        var scenario = ScenarioDefinition.Load(ScenarioTests.SamplePath("pick-and-place.scenario.json"));

        Assert.IsType<HomeStep>(scenario.Setup[0]);
        Assert.Contains(scenario.Steps, s => s is ParallelStep);
        Assert.Contains(scenario.Steps, s => s is MoveStep { Targets.Count: 1 });
    }

    [Fact]
    public void Scenario_UnknownStepType_IsReported()
    {
        var path = TempFile("bad.scenario.json");
        File.WriteAllText(path, """{ "name": "x", "steps": [ { "type": "teleport" } ] }""");

        Assert.Throws<DefinitionException>(() => ScenarioDefinition.Load(path));
    }

    private const string LegacyConfig = """
        {
          "Equipment": [
            { "Id": "CMD", "DisplayName": "CMD", "Mode": "Server", "Host": "127.0.0.1", "Port": 0, "AutoAppendCrLf": true, "IsHeartbeatSource": false,
              "Macros": [ { "Name": "피킹 준비", "Payload": "PICKING_READY" } ] },
            { "Id": "HB", "DisplayName": "HB", "Mode": "Server", "Host": "127.0.0.1", "Port": 0, "AutoAppendCrLf": true, "IsHeartbeatSource": true, "Macros": [] },
            { "Id": "PLC", "DisplayName": "PLC", "Mode": "Client", "Host": "127.0.0.1", "Port": 1, "AutoAppendCrLf": false, "IsHeartbeatSource": false, "Macros": [] }
          ],
          "Watchdog": { "CumulativeTimeoutMs": 35000, "StepTimeoutMs": 10000, "PollIntervalMs": 250 },
          "Heartbeat": { "IntervalMs": 500, "MissThreshold": 3, "PingPayload": "PING", "PongPayload": "PONG" },
          "Retry": { "MaxAttempts": 3, "DelayBetweenAttemptsMs": 3000 },
          "Simulation": { "CalcDataDelayMs": 300, "NgPayload": "NG", "AbortSentinel": "ABORT" },
          "Sequence": { "PrimaryEquipmentId": "CMD", "PickingReadyTrigger": "PICKING_READY", "CalcDataMessage": "CALC_DATA",
                        "TrackingStartMessage": "TRACKING_START", "TrackingDoneTrigger": "TRACKING_DONE", "PlaceDoneTrigger": "PLACE_DONE" }
        }
        """;

    [Fact]
    public void LegacyConfig_ImportsDevicesAndSequence()
    {
        var path = TempFile("config.json");
        File.WriteAllText(path, LegacyConfig);

        var (project, scenario) = LegacyConfigImporter.Import(path);

        Assert.Equal(["CMD", "HB", "PLC"], project.Devices.Select(d => d.Id));
        Assert.All(project.Devices, d => Assert.Equal("tcp.text", d.Type));
        Assert.Equal("client", project.Devices[2].Faces[0].Settings!["mode"]!.GetValue<string>());
        Assert.NotNull(project.Devices[1].Settings!["heartbeat"]);
        Assert.Null(project.Devices[0].Settings!["heartbeat"]);
        Assert.Equal("CMD", scenario.AbortOn!.Device);
        Assert.Equal(6, scenario.Steps.Count);
    }

    [Fact]
    public void LegacyConfig_NotLegacy_IsRejected()
    {
        var path = TempFile("other.json");
        File.WriteAllText(path, "{}");

        Assert.Throws<DefinitionException>(() => LegacyConfigImporter.Import(path));
    }

    /// <summary>The whole legacy flow end to end: a real robot program on a real socket drives the imported sequence.</summary>
    [Fact]
    public async Task LegacySequence_RunsOverRealSocket_WithSameBehaviorAsTheMvp()
    {
        var path = TempFile("config.json");
        File.WriteAllText(path, LegacyConfig);
        var (project, scenario) = LegacyConfigImporter.Import(path);
        project.Devices.RemoveAll(d => d.Id != "CMD");
        scenario.Cycle.Count = 2;

        var session = SimulationSession.Create(project, ScenarioTests.Registry());
        await using (session)
        {
            Assert.Empty(await session.Host.StartFacesAsync());
            var port = ((VirtualVision.Drivers.TextTcpFace)session.Host.FacesOf("CMD")[0]).BoundPort;
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cycles = new List<CycleResult>();
            session.Engine.Start(ClockMode.RealTime);
            await session.Engine.InvokeAsync(() =>
            {
                session.StartScenario(scenario, configure: runner =>
                {
                    runner.CycleCompleted += r => { lock (cycles) { cycles.Add(r); } };
                    runner.Finished += _ => finished.TrySetResult();
                });
                return true;
            });

            using var robot = new TcpClient();
            await robot.ConnectAsync(IPAddress.Loopback, port);
            var reader = new StreamReader(robot.GetStream(), Encoding.UTF8);
            var writer = new StreamWriter(robot.GetStream(), new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true };

            for (var cycle = 0; cycle < 2; cycle++)
            {
                await writer.WriteLineAsync("PICKING_READY");
                Assert.Equal("CALC_DATA", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
                Assert.Equal("TRACKING_START", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));
                if (cycle == 0)
                {
                    await writer.WriteLineAsync("TRACKING_DONE");
                }

                // In the second cycle TRACKING_DONE is skipped: PLACE_DONE must complete both steps.
                await writer.WriteLineAsync("PLACE_DONE");
                await WaitForCycles(cycles, cycle + 1);
            }

            await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.All(cycles, c => Assert.Equal(CycleStatus.Ok, c.Status));
            Assert.All(cycles, c => Assert.InRange(c.DurationMs, 0, 5000));
        }
    }

    private static async Task WaitForCycles(List<CycleResult> cycles, int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            lock (cycles)
            {
                if (cycles.Count >= count)
                {
                    return;
                }
            }

            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The cycle did not finish in time.");
            }

            await Task.Delay(10);
        }
    }
}
