using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using Intel.RealSense;
using Stream = Intel.RealSense.Stream;
using Intel.RealSense.VirtualVision;
using Xunit;

namespace VirtualVision.RealSense.Tests
{
    /// <summary>
    /// Streams two small images the way a program built against the RealSense wrapper reads them. The settings file must
    /// exist before the first use of the stand-in in this process, so it is written by a static constructor.
    /// </summary>
    public sealed class StandInTests
    {
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "vv-realsense-" + System.Diagnostics.Process.GetCurrentProcess().Id);

        static StandInTests()
        {
            Directory.CreateDirectory(Folder);
            Save(Path.Combine(Folder, "1_Color.png"), Color.FromArgb(200, 10, 20));
            Save(Path.Combine(Folder, "2_Color.png"), Color.FromArgb(10, 200, 30));
            // A label covering the left half of image 1: that part is 40 mm nearer than the 800 mm background.
            File.WriteAllText(Path.Combine(Folder, "1_Color.txt"), "0 0 0 0.5 0 0.5 1 0 1\n");
            var dll = typeof(Pipeline).Assembly.Location;
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(dll), "realsense.vv.ini"),
                "frames=" + Folder + "\npattern=*_Color.png\nadvanceOnTimeoutMs=5000\ndepthMm=800\nobjectHeightMm=40\ndeviceName=Intel RealSense D435I\nserial=TEST1\n");
        }

        private static void Save(string path, Color color)
        {
            using (var bitmap = new Bitmap(64, 32, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.Clear(color);
                }

                bitmap.Save(path, ImageFormat.Png);
            }
        }

        private static byte[] Bytes(Frame frame, int length)
        {
            var bytes = new byte[length];
            Marshal.Copy(frame.Data, bytes, 0, length);
            return bytes;
        }

        [Fact]
        public void TheDevice_IsListed_WithTheConfiguredNameAndSerial()
        {
            using (var context = new Context())
            {
                var devices = context.QueryDevices(false);
                Assert.Equal(1, devices.Count);
                foreach (var device in devices)
                {
                    Assert.Equal("Intel RealSense D435I", device.Info[CameraInfo.Name]);
                    Assert.Equal("TEST1", device.Info[CameraInfo.SerialNumber]);
                    var depthSensor = device.QuerySensors()[0];
                    Assert.True(depthSensor.Options.Supports(Option.DepthUnits));
                    Assert.Equal(0.001f, depthSensor.Options[Option.DepthUnits].Value);
                }
            }
        }

        [Fact]
        public void Frames_CarryTheImageAsBgr_AndALabeledDepthPlane_AndInspectionGrabsAdvance()
        {
            var pipe = new Pipeline();
            var config = new Config();
            config.EnableStream(Stream.Color, 64, 32, Format.Bgr8, 30);
            pipe.Start(config);
            try
            {
                using (var preview = pipe.WaitForFrames(1000))
                using (var first = pipe.WaitForFrames(5000))
                using (var aligned = new Align(Stream.Color).Process(first).As<FrameSet>())
                using (var color = aligned.ColorFrame)
                using (var depth = aligned.DepthFrame)
                {
                    Assert.Equal(64, color.Width);
                    Assert.Equal(64 * 3, color.Stride);
                    var bgr = Bytes(color, 3);
                    Assert.Equal(new byte[] { 20, 10, 200 }, bgr);
                    Assert.Equal(0.76f, depth.GetDistance(5, 5), 3);
                    Assert.Equal(0.8f, depth.GetDistance(60, 5), 3);

                    var cloud = new PointCloud();
                    cloud.MapTexture(color);
                    using (var points = cloud.Process(depth).As<Points>())
                    {
                        var vertices = new Intel.RealSense.Math.Vertex[points.Count];
                        points.CopyVertices(vertices);
                        Assert.Equal(64 * 32, points.Count);
                        Assert.Equal(0.76f, vertices[5].z, 3);
                    }

                    var intrinsics = color.Profile.As<VideoStreamProfile>().GetIntrinsics();
                    Assert.Equal(32f, intrinsics.ppx);
                }

                using (var second = pipe.WaitForFrames(5000))
                using (var color = second.ColorFrame)
                {
                    Assert.Equal(new byte[] { 30, 200, 10 }, Bytes(color, 3));
                }
            }
            finally
            {
                pipe.Stop();
            }
        }

        [Fact]
        public void FramesNobodyDisposes_AreReleasedByTheGarbageCollector()
        {
            // 120 full-size captures are about 420 MB; programs that forget to dispose a frame must not keep them all.
            var pipe = new Pipeline();
            var config = new Config();
            config.EnableStream(Stream.Color, 1280, 720, Format.Bgr8, 30);
            pipe.Start(config);
            try
            {
                var process = System.Diagnostics.Process.GetCurrentProcess();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                process.Refresh();
                var before = process.PrivateMemorySize64;
                for (var i = 0; i < 120; i++)
                {
                    var set = pipe.WaitForFrames(1000);
                    Assert.NotEqual(IntPtr.Zero, set.ColorFrame.Data);
                }

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                process.Refresh();
                Assert.True(process.PrivateMemorySize64 - before < 150L * 1024 * 1024, $"grew {(process.PrivateMemorySize64 - before) / (1024 * 1024)} MB");
            }
            finally
            {
                pipe.Stop();
            }
        }

        [Fact]
        public void AFrameStaysReadable_UntilItsLastHolderIsDisposed()
        {
            var pipe = new Pipeline();
            pipe.Start(new Config());
            try
            {
                var set = pipe.WaitForFrames(1000);
                var color = set.ColorFrame;
                set.Dispose();
                Assert.NotEqual(IntPtr.Zero, color.Data);
                Assert.Equal(3, Bytes(color, 3).Length);
                color.Dispose();
                Assert.Equal(IntPtr.Zero, color.Data);
            }
            finally
            {
                pipe.Stop();
            }
        }
    }
}
