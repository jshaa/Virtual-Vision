using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VirtualVision.Infrastructure.Camera;
using VirtualVision.Infrastructure.Hosting;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.ViewModels;

/// <summary>A DVP image substitution mode or size policy.</summary>
/// <param name="Value">Value saved in dvp.vv.ini.</param>
/// <param name="DisplayName">Localized name.</param>
public sealed record DvpChoice(string Value, string DisplayName);

/// <summary>Configures the adapter for each external program, without connecting to any hardware itself.</summary>
public sealed partial class DvpSettingsViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly Func<string?> _source;
    private readonly Action<DvpSettingsViewModel> _show;

    [ObservableProperty] private string _programFolder = string.Empty;
    [ObservableProperty] private string _framesFolder = string.Empty;
    [ObservableProperty] private DvpChoice _mode;
    [ObservableProperty] private DvpChoice _sizePolicy;
    [ObservableProperty] private string _model = "DSR8KM";
    [ObservableProperty] private bool _loop = true;
    [ObservableProperty] private bool _recursive = true;
    [ObservableProperty] private string _status = string.Empty;
    [ObservableProperty] private string _error = string.Empty;

    /// <summary>Creates the screen and its injectable file and window actions.</summary>
    /// <param name="settings">Stores the last program folder.</param>
    /// <param name="save">Saves application preferences.</param>
    /// <param name="show">Opens the settings window.</param>
    /// <param name="source">Locates the native DLL; omitted in the application.</param>
    public DvpSettingsViewModel(AppSettings settings, Action save, Action<DvpSettingsViewModel> show, Func<string?>? source = null)
    {
        _settings = settings;
        _save = save;
        _show = show;
        _source = source ?? DvpInstaller.FindSource;
        Modes = [new("real", Loc.T("실카메라 연결 + 파일 영상 대체")), new("virtual", Loc.T("가상 카메라 + 파일 영상"))];
        SizePolicies = [new("exact", Loc.T("카메라와 크기가 다르면 오류")), new("fit", Loc.T("카메라 크기로 자르기 / 검정 채우기"))];
        _mode = Modes[0];
        _sizePolicy = SizePolicies[0];
        OpenCommand = new RelayCommand(() => { ReadStatus(); _show(this); });
        ApplyCommand = new RelayCommand(Apply);
        RemoveCommand = new RelayCommand(Remove);
        ReadStatusCommand = new RelayCommand(ReadStatus);
        ProgramFolder = settings.DvpProgramFolder;
    }

    /// <summary>Available camera modes.</summary>
    public IReadOnlyList<DvpChoice> Modes { get; }
    /// <summary>Available image size policies.</summary>
    public IReadOnlyList<DvpChoice> SizePolicies { get; }
    /// <summary>Models offered for a virtual camera. Real mode keeps the vendor identity.</summary>
    public IReadOnlyList<string> Models { get; } = ["DSR8KM", "DSR8KC"];
    /// <summary>True when the virtual identity can be edited.</summary>
    public bool IsVirtual => Mode.Value == "virtual";
    /// <summary>Opens the screen.</summary>
    public IRelayCommand OpenCommand { get; }
    /// <summary>Installs or updates the adapter and settings.</summary>
    public IRelayCommand ApplyCommand { get; }
    /// <summary>Restores the vendor DLL.</summary>
    public IRelayCommand RemoveCommand { get; }
    /// <summary>Reads settings from the selected external program.</summary>
    public IRelayCommand ReadStatusCommand { get; }

    partial void OnModeChanged(DvpChoice value) => OnPropertyChanged(nameof(IsVirtual));
    partial void OnProgramFolderChanged(string value) => ReadStatus();

    private void Apply()
    {
        Error = string.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(ProgramFolder) || !Directory.Exists(ProgramFolder))
                throw new ArgumentException(Loc.T("대상 프로그램의 실행 폴더를 선택하세요."));
            if (string.IsNullOrWhiteSpace(FramesFolder) || !Directory.Exists(FramesFolder))
                throw new ArgumentException(Loc.T("대체 이미지 폴더를 선택하세요."));
            var source = _source() ?? throw new IOException(Loc.T("DVP 대체 DLL을 찾을 수 없습니다. 배포 패키지의 dvp/x64 폴더를 확인하세요."));
            var settings = DvpInstaller.Status(ProgramFolder).Settings.ToDictionary(k => k.Key, v => v.Value, StringComparer.OrdinalIgnoreCase);
            settings["frames"] = Path.GetFullPath(FramesFolder);
            settings["mode"] = Mode.Value;
            settings["sizePolicy"] = SizePolicy.Value;
            settings["loop"] = Loop ? "true" : "false";
            settings["recursive"] = Recursive ? "true" : "false";
            settings["model"] = Model;
            if (IsVirtual) settings["friendlyName"] = Model + "-VirtualVision";
            // Real mode never starts synthetic clocks or a VirtualVision command connection.
            DvpInstaller.Install(ProgramFolder, source, settings);
            _settings.DvpProgramFolder = Path.GetFullPath(ProgramFolder);
            _save();
            Status = Loc.T("적용했습니다. 대상 프로그램을 다시 실행하면 설정이 적용됩니다.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Error = Loc.F("DVP 설정을 적용하지 못했습니다: {0}", ex.Message);
        }
    }

    private void Remove()
    {
        Error = string.Empty;
        try
        {
            if (string.IsNullOrWhiteSpace(ProgramFolder) || !Directory.Exists(ProgramFolder))
                throw new ArgumentException(Loc.T("대상 프로그램의 실행 폴더를 선택하세요."));
            var result = DvpInstaller.Uninstall(ProgramFolder);
            Status = result.Installed ? Loc.T("DVP 영상 대체 설정이 남아 있습니다.") : Loc.T("영상 대체를 해제했습니다. 대상 프로그램을 다시 실행하세요.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Error = Loc.F("DVP 설정을 적용하지 못했습니다: {0}", ex.Message);
        }
    }

    private void ReadStatus()
    {
        Error = string.Empty;
        if (string.IsNullOrWhiteSpace(ProgramFolder) || !Directory.Exists(ProgramFolder))
        { Status = Loc.T("대상 프로그램의 실행 폴더를 선택하세요."); return; }
        try
        {
            var status = DvpInstaller.Status(ProgramFolder);
            Status = status.Installed ? Loc.T("DVP 영상 대체가 설치되어 있습니다.") : Loc.T("DVP 영상 대체가 설치되어 있지 않습니다.");
            if (status.Settings.Count == 0) return;
            FramesFolder = status.Settings.GetValueOrDefault("frames", string.Empty);
            Mode = Modes.Single(m => m.Value == status.Settings.GetValueOrDefault("mode", "virtual"));
            SizePolicy = SizePolicies.Single(p => p.Value == status.Settings.GetValueOrDefault("sizePolicy", Mode.Value == "real" ? "exact" : "fit"));
            Loop = !string.Equals(status.Settings.GetValueOrDefault("loop"), "false", StringComparison.OrdinalIgnoreCase);
            Recursive = !string.Equals(status.Settings.GetValueOrDefault("recursive"), "false", StringComparison.OrdinalIgnoreCase);
            Model = status.Settings.GetValueOrDefault("model", "DSR8KM");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { Error = Loc.F("DVP 설정을 읽지 못했습니다: {0}", ex.Message); }
    }
}
