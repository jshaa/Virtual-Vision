using System.Text.Json;
using VirtualVision.Abstractions;
using VirtualVision.Drivers;
using VirtualVision.Engine;
using VirtualVision.Infrastructure.Plugins;
using Xunit;

namespace VirtualVision.Drivers.Tests;

public sealed class PluginAndConformanceTests
{
    private static string PluginsRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "VirtualVision.sln")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory!.FullName, "artifacts", "plugins");
    }

    /// <summary>Plugin assemblies stay loaded for the life of the process, so Windows refuses to delete them.</summary>
    private static void TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            // Left for the OS temp cleanup.
        }
    }

    private static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
        }
    }

    [Fact]
    public void Loader_FindsAllBuiltPlugins_InIsolatedContexts()
    {
        var result = new PluginLoader().LoadAll(PluginsRoot());

        Assert.Empty(result.Failures);
        Assert.Equal(
            ["camera.virtual", "equipment.static", "io.virtual", "motion.virtual", "plc.melsec", "plc.modbus", "tcp.text"],
            result.Plugins.Select(p => p.Manifest.Id).Order(StringComparer.Ordinal));
        Assert.All(result.Plugins, p =>
        {
            var context = System.Runtime.Loader.AssemblyLoadContext.GetLoadContext(p.Driver.GetType().Assembly);
            Assert.NotEqual(System.Runtime.Loader.AssemblyLoadContext.Default, context);
        });
    }

    [Fact]
    public void Loader_MissingFolder_YieldsEmptyResult()
    {
        var result = new PluginLoader().LoadAll(Path.Combine(Path.GetTempPath(), "vv-no-such-folder"));

        Assert.Empty(result.Plugins);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public void Loader_BrokenPlugins_AreReported_AndDoNotStopOthers()
    {
        var root = Directory.CreateTempSubdirectory("vv-plugins").FullName;
        try
        {
            CopyDirectory(Path.Combine(PluginsRoot(), "VirtualVision.Drivers.Io.Virtual"), Path.Combine(root, "good"));

            void Plugin(string name, string manifest)
            {
                Directory.CreateDirectory(Path.Combine(root, name));
                File.WriteAllText(Path.Combine(root, name, "plugin.json"), manifest);
            }

            Plugin("bad-json", "{ not json");
            Plugin("no-assembly", """{ "id": "x", "abstractionsMajor": 0, "assembly": "Nope.dll", "entryType": "Nope" }""");
            Plugin("wrong-major", """{ "id": "x", "abstractionsMajor": 99, "assembly": "Nope.dll", "entryType": "Nope" }""");
            Plugin("empty", "{}");
            CopyDirectory(Path.Combine(PluginsRoot(), "VirtualVision.Drivers.Io.Virtual"), Path.Combine(root, "bad-type"));
            File.WriteAllText(Path.Combine(root, "bad-type", "plugin.json"),
                """{ "id": "x", "abstractionsMajor": 0, "assembly": "VirtualVision.Drivers.Io.Virtual.dll", "entryType": "VirtualVision.Drivers.IoOptions" }""");
            File.WriteAllBytes(Path.Combine(root, "corrupt.dll"), [0]);
            Plugin("corrupt", """{ "id": "x", "abstractionsMajor": 0, "assembly": "..\\corrupt.dll", "entryType": "X" }""");

            var result = new PluginLoader().LoadAll(root);

            Assert.Equal("io.virtual", Assert.Single(result.Plugins).Manifest.Id);
            Assert.Equal(6, result.Failures.Count);
            Assert.Contains(result.Failures, f => f.Directory.EndsWith("wrong-major", StringComparison.Ordinal) && f.Reason.Contains("99", StringComparison.Ordinal));
            Assert.Contains(result.Failures, f => f.Directory.EndsWith("bad-type", StringComparison.Ordinal) && f.Reason.Contains("IDriver", StringComparison.Ordinal));
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void Loader_LicensedPlugin_IsBlocked_WhenFeatureMissing()
    {
        var root = Directory.CreateTempSubdirectory("vv-plugins").FullName;
        try
        {
            var target = Path.Combine(root, "p");
            CopyDirectory(Path.Combine(PluginsRoot(), "VirtualVision.Drivers.Io.Virtual"), target);
            var manifest = File.ReadAllText(Path.Combine(target, "plugin.json")).Replace("\"id\"", "\"requiredLicenseFeature\": \"pro\",\n  \"id\"", StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(target, "plugin.json"), manifest);

            var blocked = new PluginLoader(_ => false).LoadAll(root);
            var allowed = new PluginLoader(m => m.RequiredLicenseFeature == "pro").LoadAll(root);

            Assert.Empty(blocked.Plugins);
            Assert.Contains("pro", Assert.Single(blocked.Failures).Reason);
            Assert.Single(allowed.Plugins);
        }
        finally
        {
            TryDelete(root);
        }
    }

    [Fact]
    public void Registry_ResolvesTypes_AndReportsDuplicates()
    {
        var registry = new DriverRegistry([new VirtualIoDriver(), new VirtualCameraDriver(), new VirtualIoDriver()]);

        Assert.IsType<VirtualCameraDriver>(registry.GetDriver(VirtualCameraDriver.TypeId));
        Assert.Equal(2, registry.DeviceTypes.Count);
        Assert.Single(registry.Conflicts);
        Assert.Throws<KeyNotFoundException>(() => registry.GetDriver("nope"));
    }

    public static TheoryData<IDriver> AllDrivers() =>
        new() { new ModbusPlcDriver(), new VirtualMotionDriver(), new VirtualCameraDriver(), new VirtualIoDriver(), new GenericTcpDriver(), new StaticEquipmentDriver(), new MelsecDriver() };

    private static DeviceConfig EmptyConfig(string id) => new(id, id, JsonDocument.Parse("{}").RootElement, []);

    /// <summary>Rules every driver must follow, including third-party ones.</summary>
    [Theory]
    [MemberData(nameof(AllDrivers))]
    public void Conformance_LifecycleAndContracts(IDriver driver)
    {
        Assert.NotEmpty(driver.Manifest.Id);
        Assert.NotEmpty(driver.DeviceTypes);
        foreach (var type in driver.DeviceTypes)
        {
            Assert.True(type.Footprint.WidthMm > 0 && type.Footprint.DepthMm > 0 && type.Footprint.HeightMm > 0, "A device needs a real footprint for layout scale.");

            using var engine = new SimulationEngine();
            var host = new DeviceHost(engine);
            var config = EmptyConfig("dev");
            var device = driver.CreateDevice(type.Id, config);
            Assert.Equal("dev", device.Id);
            Assert.Equal(DeviceHealth.Stopped, device.Health);

            host.Add(device, driver.CreateFaces(device, config));
            Assert.Equal("dev", device.CaptureSnapshot().DeviceId);

            device.Start();
            Assert.Equal(DeviceHealth.Running, device.Health);
            Assert.NotNull(device.CaptureSnapshot().Values);

            var manual = device.GetCapability<IManualControl>();
            Assert.NotNull(manual);
            Assert.NotEmpty(manual.ManualCommands);
            Assert.Throws<ArgumentException>(() => manual.Execute("no-such-command", new Dictionary<string, string>
            {
                ["channel"] = "0",
                ["level"] = "true",
            }));

            Assert.Null(device.GetCapability<IComparable>());

            device.OnModelFault(new InvalidOperationException("test"));
            Assert.Equal(DeviceHealth.Faulted, device.Health);

            device.Reset();
            Assert.Equal(DeviceHealth.Running, device.Health);
            engine.RunUntil(limit: SimTime.Zero + SimDuration.FromSeconds(1));

            device.Stop();
            Assert.Equal(DeviceHealth.Stopped, device.Health);
            engine.RunUntil();
        }
    }

    /// <summary>Models must behave identically across runs, or scenario results cannot be trusted.</summary>
    [Theory]
    [MemberData(nameof(AllDrivers))]
    public void Conformance_ManualCommandsAreDeterministic(IDriver driver)
    {
        static string Run(IDriver driver, string typeId)
        {
            using var engine = new SimulationEngine(11);
            var host = new DeviceHost(engine);
            var device = driver.CreateDevice(typeId, EmptyConfig("dev"));
            host.Add(device);
            host.StartDevices();
            var manual = device.GetCapability<IManualControl>()!;
            foreach (var command in manual.ManualCommands.Where(c => c.Id != "reset"))
            {
                var arguments = command.Parameters.ToDictionary(p => p.Name, p => p.DefaultValue);
                manual.Execute(command.Id, arguments);
                engine.RunUntil();
            }

            return engine.GetTraceHash();
        }

        foreach (var type in driver.DeviceTypes)
        {
            Assert.Equal(Run(driver, type.Id), Run(driver, type.Id));
        }
    }
}
