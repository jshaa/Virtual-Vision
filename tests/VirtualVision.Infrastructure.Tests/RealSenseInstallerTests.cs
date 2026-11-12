using System.Text;
using VirtualVision.Infrastructure.Camera;
using Xunit;

namespace VirtualVision.Infrastructure.Tests;

/// <summary>Putting VirtualVision's Intel.RealSense.dll into a program's folder and taking it out, keeping the wrapper.</summary>
public sealed class RealSenseInstallerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"vv-rs-{Environment.ProcessId}-{Environment.TickCount64}");

    public RealSenseInstallerTests() => Directory.CreateDirectory(Path.Combine(_root, "program"));

    private string Program => Path.Combine(_root, "program");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Ours()
    {
        var path = Path.Combine(_root, "Intel.RealSense.dll");
        File.WriteAllBytes(path, Encoding.UTF8.GetBytes("MZ...VirtualVision stand-in for Intel.RealSense.dll: frames from image files."));
        return path;
    }

    [Fact]
    public void Install_KeepsTheWrapper_WritesTheSettings_AndUninstallPutsItBack()
    {
        var wrapper = Path.Combine(Program, RealSenseInstaller.DllName);
        File.WriteAllText(wrapper, "the program's wrapper");

        var installed = RealSenseInstaller.Install(Program, Ours(), new Dictionary<string, string> { ["frames"] = @"D:\images", ["holdMs"] = "2000" });

        Assert.True(installed.Installed);
        Assert.True(installed.OriginalKept);
        Assert.Equal(@"D:\images", installed.Settings["frames"]);
        Assert.Equal("2000", installed.Settings["holdMs"]);

        var removed = RealSenseInstaller.Uninstall(Program);

        Assert.False(removed.Installed);
        Assert.Equal("the program's wrapper", File.ReadAllText(wrapper));
        Assert.False(File.Exists(Path.Combine(Program, RealSenseInstaller.SettingsName)));
    }

    [Fact]
    public void TheBuiltStandIn_IsRecognizedAsVirtualVisions()
    {
        var built = RealSenseInstaller.FindSource();

        Assert.NotNull(built);
        Assert.True(RealSenseInstaller.IsOurs(built));
    }
}
