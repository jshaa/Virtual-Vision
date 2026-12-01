using System.Runtime.InteropServices;
using System.Text;
using Xunit;

namespace VirtualVision.Drivers.Tests;

public sealed class DvpRealBuiltFactAttribute : FactAttribute
{
    public DvpRealBuiltFactAttribute()
    {
        if (!Environment.Is64BitProcess || DvpStandInTests.NativeDll is null || NativeDvp.Vendor is null)
            Skip = "Build tools/dvp/build.ps1 -BuildTestVendor first.";
    }
}

internal sealed class NativeDvp : IDisposable
{
    internal static string? Vendor
    {
        get
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                var candidate = Path.Combine(directory.FullName, "artifacts", "dvp-tests", "x64", "DvpVendorStub.dll");
                if (File.Exists(candidate)) return candidate;
            }
            return null;
        }
    }

    internal readonly string Folder = Path.Combine(Path.GetTempPath(), "vv-dvp-compat-" + Guid.NewGuid().ToString("N"));
    internal string Images => Path.Combine(Folder, "images");
    private IntPtr _library;

    [StructLayout(LayoutKind.Sequential)]
    internal struct BufferConfig
    {
        internal int Mode;
        internal uint QueueSize;
        [MarshalAs(UnmanagedType.U1)] internal bool DropNew;
        [MarshalAs(UnmanagedType.U1)] internal bool Lite;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] internal uint[] Reserved;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int Handle(uint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int Open([MarshalAs(UnmanagedType.LPStr)] string name, int mode, out uint handle);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int Enum(uint index, byte[] info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int SetInt(uint handle, int value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int SetDouble(uint handle, double value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int FrameLayout(int width, int height, uint bytes, int format, int bits);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int SetBool(uint handle, [MarshalAs(UnmanagedType.U1)] bool value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int GetBytes(uint handle, byte[] bytes);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int GetBuffer(uint handle, out BufferConfig value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int SetBuffer(uint handle, BufferConfig value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int Callback(uint handle, int streamEvent, IntPtr context, IntPtr frame, IntPtr pixels);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int Event(uint handle, int cameraEvent, IntPtr context, int parameter, IntPtr variant);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int Register(uint handle, Callback callback, int streamEvent, IntPtr context);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int RegisterEvent(uint handle, Event callback, int cameraEvent, IntPtr context);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int Command([MarshalAs(UnmanagedType.LPStr)] string line, byte[] answer, uint length);

    internal NativeDvp()
    {
        Directory.CreateDirectory(Images);
        File.Copy(DvpStandInTests.NativeDll!, Path.Combine(Folder, "DVPCamera64.dll"));
    }

    internal void Load(string settings = "")
    {
        File.WriteAllText(Path.Combine(Folder, "dvp.vv.ini"), $"frames={Images}\nfriendlyName=TEST\n" + settings, new UTF8Encoding(false));
        _library = NativeLibrary.Load(Path.Combine(Folder, "DVPCamera64.dll"));
    }

    internal T Get<T>(string name) where T : Delegate => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(_library, name));
    internal uint OpenCamera(string name = "TEST")
    {
        Assert.Equal(1, Get<Open>("dvpOpenByName")(name, 1, out var handle));
        return handle;
    }

    internal string Send(string command)
    {
        var answer = new byte[1024];
        Assert.Equal(1, Get<Command>("VvDvpCommand")(command, answer, (uint)answer.Length));
        return Encoding.UTF8.GetString(answer, 0, Array.IndexOf(answer, (byte)0));
    }

    internal void Bitmap(string name, int width, int height, byte red, byte green, byte blue)
    {
        var stride = (width * 3 + 3) & ~3;
        var bmp = new byte[54 + stride * height];
        bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        BitConverter.GetBytes(bmp.Length).CopyTo(bmp, 2);
        BitConverter.GetBytes(54).CopyTo(bmp, 10);
        BitConverter.GetBytes(40).CopyTo(bmp, 14);
        BitConverter.GetBytes(width).CopyTo(bmp, 18);
        BitConverter.GetBytes(height).CopyTo(bmp, 22);
        BitConverter.GetBytes((short)1).CopyTo(bmp, 26);
        BitConverter.GetBytes((short)24).CopyTo(bmp, 28);
        for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x)
        { var i = 54 + y * stride + x * 3; bmp[i] = blue; bmp[i + 1] = green; bmp[i + 2] = red; }
        File.WriteAllBytes(Path.Combine(Images, name), bmp);
    }

    public void Dispose()
    {
        // DLLs are pinned while their acquisition threads/callbacks exist.
        try { Directory.Delete(Folder, true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}

public sealed class DvpCompatibilityTests
{
    [DvpBuiltFact]
    public void BufferAbi_RoundTripsOneByteBools_AndRejectsUnsafeValues()
    {
        using var native = new NativeDvp();
        native.Bitmap("1.bmp", 3, 2, 255, 0, 0);
        native.Load();
        var handle = native.OpenCamera();
        Assert.Equal(140, Marshal.SizeOf<NativeDvp.BufferConfig>());
        Assert.Equal(8, Marshal.OffsetOf<NativeDvp.BufferConfig>(nameof(NativeDvp.BufferConfig.DropNew)).ToInt32());
        Assert.Equal(12, Marshal.OffsetOf<NativeDvp.BufferConfig>(nameof(NativeDvp.BufferConfig.Reserved)).ToInt32());
        var set = native.Get<NativeDvp.SetBuffer>("dvpSetBufferConfig");
        var get = native.Get<NativeDvp.GetBuffer>("dvpGetBufferConfig");
        var expected = new NativeDvp.BufferConfig { Mode = 1, QueueSize = 7, DropNew = false, Lite = true, Reserved = new uint[32] };
        Assert.Equal(1, set(handle, expected));
        Assert.Equal(1, get(handle, out var actual));
        Assert.Equal((1, 7u, false, true), (actual.Mode, actual.QueueSize, actual.DropNew, actual.Lite));
        foreach (var size in new uint[] { 0, 65, uint.MaxValue }) { expected.QueueSize = size; Assert.Equal(-5, set(handle, expected)); }
        Assert.Equal(-13, get(999, out _));
        var range = new byte[144];
        Assert.Equal(1, native.Get<NativeDvp.GetBytes>("dvpGetBufferQueueSizeDescr")(handle, range));
        Assert.Equal(new[] { 1, 1, 64, 4 }, Enumerable.Range(0, 4).Select(i => BitConverter.ToInt32(range, i * 4)).ToArray());
        Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpStart")(handle));
        expected.QueueSize = 4;
        Assert.Equal(-31, set(handle, expected));
        Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpStop")(handle));
        Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpClose")(handle));
    }

    [DvpBuiltFact]
    public void Bgr24AndRgb24_PreserveChannels_OddWidthRows_AndFrameCounters()
    {
        using var native = new NativeDvp();
        native.Bitmap("1.bmp", 3, 2, 240, 50, 10);
        native.Load();
        var handle = native.OpenCamera();
        var received = new List<(int Format, byte[] Pixels)>();
        NativeDvp.Callback callback = (_, _, _, frame, buffer) =>
        {
            var pixels = new byte[Marshal.ReadInt32(frame, 8)];
            Marshal.Copy(buffer, pixels, 0, pixels.Length);
            received.Add((Marshal.ReadInt32(frame), pixels)); return 1;
        };
        Assert.Equal(1, native.Get<NativeDvp.Register>("dvpRegisterStreamCallback")(handle, callback, 2, IntPtr.Zero));
        foreach (var format in new[] { 10, 14 })
        {
            Assert.Equal(1, native.Get<NativeDvp.SetInt>("dvpSetTargetFormat")(handle, format));
            Assert.Equal(1, native.Get<NativeDvp.SetBool>("dvpSetTriggerState")(handle, true));
            Assert.Equal(1, native.Get<NativeDvp.SetInt>("dvpSetTriggerSource")(handle, 1));
            Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpStart")(handle));
            Assert.StartsWith("FRAME 1/1", native.Send("TRIGGER"), StringComparison.Ordinal);
            var counts = new byte[168];
            Assert.Equal(1, native.Get<NativeDvp.GetBytes>("dvpGetFrameCount")(handle, counts));
            Assert.Equal(1u, BitConverter.ToUInt32(counts, 0));
            Assert.Equal(1u, BitConverter.ToUInt32(counts, 16));
            Assert.Equal(1u, BitConverter.ToUInt32(counts, 28));
            Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpStop")(handle));
        }
        Assert.Equal(new[] { 10, 14 }, received.Select(r => r.Format).ToArray());
        Assert.Equal(Enumerable.Repeat(new byte[] { 10, 50, 240 }, 6).SelectMany(x => x), received[0].Pixels);
        Assert.Equal(Enumerable.Repeat(new byte[] { 240, 50, 10 }, 6).SelectMany(x => x), received[1].Pixels);
        Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpClose")(handle));
        GC.KeepAlive(callback);
    }

    [DvpRealBuiltFact]
    public void RealMode_ForwardsVendorIdentityAndBuffers_AndReplacesOnlyProcessedPixels()
    {
        using var native = new NativeDvp();
        native.Bitmap("2.bmp", 3, 2, 255, 0, 0);
        native.Bitmap("10.bmp", 3, 2, 0, 0, 255);
        File.Copy(NativeDvp.Vendor!, Path.Combine(native.Folder, "DVPCamera64.dll.vv-original"));
        native.Load("mode=real\nsizePolicy=exact\nloop=false\n");
        var info = new byte[1216];
        Assert.Equal(1, native.Get<NativeDvp.Enum>("dvpEnum")(0, info));
        Assert.StartsWith("REAL_DSR8KC", Encoding.ASCII.GetString(info, 128, 64), StringComparison.Ordinal);
        var handle = native.OpenCamera("REAL_CAMERA");
        Assert.Equal(77u, handle);
        var config = new NativeDvp.BufferConfig { Mode = 1, QueueSize = 9, DropNew = false, Lite = true, Reserved = new uint[32] };
        Assert.Equal(1, native.Get<NativeDvp.SetBuffer>("dvpSetBufferConfig")(handle, config));
        Assert.Equal(1, native.Get<NativeDvp.GetBuffer>("dvpGetBufferConfig")(handle, out var read));
        Assert.Equal(9u, read.QueueSize);
        var processed = new List<(ulong Id, long Time, long Trigger, byte[] Pixel)>();
        var duplicate = new List<byte[]>();
        var raw = new List<byte[]>();
        NativeDvp.Callback first = (_, _, _, frame, buffer) =>
        {
            var pixel = new byte[3]; Marshal.Copy(buffer, pixel, 0, 3);
            processed.Add(((ulong)Marshal.ReadInt64(frame, 24), Marshal.ReadInt64(frame, 32), Marshal.ReadInt64(frame, 72), pixel)); return 1;
        };
        NativeDvp.Callback second = (_, _, _, _, buffer) => { var pixel = new byte[3]; Marshal.Copy(buffer, pixel, 0, 3); duplicate.Add(pixel); return 1; };
        NativeDvp.Callback beforeProcessing = (_, _, _, _, buffer) => { var pixel = new byte[3]; Marshal.Copy(buffer, pixel, 0, 3); raw.Add(pixel); return 1; };
        var failures = 0;
        NativeDvp.Event failed = (_, _, _, _, _) => { failures++; return 1; };
        var register = native.Get<NativeDvp.Register>("dvpRegisterStreamCallback");
        Assert.Equal(1, register(handle, first, 2, new IntPtr(1)));
        Assert.Equal(1, register(handle, second, 2, new IntPtr(2)));
        Assert.Equal(1, register(handle, beforeProcessing, 1, IntPtr.Zero));
        Assert.Equal(1, native.Get<NativeDvp.RegisterEvent>("dvpRegisterEventCallback")(handle, failed, 5, IntPtr.Zero));
        Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpStart")(handle));
        Assert.Empty(processed);
        var trigger = native.Get<NativeDvp.Handle>("dvpTriggerFire");
        for (var i = 0; i < 3; i++) Assert.Equal(1, trigger(handle));
        Assert.Equal(2, processed.Count);
        Assert.Equal(new byte[] { 0, 0, 255 }, processed[0].Pixel);
        Assert.Equal(new byte[] { 255, 0, 0 }, processed[1].Pixel);
        Assert.Equal(new ulong[] { 1001, 1002 }, processed.Select(p => p.Id));
        Assert.All(processed, p => Assert.Equal(123456789L, p.Time));
        Assert.Equal(new long[] { 9001, 9002 }, processed.Select(p => p.Trigger));
        Assert.Equal(processed[0].Pixel, duplicate[0]);
        Assert.Equal(processed[1].Pixel, duplicate[1]);
        Assert.Equal(3, raw.Count);
        Assert.All(raw, p => Assert.Equal(new byte[] { 0, 200, 0 }, p));
        Assert.Equal(1, failures); // Exhaustion never leaks the actual green image.
        Assert.StartsWith("ERROR real mode", native.Send("TRIGGER"), StringComparison.Ordinal);
        var counts = new byte[168];
        Assert.Equal(1, native.Get<NativeDvp.GetBytes>("dvpGetFrameCount")(handle, counts));
        Assert.Equal(3u, BitConverter.ToUInt32(counts, 0)); // Real SDK counter, not replacement count.
        Assert.Equal(1, native.Get<NativeDvp.Register>("dvpUnregisterStreamCallback")(handle, first, 2, new IntPtr(1)));
        Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpStop")(handle));
        Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpClose")(handle));
        GC.KeepAlive(first); GC.KeepAlive(second); GC.KeepAlive(beforeProcessing); GC.KeepAlive(failed);
    }

    [DvpBuiltFact]
    public async Task FullFifo_AnswersEachConcurrentCommand_AndReportsOneDroppedFrame()
    {
        using var native = new NativeDvp();
        native.Bitmap("1.bmp", 3, 2, 255, 0, 0);
        native.Bitmap("2.bmp", 3, 2, 0, 0, 255);
        native.Load();
        var handle = native.OpenCamera();
        var config = new NativeDvp.BufferConfig { Mode = 1, QueueSize = 1, DropNew = true, Lite = true, Reserved = new uint[32] };
        Assert.Equal(1, native.Get<NativeDvp.SetBuffer>("dvpSetBufferConfig")(handle, config));
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var callbacks = 0;
        NativeDvp.Callback callback = (_, _, _, _, _) =>
        {
            if (Interlocked.Increment(ref callbacks) == 1) { entered.Set(); release.Wait(TimeSpan.FromSeconds(5)); }
            return 1;
        };
        Assert.Equal(1, native.Get<NativeDvp.Register>("dvpRegisterStreamCallback")(handle, callback, 2, IntPtr.Zero));
        Assert.Equal(1, native.Get<NativeDvp.SetBool>("dvpSetTriggerState")(handle, true));
        Assert.Equal(1, native.Get<NativeDvp.SetInt>("dvpSetTriggerSource")(handle, 1));
        Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpStart")(handle));
        var first = Task.Run(() => native.Send("TRIGGER"));
        Assert.True(entered.Wait(TimeSpan.FromSeconds(3)));
        var second = Task.Run(() => native.Send("TRIGGER"));
        try
        {
            Assert.True(SpinWait.SpinUntil(() => native.Send("STATUS").Contains("queued=1", StringComparison.Ordinal), TimeSpan.FromSeconds(3)));
            Assert.Equal("NOFRAME buffer full", native.Send("TRIGGER"));
        }
        finally { release.Set(); }
        Assert.Equal("FRAME 1/2 1.bmp", await first.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal("FRAME 2/2 2.bmp", await second.WaitAsync(TimeSpan.FromSeconds(3)));
        var counts = new byte[168];
        Assert.Equal(1, native.Get<NativeDvp.GetBytes>("dvpGetFrameCount")(handle, counts));
        Assert.Equal(3u, BitConverter.ToUInt32(counts, 0));
        Assert.Equal(1u, BitConverter.ToUInt32(counts, 4));
        Assert.Equal(2u, BitConverter.ToUInt32(counts, 16));
        Assert.Equal(2u, BitConverter.ToUInt32(counts, 28));
        Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpStop")(handle));
        Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpClose")(handle));
        GC.KeepAlive(callback);
    }

    [DvpBuiltFact]
    public void InvalidNativeMode_AndHugeImageIndex_AreRejected()
    {
        using var invalid = new NativeDvp();
        invalid.Bitmap("1.bmp", 3, 2, 255, 0, 0);
        invalid.Load("mode=rela\n");
        Assert.Equal(0, invalid.Get<NativeDvp.Open>("dvpOpenByName")("TEST", 1, out _));
        using var native = new NativeDvp();
        native.Bitmap("1.bmp", 3, 2, 255, 0, 0);
        native.Load();
        var handle = native.OpenCamera();
        Assert.Equal(1, native.Get<NativeDvp.SetBool>("dvpSetTriggerState")(handle, true));
        Assert.Equal(1, native.Get<NativeDvp.SetInt>("dvpSetTriggerSource")(handle, 1));
        Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpStart")(handle));
        Assert.Equal("NOFRAME no image", native.Send("TRIGGER 99999999999999999999999999999"));
        Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpClose")(handle));
    }

    [DvpBuiltFact]
    public async Task StopDuringTriggerDelay_CancelsTheFrameBeforeReturning()
    {
        using var native = new NativeDvp();
        native.Bitmap("1.bmp", 3, 2, 255, 0, 0);
        native.Load();
        var handle = native.OpenCamera();
        var frames = 0;
        NativeDvp.Callback callback = (_, _, _, _, _) => { Interlocked.Increment(ref frames); return 1; };
        Assert.Equal(1, native.Get<NativeDvp.Register>("dvpRegisterStreamCallback")(handle, callback, 2, IntPtr.Zero));
        Assert.Equal(1, native.Get<NativeDvp.SetBool>("dvpSetTriggerState")(handle, true));
        Assert.Equal(1, native.Get<NativeDvp.SetInt>("dvpSetTriggerSource")(handle, 1));
        Assert.Equal(1, native.Get<NativeDvp.SetDouble>("dvpSetTriggerDelay")(handle, 1000000));
        Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpStart")(handle));
        var trigger = Task.Run(() => native.Send("TRIGGER"));
        try { Assert.True(SpinWait.SpinUntil(() => native.Send("STATUS").Contains("next=2", StringComparison.Ordinal), TimeSpan.FromSeconds(3))); }
        finally { Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpStop")(handle)); }
        Assert.Equal("NOFRAME acquisition changed", await trigger.WaitAsync(TimeSpan.FromSeconds(3)));
        Assert.Equal(0, frames);
        Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpClose")(handle));
        GC.KeepAlive(callback);
    }

    [DvpRealBuiltFact]
    public void RealMode_FitPadsOddWidthRows_AndRejectsOversizeOrInvalidBuffers()
    {
        using var native = new NativeDvp();
        native.Bitmap("1.bmp", 2, 1, 255, 0, 0);
        var originalPath = Path.Combine(native.Folder, "DVPCamera64.dll.vv-original");
        File.Copy(NativeDvp.Vendor!, originalPath);
        native.Load("mode=real\nsizePolicy=fit\n");
        var vendor = NativeLibrary.Load(originalPath);
        var layout = Marshal.GetDelegateForFunctionPointer<NativeDvp.FrameLayout>(NativeLibrary.GetExport(vendor, "StubFrameLayout"));
        var handle = native.OpenCamera("REAL_CAMERA");
        var frames = new List<byte[]>();
        NativeDvp.Callback callback = (_, _, _, frame, buffer) =>
        {
            var bytes = new byte[Marshal.ReadInt32(frame, 8)]; Marshal.Copy(buffer, bytes, 0, bytes.Length); frames.Add(bytes); return 1;
        };
        Assert.Equal(1, native.Get<NativeDvp.Register>("dvpRegisterStreamCallback")(handle, callback, 2, IntPtr.Zero));
        Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpStart")(handle));
        var trigger = native.Get<NativeDvp.Handle>("dvpTriggerFire");
        Assert.Equal(1, layout(int.MaxValue, int.MaxValue, uint.MaxValue, 10, 0));
        Assert.Equal(1, trigger(handle));
        Assert.Equal(1, layout(3, 2, 1, 10, 0));
        Assert.Equal(1, trigger(handle));
        Assert.Equal(1, layout(3, 2, 18, 10, 4));
        Assert.Equal(1, trigger(handle));
        Assert.Empty(frames);
        Assert.Equal(1, layout(3, 2, 18, 10, 0));
        Assert.Equal(1, trigger(handle));
        Assert.Single(frames);
        Assert.Equal(new byte[] { 0, 0, 255, 0, 0, 255, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, frames[0]);
        Assert.Equal(1, native.Get<NativeDvp.Handle>("dvpClose")(handle));
        GC.KeepAlive(callback);
    }

    [DvpRealBuiltFact]
    public void RealMode_SizeMismatch_OrMissingVendor_NeverFallsBackToVirtualFrames()
    {
        using var mismatch = new NativeDvp();
        mismatch.Bitmap("1.bmp", 4, 2, 255, 0, 0);
        File.Copy(NativeDvp.Vendor!, Path.Combine(mismatch.Folder, "DVPCamera64.dll.vv-original"));
        mismatch.Load("mode=real\n"); // Exact-size is the native real-mode default.
        var handle = mismatch.OpenCamera("REAL_CAMERA");
        var received = 0;
        NativeDvp.Callback callback = (_, _, _, _, _) => { received++; return 1; };
        Assert.Equal(1, mismatch.Get<NativeDvp.Register>("dvpRegisterStreamCallback")(handle, callback, 2, IntPtr.Zero));
        Assert.Equal(1, mismatch.Get<NativeDvp.Handle>("dvpStart")(handle));
        Assert.Equal(1, mismatch.Get<NativeDvp.Handle>("dvpTriggerFire")(handle));
        Assert.Equal(0, received);
        Assert.Equal(1, mismatch.Get<NativeDvp.Handle>("dvpClose")(handle));
        using var missing = new NativeDvp();
        missing.Bitmap("1.bmp", 3, 2, 255, 0, 0);
        missing.Load("mode=real\n");
        Assert.Equal(0, missing.Get<NativeDvp.Open>("dvpOpenByName")("REAL_CAMERA", 1, out _));
        GC.KeepAlive(callback);
    }
}
