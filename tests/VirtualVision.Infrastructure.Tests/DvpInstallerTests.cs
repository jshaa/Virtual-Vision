using System.Text;
using VirtualVision.Infrastructure.Camera;
using Xunit;

namespace VirtualVision.Infrastructure.Tests;

/// <summary>Putting VirtualVision's DVPCamera64.dll into a program's folder and taking it out, keeping what was there.</summary>
public sealed class DvpInstallerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"vv-dvp-{Environment.ProcessId}-{Environment.TickCount64}");

    public DvpInstallerTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "program"));
        Directory.CreateDirectory(Path.Combine(_root, "source"));
    }

    private string Program => Path.Combine(_root, "program");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // A stand-in for the built DLL: what matters to the installer is the marker string.
    private string Ours()
    {
        var path = Path.Combine(_root, "source", DvpInstaller.DllName);
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes("MZ...dvpRefresh\0VirtualVision stand-in for DVPCamera64.dll 1\0"));
        return path;
    }

    [Fact]
    public void Install_KeepsTheSdkDll_WritesSettings_AndUninstallPutsItBack()
    {
        var vendor = Path.Combine(Program, DvpInstaller.DllName);
        File.WriteAllText(vendor, "DVP2 SDK runtime");
        File.WriteAllText(Path.Combine(Program, "DVPCameraCS64.dll"), "SDK .NET wrapper");
        var settings = new Dictionary<string, string> { ["frames"] = @"D:\images\4000", ["endpoint"] = "127.0.0.1:30200" };

        var installed = DvpInstaller.Install(Program, Ours(), settings);

        Assert.True(installed.Installed);
        Assert.True(installed.OriginalKept);
        Assert.Equal(@"D:\images\4000", installed.Settings["frames"]);
        Assert.Equal("127.0.0.1:30200", installed.Settings["endpoint"]);
        Assert.Equal("DVP2 SDK runtime", File.ReadAllText(Path.Combine(Program, DvpInstaller.BackupName)));

        // Installing again keeps the SDK's copy instead of backing up our own.
        Assert.True(DvpInstaller.Install(Program, Ours(), settings).Installed);
        Assert.Equal("DVP2 SDK runtime", File.ReadAllText(Path.Combine(Program, DvpInstaller.BackupName)));

        var removed = DvpInstaller.Uninstall(Program);

        Assert.False(removed.Installed);
        Assert.False(removed.OriginalKept);
        Assert.Empty(removed.Settings);
        Assert.Equal("DVP2 SDK runtime", File.ReadAllText(vendor));
        Assert.Equal("SDK .NET wrapper", File.ReadAllText(Path.Combine(Program, "DVPCameraCS64.dll")));
    }

    [Fact]
    public void Install_RefusesWhenTheSdkDllWouldBeLost()
    {
        File.WriteAllText(Path.Combine(Program, DvpInstaller.DllName), "a newer SDK runtime");
        File.WriteAllText(Path.Combine(Program, DvpInstaller.BackupName), "an older SDK runtime");

        Assert.Throws<IOException>(() => DvpInstaller.Install(Program, Ours(), new Dictionary<string, string>()));
        Assert.Equal("a newer SDK runtime", File.ReadAllText(Path.Combine(Program, DvpInstaller.DllName)));
    }

    [Fact]
    public void Uninstall_LeavesAFolderWithoutTheStandInAsItIs()
    {
        File.WriteAllText(Path.Combine(Program, DvpInstaller.DllName), "DVP2 SDK runtime");
        File.WriteAllText(Path.Combine(Program, DvpInstaller.SettingsName), "frames=mine");

        var status = DvpInstaller.Uninstall(Program);

        Assert.False(status.Installed);
        Assert.Equal("DVP2 SDK runtime", File.ReadAllText(Path.Combine(Program, DvpInstaller.DllName)));
        Assert.Equal("frames=mine", File.ReadAllText(Path.Combine(Program, DvpInstaller.SettingsName)));
    }
}
