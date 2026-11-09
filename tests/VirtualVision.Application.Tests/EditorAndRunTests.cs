using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using VirtualVision.Abstractions;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Running;
using VirtualVision.Application.Scenarios;
using VirtualVision.Engine;
using Xunit;

namespace VirtualVision.Application.Tests;

public sealed class EditorAndRunTests
{
    private static readonly DeviceTypeDescriptor CameraType =
        new("camera.virtual", "카메라", DeviceCategory.Camera, new Dimensions3D(100, 100, 150), []);

    private static readonly DeviceTypeDescriptor PlcType =
        new("plc.modbus", "PLC", DeviceCategory.Plc, new Dimensions3D(300, 150, 400), ["modbus-tcp"]);

    [Fact]
    public void AddDevice_AssignsUniqueIds_AndDefaultFaces()
    {
        var editor = new ProjectEditor(new ProjectDefinition());

        var first = editor.AddDevice(CameraType, 10, 20);
        var second = editor.AddDevice(CameraType, 30, 40);
        var plc = editor.AddDevice(PlcType, 0, 0);

        Assert.Equal("camera1", first.Id);
        Assert.Equal("camera2", second.Id);
        Assert.Equal(10, first.Pose.X);
        Assert.Equal("modbus-tcp", Assert.Single(plc.Faces).Protocol);
        Assert.Empty(first.Faces);
    }

    [Fact]
    public void UndoRedo_RestoresEveryKindOfEdit()
    {
        var editor = new ProjectEditor(new ProjectDefinition());
        var device = editor.AddDevice(CameraType, 0, 0);

        editor.SetPoses(new Dictionary<string, Pose> { [device.Id] = new() { X = 500, YawDeg = 90 } });
        Assert.Equal(500, device.Pose.X);
        editor.Undo();
        Assert.Equal(0, device.Pose.X);
        editor.Redo();
        Assert.Equal(90, device.Pose.YawDeg);

        editor.Rename(device.Id, "새 이름");
        editor.Undo();
        Assert.NotEqual("새 이름", device.DisplayName);

        editor.SetSettings(device.Id, """{ "exposureMs": 5 }""");
        Assert.Equal(5, device.Settings!["exposureMs"]!.GetValue<int>());
        editor.Undo();
        Assert.Null(device.Settings);

        editor.RemoveDevices([device.Id]);
        Assert.Empty(editor.Project.Devices);
        editor.Undo();
        Assert.Same(device, Assert.Single(editor.Project.Devices));

        editor.Undo(); // Redo of the pose was the last pose edit, so this undoes it.
        editor.Undo(); // This undoes the add.
        Assert.Empty(editor.Project.Devices);
        Assert.False(editor.CanUndo);
    }

    [Fact]
    public void Remove_RestoresOriginalListOrder_OnUndo()
    {
        var editor = new ProjectEditor(new ProjectDefinition());
        var a = editor.AddDevice(CameraType, 0, 0);
        var b = editor.AddDevice(CameraType, 0, 0);
        var c = editor.AddDevice(CameraType, 0, 0);

        editor.RemoveDevices([a.Id, c.Id]);
        Assert.Same(b, Assert.Single(editor.Project.Devices));
        editor.Undo();

        Assert.Equal([a, b, c], editor.Project.Devices);
    }

    [Fact]
    public void SetSettings_InvalidJson_ThrowsAndChangesNothing()
    {
        var editor = new ProjectEditor(new ProjectDefinition());
        var device = editor.AddDevice(CameraType, 0, 0);
        var before = editor.UndoDescription;

        Assert.ThrowsAny<JsonException>(() => editor.SetSettings(device.Id, "{ bad"));

        Assert.Null(device.Settings);
        Assert.Equal(before, editor.UndoDescription);
    }

    [Fact]
    public void Dirty_TracksSavedRevision_ThroughUndo()
    {
        var editor = new ProjectEditor(new ProjectDefinition());
        Assert.False(editor.IsDirty);

        editor.AddDevice(CameraType, 0, 0);
        Assert.True(editor.IsDirty);

        editor.MarkSaved("x.vvproj");
        Assert.False(editor.IsDirty);

        editor.AddDevice(CameraType, 0, 0);
        Assert.True(editor.IsDirty);
        editor.Undo();
        Assert.False(editor.IsDirty);

        editor.Undo();
        Assert.True(editor.IsDirty);

        // Editing after an undo leaves the saved state unreachable: it must stay dirty.
        editor.AddDevice(PlcType, 0, 0);
        Assert.True(editor.IsDirty);
    }

    [Theory]
    [InlineData(0, 0, 0, true)]
    [InlineData(99, 0, 0, true)]
    [InlineData(101, 0, 0, false)]
    [InlineData(0, 101, 0, false)]
    public void Overlap_AxisAligned(double x, double y, double yaw, bool expected)
    {
        var size = new Dimensions3D(100, 100, 100);

        Assert.Equal(expected, LayoutValidator.Overlaps(new Pose(), size, new Pose { X = x, Y = y, YawDeg = yaw }, size, 0));
    }

    [Fact]
    public void Overlap_UsesRotation()
    {
        var size = new Dimensions3D(100, 100, 100);
        var diagonal = 50 * Math.Sqrt(2);

        // A square rotated 45 degrees reaches sqrt(2) times as far along X.
        Assert.False(LayoutValidator.Overlaps(new Pose(), size, new Pose { X = 110 }, size, 0));
        Assert.True(LayoutValidator.Overlaps(new Pose(), size, new Pose { X = 50 + diagonal - 1, YawDeg = 45 }, size, 0));
        Assert.False(LayoutValidator.Overlaps(new Pose(), size, new Pose { X = 50 + diagonal + 1, YawDeg = 45 }, size, 0));

        // A long thin part overlaps only when turned toward its neighbor.
        var rail = new Dimensions3D(1000, 50, 50);
        Assert.False(LayoutValidator.Overlaps(new Pose(), rail, new Pose { Y = 200 }, size, 0));
        Assert.True(LayoutValidator.Overlaps(new Pose { YawDeg = 90 }, rail, new Pose { Y = 200 }, size, 0));
    }

    [Fact]
    public void Validator_ReportsOverlapAndClearance()
    {
        var project = new ProjectDefinition
        {
            Devices =
            [
                new DeviceDefinition { Id = "a", DisplayName = "A", Type = "t" },
                new DeviceDefinition { Id = "b", DisplayName = "B", Type = "t", Pose = new Pose { X = 50 } },
                new DeviceDefinition { Id = "c", DisplayName = "C", Type = "t", Pose = new Pose { X = 1000 } },
                new DeviceDefinition { Id = "d", DisplayName = "D", Type = "t", Pose = new Pose { X = 1150 } },
                new DeviceDefinition { Id = "unknown", DisplayName = "U", Type = "unknown", Pose = new Pose { X = 0 } },
            ],
        };

        var issues = LayoutValidator.Validate(project, d => d.Type == "t" ? new Dimensions3D(100, 100, 100) : null, clearanceMm: 100);

        Assert.Equal(2, issues.Count);
        Assert.Contains(issues, i => i.DeviceA == "a" && i.DeviceB == "b" && i.Message.Contains("겹칩니다", StringComparison.Ordinal));
        Assert.Contains(issues, i => i.DeviceA == "c" && i.DeviceB == "d" && i.Message.Contains("간격", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(0, 0, true)] // same floor
    [InlineData(700, 0, false)] // resting exactly on top: touching is not overlapping
    [InlineData(699, 0, true)] // sunk 1 mm into the table top
    [InlineData(1400, 0, false)] // camera mounted well above
    [InlineData(-50, 0, true)] // base below, top still inside
    public void SharesHeight_ComparesVerticalRanges(double upperZ, double lowerZ, bool expected)
    {
        var table = new Dimensions3D(800, 600, 700);
        var part = new Dimensions3D(300, 200, 400);

        Assert.Equal(expected, LayoutValidator.SharesHeight(new Pose { Z = lowerZ }, table, new Pose { Z = upperZ }, part));
        Assert.Equal(expected, LayoutValidator.SharesHeight(new Pose { Z = upperZ }, part, new Pose { Z = lowerZ }, table));
    }

    [Fact]
    public void Validator_IgnoresStackedDevices_AndWarnsBelowFloor()
    {
        var sizes = new Dictionary<string, Dimensions3D>
        {
            ["table"] = new(800, 600, 700),
            ["robot"] = new(400, 190, 450),
            ["camera"] = new(340, 70, 130),
        };
        var project = new ProjectDefinition
        {
            Devices =
            [
                new DeviceDefinition { Id = "table", DisplayName = "테이블", Type = "table" },
                new DeviceDefinition { Id = "robot", DisplayName = "로봇", Type = "robot", Pose = new Pose { X = -150, Z = 700 } },
                new DeviceDefinition { Id = "camera", DisplayName = "카메라", Type = "camera", Pose = new Pose { X = 150, Z = 1400 } },
            ],
        };

        // A robot on the table and a camera above it share the footprint, not the space.
        Assert.Empty(LayoutValidator.Validate(project, d => sizes[d.Type], clearanceMm: 100));

        project.Devices[1].Pose.Z = 500;
        var sunk = Assert.Single(LayoutValidator.Validate(project, d => sizes[d.Type]));
        Assert.Equal(("table", "robot"), (sunk.DeviceA, sunk.DeviceB));

        project.Devices[1].Pose.Z = 700;
        project.Devices[2].Pose = new Pose { X = 3000, Z = -20 };
        var below = Assert.Single(LayoutValidator.Validate(project, d => sizes[d.Type]));
        Assert.Equal(("camera", "camera"), (below.DeviceA, below.DeviceB));
        Assert.Contains("바닥", below.Message, StringComparison.Ordinal);
        Assert.Contains("20mm", below.Message, StringComparison.Ordinal);
    }

    private static ProjectDefinition LineWithFaces(int modbusPort) => new()
    {
        Name = "run",
        Devices =
        [
            new DeviceDefinition
            {
                Id = "plc",
                Type = "plc.modbus",
                Faces = [new FaceDefinition { Protocol = "modbus-tcp", Settings = new System.Text.Json.Nodes.JsonObject { ["port"] = modbusPort } }],
            },
            new DeviceDefinition { Id = "cam", Type = "camera.virtual" },
        ],
    };

    /// <summary>B1 at the new UI's entry point: a port conflict must be reported and must not stop the run.</summary>
    [Fact]
    public async Task B1_PortConflict_IsReported_AndTheRunContinues()
    {
        var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        var port = ((IPEndPoint)blocker.LocalEndpoint).Port;
        try
        {
            await using var controller = new RunController(ScenarioTests.Registry());

            var result = await controller.StartAsync(LineWithFaces(port), null, ClockMode.RealTime);

            var failure = Assert.Single(result.FaceFailures);
            Assert.Equal("plc", failure.DeviceId);
            Assert.True(controller.IsRunning);
            var snapshot = await controller.SnapshotAsync();
            Assert.Equal(2, snapshot.Devices.Count);
            Assert.Equal("트리거됨", await controller.ExecuteManualAsync("cam", "trigger", new Dictionary<string, string>()));
        }
        finally
        {
            blocker.Stop();
        }
    }

    [Fact]
    public async Task Stop_ReleasesPorts_SoARestartSucceeds()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        await using var controller = new RunController(ScenarioTests.Registry());

        for (var i = 0; i < 3; i++)
        {
            Assert.Empty((await controller.StartAsync(LineWithFaces(port), null, ClockMode.RealTime)).FaceFailures);
            await controller.StopAsync();
        }
    }

    [Fact]
    public async Task Start_WhileRunning_IsRefused()
    {
        await using var controller = new RunController(ScenarioTests.Registry());
        await controller.StartAsync(LineWithFaces(0), null, ClockMode.RealTime);

        await Assert.ThrowsAsync<InvalidOperationException>(() => controller.StartAsync(LineWithFaces(0), null, ClockMode.RealTime));
    }

    [Fact]
    public async Task Scenario_RunsInBackground_AndDeterministically_InFastMode()
    {
        static async Task<string> RunOnce()
        {
            await using var controller = new RunController(ScenarioTests.Registry());
            await controller.StartAsync(ProjectStore.Load(ScenarioTests.SamplePath("line-a.vvproj")), null, ClockMode.AsFastAsPossible);
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var cycles = 0;
            await controller.StartScenarioAsync(
                ScenarioDefinition.Load(ScenarioTests.SamplePath("pick-and-place.scenario.json")),
                20,
                _ => cycles++,
                _ => finished.TrySetResult());

            // Polling the state during the run must not disturb it.
            while (!finished.Task.IsCompleted)
            {
                await controller.SnapshotAsync();
                await Task.Delay(1);
            }

            Assert.Equal(20, cycles);
            var session = controller.Session!;
            return await session.Engine.InvokeAsync(session.Engine.GetTraceHash);
        }

        Assert.Equal(await RunOnce(), await RunOnce());
    }

    [Fact]
    public async Task Pause_HoldsTheSnapshotClock()
    {
        await using var controller = new RunController(ScenarioTests.Registry());
        await controller.StartAsync(LineWithFaces(0), null, ClockMode.RealTime);
        await Task.Delay(30);

        controller.Pause();
        await Task.Delay(30);
        var first = await controller.SnapshotAsync();
        await Task.Delay(80);
        var second = await controller.SnapshotAsync();
        controller.Resume();
        await Task.Delay(50);
        var third = await controller.SnapshotAsync();

        Assert.Equal(EngineState.Paused, first.EngineState);
        Assert.Equal(first.Now, second.Now);
        Assert.True(third.Now > second.Now);
    }

    [Fact]
    public async Task BridgeFailure_IsReported_AndTheRunContinues()
    {
        await using var controller = new RunController(
            ScenarioTests.Registry(),
            _ => throw new InvalidOperationException("port in use"));

        var result = await controller.StartAsync(LineWithFaces(0), null, ClockMode.RealTime);

        Assert.Equal("port in use", result.BridgeError);
        Assert.Null(result.BridgeAddress);
        Assert.True(controller.IsRunning);
    }

    [Fact]
    public async Task ManualFaultAndReset_WorkThroughTheController()
    {
        await using var controller = new RunController(ScenarioTests.Registry());
        await controller.StartAsync(LineWithFaces(0), null, ClockMode.RealTime);

        await controller.ArmFaultAsync("cam", new FaultSpec("reject-trigger", Count: 1));
        Assert.Equal("거부됨", await controller.ExecuteManualAsync("cam", "trigger", new Dictionary<string, string>()));
        await controller.ClearFaultsAsync("cam");
        await controller.ResetDeviceAsync("cam");

        var snapshot = await controller.SnapshotAsync();
        Assert.Equal(DeviceHealth.Running, snapshot.Devices.Single(d => d.DeviceId == "cam").Health);
    }
}
