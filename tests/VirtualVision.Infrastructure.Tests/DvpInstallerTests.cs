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
        Directory.CreateDirectory(Path.Combine(_root, "images"));
        File.WriteAllBytes(Path.Combine(_root, "images", "1.bmp"), [0]);
    }

    private string Program => Path.Combine(_root, "program");

    private Dictionary<string, string> Settings => new() { ["frames"] = Path.Combine(_root, "images") };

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
        var settings = Settings;
        settings["endpoint"] = "127.0.0.1:30200";

        var installed = DvpInstaller.Install(Program, Ours(), settings);

        Assert.True(installed.Installed);
        Assert.True(installed.OriginalKept);
        Assert.Equal(Path.Combine(_root, "images"), installed.Settings["frames"]);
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

        Assert.Throws<IOException>(() => DvpInstaller.Install(Program, Ours(), Settings));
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

    [Fact]
    public void InvalidSourceAndInjectedSettings_NeverMoveTheVendorDll()
    {
        var vendor = Path.Combine(Program, DvpInstaller.DllName);
        File.WriteAllText(vendor, "original runtime");
        Assert.Throws<IOException>(() => DvpInstaller.Install(Program, Path.Combine(_root, "missing.dll"), Settings));
        var injected = Settings;
        injected["model"] = "DSR8KM\nmode=real";
        Assert.Throws<ArgumentException>(() => DvpInstaller.Install(Program, Ours(), injected));
        Assert.Equal("original runtime", File.ReadAllText(vendor));
        Assert.False(File.Exists(Path.Combine(Program, DvpInstaller.BackupName)));
    }

    [Fact]
    public void RealMode_RequiresAnX64Vendor_AndCanBeUpdatedAndRestored()
    {
        var settings = Settings;
        settings["mode"] = "real";
        Assert.Throws<IOException>(() => DvpInstaller.Install(Program, Ours(), settings));
        var original = new byte[134];
        original[0] = (byte)'M'; original[1] = (byte)'Z';
        BitConverter.GetBytes(128).CopyTo(original, 60);
        BitConverter.GetBytes(0x4550).CopyTo(original, 128);
        original[132] = 0x64; original[133] = 0x86;
        var target = Path.Combine(Program, DvpInstaller.DllName);
        File.WriteAllBytes(target, original);
        var installed = DvpInstaller.Install(Program, Ours(), settings);
        Assert.Equal("real", installed.Settings["mode"]);
        Assert.Equal("exact", installed.Settings["sizePolicy"]);
        Assert.True(DvpInstaller.Install(Program, Ours(), settings).Installed);
        Assert.False(DvpInstaller.Uninstall(Program).Installed);
        Assert.Equal(original, File.ReadAllBytes(target));
    }

    [Fact]
    public void UpdatingLockedSettings_RollsBackTheDll_AndKeepsTheOriginalBackup()
    {
        File.WriteAllText(Path.Combine(Program, DvpInstaller.DllName), "vendor");
        var source = Ours();
        DvpInstaller.Install(Program, source, Settings);
        var target = Path.Combine(Program, DvpInstaller.DllName);
        var before = File.ReadAllBytes(target);
        var settingsPath = Path.Combine(Program, DvpInstaller.SettingsName);
        var oldSettings = File.ReadAllText(settingsPath);
        File.AppendAllText(source, "updated adapter");
        using (var held = File.Open(settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = Record.Exception(() => DvpInstaller.Install(Program, source, Settings));
            Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        }
        Assert.Equal(before, File.ReadAllBytes(target));
        Assert.Equal(oldSettings, File.ReadAllText(settingsPath));
        Assert.Equal("vendor", File.ReadAllText(Path.Combine(Program, DvpInstaller.BackupName)));
        Assert.Empty(Directory.EnumerateFiles(Program, "*.tmp-*"));
    }

    [Fact]
    public void EmptyImageFolder_OrInvalidMode_IsRejectedBeforeInstallation()
    {
        var settings = Settings;
        settings["mode"] = "unknown";
        Assert.Throws<ArgumentException>(() => DvpInstaller.Install(Program, Ours(), settings));
        settings["mode"] = "virtual";
        File.Delete(Path.Combine(_root, "images", "1.bmp"));
        Assert.Throws<ArgumentException>(() => DvpInstaller.Install(Program, Ours(), settings));
        Assert.False(File.Exists(Path.Combine(Program, DvpInstaller.DllName)));
    }
}
