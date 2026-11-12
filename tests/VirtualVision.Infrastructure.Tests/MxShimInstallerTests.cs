using VirtualVision.Infrastructure.Mx;
using Xunit;

namespace VirtualVision.Infrastructure.Tests;

public sealed class MxShimInstallerTests
{
    /// <summary>A registry in memory: (view, key) to values. Key names compare without case, as in Windows.</summary>
    internal sealed class FakeRegistry : IClassRegistry
    {
        public Dictionary<(ClassView, string), Dictionary<string, string>> Keys { get; } = [];

        private static (ClassView, string) Id(ClassView view, string key) => (view, key.ToUpperInvariant());

        public string? Get(ClassView view, string key, string? name) =>
            Keys.TryGetValue(Id(view, key), out var values) && values.TryGetValue(name ?? string.Empty, out var value) ? value : null;

        public void Set(ClassView view, string key, string? name, string value)
        {
            var parts = key.Split('\\');
            for (var i = 1; i <= parts.Length; i++)
            {
                Keys.TryAdd(Id(view, string.Join('\\', parts.Take(i))), []);
            }

            Keys[Id(view, key)][name ?? string.Empty] = value;
        }

        public bool Exists(ClassView view, string key) => Keys.ContainsKey(Id(view, key));

        /// <summary>Keys registered for all users, which a per-user install sees but must not change.</summary>
        public HashSet<(ClassView, string)> Machine { get; } = [];

        public bool ExistsForCom(ClassView view, string key) => Exists(view, key) || Machine.Contains(Id(view, key));

        public void AddMachine(ClassView view, string key) => Machine.Add(Id(view, key));

        public void Delete(ClassView view, string key)
        {
            var prefix = key.ToUpperInvariant();
            foreach (var existing in Keys.Keys.Where(k => k.Item1 == view && (k.Item2 == prefix || k.Item2.StartsWith(prefix + "\\", StringComparison.Ordinal))).ToList())
            {
                Keys.Remove(existing);
            }
        }

        public FakeRegistry Copy()
        {
            var copy = new FakeRegistry();
            foreach (var (key, values) in Keys)
            {
                copy.Keys[key] = new Dictionary<string, string>(values);
            }

            return copy;
        }
    }

    /// <summary>What MX Component itself registers, as read from a PC with it installed.</summary>
    internal static FakeRegistry WithProduct()
    {
        var registry = new FakeRegistry();
        registry.Set(ClassView.X86, @"CLSID\{63885648-1785-41A4-82D5-C578D29E4DA8}\InprocServer32", null, @"C:\Program Files (x86)\MELSOFT\ACT\Control\ActUtlType.dll");
        registry.Set(ClassView.X86, @"CLSID\{78703D55-4042-4046-845D-7BBE83FB2F44}\InprocServer32", null, @"C:\Program Files (x86)\MELSOFT\ACT\Control\ActProgType.dll");
        registry.Set(ClassView.X86, @"CLSID\{F0B1A112-BFCB-4DA3-9535-C296D69A17E0}\LocalServer32", null, @"C:\Program Files (x86)\MELSOFT\ACT\Control\ActUtlType64.exe");
        registry.Set(ClassView.X86, @"ActUtlType.ActUtlType\CLSID", null, "{63885648-1785-41A4-82D5-C578D29E4DA8}");
        return registry;
    }

    [Fact]
    public void Install_RedirectsEveryClass_AndLeavesTheProductUntouched()
    {
        var registry = WithProduct();
        var installer = new MxShimInstaller(registry);

        Assert.Empty(installer.Install(@"C:\vv\x86\VirtualVision.MxShim.dll", @"C:\vv\x64\VirtualVision.MxShim.dll"));

        var status = installer.Status();
        Assert.All(status, s => Assert.True(s.Redirected));
        Assert.Equal(@"C:\vv\x86\VirtualVision.MxShim.dll", status.Single(s => s.Class.Name == "ActUtlType").ShimPath);
        Assert.Equal(@"C:\vv\x64\VirtualVision.MxShim.dll", status.Single(s => s.Class.Name == "ActUtlType64").ShimPath);
        Assert.True(status.Single(s => s.Class.Name == "ActUtlType").ProductInstalled);
        Assert.Equal(@"C:\Program Files (x86)\MELSOFT\ACT\Control\ActUtlType.dll", registry.Get(ClassView.X86, @"CLSID\{63885648-1785-41A4-82D5-C578D29E4DA8}\InprocServer32", null));
        Assert.Equal("Both", registry.Get(ClassView.X86, @"CLSID\{D0F1B3A1-6C1E-4B7E-9A51-0B5C7E2A1101}\InprocServer32", "ThreadingModel"));
    }

    /// <summary>The usual case: MX Component is installed for all users and the shim per user, as on the development PC.</summary>
    [Fact]
    public void PerUserInstall_OverAMachineWideProduct_AddsNoProgIds_AndLeavesNothingBehind()
    {
        var registry = new FakeRegistry();
        registry.AddMachine(ClassView.X86, @"CLSID\{63885648-1785-41A4-82D5-C578D29E4DA8}\InprocServer32");
        registry.AddMachine(ClassView.X86, @"CLSID\{F0B1A112-BFCB-4DA3-9535-C296D69A17E0}\LocalServer32");
        foreach (var progId in new[] { "ActUtlType.ActUtlType", "ActProgType.ActProgType" })
        {
            registry.AddMachine(ClassView.X86, progId);
        }

        var installer = new MxShimInstaller(registry);
        Assert.Empty(installer.Install("a.dll", "b.dll"));

        Assert.False(registry.Exists(ClassView.X86, "ActUtlType.ActUtlType"));
        Assert.True(installer.Status().Single(s => s.Class.Name == "ActUtlType").ProductInstalled);
        Assert.True(installer.Status().Single(s => s.Class.Name == "ActUtlType64").ProductInstalled);

        installer.Uninstall();
        Assert.DoesNotContain(registry.Keys.Keys, k => k.Item2 is not "CLSID");
    }

    [Fact]
    public void Uninstall_RestoresTheRegistryExactly()
    {
        var registry = WithProduct();
        var before = registry.Copy();
        var installer = new MxShimInstaller(registry);

        installer.Install("a.dll", "b.dll");
        installer.Uninstall();

        // Software\Classes\CLSID always exists on Windows; the fake only creates it on first write.
        Assert.Equal(
            before.Keys.Keys.Where(k => k.Item2 != "CLSID").OrderBy(k => k.ToString()),
            registry.Keys.Keys.Where(k => k.Item2 != "CLSID").OrderBy(k => k.ToString()));
        foreach (var (key, values) in before.Keys)
        {
            Assert.Equal(values, registry.Keys[key]);
        }
    }

    [Fact]
    public void WithoutTheProduct_InstallAddsProgIds_AndUninstallRemovesEverything()
    {
        var registry = new FakeRegistry();
        var installer = new MxShimInstaller(registry);

        installer.Install("a.dll", "b.dll");
        Assert.Equal("{63885648-1785-41A4-82D5-C578D29E4DA8}", registry.Get(ClassView.X86, @"ActUtlType.ActUtlType\CLSID", null));
        Assert.All(installer.Status(), s => Assert.False(s.ProductInstalled));

        installer.Uninstall();
        Assert.DoesNotContain(registry.Keys.Keys, k => k.Item2 is not "CLSID");
    }

    [Fact]
    public void ARedirectToSomethingElse_IsNotOverwritten()
    {
        var registry = WithProduct();
        registry.Set(ClassView.X86, @"CLSID\{63885648-1785-41A4-82D5-C578D29E4DA8}\TreatAs", null, "{11111111-2222-3333-4444-555555555555}");
        var before = registry.Copy();

        var problems = new MxShimInstaller(registry).Install("a.dll", "b.dll");

        Assert.Single(problems);
        Assert.Equal(before.Keys.Count, registry.Keys.Count);
        new MxShimInstaller(registry).Uninstall();
        Assert.Equal("{11111111-2222-3333-4444-555555555555}", registry.Get(ClassView.X86, @"CLSID\{63885648-1785-41A4-82D5-C578D29E4DA8}\TreatAs", null));
    }

    [Fact]
    public void Settings_ListStations_AndRejectBadEndpoints()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mxshim-{Guid.NewGuid():N}.ini");
        try
        {
            MxShimInstaller.WriteSettings(path, "127.0.0.1:5000", new Dictionary<int, string> { [2] = "127.0.0.1:5001", [1] = "127.0.0.1:5000" });
            var text = File.ReadAllText(path);
            Assert.Contains("endpoint=127.0.0.1:5000", text, StringComparison.Ordinal);
            Assert.True(text.IndexOf("1=127.0.0.1:5000", StringComparison.Ordinal) < text.IndexOf("2=127.0.0.1:5001", StringComparison.Ordinal));

            Assert.Throws<ArgumentException>(() => MxShimInstaller.WriteSettings(path, "127.0.0.1", new Dictionary<int, string>()));
            Assert.Throws<ArgumentException>(() => MxShimInstaller.WriteSettings(path, "127.0.0.1:70000", new Dictionary<int, string>()));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
