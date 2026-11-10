using System.IO.Compression;
using VirtualVision.Application.Cad;
using VirtualVision.Application.Running;
using VirtualVision.Drivers;
using VirtualVision.Infrastructure.Hosting;
using VirtualVision.Infrastructure.Localization;
using VirtualVision.Infrastructure.Plugins;
using VirtualVision.Services;
using VirtualVision.ViewModels;
using Xunit;

namespace VirtualVision.App.Tests;

/// <summary>The help menu and start page, tested without windows.</summary>
public sealed class HelpAndStartTests
{
    private sealed class FakeActions : IHelpActions
    {
        public Queue<bool> Answers { get; } = new();

        public string? NextSave { get; set; }

        public List<string> Opened { get; } = [];

        public List<string> Revealed { get; } = [];

        public List<string> Messages { get; } = [];

        public string? Copied { get; private set; }

        public int AboutShown { get; private set; }

        public void Open(string path) => Opened.Add(path);

        public void Reveal(string path) => Revealed.Add(path);

        public void Copy(string text) => Copied = text;

        public void Inform(string title, string message) => Messages.Add(title + ": " + message);

        public bool Confirm(string title, string message)
        {
            Messages.Add(title + ": " + message);
            return Answers.Count > 0 && Answers.Dequeue();
        }

        public string? NextOpen { get; set; }

        public string? PickFileToOpen(string title, string filter) => NextOpen;

        public string? PickFileToSave(string title, string filter, string suggestedName) => NextSave;

        public void ShowAbout(HelpViewModel help) => AboutShown++;

        public int SettingsShown { get; private set; }

        public void ShowSettings(SettingsViewModel settings) => SettingsShown++;
    }

    private sealed class Dialogs : IUserDialogs
    {
        public string? PickFileToOpen(string title, string filter) => null;

        public string? PickFileToSave(string title, string filter, string suggestedName) => null;

        public void ShowError(string title, string message)
        {
        }

        public SaveChoice AskToSave(string projectName) => SaveChoice.Discard;

        public bool ConfirmCadImport(CadImportViewModel settings, CadLibrary library) => false;
    }

    private sealed class NoConverter : ICadConverter
    {
        public bool IsAvailable => false;

        public Task ConvertAsync(string source, string output, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }

    private static readonly ProductInfo TestBuild = new("0.1.0-test.4", "abcdef1234", ProductInfo.TestChannel, new DateOnly(2026, 11, 9), new DateOnly(2027, 2, 7))
    {
        SupportContact = "qa@example.com",
    };

    private static string Temp() => Directory.CreateTempSubdirectory("vv-help").FullName;

    private static (HelpViewModel Help, FakeActions Actions, List<string> Languages, string Install) Help(ProductInfo? product = null, string? project = null)
    {
        var root = Temp();
        var paths = new AppPaths(Path.Combine(root, "machine"), Path.Combine(root, "user"));
        var install = Path.Combine(root, "install");
        Directory.CreateDirectory(install);
        var actions = new FakeActions();
        var languages = new List<string>();
        var help = new HelpViewModel(
            product ?? TestBuild,
            "평가판",
            "machine-a",
            string.Empty,
            paths,
            new ProductFiles(install),
            actions,
            () => new DiagnosticsContext("평가판", "machine-a", ["plc.modbus 0.1.0"], []),
            () => project,
            languages.Add);
        return (help, actions, languages, install);
    }

    private static ShellViewModel Shell()
    {
        var registry = new DriverRegistry([new ModbusPlcDriver(), new VirtualCameraDriver(), new StaticEquipmentDriver()]);
        var cad = new CadLibrary(Temp(), new NoConverter());
        return new ShellViewModel(registry, new RunController(registry), new Dialogs(), [], cad);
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

    [Fact]
    public void About_ShowsEverythingNeededToIdentifyTheBuild()
    {
        var (help, actions, _, _) = Help();

        var text = help.AboutText;
        help.CopyAboutCommand.Execute(null);

        Assert.Contains("0.1.0-test.4 (abcdef1)", text, StringComparison.Ordinal);
        Assert.Contains("2027-02-07", text, StringComparison.Ordinal);
        Assert.Contains("machine-a", text, StringComparison.Ordinal);
        Assert.Contains("qa@example.com", text, StringComparison.Ordinal);
        Assert.Equal(text, actions.Copied);
    }

    [Fact]
    public void About_WithoutAContact_PointsToWhoeverGaveTheBuild()
    {
        var (help, _, _, _) = Help(TestBuild with { SupportContact = null });

        Assert.Contains("테스트 버전을 전달한 담당자", help.AboutText, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportDiagnostics_ShowsWhatIsInside_ThenSavesWithTheProject_AndRevealsIt()
    {
        var project = Path.Combine(Temp(), "line.vvproj");
        File.WriteAllText(project, "{}");
        var (help, actions, _, _) = Help(project: project);
        var zip = Path.Combine(Temp(), "diag.zip");
        actions.Answers.Enqueue(true);
        actions.Answers.Enqueue(true);
        actions.NextSave = zip;

        Assert.Equal(zip, help.ExportDiagnostics());

        Assert.Contains(actions.Messages, m => m.Contains("PC", StringComparison.Ordinal));
        Assert.Equal([zip], actions.Revealed);
        using var archive = ZipFile.OpenRead(zip);
        Assert.Contains(archive.Entries, e => e.FullName == "project/line.vvproj");
    }

    [Fact]
    public void ExportDiagnostics_CanLeaveTheProjectOut()
    {
        var project = Path.Combine(Temp(), "line.vvproj");
        File.WriteAllText(project, "{}");
        var (help, actions, _, _) = Help(project: project);
        var zip = Path.Combine(Temp(), "diag.zip");
        actions.Answers.Enqueue(true);
        actions.Answers.Enqueue(false);
        actions.NextSave = zip;

        help.ExportDiagnostics();

        using var archive = ZipFile.OpenRead(zip);
        Assert.DoesNotContain(archive.Entries, e => e.FullName.StartsWith("project/", StringComparison.Ordinal));
    }

    [Fact]
    public void ExportDiagnostics_DeclinedOrCancelled_WritesNothing()
    {
        var (help, actions, _, _) = Help();

        Assert.Null(help.ExportDiagnostics());

        actions.Answers.Enqueue(true);
        actions.NextSave = null;
        Assert.Null(help.ExportDiagnostics());
        Assert.Empty(actions.Revealed);
    }

    [Fact]
    public void ReportProblem_SaysWhereToSend_AndOffersTheDiagnosticsFile()
    {
        var (help, actions, _, _) = Help();
        actions.Answers.Enqueue(false);

        help.ReportProblemCommand.Execute(null);

        var message = Assert.Single(actions.Messages);
        Assert.Contains("qa@example.com", message, StringComparison.Ordinal);
        Assert.Empty(actions.Revealed);
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData("ko", "ko")]
    [InlineData("auto", "auto")]
    [InlineData("klingon", "auto")]
    public void Language_IsSaved_AndAppliesAfterRestart(string chosen, string saved)
    {
        var (help, actions, languages, _) = Help();

        help.LanguageCommand.Execute(chosen);

        Assert.Equal([saved], languages);
        Assert.Contains(actions.Messages, m => m.Contains("Restart", StringComparison.Ordinal));
    }

    [Fact]
    public void UserGuide_OpensTheInstalledCopyInTheScreenLanguage()
    {
        var (help, actions, _, install) = Help();
        Directory.CreateDirectory(Path.Combine(install, "docs", "en"));
        Directory.CreateDirectory(Path.Combine(install, "docs", "ko"));
        File.WriteAllText(Path.Combine(install, "docs", "en", "03-user-guide.html"), "en");
        File.WriteAllText(Path.Combine(install, "docs", "ko", "03-user-guide.html"), "ko");

        using (Loc.Scope(Loc.English))
        {
            help.UserGuideCommand.Execute(null);
        }

        Assert.Equal(Path.Combine(install, "docs", "en", "03-user-guide.html"), Assert.Single(actions.Opened));
    }

    [Fact]
    public void Tutorial_OpensFromTheHelpMenu_AndShipsInBothLanguages()
    {
        var (help, actions, _, install) = Help();
        Directory.CreateDirectory(Path.Combine(install, "docs", "ko"));
        File.WriteAllText(Path.Combine(install, "docs", "ko", HelpViewModel.Tutorial + ".html"), "ko");

        using (Loc.Scope(Loc.Korean))
        {
            help.TutorialCommand.Execute(null);
        }

        Assert.Equal(Path.Combine(install, "docs", "ko", HelpViewModel.Tutorial + ".html"), Assert.Single(actions.Opened));

        // The sources the package is built from.
        var repository = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repository, "VirtualVision.sln")))
        {
            repository = Path.GetDirectoryName(repository)!;
        }

        Assert.True(File.Exists(Path.Combine(repository, "docs", HelpViewModel.Tutorial + ".md")));
        Assert.True(File.Exists(Path.Combine(repository, "docs", "en", HelpViewModel.Tutorial + ".md")));
        Assert.Contains(HelpViewModel.Tutorial, File.ReadAllText(Path.Combine(repository, "build", "publish.ps1")), StringComparison.Ordinal);
    }

    [Fact]
    public void MissingDocument_SaysSo_InsteadOfFailing()
    {
        var (help, actions, _, _) = Help();

        help.NoticesCommand.Execute(null);

        Assert.Empty(actions.Opened);
        Assert.Contains(actions.Messages, m => m.Contains("THIRD-PARTY-NOTICES.txt", StringComparison.Ordinal));
    }

    [Fact]
    public void StartPage_IsShownAtFirst_AndListsOnlyFilesThatExist()
    {
        var shell = Shell();

        shell.SetStartItems([Path.Combine(Temp(), "gone.vvproj"), SampleProject()], [SampleProject()]);

        Assert.True(shell.ShowStartPage);
        Assert.Equal("line-a", Assert.Single(shell.RecentProjects).Name);
        Assert.Single(shell.SampleProjects);
        Assert.True(shell.HasRecentProjects);
    }

    [Fact]
    public void StartPage_ClosesWhenAProjectOpens()
    {
        var shell = Shell();
        shell.SetStartItems([], [SampleProject()]);

        shell.OpenStartItemCommand.Execute(shell.SampleProjects[0]);

        Assert.False(shell.ShowStartPage);
        Assert.NotEmpty(shell.Devices);
    }

    [Fact]
    public void StartPage_ClosesWhenTheUserStartsEmpty_OrPlacesADevice()
    {
        var dismissed = Shell();
        dismissed.DismissStartCommand.Execute(null);
        Assert.False(dismissed.ShowStartPage);

        var placed = Shell();
        placed.AddDeviceCommand.Execute(placed.Palette.SelectMany(g => g.Items).First());
        Assert.False(placed.ShowStartPage);

        var renewed = Shell();
        renewed.NewProjectCommand.Execute(null);
        Assert.False(renewed.ShowStartPage);
    }
}
