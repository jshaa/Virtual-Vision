using System.Text.Json.Nodes;
using Grpc.Core;
using Grpc.Net.Client;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Running;
using VirtualVision.Application.Scenarios;
using VirtualVision.Bridge.Grpc;
using VirtualVision.Bridge.V1;
using VirtualVision.Drivers;
using VirtualVision.Engine;
using VirtualVision.Infrastructure.Plugins;
using Xunit;

namespace VirtualVision.Bridge.Tests;

/// <summary>Exercises the public API over a real HTTP/2 connection, the same way an external program does.</summary>
public sealed class BridgeTests
{
    private sealed class Harness : IAsyncDisposable
    {
        private Harness(SimulationSession session, GrpcBridgeHost bridge, GrpcChannel channel)
        {
            Session = session;
            Bridge = bridge;
            Channel = channel;
        }

        public SimulationSession Session { get; }

        public GrpcBridgeHost Bridge { get; }

        public GrpcChannel Channel { get; }

        public Simulation.SimulationClient Simulation => new(Channel);

        public Plc.PlcClient Plc => new(Channel);

        public Camera.CameraClient Camera => new(Channel);

        public Motion.MotionClient Motion => new(Channel);

        public Io.IoClient Io => new(Channel);

        public Messages.MessagesClient Messages => new(Channel);

        public Report.ReportClient Report => new(Channel);

        public static async Task<Harness> Start(ClockMode mode = ClockMode.RealTime, double rate = 1000, BridgeLimits? limits = null)
        {
            var project = new ProjectDefinition
            {
                Name = "bridge-test",
                Devices =
                [
                    new DeviceDefinition { Id = "plc", Type = "plc.modbus", DisplayName = "PLC", Settings = JsonNode.Parse("""{ "tags": [ { "name": "A", "address": "holding:0", "type": "int16" }, { "name": "B", "address": "coil:0", "type": "bool" } ] }""")!.AsObject() },
                    new DeviceDefinition { Id = "cam", Type = "camera.virtual", DisplayName = "CAM", Settings = JsonNode.Parse("""{ "exposureMs": 5, "processingMs": 5, "width": 32, "height": 16 }""")!.AsObject() },
                    new DeviceDefinition { Id = "m", Type = "motion.virtual", DisplayName = "M", Settings = JsonNode.Parse("""{ "axes": [ { "name": "X" }, { "name": "Y" } ] }""")!.AsObject() },
                    new DeviceDefinition { Id = "io", Type = "io.virtual", DisplayName = "IO", Settings = JsonNode.Parse("""{ "inputs": 2, "outputs": 2 }""")!.AsObject() },
                    new DeviceDefinition { Id = "tcp", Type = "tcp.text", DisplayName = "TCP" },
                ],
            };
            var registry = new DriverRegistry([new ModbusPlcDriver(), new VirtualCameraDriver(), new VirtualMotionDriver(), new VirtualIoDriver(), new GenericTcpDriver()]);
            var session = SimulationSession.Create(project, registry);
            session.Engine.Start(mode, rate);
            var bridge = await GrpcBridgeHost.StartAsync(session, 0, limits ?? BridgeLimits.None);
            return new Harness(session, bridge, GrpcChannel.ForAddress(bridge.Address));
        }

        public async ValueTask DisposeAsync()
        {
            Channel.Dispose();
            await Bridge.DisposeAsync();
            await Session.DisposeAsync();
        }
    }

    private static CallOptions Quick() => new(deadline: DateTime.UtcNow.AddSeconds(10));

    [Fact]
    public async Task ConnectionLimit_TurnsAwayTheExtraProgram_AndFreesTheSlotWhenOneLeaves()
    {
        var refused = new List<string>();
        await using var h = await Harness.Start(limits: new BridgeLimits(1, address => { lock (refused) { refused.Add(address); } }));
        await h.Simulation.GetInfoAsync(new Empty(), Quick());

        // A second program, with its own connection, while the first stays connected.
        using (var second = GrpcChannel.ForAddress(h.Bridge.Address))
        {
            var error = await Assert.ThrowsAsync<RpcException>(() => new Simulation.SimulationClient(second).GetInfoAsync(new Empty(), Quick()).ResponseAsync);
            Assert.Equal(StatusCode.Unavailable, error.StatusCode);
        }

        lock (refused)
        {
            Assert.NotEmpty(refused);
        }

        // The first program still works, and once it leaves another may connect.
        await h.Simulation.GetInfoAsync(new Empty(), Quick());
        h.Channel.Dispose();
        using var third = GrpcChannel.ForAddress(h.Bridge.Address);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            try
            {
                await new Simulation.SimulationClient(third).GetInfoAsync(new Empty(), Quick());
                break;
            }
            catch (RpcException) when (DateTime.UtcNow < deadline)
            {
                // The server notices the first connection closing a moment after the client drops it.
                await Task.Delay(100);
            }
        }
    }

    [Fact]
    public async Task Info_And_DeviceList_DescribeTheSession()
    {
        await using var h = await Harness.Start();

        var info = await h.Simulation.GetInfoAsync(new Empty(), Quick());
        var devices = await h.Simulation.ListDevicesAsync(new Empty(), Quick());

        Assert.Equal("bridge-test", info.Project);
        Assert.Equal("RealTime", info.ClockMode);
        Assert.Equal(5, devices.Devices.Count);
        Assert.Contains("camera", devices.Devices.Single(d => d.Id == "cam").Capabilities);
        Assert.Contains("motion", devices.Devices.Single(d => d.Id == "m").Capabilities);
    }

    [Fact]
    public async Task Plc_ReadsWrites_AndStreamsChanges()
    {
        await using var h = await Harness.Start();
        var names = new TagNames { Device = "plc" };
        names.Tags.Add("A");
        using var watch = h.Plc.WatchTags(names, Quick());

        Assert.True(await watch.ResponseStream.MoveNext(default));
        Assert.Equal(0, watch.ResponseStream.Current.Values[0].Value);

        var write = new TagValues { Device = "plc" };
        write.Values.Add(new TagValue { Tag = "A", Value = 123 });
        await h.Plc.WriteTagsAsync(write, Quick());

        Assert.True(await watch.ResponseStream.MoveNext(default));
        Assert.Equal(123, watch.ResponseStream.Current.Values[0].Value);
        Assert.Equal(123, (await h.Plc.ReadTagsAsync(names, Quick())).Values[0].Value);
        Assert.Equal(["A", "B"], (await h.Plc.ListTagsAsync(new DeviceRef { Device = "plc" }, Quick())).Tags);
    }

    [Fact]
    public async Task Camera_Grab_ReturnsFrameWithPixels()
    {
        await using var h = await Harness.Start();

        var frame = await h.Camera.GrabAsync(new GrabRequest { Device = "cam", IncludePixels = true }, Quick());

        Assert.Equal(1, frame.FrameNumber);
        Assert.Equal(32 * 16, frame.Pixels.Length);
        Assert.Equal(Inspection.Ok, frame.Result);
        Assert.Equal(10_000_000, frame.ReadyTimeNs - frame.TriggerTimeNs);
    }

    [Fact]
    public async Task Camera_DroppedFrame_FailsAtTheCallDeadline()
    {
        await using var h = await Harness.Start();
        await h.Simulation.ArmFaultAsync(new FaultRequest { Device = "cam", Kind = "drop-frame", Count = 1 }, Quick());

        var ex = await Assert.ThrowsAsync<RpcException>(() =>
            h.Camera.GrabAsync(new GrabRequest { Device = "cam" }, new CallOptions(deadline: DateTime.UtcNow.AddMilliseconds(300))).ResponseAsync);

        Assert.Equal(StatusCode.DeadlineExceeded, ex.StatusCode);
        var next = await h.Camera.GrabAsync(new GrabRequest { Device = "cam" }, Quick());
        Assert.True(next.FrameNumber >= 1);
    }

    [Fact]
    public async Task Motion_Move_ReturnsWhenDone_InSimulationTime()
    {
        await using var h = await Harness.Start();
        var request = new MoveRequest { Device = "m", VelocityMmPerS = 100, AccelerationMmPerS2 = 100 };
        request.TargetsMm["X"] = 100;
        var before = (await h.Simulation.GetInfoAsync(new Empty(), Quick())).SimTimeNs;

        var result = await h.Motion.MoveAsync(request, Quick());
        var state = await h.Motion.GetAxisStateAsync(new AxisRef { Device = "m", Axis = "X" }, Quick());

        Assert.Equal("Completed", result.Outcome);
        Assert.True(result.SimTimeNs - before >= 2_000_000_000 - 50_000_000, $"took {result.SimTimeNs - before} ns");
        Assert.Equal(100.0, state.PositionMm, 6);
        Assert.Equal("Idle", state.Status);
    }

    [Fact]
    public async Task Motion_Rejected_IsReported_NotAnRpcError()
    {
        await using var h = await Harness.Start();
        var request = new MoveRequest { Device = "m", VelocityMmPerS = 100, AccelerationMmPerS2 = 100 };
        request.TargetsMm["X"] = 99999;

        var result = await h.Motion.MoveAsync(request, Quick());

        Assert.Equal("Rejected", result.Outcome);
        Assert.Contains("리밋", result.Message);
    }

    [Fact]
    public async Task Errors_MapToMeaningfulStatusCodes()
    {
        await using var h = await Harness.Start();

        var missingDevice = await Assert.ThrowsAsync<RpcException>(() =>
            h.Simulation.GetDeviceStateAsync(new DeviceRef { Device = "ghost" }, Quick()).ResponseAsync);
        var wrongCapability = await Assert.ThrowsAsync<RpcException>(() =>
            h.Plc.ListTagsAsync(new DeviceRef { Device = "cam" }, Quick()).ResponseAsync);
        var badChannel = await Assert.ThrowsAsync<RpcException>(() =>
            h.Io.SetLevelAsync(new SetLevelRequest { Device = "io", Channel = 99, Output = true }, Quick()).ResponseAsync);

        Assert.Equal(StatusCode.NotFound, missingDevice.StatusCode);
        Assert.Contains("ghost", missingDevice.Status.Detail);
        Assert.Equal(StatusCode.FailedPrecondition, wrongCapability.StatusCode);
        Assert.Equal(StatusCode.InvalidArgument, badChannel.StatusCode);
    }

    [Fact]
    public async Task Io_And_ManualCommands_Work()
    {
        await using var h = await Harness.Start();

        await h.Io.SetLevelAsync(new SetLevelRequest { Device = "io", Channel = 1, Output = true, Level = true }, Quick());
        var levels = await h.Io.GetLevelsAsync(new DeviceRef { Device = "io" }, Quick());
        var commands = await h.Simulation.ListManualCommandsAsync(new DeviceRef { Device = "cam" }, Quick());
        var manual = new ManualRequest { Device = "cam", Command = "trigger" };
        var reply = await h.Simulation.ExecuteManualAsync(manual, Quick());

        Assert.True(levels.Outputs[1]);
        Assert.False(levels.Outputs[0]);
        Assert.Contains(commands.Commands, c => c.Id == "trigger");
        Assert.Equal("트리거됨", reply.Result);
    }

    [Fact]
    public async Task Events_AreStreamed_WithFilters()
    {
        await using var h = await Harness.Start();
        var filter = new EventFilter();
        filter.Sources.Add("cam");
        filter.KindPrefixes.Add("camera.frame");
        using var events = h.Simulation.SubscribeEvents(filter, Quick());
        await Task.Delay(100);

        await h.Camera.GrabAsync(new GrabRequest { Device = "cam" }, Quick());

        Assert.True(await events.ResponseStream.MoveNext(default));
        Assert.Equal("camera.frame", events.ResponseStream.Current.Kind);
        Assert.Equal("cam", events.ResponseStream.Current.Source);
    }

    [Fact]
    public async Task Report_MeasuresCycles_FromTheClientProgram()
    {
        await using var h = await Harness.Start();
        for (var i = 0; i < 3; i++)
        {
            await h.Report.BeginCycleAsync(new CycleBegin { Line = "L" }, Quick());
            await h.Camera.GrabAsync(new GrabRequest { Device = "cam" }, Quick());
            var cycle = await h.Report.EndCycleAsync(new CycleEnd { Line = "L", Ok = true }, Quick());
            Assert.True(cycle.DurationMs >= 10);
        }

        var stats = await h.Report.GetStatisticsAsync(new StatisticsRequest { Line = "L" }, Quick());

        Assert.Equal(3, stats.Total);
        Assert.Equal(3, stats.Ok);
        Assert.True(stats.MeanMs >= 10);
    }

    [Fact]
    public async Task Signal_CompletesWaitSignal_InARunningScenario()
    {
        await using var h = await Harness.Start();
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scenario = new ScenarioDefinition
        {
            Name = "s",
            Steps = [new WaitSignalStep { Name = "go", StartsCycle = true }],
        };

        var runner = await h.Session.Engine.InvokeAsync(() => h.Session.StartScenario(scenario, configure: r => r.Finished += _ => finished.TrySetResult()));
        await h.Report.SignalAsync(new SignalRequest { Name = "go" }, Quick());

        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(runner.IsFinished);
    }

    [Fact]
    public async Task Lockstep_Client_ControlsTheSimulationClock()
    {
        await using var h = await Harness.Start(ClockMode.Lockstep);
        using var call = h.Simulation.JoinLockstep(new CallOptions(deadline: DateTime.UtcNow.AddSeconds(30)));
        await call.RequestStream.WriteAsync(new LockstepAck { Participant = "test" });

        var times = new List<long>();
        for (var i = 0; i < 5; i++)
        {
            Assert.True(await call.ResponseStream.MoveNext(default));
            var tick = call.ResponseStream.Current;
            times.Add(tick.SimTimeNs);
            await call.RequestStream.WriteAsync(new LockstepAck { Tick = tick.Tick });
        }

        await call.RequestStream.CompleteAsync();

        Assert.Equal([1_000_000L, 2_000_000L, 3_000_000L, 4_000_000L, 5_000_000L], times);
    }

    /// <summary>The sample flow of sdk/: a program reacting to a real scenario through the PLC handshake.</summary>
    [Fact]
    public async Task ExternalProgramFlow_CompletesAScenario_AndMeasuresTact()
    {
        await using var h = await Harness.Start(rate: 1);
        var scenario = new ScenarioDefinition
        {
            Name = "handshake",
            Cycle = new CycleOptions { Count = 3 },
            Steps =
            [
                new SetTagStep { Id = "request", Device = "plc", Tag = "A", Value = 1 },
                new WaitTagStep { Id = "reply", Device = "plc", Tag = "B", EqualsValue = 1 },
                new SetTagStep { Id = "clear", Device = "plc", Tag = "A", Value = 0 },
                new WaitTagStep { Id = "released", Device = "plc", Tag = "B", EqualsValue = 0 },
            ],
        };
        var collector = new StatisticsCollector();
        var finished = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await h.Session.Engine.InvokeAsync(() => h.Session.StartScenario(scenario, configure: r =>
        {
            r.CycleCompleted += collector.Add;
            r.Finished += reason => finished.TrySetResult(reason);
        }));

        async Task WaitFor(string tag, double value)
        {
            var names = new TagNames { Device = "plc" };
            names.Tags.Add(tag);
            using var watch = h.Plc.WatchTags(names, Quick());
            while (await watch.ResponseStream.MoveNext(default))
            {
                if (watch.ResponseStream.Current.Values.Any(v => v.Value.Equals(value)))
                {
                    return;
                }
            }
        }

        async Task Write(string tag, double value)
        {
            var write = new TagValues { Device = "plc" };
            write.Values.Add(new TagValue { Tag = tag, Value = value });
            await h.Plc.WriteTagsAsync(write, Quick());
        }

        for (var i = 0; i < 3; i++)
        {
            await WaitFor("A", 1);
            await h.Camera.GrabAsync(new GrabRequest { Device = "cam" }, Quick());
            await Write("B", 1);
            await WaitFor("A", 0);
            await Write("B", 0);
        }

        Assert.Null(await finished.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        var stats = await h.Session.Engine.InvokeAsync(collector.Compute);
        Assert.Equal(3, stats.OkCycles);
        Assert.True(stats.CycleTime.Mean >= 10, $"mean {stats.CycleTime.Mean}");
    }
}
