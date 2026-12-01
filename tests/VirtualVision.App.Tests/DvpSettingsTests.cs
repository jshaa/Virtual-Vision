using System.Text;
using VirtualVision.Infrastructure.Camera;
using VirtualVision.Infrastructure.Hosting;
using VirtualVision.ViewModels;
using Xunit;

namespace VirtualVision.App.Tests;

public sealed class DvpSettingsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("vv-dvp-settings-").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private (DvpSettingsViewModel View, AppSettings Stored, List<string> Saves) Create()
    {
        var program = Directory.CreateDirectory(Path.Combine(_root, "program")).FullName;
        var frames = Directory.CreateDirectory(Path.Combine(_root, "frames")).FullName;
        File.WriteAllBytes(Path.Combine(frames, "1.bmp"), [0]);
        var source = Path.Combine(_root, "adapter.dll");
        File.WriteAllText(source, "MZ VirtualVision stand-in for DVPCamera64.dll", Encoding.ASCII);
        var stored = new AppSettings { DvpProgramFolder = program };
        var saves = new List<string>();
        var view = new DvpSettingsViewModel(stored, () => saves.Add(stored.DvpProgramFolder), _ => { }, () => source) { FramesFolder = frames };
        return (view, stored, saves);
    }

    [Fact]
    public void DefaultIsRealCamera_AndOpeningOrEditingDoesNotInstallAnything()
    {
        var (view, _, saves) = Create();
        view.OpenCommand.Execute(null);
        Assert.Equal("real", view.Mode.Value);
        Assert.Equal("exact", view.SizePolicy.Value);
        Assert.False(view.IsVirtual);
        Assert.Empty(saves);
        Assert.False(File.Exists(Path.Combine(view.ProgramFolder, DvpInstaller.DllName)));
    }

    [Fact]
    public void ApplyVirtual_PersistsPerProgramOptions_AndRestoreRemovesTheAdapter()
    {
        var (view, stored, saves) = Create();
        view.Mode = view.Modes.Single(m => m.Value == "virtual");
        view.Model = "DSR8KC";
        view.Loop = false;
        view.Recursive = false;
        view.ApplyCommand.Execute(null);
        Assert.Empty(view.Error);
        Assert.Single(saves);
        Assert.Equal(view.ProgramFolder, stored.DvpProgramFolder);
        var status = DvpInstaller.Status(view.ProgramFolder);
        Assert.Equal("virtual", status.Settings["mode"]);
        Assert.Equal("DSR8KC", status.Settings["model"]);
        Assert.Equal("false", status.Settings["loop"]);
        view.Loop = true;
        view.ReadStatusCommand.Execute(null);
        Assert.False(view.Loop);
        view.RemoveCommand.Execute(null);
        Assert.Empty(view.Error);
        Assert.False(DvpInstaller.Status(view.ProgramFolder).Installed);
    }

    [Fact]
    public void RealModeWithoutVendor_AndEmptyImages_ShowErrorsWithoutSaving()
    {
        var (view, _, saves) = Create();
        view.ApplyCommand.Execute(null);
        Assert.NotEmpty(view.Error);
        Assert.Empty(saves);
        Assert.False(DvpInstaller.Status(view.ProgramFolder).Installed);
        view.FramesFolder = Path.Combine(_root, "missing");
        view.ApplyCommand.Execute(null);
        Assert.NotEmpty(view.Error);
        Assert.Empty(saves);
    }

    [Fact]
    public void SwitchingProgramFolders_ReadsTheirOwnSettings()
    {
        var (view, _, _) = Create();
        var first = view.ProgramFolder;
        view.Mode = view.Modes.Single(m => m.Value == "virtual");
        view.ApplyCommand.Execute(null);
        var other = Directory.CreateDirectory(Path.Combine(_root, "other")).FullName;
        view.ProgramFolder = other;
        view.Model = "DSR8KC";
        view.Loop = false;
        view.ApplyCommand.Execute(null);
        Assert.Empty(view.Error);
        view.ProgramFolder = first;
        Assert.Equal("DSR8KM", view.Model);
        Assert.True(view.Loop);
        view.ProgramFolder = other;
        Assert.Equal("DSR8KC", view.Model);
        Assert.False(view.Loop);
    }
}
