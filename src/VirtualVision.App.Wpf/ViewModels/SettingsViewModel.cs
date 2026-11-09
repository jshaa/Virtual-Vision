using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VirtualVision.Infrastructure.Hosting;
using VirtualVision.Infrastructure.Localization;
using VirtualVision.Services;

namespace VirtualVision.ViewModels;

/// <summary>A language the user can pick.</summary>
/// <param name="Value">The stored setting: ko, en or auto.</param>
/// <param name="DisplayName">How it is shown. Each language is named in itself.</param>
public sealed record LanguageChoice(string Value, string DisplayName);

/// <summary>The settings window: user preferences that used to need editing settings.json by hand.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly IHelpActions _actions;

    [ObservableProperty]
    private LanguageChoice _language;

    [ObservableProperty]
    private string _bridgePortText = string.Empty;

    [ObservableProperty]
    private string _error = string.Empty;

    /// <summary>Creates the view model.</summary>
    /// <param name="settings">The settings being edited. Changed only by <see cref="Apply"/>.</param>
    /// <param name="save">Writes the settings file.</param>
    /// <param name="paths">The data folders.</param>
    /// <param name="actions">Talks to Windows.</param>
    public SettingsViewModel(AppSettings settings, Action save, AppPaths paths, IHelpActions actions)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _settings = settings;
        _save = save;
        _actions = actions;
        DataFolder = paths.UserRoot;
        Languages =
        [
            new(Loc.Automatic, Loc.T("Windows 설정 따르기")),
            new(Loc.Korean, "한국어"), // NoLoc: each language is named in itself
            new(Loc.English, "English"),
        ];
        _language = Languages[0];
        OpenCommand = new RelayCommand(Open);
        DataFolderCommand = new RelayCommand(() => _actions.Open(DataFolder));
        Reset();
    }

    /// <summary>The languages offered.</summary>
    public IReadOnlyList<LanguageChoice> Languages { get; }

    /// <summary>Where logs, crash reports, settings and recovery copies are kept.</summary>
    public string DataFolder { get; }

    /// <summary>Opens the settings window.</summary>
    public IRelayCommand OpenCommand { get; }

    /// <summary>Opens the data folder.</summary>
    public IRelayCommand DataFolderCommand { get; }

    /// <summary>Shows the stored settings again, discarding edits.</summary>
    public void Reset()
    {
        Language = Languages.FirstOrDefault(l => string.Equals(l.Value, _settings.Language, StringComparison.OrdinalIgnoreCase)) ?? Languages[0];
        BridgePortText = _settings.BridgePort.ToString(CultureInfo.InvariantCulture);
        Error = string.Empty;
    }

    /// <summary>Checks and stores the edits.</summary>
    /// <returns>False when something is invalid; <see cref="Error"/> says what.</returns>
    public bool Apply()
    {
        if (!int.TryParse(BridgePortText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
        {
            Error = Loc.T("gRPC 포트는 1에서 65535 사이의 숫자여야 합니다.");
            return false;
        }

        var languageChanged = !string.Equals(_settings.Language, Language.Value, StringComparison.OrdinalIgnoreCase);
        _settings.Language = Language.Value;
        _settings.BridgePort = port;
        _save();
        Error = string.Empty;
        if (languageChanged)
        {
            _actions.Inform(Loc.T("언어"), Loc.T("VirtualVision을 다시 시작하면 바뀐 언어로 표시됩니다.") + "\nRestart VirtualVision to apply the new language.");
        }

        return true;
    }

    private void Open()
    {
        Reset();
        _actions.ShowSettings(this);
    }
}
