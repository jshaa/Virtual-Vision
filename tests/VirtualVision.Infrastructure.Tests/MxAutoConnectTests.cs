using System.Text;
using VirtualVision.Infrastructure.Mx;
using Xunit;

namespace VirtualVision.Infrastructure.Tests;

/// <summary>MX Component programs reach the virtual PLC for one run, without anyone running vv mx install.</summary>
public sealed class MxAutoConnectTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"vv-mxauto-{Environment.ProcessId}-{Guid.NewGuid():N}");

    public MxAutoConnectTests()
    {
        foreach (var arch in MxShimFiles.Architectures)
        {
            Directory.CreateDirectory(Path.Combine(Source, arch));
            File.WriteAllText(Path.Combine(Source, arch, MxShimInstaller.DllName), "shim " + arch);
        }
    }

    private string Source => Path.Combine(_root, "source");

    private string Target => Path.Combine(_root, "target");

    private string Settings => Path.Combine(Target, "mxshim.ini");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void ARun_Connects_AndItsEndPutsEverythingBack()
    {
        var registry = MxShimInstallerTests.WithProduct();
        var before = registry.Copy();
        Directory.CreateDirectory(Target);
        File.WriteAllText(Settings, "[default]\nendpoint=127.0.0.1:6000\n\n[station]\n1=127.0.0.1:5000\n2=127.0.0.1:7000\n", Encoding.ASCII);
        var original = File.ReadAllBytes(Settings);

        using (var connection = MxAutoConnect.Begin(["0.0.0.0:5000"], Source, Target, registry))
        {
            Assert.True(connection.Connected);
            Assert.True(connection.Owned);
            Assert.All(new MxShimInstaller(registry).Status(), s => Assert.True(s.Redirected));
            var settings = File.ReadAllText(Settings);
            Assert.Contains("endpoint=127.0.0.1:5000", settings, StringComparison.Ordinal);
            Assert.Contains("1=127.0.0.1:5000", settings, StringComparison.Ordinal);

            // A route to a PLC this run does not serve would only fail; it is left out for the run.
            Assert.DoesNotContain("7000", settings, StringComparison.Ordinal);
            Assert.True(MxAutoConnect.IsHeldByRun(Target));
        }

        Assert.All(new MxShimInstaller(registry).Status(), s => Assert.False(s.Redirected));
        // The product's keys are exactly as they were; at most an empty CLSID container key remains, as Windows has anyway.
        foreach (var (key, values) in before.Keys)
        {
            Assert.Equal(values, registry.Keys[key]);
        }

        Assert.All(registry.Keys.Where(k => !before.Keys.ContainsKey(k.Key)), k => Assert.Empty(k.Value));
        Assert.Equal(original, File.ReadAllBytes(Settings));
        Assert.False(MxAutoConnect.IsHeldByRun(Target));
        Assert.False(Directory.Exists(Path.Combine(Target, "x86")));
    }

    [Fact]
    public void AConnectionMadeByHand_IsLeftAsItIs()
    {
        var registry = MxShimInstallerTests.WithProduct();
        new MxShimInstaller(registry).Install(@"C:\manual\x86\VirtualVision.MxShim.dll", @"C:\manual\x64\VirtualVision.MxShim.dll");

        using (var connection = MxAutoConnect.Begin(["127.0.0.1:5000"], Source, Target, registry))
        {
            Assert.True(connection.Connected);
            Assert.False(connection.Owned);
        }

        Assert.All(new MxShimInstaller(registry).Status(), s => Assert.True(s.Redirected));
        Assert.False(File.Exists(Settings));
    }

    [Fact]
    public void ARunWithoutAVirtualMelsecPlc_ChangesNothing()
    {
        var registry = MxShimInstallerTests.WithProduct();

        using var connection = MxAutoConnect.Begin([], Source, Target, registry);

        Assert.False(connection.Connected);
        Assert.Equal(string.Empty, connection.Message);
        Assert.False(Directory.Exists(Target));
    }

    [Fact]
    public void WithoutTheReplacement_TheRunSaysSo_AndChangesNothing()
    {
        var registry = MxShimInstallerTests.WithProduct();

        using var connection = MxAutoConnect.Begin(["127.0.0.1:5000"], null, Target, registry);

        Assert.False(connection.Connected);
        Assert.NotEmpty(connection.Message);
        Assert.All(new MxShimInstaller(registry).Status(), s => Assert.False(s.Redirected));
    }

    [Fact]
    public void AConnectionLeftByARunThatCrashed_IsRemovedOnTheNextStart()
    {
        var registry = MxShimInstallerTests.WithProduct();
        var connection = MxAutoConnect.Begin(["127.0.0.1:5000"], Source, Target, registry);
        Assert.True(connection.Owned);

        // The run never disposes its connection. While its process lives, nothing is touched.
        Assert.Null(MxAutoConnect.Recover(Target, registry, (_, _) => true));
        Assert.All(new MxShimInstaller(registry).Status(), s => Assert.True(s.Redirected));

        Assert.NotNull(MxAutoConnect.Recover(Target, registry, (_, _) => false));
        Assert.All(new MxShimInstaller(registry).Status(), s => Assert.False(s.Redirected));
        Assert.False(File.Exists(Settings));
        Assert.False(MxAutoConnect.IsHeldByRun(Target));
    }
}
