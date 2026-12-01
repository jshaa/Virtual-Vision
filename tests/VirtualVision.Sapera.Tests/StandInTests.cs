using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using DALSA.SaperaLT.SapClassBasic;
using DALSA.SaperaLT.SapClassBasic.VirtualVision;
using Xunit;

namespace VirtualVision.Sapera.Tests
{
    /// <summary>The processing class a Sapera program derives, as the COSMETICS inspection program does.</summary>
    public sealed class ProgramProcessing : SapProcessing
    {
        public ProgramProcessing(SapBuffer buffers)
            : base(buffers)
        {
        }

        public int Runs { get; private set; }

        public override bool Run()
        {
            Runs++;
            return true;
        }
    }

    /// <summary>
    /// Acquires images the way a program built against Sapera LT does: acquisition, buffer, transfer, color conversion and
    /// processing objects, a transfer callback that copies the converted buffer, and triggers from a stand-in VirtualVision
    /// text device. The settings file must exist before the stand-in's first use in this process, so a static constructor
    /// writes it.
    /// </summary>
    public sealed class StandInTests
    {
        private static readonly string Folder = Path.Combine(Path.GetTempPath(), "vv-sapera-" + System.Diagnostics.Process.GetCurrentProcess().Id);
        private static readonly TcpListener VirtualVision = new TcpListener(IPAddress.Loopback, 0);

        static StandInTests()
        {
            Directory.CreateDirectory(Path.Combine(Folder, "OK"));
            Directory.CreateDirectory(Path.Combine(Folder, "NG"));
            Save(Path.Combine(Folder, "OK", "OK (2).bmp"), Color.FromArgb(10, 200, 30));
            Save(Path.Combine(Folder, "OK", "OK (10).bmp"), Color.FromArgb(10, 20, 200));
            Save(Path.Combine(Folder, "NG", "1.bmp"), Color.FromArgb(200, 10, 20));
            VirtualVision.Start();
            var port = ((IPEndPoint)VirtualVision.LocalEndpoint).Port;
            var dll = typeof(SapBuffer).Assembly.Location;
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(dll), "sapera.vv.ini"),
                "frames=" + Folder + "\nendpoint=127.0.0.1:" + port + "\nsoftwareTrigger=repeat\n");
        }

        private static void Save(string path, Color color)
        {
            using (var bitmap = new Bitmap(8, 4, PixelFormat.Format24bppRgb))
            {
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.Clear(color);
                }

                bitmap.Save(path, ImageFormat.Bmp);
            }
        }

        [Fact]
        public void TheStandIn_HasSaperasIdentity_AndLoadsDespiteNotBeingSignedByDalsa()
        {
            var name = typeof(SapBuffer).Assembly.GetName();

            Assert.Equal("DALSA.SaperaLT.SapClassBasic", name.Name);
            Assert.Equal(new Version(8, 60, 0, 2120), name.Version);
            Assert.Equal("4d8604101dcb6b58", string.Concat(name.GetPublicKeyToken().Select(b => b.ToString("x2"))));
        }

        [Fact]
        public void AProgram_ReceivesEachTriggeredImage_InItsTransferCallback()
        {
            // Built and connected as CDalsa does it.
            var location = new SapLocation("Xtium2-CL_MX4_1", 4);
            var acquisition = new SapAcquisition(location, "camera.ccf");
            SapBuffer buffers = new SapBufferWithTrash(1, acquisition, SapBuffer.MemoryType.ScatterGatherPhysical);
            SapTransfer transfer = new SapAcqToBuf(acquisition, buffers);
            transfer.Pairs[0].EventType = SapXferPair.XferEventType.EndOfFrame;
            transfer.XferNotifyContext = "context";
            var conversion = new SapColorConversion(acquisition, buffers);
            var processing = new ProgramProcessing(buffers);
            Assert.True(acquisition.Create() && buffers.Create() && transfer.Create() && processing.Create());
            transfer.Pairs[0].Cycle = SapXferPair.CycleMode.NextWithTrash;
            Assert.Equal(SapXferPair.CycleMode.NextWithTrash, transfer.Pairs[0].Cycle);
            Assert.True(conversion.Enable(true, true) && conversion.Create());
            Assert.True(conversion.OutputBuffer.Initialized);

            var frames = new List<(int Width, int Height, byte[] Pixel, object Context)>();
            var arrived = new SemaphoreSlim(0);
            transfer.XferNotify += (sender, args) =>
            {
                conversion.OutputBuffer.GetAddress(out var address);
                var length = processing.Buffer.Width * processing.Buffer.Height * conversion.OutputBuffer.BytesPerPixel;
                var bytes = new byte[length];
                Marshal.Copy(address, bytes, 0, length);
                frames.Add((processing.Buffer.Width, processing.Buffer.Height, bytes.Take(4).ToArray(), args.Context));
                processing.ExecuteNext();
                arrived.Release();
            };

            // Grabbing, with the program's one-shot software trigger: it repeats the first image without moving on.
            Assert.True(transfer.Grab());
            Assert.True(acquisition.SoftwareTrigger(SapAcquisition.SoftwareTriggerType.External));
            Assert.True(arrived.Wait(10000));

            // VirtualVision connects... the stand-in connects to VirtualVision's text device and takes triggers from it.
            using (var peer = VirtualVision.AcceptTcpClient())
            using (var reader = new StreamReader(peer.GetStream(), Encoding.UTF8))
            using (var writer = new StreamWriter(peer.GetStream(), new UTF8Encoding(false)) { NewLine = "\r\n", AutoFlush = true })
            {
                peer.ReceiveTimeout = 10000;
                var replies = new List<string>();
                foreach (var command in new[] { "TRIGGER", "TRIGGER", "TRIGGER 3", "TRIGGER NG\\1.bmp" })
                {
                    writer.WriteLine(command);
                    replies.Add(reader.ReadLine());
                    Assert.True(arrived.Wait(10000));
                }

                // Subfolders included, numbers compared as numbers: NG\1, OK\OK (2), OK\OK (10).
                Assert.Equal(new[] { "FRAME 1/3 NG\\1.bmp", "FRAME 2/3 OK\\OK (2).bmp", "FRAME 3/3 OK\\OK (10).bmp", "FRAME 1/3 NG\\1.bmp" }, replies);

                transfer.Freeze();
                writer.WriteLine("TRIGGER");
                Assert.Equal("NOFRAME not grabbing", reader.ReadLine());
            }

            Assert.Equal(5, frames.Count);
            Assert.All(frames, f => Assert.Equal((8, 4, "context"), (f.Width, f.Height, f.Context)));

            // BGRX: red NG\1, then green OK (2) and blue OK (10).
            Assert.Equal(new byte[] { 20, 10, 200 }, frames[1].Pixel.Take(3));
            Assert.Equal(new byte[] { 30, 200, 10 }, frames[2].Pixel.Take(3));
            Assert.Equal(new byte[] { 200, 20, 10 }, frames[3].Pixel.Take(3));
            Assert.Equal(5, processing.Runs);
            Assert.Contains("frame 2/3 OK\\OK (2).bmp 8x4 (trigger: VirtualVision)", File.ReadAllText(Path.Combine(Path.GetDirectoryName(typeof(SapBuffer).Assembly.Location), "sapera.vv.log")));

            transfer.Destroy();
            processing.Destroy();
            conversion.Destroy();
            buffers.Destroy();
            acquisition.Destroy();
            transfer.Dispose();
            buffers.Dispose();
        }

        [Fact]
        public void Images_AreChosenInOrder_ByNumber_OrByName_AndStopAtTheEndWithoutLoop()
        {
            var settings = Path.Combine(Folder, "noloop");
            Directory.CreateDirectory(settings);
            File.WriteAllText(Path.Combine(settings, "sapera.vv.ini"), "frames=" + Folder + "\nloop=false\n");
            var source = new FrameSource(settings, start: false);

            Assert.Equal(new[] { "NG\\1.bmp", "OK\\OK (2).bmp", "OK\\OK (10).bmp" }, source.Images.Select((_, i) => source.NameOf(i)));
            Assert.Equal(0, source.Choose(null, repeat: true));
            Assert.Equal(0, source.Choose(null, repeat: false));
            Assert.Equal(0, source.Choose(null, repeat: true));
            Assert.Equal(2, source.Choose("OK (10).bmp", repeat: false));
            Assert.Equal(-1, source.Choose(null, repeat: false));
            Assert.Equal(1, source.Choose("2", repeat: false));
            Assert.Equal(-1, source.Choose("9", repeat: false));
        }
    }
}
