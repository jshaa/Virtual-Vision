using VirtualVision.Abstractions;
using VirtualVision.Drivers;
using VirtualVision.Engine;
using Xunit;

namespace VirtualVision.Drivers.Tests;

public sealed class CameraAndIoTests
{
    private static (SimulationEngine Engine, DeviceHost Host, VirtualCameraDevice Camera, List<CameraFrame> Frames) Camera(CameraOptions? options = null, ulong seed = 1)
    {
        var engine = new SimulationEngine(seed);
        var host = new DeviceHost(engine);
        var camera = new VirtualCameraDevice("cam", options ?? new CameraOptions { ExposureMs = 10, ProcessingMs = 40, Width = 64, Height = 48 });
        host.Add(camera);
        host.StartDevices();
        var frames = new List<CameraFrame>();
        camera.FrameReady += frames.Add;
        return (engine, host, camera, frames);
    }

    [Fact]
    public void Trigger_DeliversFrame_AfterExposureAndProcessing()
    {
        var (engine, _, camera, frames) = Camera();
        using (engine)
        {
            Assert.True(camera.Trigger());

            engine.RunUntil();

            var frame = Assert.Single(frames);
            Assert.Equal(1, frame.FrameNumber);
            Assert.Equal(50.0, (frame.ReadyTime - frame.TriggerTime).TotalMilliseconds, 6);
            Assert.Equal(InspectionResult.Ok, frame.Result);
            Assert.InRange(frame.Score, 0.8, 1.0);
        }
    }

    [Fact]
    public void Trigger_WhileBusy_IsRejected_AndCounted()
    {
        var (engine, _, camera, frames) = Camera();
        using (engine)
        {
            Assert.True(camera.Trigger());
            Assert.False(camera.Trigger());

            engine.RunUntil();

            Assert.Single(frames);
            Assert.True(camera.Trigger());
            Assert.Contains(camera.CaptureSnapshot().Values, v => v.Key == "거부" && v.Value == "1");
        }
    }

    [Fact]
    public void Trigger_WhenStopped_IsRejected()
    {
        using var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var camera = new VirtualCameraDevice("cam", new CameraOptions());
        host.Add(camera);

        Assert.False(camera.Trigger());
    }

    private static string RunResults(ulong seed, double ngRate)
    {
        var (engine, _, camera, frames) = Camera(new CameraOptions { ExposureMs = 1, ProcessingMs = 1, JitterMs = 3, NgRate = ngRate, Width = 8, Height = 8 }, seed);
        using (engine)
        {
            for (var i = 0; i < 200; i++)
            {
                camera.Trigger();
                engine.RunUntil();
            }

            return string.Join(",", frames.Select(f => $"{f.Result}:{f.Score:R}:{f.ReadyTime.Nanoseconds}"));
        }
    }

    [Fact]
    public void Results_AreRepeatable_ForASeed()
    {
        Assert.Equal(RunResults(5, 0.2), RunResults(5, 0.2));
        Assert.NotEqual(RunResults(5, 0.2), RunResults(6, 0.2));
    }

    [Fact]
    public void NgRate_ProducesRoughlyThatShareOfNgFrames()
    {
        var ng = RunResults(9, 0.3).Split(',').Count(r => r.StartsWith("Ng", StringComparison.Ordinal));

        Assert.InRange(ng, 40, 80);
    }

    [Fact]
    public void Pixels_AreRepeatable_AndShowDefectOnNg()
    {
        var (engine, host, camera, frames) = Camera(new CameraOptions { ExposureMs = 1, ProcessingMs = 1, Width = 64, Height = 48 });
        using (engine)
        {
            camera.Trigger();
            engine.RunUntil();
            host.Faults("cam").Arm(new FaultSpec("wrong-result", Count: 1));
            camera.Trigger();
            engine.RunUntil();

            var ok = frames[0];
            var ng = frames[1];
            Assert.Equal(InspectionResult.Ng, ng.Result);
            Assert.Equal(ok.ReadPixels(), ok.ReadPixels());
            Assert.Equal(64 * 48, ok.ReadPixels().Length);
            Assert.Contains((byte)20, ng.ReadPixels());
            Assert.DoesNotContain((byte)20, ok.ReadPixels());
        }
    }

    [Fact]
    public void Fault_DropFrame_DeliversNothing_AndAllowsNextTrigger()
    {
        var (engine, host, camera, frames) = Camera();
        using (engine)
        {
            host.Faults("cam").Arm(new FaultSpec("drop-frame", Count: 1));
            camera.Trigger();
            engine.RunUntil();
            Assert.Empty(frames);

            camera.Trigger();
            engine.RunUntil();
            Assert.Single(frames);
        }
    }

    [Fact]
    public void Fault_FrameDelay_AddsTime()
    {
        var (engine, host, camera, frames) = Camera();
        using (engine)
        {
            host.Faults("cam").Arm(new FaultSpec("frame-delay", Count: 1, Magnitude: 100));
            camera.Trigger();
            engine.RunUntil();

            Assert.Equal(150.0, (frames[0].ReadyTime - frames[0].TriggerTime).TotalMilliseconds, 6);
        }
    }

    [Fact]
    public void ImageDirectory_DeliversFilesInNameOrder_Repeating()
    {
        var directory = Directory.CreateTempSubdirectory("vv-camera").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(directory, "b.png"), [2]);
            File.WriteAllBytes(Path.Combine(directory, "a.png"), [1]);
            File.WriteAllBytes(Path.Combine(directory, "notes.txt"), [9]);
            var (engine, _, camera, frames) = Camera(new CameraOptions { ExposureMs = 1, ProcessingMs = 1, ImageDirectory = directory });
            using (engine)
            {
                for (var i = 0; i < 3; i++)
                {
                    camera.Trigger();
                    engine.RunUntil();
                }

                Assert.Equal(new byte[] { 1 }, frames[0].ReadPixels());
                Assert.Equal(new byte[] { 2 }, frames[1].ReadPixels());
                Assert.Equal(new byte[] { 1 }, frames[2].ReadPixels());
                Assert.Equal("png", frames[0].PixelFormat);
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ImageDirectory_WithoutImages_FailsAtConstruction()
    {
        var directory = Directory.CreateTempSubdirectory("vv-camera").FullName;
        try
        {
            Assert.Throws<ArgumentException>(() => new VirtualCameraDevice("c", new CameraOptions { ImageDirectory = directory }));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void DigitalIo_RaisesChanges_OnlyOnEdges()
    {
        using var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var io = new VirtualIoDevice("io", new IoOptions { Inputs = 4, Outputs = 4 });
        host.Add(io);
        host.StartDevices();
        var changes = new List<(bool, int, bool)>();
        io.LevelChanged += (o, c, l) => changes.Add((o, c, l));

        io.SetInput(1, true);
        io.SetInput(1, true);
        io.SetOutput(2, true);
        io.SetInput(1, false);

        Assert.Equal([(false, 1, true), (true, 2, true), (false, 1, false)], changes);
        Assert.False(io.ReadInput(1));
        Assert.True(io.ReadOutput(2));
        Assert.Contains(io.CaptureSnapshot().Values, v => v.Key == "출력" && v.Value == "0010");
    }

    [Fact]
    public void DigitalIo_StuckInput_IgnoresWiring()
    {
        using var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var io = new VirtualIoDevice("io", new IoOptions());
        host.Add(io);
        host.StartDevices();
        host.Faults("io").Arm(new FaultSpec("stuck-input", Magnitude: 3));

        io.SetInput(3, true);
        io.SetInput(4, true);

        Assert.False(io.ReadInput(3));
        Assert.True(io.ReadInput(4));
    }
}
