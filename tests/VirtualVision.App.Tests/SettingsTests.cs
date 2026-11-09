using VirtualVision.Infrastructure.Hosting;
using VirtualVision.Services;
using VirtualVision.ViewModels;
using Xunit;

namespace VirtualVision.App.Tests;

public sealed class SettingsTests
{
    private sealed class Actions : IHelpActions
    {
        public List<string> Messages { get; } = [];

        public List<string> Opened { get; } = [];

        public int SettingsShown { get; private set; }

        public void Open(string path) => Opened.Add(path);

        public void Reveal(string path)
        {
        }

        public void Copy(string text)
        {
        }

        public void Inform(string title, string message) => Messages.Add(message);

        public bool Confirm(string title, string message) => false;

        public string? PickFileToOpen(string title, string filter) => null;

        public string? PickFileToSave(string title, string filter, string suggestedName) => null;

        public void ShowAbout(HelpViewModel help)
        {
        }

        public void ShowSettings(SettingsViewModel settings) => SettingsShown++;
    }

    private static (SettingsViewModel View, AppSettings Settings, Actions Actions, List<int> Saves) Create(AppSettings? settings = null)
    {
        settings ??= new AppSettings();
        var saves = new List<int>();
        var actions = new Actions();
        var root = Directory.CreateTempSubdirectory("vv-settings").FullName;
        var view = new SettingsViewModel(settings, () => saves.Add(settings.BridgePort), new AppPaths(root, root), actions);
        return (view, settings, actions, saves);
    }

    [Fact]
    public void Opening_ShowsTheStoredValues()
    {
        var (view, _, actions, _) = Create(new AppSettings { Language = "en", BridgePort = 50100 });

        view.OpenCommand.Execute(null);

        Assert.Equal("en", view.Language.Value);
        Assert.Equal("50100", view.BridgePortText);
        Assert.Equal(1, actions.SettingsShown);
    }

    [Fact]
    public void Apply_StoresValidValues_AndSaysWhenARestartIsNeeded()
    {
        var (view, settings, actions, saves) = Create();
        view.Language = view.Languages.Single(l => l.Value == "en");
        view.BridgePortText = " 50200 ";

        Assert.True(view.Apply());

        Assert.Equal("en", settings.Language);
        Assert.Equal(50200, settings.BridgePort);
        Assert.Equal([50200], saves);
        Assert.Contains(actions.Messages, m => m.Contains("Restart", StringComparison.Ordinal));
    }

    [Fact]
    public void Apply_WithoutALanguageChange_DoesNotAskForARestart()
    {
        var (view, _, actions, _) = Create();
        view.BridgePortText = "50300";

        Assert.True(view.Apply());

        Assert.Empty(actions.Messages);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("70000")]
    [InlineData("abc")]
    [InlineData("")]
    public void InvalidPort_IsRefused_AndNothingIsSaved(string port)
    {
        var (view, settings, _, saves) = Create();
        view.BridgePortText = port;

        Assert.False(view.Apply());

        Assert.NotEmpty(view.Error);
        Assert.Equal(50051, settings.BridgePort);
        Assert.Empty(saves);
    }

    [Fact]
    public void Cancel_LeavesTheStoredValuesAlone()
    {
        var (view, settings, _, _) = Create();
        view.BridgePortText = "1234";

        view.Reset();

        Assert.Equal("50051", view.BridgePortText);
        Assert.Equal(50051, settings.BridgePort);
    }
}
