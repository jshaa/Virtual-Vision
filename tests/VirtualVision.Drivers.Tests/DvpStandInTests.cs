using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace VirtualVision.Drivers.Tests;

/// <summary>Skipped until tools/dvp/build.ps1 has built the native DLL.</summary>
public sealed class DvpBuiltFactAttribute : FactAttribute
{
    public DvpBuiltFactAttribute()
    {
        if (DvpStandInTests.NativeDll is null || !Environment.Is64BitProcess)
        {
            Skip = "Build the native DVPCamera64.dll first: tools/dvp/build.ps1";
        }
    }
}

/// <summary>
/// VirtualVision's DVPCamera64.dll called the way a DVP2 program calls it: find and open the camera, configure an external
/// frame trigger, start, and receive the folder's images as Mono8 frames when VirtualVision sends TRIGGER.
/// </summary>
public sealed class DvpStandInTests : IDisposable
{
    private const int Ok = 1;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"vv-dvpdll-{Environment.ProcessId}-{Environment.TickCount64}");

    public static string? NativeDll
    {
        get
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                var dll = Path.Combine(directory.FullName, "artifacts", "dvp", "x64", "DVPCamera64.dll");
                if (File.Exists(dll))
                {
                    return dll;
                }
            }

            return null;
        }
    }

    public void Dispose()
    {
        // The DLL stays loaded for the life of the test process, so its copy cannot be deleted.
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Refresh(out uint count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Enum(uint index, byte[] info);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int OpenByName([MarshalAs(UnmanagedType.LPStr)] string name, int mode, out uint handle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Handle(uint handle);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetInt(uint handle, int value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetInt(uint handle, out int value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetBool(uint handle, [MarshalAs(UnmanagedType.U1)] bool value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetBool(uint handle, [MarshalAs(UnmanagedType.U1)] out bool value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetRegion(uint handle, int[] region);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetEnumValue(uint handle, [MarshalAs(UnmanagedType.LPStr)] string key, out uint current, uint[] values, ref uint count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int StreamCallback(uint handle, int streamEvent, IntPtr context, IntPtr frame, IntPtr buffer);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EventCallback(uint handle, int cameraEvent, IntPtr context, int param, IntPtr variant);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RegisterStream(uint handle, StreamCallback proc, int streamEvent, IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RegisterEvent(uint handle, EventCallback proc, int cameraEvent, IntPtr context);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Command([MarshalAs(UnmanagedType.LPStr)] string line, byte[] answer, uint size);

    private sealed record Received(int Format, int Bits, uint Bytes, int Width, int Height, ulong Id, byte FirstPixel, byte LastPixel);

    // An uncompressed 24-bit BMP of one gray level.
    private static void WriteBmp(string path, int width, int height, byte gray)
    {
        var stride = (width * 3 + 3) & ~3;
        var image = new byte[54 + stride * height];
        image[0] = (byte)'B';
        image[1] = (byte)'M';
        BitConverter.GetBytes(image.Length).CopyTo(image, 2);
        BitConverter.GetBytes(54).CopyTo(image, 10);
        BitConverter.GetBytes(40).CopyTo(image, 14);
        BitConverter.GetBytes(width).CopyTo(image, 18);
        BitConverter.GetBytes(height).CopyTo(image, 22);
        BitConverter.GetBytes((short)1).CopyTo(image, 26);
        BitConverter.GetBytes((short)24).CopyTo(image, 28);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width * 3; x++)
            {
                image[54 + y * stride + x] = gray;
            }
        }

        File.WriteAllBytes(path, image);
    }

    private static string Text(byte[] bytes, int offset, int size)
    {
        var end = Array.IndexOf(bytes, (byte)0, offset, size);
        return Encoding.ASCII.GetString(bytes, offset, (end < 0 ? offset + size : end) - offset);
    }

    [DvpBuiltFact]
    public void ProgramFlow_ExternalTrigger_DeliversTheFolderInNaturalOrder_AsMono8OfTheCameraSize()
    {
        Directory.CreateDirectory(Path.Combine(_folder, "images"));
        WriteBmp(Path.Combine(_folder, "images", "2.bmp"), 64, 32, 20);
        WriteBmp(Path.Combine(_folder, "images", "10.bmp"), 80, 40, 100);
        WriteBmp(Path.Combine(_folder, "images", "3.bmp"), 64, 32, 30);
        File.Copy(NativeDll!, Path.Combine(_folder, "DVPCamera64.dll"));
        File.WriteAllText(Path.Combine(_folder, "dvp.vv.ini"),
            $"frames={Path.Combine(_folder, "images")}\nmodel=DSR8KM\nfriendlyName=DSR8KM-10.0.0.9\nserial=GL0001\nuserId=TEST_MONO\n");

        var library = NativeLibrary.Load(Path.Combine(_folder, "DVPCamera64.dll"));
        T Get<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

        Assert.Equal(Ok, Get<Refresh>("dvpRefresh")(out var count));
        Assert.Equal(1u, count);
        var info = new byte[1216];
        Assert.Equal(Ok, Get<Enum>("dvpEnum")(0, info));
        Assert.Equal("DSR8KM", Text(info, 128, 64));
        Assert.Equal("DSR8KM-10.0.0.9", Text(info, 640, 64));
        Assert.Equal("GL0001", Text(info, 768, 64));
        Assert.Equal("TEST_MONO", Text(info, 960, 128));
        Assert.Equal("GL0001", Text(info, 1088, 64));

        Assert.Equal(-1100, Get<OpenByName>("dvpOpenByName")("DSR8KM-other", 1, out _));
        Assert.Equal(Ok, Get<OpenByName>("dvpOpenByName")("DSR8KM-10.0.0.9", 1, out var handle));
        Assert.Equal(1u, handle);

        var region = new int[36];
        Assert.Equal(Ok, Get<GetRegion>("dvpGetRoi")(handle, region));
        Assert.Equal(64, region[2]); // the first image sets the sensor width and frame height
        Assert.Equal(32, region[3]);

        var values = new uint[64];
        uint supported = 64;
        Assert.Equal(Ok, Get<GetEnumValue>("dvpGetEnumValue")(handle, "TriggerSource", out _, values, ref supported));
        Assert.Equal(9u, supported); // software and LINE1..LINE8
        supported = 64;
        Assert.Equal(-58, Get<GetEnumValue>("dvpGetEnumValue")(handle, "NoSuchFeature", out _, values, ref supported));

        Assert.Equal(Ok, Get<SetInt>("dvpSetTargetFormat")(handle, 30));
        Assert.Equal(-2, Get<SetInt>("dvpSetTargetFormat")(handle, 11)); // Mono8 only
        Assert.Equal(Ok, Get<SetInt>("dvpSetTriggerSource")(handle, 3));
        Assert.Equal(Ok, Get<SetBool>("dvpSetTriggerState")(handle, true));
        Assert.Equal(Ok, Get<GetBool>("dvpGetTriggerState")(handle, out var triggerOn));
        Assert.True(triggerOn);

        var frames = new List<Received>();
        StreamCallback stream = (_, _, _, frame, buffer) =>
        {
            var bytes = (uint)Marshal.ReadInt32(frame, 8);
            lock (frames)
            {
                frames.Add(new Received(Marshal.ReadInt32(frame, 0), Marshal.ReadInt32(frame, 4), bytes, Marshal.ReadInt32(frame, 12),
                    Marshal.ReadInt32(frame, 16), (ulong)Marshal.ReadInt64(frame, 24), Marshal.ReadByte(buffer), Marshal.ReadByte(buffer, (int)bytes - 1)));
            }

            return 1;
        };
        var events = new List<int>();
        EventCallback onEvent = (_, cameraEvent, _, _, _) =>
        {
            lock (events)
            {
                events.Add(cameraEvent);
            }

            return 1;
        };
        Assert.Equal(Ok, Get<RegisterStream>("dvpRegisterStreamCallback")(handle, stream, 2, IntPtr.Zero));
        Assert.Equal(Ok, Get<RegisterEvent>("dvpRegisterEventCallback")(handle, onEvent, 7, IntPtr.Zero));

        var answer = new byte[256];
        string Send(string line)
        {
            Assert.Equal(Ok, Get<Command>("VvDvpCommand")(line, answer, (uint)answer.Length));
            return Text(answer, 0, answer.Length);
        }

        Assert.Equal("NOFRAME not grabbing", Send("TRIGGER"));
        Assert.Equal(-10, Get<Handle>("dvpTriggerFire")(handle)); // not started
        Assert.Equal(Ok, Get<Handle>("dvpStart")(handle));
        Assert.Equal(Ok, Get<GetInt>("dvpGetStreamState")(handle, out var state));
        Assert.Equal(2, state);
        Assert.Equal(-31, Get<Handle>("dvpTriggerFire")(handle)); // the trigger source is a line, not software

        Assert.Equal("FRAME 1/3 2.bmp", Send("TRIGGER"));
        Assert.Equal("FRAME 2/3 3.bmp", Send("TRIGGER"));
        Assert.Equal("FRAME 3/3 10.bmp", Send("TRIGGER"));
        Assert.Equal("FRAME 1/3 2.bmp", Send("TRIGGER")); // loops
        Assert.Equal("FRAME 3/3 10.bmp", Send("TRIGGER 10.bmp"));
        Assert.Equal("NOFRAME no image", Send("TRIGGER 9"));

        lock (frames)
        {
            Assert.Equal(5, frames.Count);
            Assert.All(frames, f => Assert.Equal((0, 0, 64 * 32u, 64, 32), (f.Format, f.Bits, f.Bytes, f.Width, f.Height)));
            Assert.Equal(new byte[] { 20, 30, 100, 20, 100 }, frames.Select(f => f.FirstPixel).ToArray());
            Assert.Equal(new ulong[] { 1, 2, 3, 4, 5 }, frames.Select(f => f.Id).ToArray());
        }

        // The camera goes away: lost-connection event, offline, nothing to find or deliver; then it comes back.
        Assert.Equal("OK DISCONNECT", Send("DISCONNECT"));
        lock (events)
        {
            Assert.Contains(7, events);
        }

        Assert.Equal(Ok, Get<GetBool>("dvpIsOnline")(handle, out var online));
        Assert.False(online);
        Assert.Equal(Ok, Get<Refresh>("dvpRefresh")(out count));
        Assert.Equal(0u, count);
        Assert.Equal("NOFRAME camera offline", Send("TRIGGER"));
        Assert.Equal("OK RECONNECT", Send("RECONNECT"));
        Assert.Equal(Ok, Get<Handle>("dvpClose")(handle));
        Assert.Equal(-13, Get<Handle>("dvpStart")(handle));
        GC.KeepAlive(stream);
        GC.KeepAlive(onEvent);

        var log = File.ReadAllText(Path.Combine(_folder, "dvp.vv.log"));
        Assert.Contains("3 images", log, StringComparison.Ordinal);
        Assert.Contains("10.bmp 64x32 (image 80x40 fitted)", log, StringComparison.Ordinal);
    }
}
