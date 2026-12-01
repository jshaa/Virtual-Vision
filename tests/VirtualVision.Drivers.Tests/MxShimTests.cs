using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using VirtualVision.Abstractions;
using VirtualVision.Drivers;
using VirtualVision.Engine;
using Xunit;

namespace VirtualVision.Drivers.Tests;

/// <summary>Runs where tools/mxshim/build.ps1 has built the MX Component replacement. Skipped elsewhere.</summary>
public sealed class MxShimFactAttribute : FactAttribute
{
    public MxShimFactAttribute()
    {
        if (!OperatingSystem.IsWindows() || MxShim.DllPath is null)
        {
            Skip = "Build the MX Component replacement with tools/mxshim/build.ps1 to run this.";
        }
    }
}

/// <summary>Runs only where MX Component itself is installed, to compare our interfaces with the product's.</summary>
public sealed class MxProductFactAttribute : FactAttribute
{
    public MxProductFactAttribute()
    {
        if (!OperatingSystem.IsWindows() || MxShim.DllPath is null)
        {
            Skip = "Build the MX Component replacement with tools/mxshim/build.ps1 to run this.";
        }
        else if (!Directory.Exists(MxShim.ProductFolder))
        {
            Skip = "MX Component is not installed on this PC.";
        }
    }
}

/// <summary>Loads the shim straight from its DLL, the way COM does once the class is registered.</summary>
internal static class MxShim
{
    public const string ProductFolder = @"C:\Program Files (x86)\MELSOFT\ACT\Control";

    public static readonly Guid ActUtlType = new("63885648-1785-41A4-82D5-C578D29E4DA8");
    public static readonly Guid ActUtlType64 = new("F0B1A112-BFCB-4DA3-9535-C296D69A17E0");
    public static readonly Guid ActProgType64 = new("A6EBE2CA-37B5-47C8-937B-D04425AFF7DC");

    private static IntPtr _module;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetClassObject(ref Guid clsid, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IClassFactory factory);

    public static string? DllPath { get; } = Find();

    private static string? Find()
    {
        var arch = Environment.Is64BitProcess ? "x64" : "x86";
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "artifacts", "mxshim", arch, "VirtualVision.MxShim.dll");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static object Create(Guid clsid, Guid iid)
    {
        if (_module == IntPtr.Zero)
        {
            _module = NativeLibrary.Load(DllPath!);
        }

        var entry = Marshal.GetDelegateForFunctionPointer<GetClassObject>(NativeLibrary.GetExport(_module, "DllGetClassObject"));
        var factoryId = typeof(IClassFactory).GUID;
        Marshal.ThrowExceptionForHR(entry(ref clsid, ref factoryId, out var factory));
        factory.CreateInstance(null, ref iid, out var instance);
        return instance;
    }

    [ComImport]
    [Guid("00000001-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IClassFactory
    {
        void CreateInstance([MarshalAs(UnmanagedType.IUnknown)] object? outer, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object instance);

        void LockServer(bool locked);
    }
}

/// <summary>The product's 64-bit interface, slot for slot, so these calls exercise the vtable a real program uses.</summary>
[ComImport]
[Guid("174DD3F4-961E-4833-A4D2-6BFFE5DDFC6C")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IActUtlType64
{
    [PreserveSig] int GetStation(out int value);
    [PreserveSig] int SetStation(int value);
    [PreserveSig] int GetPassword([MarshalAs(UnmanagedType.BStr)] out string value);
    [PreserveSig] int SetPassword([MarshalAs(UnmanagedType.BStr)] string value);
    [PreserveSig] int Open(out int code);
    [PreserveSig] int Close(out int code);
    [PreserveSig] int ReadDeviceBlock2([MarshalAs(UnmanagedType.BStr)] string device, int size, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] short[] data, out int code);
    [PreserveSig] int WriteDeviceBlock2([MarshalAs(UnmanagedType.BStr)] string device, int size, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] short[] data, out int code);
    [PreserveSig] int ReadDeviceRandom2([MarshalAs(UnmanagedType.BStr)] string list, int size, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] short[] data, out int code);
    [PreserveSig] int WriteDeviceRandom2([MarshalAs(UnmanagedType.BStr)] string list, int size, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] short[] data, out int code);
    [PreserveSig] int CheckControl(out int code);
    [PreserveSig] int GetCpuType([MarshalAs(UnmanagedType.BStr)] out string name, out int cpuCode, out int code);
    [PreserveSig] int SetCpuStatus(int operation, out int code);
    [PreserveSig] int ReadDeviceBlock([MarshalAs(UnmanagedType.BStr)] string device, int size, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] data, out int code);
    [PreserveSig] int WriteDeviceBlock([MarshalAs(UnmanagedType.BStr)] string device, int size, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] data, out int code);
    [PreserveSig] int ReadDeviceRandom([MarshalAs(UnmanagedType.BStr)] string list, int size, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] data, out int code);
    [PreserveSig] int WriteDeviceRandom([MarshalAs(UnmanagedType.BStr)] string list, int size, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] data, out int code);
    [PreserveSig] int ReadBuffer(int startIo, int address, int size, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] short[] data, out int code);
    [PreserveSig] int WriteBuffer(int startIo, int address, int size, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] short[] data, out int code);
    [PreserveSig] int GetClockData(out short year, out short month, out short day, out short dayOfWeek, out short hour, out short minute, out short second, out int code);
    [PreserveSig] int SetClockData(short year, short month, short day, short dayOfWeek, short hour, short minute, short second, out int code);
    [PreserveSig] int SetDevice([MarshalAs(UnmanagedType.BStr)] string device, int value, out int code);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.BStr)] string device, out int value, out int code);
    [PreserveSig] int GetDevice2([MarshalAs(UnmanagedType.BStr)] string device, out short value, out int code);
    [PreserveSig] int SetDevice2([MarshalAs(UnmanagedType.BStr)] string device, short value, out int code);
}

/// <summary>The OnDeviceStatus event interface of ActUtlType.</summary>
[ComImport]
[Guid("0D40C842-E0AE-40FE-BB36-894B27D170BF")]
[InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
public interface IActUtlTypeEvents
{
    [DispId(1)]
    void OnDeviceStatus([MarshalAs(UnmanagedType.BStr)] string device, int value, int returnCode);
}

/// <summary>Collects events.</summary>
[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
public sealed class StatusSink : IActUtlTypeEvents
{
    public List<(string Device, int Value, int Code)> Received { get; } = [];

    public void OnDeviceStatus(string device, int value, int returnCode)
    {
        lock (Received)
        {
            Received.Add((device, value, returnCode));
        }
    }
}

public sealed class MxShimTests : IDisposable
{
    private const int NotOpen = unchecked((int)0xF0000004);
    private const int AlreadyOpen = unchecked((int)0xF0000003);
    private const int StationNotConfigured = unchecked((int)0xF0000002);
    private const int NotSupported = unchecked((int)0xF0000007);
    private const int DeviceName = 0x01802001;
    private const int Connection = 0x01808008;

    private readonly string _config = Path.Combine(Path.GetTempPath(), $"mxshim-{Guid.NewGuid():N}.ini");

    public MxShimTests()
    {
        Environment.SetEnvironmentVariable("VIRTUALVISION_MXSHIM_CONFIG", _config);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("VIRTUALVISION_MXSHIM_CONFIG", null);
        File.Delete(_config);
    }

    private static MelsecOptions Tags() => new()
    {
        ResponseDelayMs = 0,
        Tags =
        [
            new MelsecTagOptions { Name = "Run", Address = "M100", Type = "bool" },
            new MelsecTagOptions { Name = "Speed", Address = "D100", Type = "int16", Initial = -5 },
            new MelsecTagOptions { Name = "Count", Address = "D200", Type = "int32", Initial = 70000 },
            new MelsecTagOptions { Name = "Timer", Address = "TN3", Type = "int16", Initial = 42 },
        ],
    };

    private async Task<(SimulationEngine Engine, DeviceHost Host, VirtualMelsecPlc Plc, McProtocolFace Face)> Start()
    {
        var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var plc = new VirtualMelsecPlc("plc", Tags());
        var face = new McProtocolFace(plc, new McFaceOptions { Port = 0 });
        host.Add(plc, [face]);
        host.StartDevices();
        Assert.Empty(await host.StartFacesAsync());
        engine.Start(ClockMode.RealTime);
        File.WriteAllText(_config, $"[default]\nendpoint=127.0.0.1:{face.BoundPort}\ntimeout_ms=3000\n");
        return (engine, host, plc, face);
    }

    private static async Task Stop(SimulationEngine engine, DeviceHost host)
    {
        await host.DisposeAsync();
        await engine.StopAsync();
        engine.Dispose();
    }

    private static IActUtlType64 NewUtl() => (IActUtlType64)MxShim.Create(MxShim.ActUtlType64, typeof(IActUtlType64).GUID);

    [MxShimFact]
    public void BeforeOpen_EveryCallAnswersNotOpen_LikeTheProduct()
    {
        var mx = NewUtl();
        Assert.Equal(0, mx.GetDevice("D0", out _, out var code));
        Assert.Equal(NotOpen, code);
        mx.Close(out code);
        Assert.Equal(NotOpen, code);
        mx.GetDevice("QQ0", out _, out code);
        Assert.Equal(NotOpen, code);
    }

    /// <summary>"D100.3" names bit 3 of D100 (bit 0 to F, hexadecimal), as programs whose PLC handshake lives in data registers use it.</summary>
    [MxShimFact]
    public async Task BitsOfWordDevices_ReadAndWriteOneBit_AndLeaveTheOthers()
    {
        var (engine, host, plc, _) = await Start();
        try
        {
            var mx = NewUtl();
            mx.Open(out var code);
            Assert.Equal(0, code);
            mx.SetDevice("D300", 0b1000_0000_0000_0001, out code);
            Assert.Equal(0, code);

            mx.SetDevice("D300.3", 1, out code);
            Assert.Equal(0, code);
            mx.SetDevice("D300.0", 0, out code);
            Assert.Equal(0, code);
            mx.GetDevice("D300", out var word, out code);
            Assert.Equal((0, 0b1000_0000_0000_1000), (code, word));
            mx.GetDevice("D300.F", out var bitF, out code);
            Assert.Equal((0, 1), (code, bitF));
            mx.GetDevice("d300.e", out var bitE, out code);
            Assert.Equal((0, 0), (code, bitE));

            // A bit device has no bits inside, and a bit number is one hexadecimal digit.
            mx.GetDevice("M100.1", out _, out code);
            Assert.Equal(DeviceName, code);
            mx.GetDevice("D300.10", out _, out code);
            Assert.Equal(DeviceName, code);

            // Lists take whole devices only.
            mx.ReadDeviceRandom("D300.3", 1, new int[1], out code);
            Assert.Equal(NotSupported, code);
            mx.Close(out _);
        }
        finally
        {
            await Stop(engine, host);
        }
    }

    [Fact]
    public void BitOfWordTag_ReadsAndWritesOneBitOfTheWord()
    {
        using var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var plc = new VirtualMelsecPlc("plc", new MelsecOptions { Tags = [new MelsecTagOptions { Name = "Ready", Address = "D13201.8", Type = "bool" }] });
        host.Add(plc);
        host.StartDevices();
        plc.Memory.Words("D")[13201] = 0x0001;

        plc.WriteTag("Ready", 1);

        Assert.Equal(0x0101, plc.Memory.Words("D")[13201]);
        Assert.Equal(1, plc.ReadTag("Ready"));
        plc.Memory.Words("D")[13201] = 0x0001;
        Assert.Equal(0, plc.ReadTag("Ready"));
        Assert.Throws<ArgumentException>(() => new VirtualMelsecPlc("p", new MelsecOptions { Tags = [new MelsecTagOptions { Name = "T", Address = "M10.1", Type = "bool" }] }));
        Assert.Throws<ArgumentException>(() => new VirtualMelsecPlc("p", new MelsecOptions { Tags = [new MelsecTagOptions { Name = "T", Address = "D10.G", Type = "bool" }] }));
    }

    [MxShimFact]
    public async Task SingleDevices_ReadAndWrite_TheVirtualPlc()
    {
        var (engine, host, plc, _) = await Start();
        try
        {
            var mx = NewUtl();
            mx.Open(out var code);
            Assert.Equal(0, code);

            // LONG functions leave the upper word zero, SHORT functions keep the sign (manual 11.1).
            mx.GetDevice("D100", out var value, out code);
            Assert.Equal((0, 65531), (code, value));
            mx.GetDevice2("D100", out var shortValue, out code);
            Assert.Equal((0, (short)-5), (code, shortValue));

            mx.SetDevice("D100", 321, out code);
            Assert.Equal(0, code);
            Assert.Equal(321, await engine.InvokeAsync(() => plc.ReadTag("Speed")));

            mx.SetDevice("m100", 1, out code);
            Assert.Equal(0, code);
            Assert.Equal(1, await engine.InvokeAsync(() => plc.ReadTag("Run")));

            mx.GetDevice("TN3", out value, out code);
            Assert.Equal((0, 42), (code, value));

            await engine.InvokeAsync(() =>
            {
                plc.SetInput(0x1A, true);
                return true;
            });
            mx.GetDevice("X1A", out value, out code);
            Assert.Equal((0, 1), (code, value));

            mx.Open(out code);
            Assert.Equal(AlreadyOpen, code);
            mx.CheckControl(out code);
            Assert.Equal(0, code);
            mx.Close(out code);
            Assert.Equal(0, code);
        }
        finally
        {
            await Stop(engine, host);
        }
    }

    [MxShimFact]
    public async Task BlocksAndDigits_FollowTheManualLayout()
    {
        var (engine, host, _, _) = await Start();
        try
        {
            var mx = NewUtl();
            mx.Open(out var code);

            // D200 holds 70000 as two words: low 0x1170, high 1.
            var words = new int[2];
            mx.ReadDeviceBlock("D200", 2, words, out code);
            Assert.Equal(0, code);
            Assert.Equal([0x1170, 1], words);

            // A bit device in a block is 16 points per element, lowest device number in the lowest bit.
            mx.WriteDeviceBlock("M16", 2, [0x8001, 0x0003], out code);
            Assert.Equal(0, code);
            mx.GetDevice("M16", out var bit, out code);
            Assert.Equal(1, bit);
            mx.GetDevice("M31", out bit, out code);
            Assert.Equal(1, bit);
            mx.GetDevice("K8M16", out var dword, out code);
            Assert.Equal(0x00038001, dword);

            // K2 writes eight bits and leaves the ninth alone.
            mx.SetDevice("M40", 1, out code);
            mx.SetDevice("M48", 1, out code);
            mx.SetDevice("K2M40", 0xA5, out code);
            Assert.Equal(0, code);
            mx.GetDevice("K4M40", out var digits, out code);
            Assert.Equal(0x1A5, digits);

            var shorts = new short[] { -1, 2 };
            mx.WriteDeviceBlock2("D500", 2, shorts, out code);
            var back = new short[2];
            mx.ReadDeviceBlock2("D500", 2, back, out code);
            Assert.Equal(shorts, back);
            mx.Close(out _);
        }
        finally
        {
            await Stop(engine, host);
        }
    }

    [MxShimFact]
    public async Task RandomLists_UseLineFeeds_AndKeepTheirOrder()
    {
        var (engine, host, _, _) = await Start();
        try
        {
            var mx = NewUtl();
            mx.Open(out var code);
            mx.WriteDeviceRandom("D10\nM5\nK4M64\nW1F", 4, [7, 1, 0xBEEF, 9], out code);
            Assert.Equal(0, code);

            var values = new int[5];
            mx.ReadDeviceRandom("W1F\nK4M64\nM5\nD10\nM6\n", 5, values, out code);
            Assert.Equal(0, code);
            Assert.Equal([9, 0xBEEF, 1, 7, 0], values);

            mx.ReadDeviceRandom("D10\nD11", 3, values, out code);
            Assert.Equal(0x01802005, code);
            mx.Close(out _);
        }
        finally
        {
            await Stop(engine, host);
        }
    }

    [MxShimFact]
    public async Task UnknownAndUnsupportedDevices_AreTold_Apart()
    {
        var (engine, host, _, _) = await Start();
        try
        {
            var mx = NewUtl();
            mx.Open(out var code);
            mx.GetDevice("QQ1", out _, out code);
            Assert.Equal(DeviceName, code);
            mx.GetDevice("U20\\G100", out _, out code);
            Assert.Equal(NotSupported, code);
            mx.GetDevice("LTN0", out _, out code);
            Assert.Equal(NotSupported, code);
            mx.ReadBuffer(0x20, 100, 1, new short[1], out code);
            Assert.Equal(NotSupported, code);
            mx.Close(out _);
        }
        finally
        {
            await Stop(engine, host);
        }
    }

    [MxShimFact]
    public async Task Stations_AreRoutedByTheIniFile()
    {
        var (engine, host, _, face) = await Start();
        try
        {
            File.WriteAllText(_config, $"[station]\n3=127.0.0.1:{face.BoundPort}\n");
            var mx = NewUtl();
            mx.SetStation(1);
            mx.Open(out var code);
            Assert.Equal(StationNotConfigured, code);

            mx.SetStation(3);
            mx.Open(out code);
            Assert.Equal(0, code);
            mx.Close(out _);

            // ActProgType is addressed by host, as configured in the program.
            var prog = (IDispatch64)MxShim.Create(MxShim.ActProgType64, typeof(IDispatch64).GUID);
            Assert.NotNull(prog);
        }
        finally
        {
            await Stop(engine, host);
        }
    }

    [MxShimFact]
    public void NoVirtualPlc_IsAConnectionError()
    {
        var unused = new TcpListener(IPAddress.Loopback, 0);
        unused.Start();
        var port = ((IPEndPoint)unused.LocalEndpoint).Port;
        unused.Stop();
        File.WriteAllText(_config, $"[default]\nendpoint=127.0.0.1:{port}\n");

        var mx = NewUtl();
        mx.Open(out var code);
        Assert.Equal(Connection, code);
    }

    [MxShimFact]
    public async Task LateBinding_ThroughIDispatch_Works_LikeVbaAndScripts()
    {
        var (engine, host, _, _) = await Start();
        try
        {
            dynamic mx = MxShim.Create(MxShim.ActUtlType, new Guid("00020400-0000-0000-C000-000000000046"));
            mx.ActLogicalStationNumber = 0;
            Assert.Equal(0, (int)mx.Open());
            Assert.Equal(0, (int)mx.SetDevice("D20", 1234));
            int value = 0;
            Assert.Equal(0, (int)mx.GetDevice("D20", out value));
            Assert.Equal(1234, value);
            Assert.Equal(0, (int)mx.Close());
        }
        finally
        {
            await Stop(engine, host);
        }
    }

    [MxShimFact]
    public async Task EntryDeviceStatus_RaisesOnDeviceStatus_WhenTheConditionBecomesTrue()
    {
        var (engine, host, plc, _) = await Start();
        try
        {
            var mx = MxShim.Create(MxShim.ActUtlType, new Guid("00020400-0000-0000-C000-000000000046"));
            var container = (IConnectionPointContainer)mx;
            var eventsId = typeof(IActUtlTypeEvents).GUID;
            container.FindConnectionPoint(ref eventsId, out var point);
            var sink = new StatusSink();
            Assert.NotNull(point);
            point.Advise(sink, out var cookie);

            dynamic control = mx;
            Assert.Equal(0, (int)control.Open());
            int[] expected = [1];
            Assert.Equal(0, (int)control.EntryDeviceStatus("M100", 1, 1, ref expected[0]));
            await Task.Delay(1500);
            Assert.Empty(sink.Received);

            await engine.InvokeAsync(() =>
            {
                plc.WriteTag("Run", 1);
                return true;
            });
            for (var i = 0; i < 40 && sink.Received.Count == 0; i++)
            {
                await Task.Delay(100);
            }

            Assert.Equal([("M100", 1, 0)], sink.Received);
            Assert.Equal(0, (int)control.FreeDeviceStatus());
            point.Unadvise(cookie);
            Assert.Equal(0, (int)control.Close());
        }
        finally
        {
            await Stop(engine, host);
        }
    }

    /// <summary>
    /// The vtable is the contract: a program compiled against MX Component calls slots by number. Every slot, ID, name and
    /// parameter type must match the installed product's type library.
    /// </summary>
    [MxProductFact]
    public void TypeLibrary_MatchesTheProduct_SlotForSlot()
    {
        var ours = Load(MxShim.DllPath!);
        var pairs = new (string File, string Interface)[]
        {
            ("ActUtlType.tlb", "IActUtlType"),
            ("ActProgType.tlb", "IActProgType"),
            ("ActUtlType64.exe", "IActUtlType64"),
            ("ActProgType64.exe", "IActProgType64"),
        };
        foreach (var (file, name) in pairs)
        {
            var product = Load(Path.Combine(MxShim.ProductFolder, file));
            Assert.Equal(Describe(product, name), Describe(ours, name));
        }
    }

    [DllImport("oleaut32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void LoadTypeLibEx(string file, int kind, out ITypeLib library);

    private static ITypeLib Load(string file)
    {
        LoadTypeLibEx(file, 2, out var library);
        return library;
    }

    private static List<string> Describe(ITypeLib library, string name)
    {
        var lines = new List<string>();
        for (var i = 0; i < library.GetTypeInfoCount(); i++)
        {
            library.GetTypeInfo(i, out var info);
            info.GetDocumentation(-1, out var typeName, out _, out _, out _);
            if (typeName != name)
            {
                continue;
            }

            info.GetTypeAttr(out var attrPointer);
            var attr = Marshal.PtrToStructure<System.Runtime.InteropServices.ComTypes.TYPEATTR>(attrPointer);
            lines.Add($"{attr.guid} {attr.typekind}");
            for (var f = 0; f < attr.cFuncs; f++)
            {
                info.GetFuncDesc(f, out var funcPointer);
                var func = Marshal.PtrToStructure<FUNCDESC>(funcPointer);
                var names = new string[func.cParams + 1];
                info.GetNames(func.memid, names, names.Length, out _);
                var parameters = Enumerable.Range(0, func.cParams)
                    .Select(p => Marshal.PtrToStructure<ELEMDESC>(func.lprgelemdescParam + (p * Marshal.SizeOf<ELEMDESC>())))
                    .Select(e => $"{TypeName(e.tdesc)}/{(int)e.desc.paramdesc.wParamFlags & 0x3}");
                lines.Add($"{f} {func.memid:X} {func.invkind} {names[0]}({string.Join(",", parameters)}) {TypeName(func.elemdescFunc.tdesc)}");
                info.ReleaseFuncDesc(funcPointer);
            }

            info.ReleaseTypeAttr(attrPointer);
        }

        Assert.NotEmpty(lines);
        return lines;
    }

    private static string TypeName(TYPEDESC description) => (VarEnum)description.vt == VarEnum.VT_PTR
        ? TypeName(Marshal.PtrToStructure<TYPEDESC>(description.lpValue)) + "*"
        : ((VarEnum)description.vt).ToString();
}

/// <summary>IUnknown placeholder used to check that ActProgType64 can be created.</summary>
[ComImport]
[Guid("E59ADB99-62FA-4DA7-BC3B-BE7702395BD4")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IDispatch64
{
}
