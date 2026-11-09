using VirtualVision.Application.Cad;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Running;
using VirtualVision.Drivers;
using VirtualVision.Infrastructure.Hosting;
using VirtualVision.Infrastructure.Plugins;
using VirtualVision.Services;
using VirtualVision.ViewModels;
using Xunit;

namespace VirtualVision.App.Tests;

/// <summary>Autosave, recovery after a crash, and noticing that a run did not end cleanly.</summary>
public sealed class RecoveryTests
{
    private static readonly DateTime Now = new(2026, 11, 9, 3, 0, 0, DateTimeKind.Utc);

    private sealed class Dialogs : IUserDialogs
    {
        public string? NextSave { get; set; }

        public SaveChoice Choice { get; set; } = SaveChoice.Discard;

        public string? PickFileToOpen(string title, string filter) => null;

        public string? PickFileToSave(string title, string filter, string suggestedName) => NextSave;

        public void ShowError(string title, string message)
        {
        }

        public SaveChoice AskToSave(string projectName) => Choice;

        public bool ConfirmCadImport(CadImportViewModel settings, CadLibrary library) => false;
    }

    private sealed class NoConverter : ICadConverter
    {
        public bool IsAvailable => false;

        public Task ConvertAsync(string source, string output, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }

    private static string Temp() => Directory.CreateTempSubdirectory("vv-recovery").FullName;

    private static (ShellViewModel Shell, Dialogs Dialogs, RecoveryStore Store) Shell(string directory, string owner = "100.session")
    {
        var registry = new DriverRegistry([new VirtualCameraDriver(), new StaticEquipmentDriver()]);
        var dialogs = new Dialogs();
        var store = new RecoveryStore(directory, owner);
        var shell = new ShellViewModel(registry, new RunController(registry), dialogs, [], new CadLibrary(Temp(), new NoConverter())) { Recovery = store };
        return (shell, dialogs, store);
    }

    private static void AddCamera(ShellViewModel shell) => shell.AddDeviceCommand.Execute(shell.Palette.SelectMany(g => g.Items).First(i => i.Type.Id == "camera.virtual"));

    [Fact]
    public void UnsavedChanges_AreCopied_OnlyWhenChanged_AndNotMoreOftenThanTheInterval()
    {
        var (shell, _, store) = Shell(Temp());

        Assert.False(shell.AutosaveIfDue(Now));
        AddCamera(shell);
        Assert.True(shell.AutosaveIfDue(Now));
        Assert.False(shell.AutosaveIfDue(Now.AddMinutes(5)));
        AddCamera(shell);
        Assert.False(shell.AutosaveIfDue(Now.AddSeconds(30)));
        Assert.True(shell.AutosaveIfDue(Now.AddMinutes(1)));

        var entry = Assert.Single(store.List());
        Assert.Null(entry.OriginalPath);
        Assert.Equal(2, RecoveryStore.Load(entry).Devices.Count);
    }

    [Fact]
    public void Saving_RemovesTheCopy()
    {
        var (shell, dialogs, store) = Shell(Temp());
        AddCamera(shell);
        shell.AutosaveIfDue(Now);
        dialogs.NextSave = Path.Combine(Temp(), "line.vvproj");

        shell.SaveProjectCommand.Execute(null);

        Assert.Empty(store.List());
    }

    [Fact]
    public void ClosingAndDiscarding_RemovesTheCopy()
    {
        var (shell, _, store) = Shell(Temp());
        AddCamera(shell);
        shell.AutosaveIfDue(Now);

        Assert.True(shell.ConfirmClose());

        Assert.Empty(store.List());
    }

    [Fact]
    public void ACrashedRunsCopy_RestoresUnderItsOriginalFile_AsUnsaved()
    {
        var directory = Temp();
        var file = Path.Combine(Temp(), "line.vvproj");
        var (crashed, _, _) = Shell(directory, "1.session");
        crashed.OpenProjectFile(SampleProject());
        ProjectStore.Save(file, crashed.Editor.Project);
        crashed.OpenProjectFile(file);
        AddCamera(crashed);
        crashed.AutosaveIfDue(Now);
        var devices = crashed.Devices.Count;

        var (next, _, store) = Shell(directory, "2.session");
        var entry = Assert.Single(store.List());
        Assert.Equal("1.session", entry.Owner);
        Assert.True(next.RestoreRecovery(entry));

        Assert.Equal(file, next.Editor.FilePath);
        Assert.True(next.Editor.IsDirty);
        Assert.Equal(devices, next.Devices.Count);
        Assert.False(next.ShowStartPage);

        // The crashed run's copy is gone; this run writes its own on the next tick.
        Assert.Empty(store.List());
        Assert.True(next.AutosaveIfDue(Now.AddSeconds(1)));
        Assert.Equal("2.session", Assert.Single(store.List()).Owner);
    }

    [Fact]
    public void NeverSavedProjects_OfDifferentRuns_DoNotOverwriteEachOther()
    {
        var directory = Temp();
        var (first, _, _) = Shell(directory, "1.session");
        var (second, _, store) = Shell(directory, "2.session");
        AddCamera(first);
        AddCamera(second);

        first.AutosaveIfDue(Now);
        second.AutosaveIfDue(Now);

        Assert.Equal(2, store.List().Count);
    }

    [Fact]
    public void SessionMarker_SeesACrashedRun_ButNotItsOwnOrARunningOne()
    {
        var directory = Temp();
        Assert.False(SessionMarker.CollectAbnormalEnds(directory));

        // A marker for a process that does not exist, as a crashed run leaves behind.
        File.WriteAllText(Path.Combine(directory, "999999.session"), "1");
        var own = SessionMarker.Begin(directory);

        Assert.True(SessionMarker.CollectAbnormalEnds(directory));
        Assert.False(SessionMarker.CollectAbnormalEnds(directory));
        Assert.True(File.Exists(own));

        SessionMarker.End(own);
        Assert.False(File.Exists(own));
    }

    private static string SampleProject()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory!.FullName, "VirtualVision.sln")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory.FullName, "samples", "line-a", "line-a.vvproj");
    }
}
