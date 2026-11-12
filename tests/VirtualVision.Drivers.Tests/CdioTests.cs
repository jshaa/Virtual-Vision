using System.Runtime.InteropServices;
using System.Text;
using VirtualVision.Abstractions;
using VirtualVision.Drivers;
using VirtualVision.Engine;
using Xunit;

namespace VirtualVision.Drivers.Tests;

/// <summary>Skipped until tools/cdio/build.ps1 has built the native DLL.</summary>
public sealed class CdioBuiltFactAttribute : FactAttribute
{
    public CdioBuiltFactAttribute()
    {
        if (CdioTests.NativeDll is null)
        {
            Skip = "Build the native cdio.dll first: tools/cdio/build.ps1";
        }
    }
}

/// <summary>The cdio face of a virtual IO bank, and VirtualVision's cdio.dll calling it the way a program does.</summary>
public sealed class CdioTests
{
    public static string? NativeDll
    {
        get
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
            {
                var dll = Path.Combine(directory.FullName, "artifacts", "cdio", Environment.Is64BitProcess ? "x64" : "x86", "cdio.dll");
                if (File.Exists(dll))
                {
                    return dll;
                }
            }

            return null;
        }
    }

    private static (SimulationEngine Engine, VirtualIoDevice Device) Bank()
    {
        var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var device = new VirtualIoDevice("dio", new IoOptions { Inputs = 16, Outputs = 12 });
        host.Add(device);
        host.StartDevices();
        return (engine, device);
    }

    [Fact]
    public void Answers_FollowTheApi_BitsPortsAndErrorCodes()
    {
        var (engine, device) = Bank();
        using (engine)
        {
            device.SetInput(3, true);
            device.SetInput(9, true);

            Assert.Equal("OK 2 2", CdioFace.Answer(device, "DIO000", "HELLO dio000"));
            Assert.Equal("NG 10000", CdioFace.Answer(device, "DIO000", "HELLO DIO001"));
            Assert.Equal("OK 2 2", CdioFace.Answer(device, "*", "HELLO anything"));
            Assert.Equal("OK 1", CdioFace.Answer(device, "DIO000", "INB 3"));
            Assert.Equal("OK 0", CdioFace.Answer(device, "DIO000", "INB 4"));
            Assert.Equal("OK 8", CdioFace.Answer(device, "DIO000", "INP 0"));
            Assert.Equal("OK 2", CdioFace.Answer(device, "DIO000", "INP 1"));
            Assert.Equal("NG 20102", CdioFace.Answer(device, "DIO000", "INB 16"));
            Assert.Equal("NG 20100", CdioFace.Answer(device, "DIO000", "INP 2"));

            Assert.Equal("OK", CdioFace.Answer(device, "DIO000", "OUTB 5 1"));
            Assert.True(device.ReadOutput(5));
            Assert.Equal("OK 32", CdioFace.Answer(device, "DIO000", "ECHOP 0"));
            Assert.Equal("NG 20104", CdioFace.Answer(device, "DIO000", "OUTB 5 2"));
            Assert.Equal("NG 20102", CdioFace.Answer(device, "DIO000", "OUTB 12 1"));
            Assert.Equal("OK", CdioFace.Answer(device, "DIO000", "OUTP 1 15"));
            Assert.True(device.ReadOutput(11));
            Assert.Equal("OK 1", CdioFace.Answer(device, "DIO000", "ECHOB 8"));
            Assert.Equal("OK", CdioFace.Answer(device, "DIO000", "RESET"));
            Assert.False(device.ReadOutput(5));
            Assert.Equal("NG 20001", CdioFace.Answer(device, "DIO000", "DIOX 1"));
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Ansi)]
    private delegate int DioInit(string deviceName, ref short id);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int DioExit(short id);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int DioInpBit(short id, short bit, out byte data);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int DioOutBit(short id, short bit, byte data);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int DioGetMaxPorts(short id, out short inPorts, out short outPorts);

    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Ansi)]
    private delegate int DioGetErrorString(int code, StringBuilder text);

    private static T Function<T>(IntPtr library, string name) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(library, name));

    [CdioBuiltFact]
    public async Task TheNativeDll_ReadsInputsAndWritesOutputs_OfTheVirtualBank()
    {
        var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var device = new VirtualIoDevice("dio", new IoOptions());
        var face = new CdioFace(device, new CdioFaceOptions { Port = 0 });
        host.Add(device, [face]);
        host.StartDevices();
        Assert.Empty(await host.StartFacesAsync());
        engine.Start(ClockMode.RealTime);
        var events = new List<string>();
        engine.EventPublished += e =>
        {
            lock (events)
            {
                events.Add(e.Kind);
            }
        };

        var library = NativeLibrary.Load(NativeDll!);
        var previous = Environment.GetEnvironmentVariable("VV_CDIO_ENDPOINT");
        Environment.SetEnvironmentVariable("VV_CDIO_ENDPOINT", $"127.0.0.1:{face.BoundPort}");
        try
        {
            var init = Function<DioInit>(library, "DioInit");
            var inp = Function<DioInpBit>(library, "DioInpBit");
            var outp = Function<DioOutBit>(library, "DioOutBit");
            var ports = Function<DioGetMaxPorts>(library, "DioGetMaxPorts");
            var exit = Function<DioExit>(library, "DioExit");
            var describe = Function<DioGetErrorString>(library, "DioGetErrorString");

            short id = -1;
            Assert.Equal(0, init("DIO000", ref id));
            Assert.Equal(0, ports(id, out var inPorts, out var outPorts));
            Assert.Equal((2, 2), (inPorts, outPorts));

            await engine.InvokeAsync(() => { device.SetInput(2, true); return 0; });
            Assert.Equal(0, inp(id, 2, out var level));
            Assert.Equal(1, level);
            Assert.Equal(0, inp(id, 3, out level));
            Assert.Equal(0, level);

            Assert.Equal(0, outp(id, 7, 1));
            Assert.True(await engine.InvokeAsync(() => device.ReadOutput(7)));

            Assert.Equal(20102, inp(id, 40, out _));
            Assert.Equal(20104, outp(id, 1, 5));
            Assert.Equal(10001, inp(99, 0, out _));
            short other = -1;
            Assert.Equal(10000, init("DIO001", ref other));
            var text = new StringBuilder(256);
            Assert.Equal(0, describe(10002, text));
            Assert.Contains("VirtualVision", text.ToString(), StringComparison.Ordinal);
            Assert.Equal(0, exit(id));
            Assert.Equal(10001, exit(id));

            Environment.SetEnvironmentVariable("VV_CDIO_ENDPOINT", "127.0.0.1:1");
            Assert.Equal(10002, init("DIO000", ref other));
        }
        finally
        {
            Environment.SetEnvironmentVariable("VV_CDIO_ENDPOINT", previous);
            NativeLibrary.Free(library);
            await host.DisposeAsync();
            await engine.StopAsync();
            engine.Dispose();
        }

        lock (events)
        {
            Assert.Contains("cdio.open", events);
            Assert.Contains("io.level", events);
        }
    }

    [Fact]
    public void AnIoBank_RefusesAFaceItDoesNotKnow() =>
        Assert.Throws<ArgumentException>(() => new VirtualIoDriver().CreateFaces(
            new VirtualIoDevice("x", new IoOptions()),
            new DeviceConfig("x", "x", default, [new FaceConfig("modbus-tcp", default)])));
}
