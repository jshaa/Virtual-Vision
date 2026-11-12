using System.Text;
using VirtualVision.Infrastructure.Dio;
using Xunit;

namespace VirtualVision.Infrastructure.Tests;

/// <summary>Putting VirtualVision's cdio.dll into a program's folder and taking it out, keeping what was there.</summary>
public sealed class CdioInstallerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"vv-cdio-{Environment.ProcessId}-{Environment.TickCount64}");

    public CdioInstallerTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "program"));
        Directory.CreateDirectory(Path.Combine(_root, "source"));
    }

    private string Program => Path.Combine(_root, "program");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    // A stand-in for the built DLL: what matters to the installer is the marker export name.
    private string Ours()
    {
        var path = Path.Combine(_root, "source", "cdio.dll");
        File.WriteAllBytes(path, Encoding.ASCII.GetBytes("MZ...DioInit\0VvCdioVersion\0"));
        return path;
    }

    private void CopyTargetProgram()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "VirtualVision.sln")))
        {
            root = root.Parent!;
        }

        var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ? "Release" : "Debug";
        var exe = Path.Combine(root.FullName, "tests", "VirtualVision.TestTarget", "bin", configuration, "net10.0-windows", "VirtualVision.TestTarget.exe");
        File.Copy(exe, Path.Combine(Program, "VirtualVision.TestTarget.exe"));
    }

    [Fact]
    public void Install_KeepsTheProgramsOwnDll_AndUninstallPutsItBack()
    {
        CopyTargetProgram();
        var vendor = Path.Combine(Program, "cdio.dll");
        File.WriteAllText(vendor, "vendor driver dll");

        var installed = CdioInstaller.Install(Program, Ours(), "127.0.0.1:50999");

        Assert.True(installed.Installed);
        Assert.True(installed.OriginalKept);
        Assert.Equal("127.0.0.1:50999", installed.Endpoint);
        Assert.Equal("vendor driver dll", File.ReadAllText(Path.Combine(Program, CdioInstaller.BackupName)));

        var reinstalled = CdioInstaller.Install(Program, Ours());
        Assert.True(reinstalled.Installed);
        Assert.Equal("vendor driver dll", File.ReadAllText(Path.Combine(Program, CdioInstaller.BackupName)));

        var removed = CdioInstaller.Uninstall(Program);

        Assert.False(removed.Installed);
        Assert.False(removed.OriginalKept);
        Assert.Equal("vendor driver dll", File.ReadAllText(vendor));
        Assert.False(File.Exists(Path.Combine(Program, CdioInstaller.SettingsName)));
    }

    [Fact]
    public void Uninstall_WithNothingInstalled_LeavesTheFolderAlone()
    {
        CopyTargetProgram();
        var vendor = Path.Combine(Program, "cdio.dll");
        File.WriteAllText(vendor, "vendor driver dll");

        CdioInstaller.Uninstall(Program);

        Assert.Equal("vendor driver dll", File.ReadAllText(vendor));
    }

    [Fact]
    public void Architecture_IsReadFromTheProgramsExecutable()
    {
        CopyTargetProgram();

        Assert.Equal(Environment.Is64BitOperatingSystem ? "x64" : "x86", CdioInstaller.DetectArchitecture(Program));
    }

    [Fact]
    public void Architecture_OfANetImage_FollowsItsFlags()
    {
        // A minimal PE32 image with a CLR header: IL-only runs as x64; with 32BITPREFERRED as x86.
        static byte[] Image(uint flags)
        {
            var image = new byte[0x400];
            BitConverter.GetBytes(0x80).CopyTo(image, 0x3C);
            BitConverter.GetBytes((ushort)0x14C).CopyTo(image, 0x80 + 4);
            BitConverter.GetBytes((ushort)1).CopyTo(image, 0x80 + 6);
            BitConverter.GetBytes((ushort)224).CopyTo(image, 0x80 + 20);
            BitConverter.GetBytes((ushort)0x10B).CopyTo(image, 0x98);
            BitConverter.GetBytes(0x2000u).CopyTo(image, 0x98 + 96 + (14 * 8));
            var section = 0x98 + 224;
            BitConverter.GetBytes(0x200u).CopyTo(image, section + 8);
            BitConverter.GetBytes(0x2000u).CopyTo(image, section + 12);
            BitConverter.GetBytes(0x200u).CopyTo(image, section + 16);
            BitConverter.GetBytes(0x200u).CopyTo(image, section + 20);
            BitConverter.GetBytes(flags).CopyTo(image, 0x200 + 16);
            return image;
        }

        Assert.Equal("x64", CdioInstaller.Architecture(Image(0x1)));
        Assert.Equal("x86", CdioInstaller.Architecture(Image(0x1 | 0x20000)));
        Assert.Equal("x86", CdioInstaller.Architecture(Image(0x1 | 0x2)));
    }
}
