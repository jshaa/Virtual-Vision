using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.Input;
using VirtualVision.Infrastructure.Hosting;
using VirtualVision.Infrastructure.Licensing;
using VirtualVision.Infrastructure.Localization;
using VirtualVision.Services;

namespace VirtualVision.ViewModels;

/// <summary>
/// The help menu: which build this is, where the documents are, and how a tester reports a problem with everything
/// support needs attached.
/// </summary>
public sealed class HelpViewModel
{
    /// <summary>The user guide's document name.</summary>
    public const string UserGuide = "03-user-guide";

    /// <summary>The release notes' document name.</summary>
    public const string ReleaseNotes = "release-notes";

    /// <summary>The MX Component tutorial's document name.</summary>
    public const string Tutorial = "09-tutorial-mx";

    private readonly ProductInfo _product;
    private readonly AppPaths _paths;
    private readonly ProductFiles _files;
    private readonly IHelpActions _actions;
    private readonly Func<DiagnosticsContext> _context;
    private readonly Func<string?> _currentProject;
    private readonly Action<string> _saveLanguage;
    private readonly Func<string, LicenseInstallResult>? _installLicense;
    private readonly Func<Task<UpdateCheck>>? _checkUpdates;
    private readonly string _license;
    private readonly string _machineId;
    private readonly string _testPeriod;

    /// <summary>Creates the view model.</summary>
    /// <param name="product">The build.</param>
    /// <param name="license">The license state, as shown to the user.</param>
    /// <param name="machineId">This PC's license id.</param>
    /// <param name="testPeriod">The test period notice, or empty.</param>
    /// <param name="paths">The data folders.</param>
    /// <param name="files">Finds shipped documents.</param>
    /// <param name="actions">Talks to Windows.</param>
    /// <param name="context">Collects the running state for a diagnostics file.</param>
    /// <param name="currentProject">The open project file, or null.</param>
    /// <param name="saveLanguage">Stores the language setting.</param>
    /// <param name="installLicense">Checks and installs a license file, or null when this build cannot install one.</param>
    /// <param name="checkUpdates">Reads the update feed, or null to say only that no feed is set.</param>
    public HelpViewModel(
        ProductInfo product,
        string license,
        string machineId,
        string testPeriod,
        AppPaths paths,
        ProductFiles files,
        IHelpActions actions,
        Func<DiagnosticsContext> context,
        Func<string?> currentProject,
        Action<string> saveLanguage,
        Func<string, LicenseInstallResult>? installLicense = null,
        Func<Task<UpdateCheck>>? checkUpdates = null)
    {
        _product = product;
        _license = license;
        _machineId = machineId;
        _testPeriod = testPeriod;
        _paths = paths;
        _files = files;
        _actions = actions;
        _context = context;
        _currentProject = currentProject;
        _saveLanguage = saveLanguage;
        _installLicense = installLicense;
        _checkUpdates = checkUpdates;

        AboutCommand = new RelayCommand(() => _actions.ShowAbout(this));
        UserGuideCommand = new RelayCommand(() => OpenDocument(UserGuide));
        ReleaseNotesCommand = new RelayCommand(() => OpenDocument(ReleaseNotes));
        TutorialCommand = new RelayCommand(() => OpenDocument(Tutorial));
        ReportProblemCommand = new RelayCommand(ReportProblem);
        ExportDiagnosticsCommand = new RelayCommand(() => ExportDiagnostics());
        NoticesCommand = new RelayCommand(OpenNotices);
        DataFolderCommand = new RelayCommand(() => _actions.Open(_paths.UserRoot));
        CopyAboutCommand = new RelayCommand(() => _actions.Copy(AboutText));
        LanguageCommand = new RelayCommand<string>(SetLanguage);
        CopyMachineIdCommand = new RelayCommand(() => _actions.Copy(_machineId));
        InstallLicenseCommand = new RelayCommand(() => InstallLicense());
        CheckUpdatesCommand = new AsyncRelayCommand(CheckUpdatesAsync);
    }

    /// <summary>Checks for a newer build and offers its download page. Only when the user asks.</summary>
    public IAsyncRelayCommand CheckUpdatesCommand { get; }

    /// <summary>Checks for a newer build and offers to open its download page.</summary>
    /// <returns>The result.</returns>
    public async Task<UpdateCheck> CheckUpdatesAsync()
    {
        var result = _checkUpdates is null
            ? new UpdateCheck(UpdateState.NotConfigured, null, UpdateChecker.NotConfiguredMessage(_product))
            : await _checkUpdates().ConfigureAwait(true);
        if (result.State == UpdateState.Available && result.Feed is { } feed)
        {
            if (_actions.Confirm(Loc.T("새 버전 확인"), result.Message + "\n\n" + Loc.T("다운로드 페이지를 열까요?")))
            {
                _actions.Open(feed.Download);
            }
        }
        else
        {
            _actions.Inform(Loc.T("새 버전 확인"), result.Message);
        }

        return result;
    }

    /// <summary>Copies this PC's id, which the vendor needs to issue a license locked to it.</summary>
    public IRelayCommand CopyMachineIdCommand { get; }

    /// <summary>Asks for a license file, checks it and installs it.</summary>
    public IRelayCommand InstallLicenseCommand { get; }

    /// <summary>Asks for a license file and installs it when it is valid for this PC.</summary>
    /// <returns>The result, or null when cancelled.</returns>
    public LicenseInstallResult? InstallLicense()
    {
        if (_installLicense is null)
        {
            return null;
        }

        var file = _actions.PickFileToOpen(Loc.T("라이선스 파일 설치"), Loc.T("VirtualVision 라이선스 (*.vvlic)|*.vvlic|모든 파일 (*.*)|*.*"));
        if (file is null)
        {
            return null;
        }

        var result = _installLicense(file);
        _actions.Inform(Loc.T("라이선스"), result.Message);
        return result;
    }

    /// <summary>Shows the about window.</summary>
    public IRelayCommand AboutCommand { get; }

    /// <summary>Opens the user guide.</summary>
    public IRelayCommand UserGuideCommand { get; }

    /// <summary>Opens the release notes.</summary>
    public IRelayCommand ReleaseNotesCommand { get; }

    /// <summary>Opens the tutorial on testing an MX Component program without the equipment.</summary>
    public IRelayCommand TutorialCommand { get; }

    /// <summary>Explains how to report a problem, then offers to create the diagnostics file.</summary>
    public IRelayCommand ReportProblemCommand { get; }

    /// <summary>Creates a diagnostics file.</summary>
    public IRelayCommand ExportDiagnosticsCommand { get; }

    /// <summary>Opens the open source notices.</summary>
    public IRelayCommand NoticesCommand { get; }

    /// <summary>Opens the folder with logs, crash reports and settings.</summary>
    public IRelayCommand DataFolderCommand { get; }

    /// <summary>Copies the about text, for pasting into a report.</summary>
    public IRelayCommand CopyAboutCommand { get; }

    /// <summary>Changes the screen language: ko, en or auto. Applied at the next start.</summary>
    public IRelayCommand<string> LanguageCommand { get; }

    /// <summary>Everything that identifies this build and PC, one item per line.</summary>
    public string AboutText
    {
        get
        {
            var text = new StringBuilder();
            void Line(string name, string? value) => text.AppendLine(CultureInfo.InvariantCulture, $"{name}: {value}");
            Line(Loc.T("버전"), _product.DisplayVersion);
            Line(Loc.T("채널"), _product.IsTestBuild ? Loc.T("테스트 버전") : _product.IsSoldBuild ? Loc.T("정식 버전") : _product.Channel);
            if (_product.BuildDate is { } built)
            {
                Line(Loc.T("빌드 날짜"), built.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }

            if (_product.TestExpires is { } expires)
            {
                Line(Loc.T("사용 기한"), expires.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }

            Line(Loc.T("라이선스"), _license);
            Line(Loc.T("PC ID"), _machineId);
            Line(Loc.T("문제 보고"), SupportDestination);
            Line(Loc.T("데이터 폴더"), _paths.UserRoot);
            Line("Windows", Environment.OSVersion.VersionString);
            Line(".NET", Environment.Version.ToString());
            if (_testPeriod.Length > 0)
            {
                text.AppendLine().AppendLine(_testPeriod);
            }

            return text.ToString().TrimEnd();
        }
    }

    /// <summary>Where problem reports go: the build's support contact, else whoever the user got this copy from.</summary>
    private string SupportDestination => _product.SupportContact
        ?? (_product.IsSoldBuild ? Loc.T("VirtualVision 판매처") : Loc.T("테스트 버전을 전달한 담당자"));

    /// <summary>Creates a diagnostics file after showing what it contains, then shows it in Explorer.</summary>
    /// <returns>The file, or null when cancelled or failed.</returns>
    public string? ExportDiagnostics()
    {
        if (!_actions.Confirm(Loc.T("진단 정보 내보내기"), DiagnosticsBundle.ContentNotice + "\n\n" + Loc.T("계속할까요?")))
        {
            return null;
        }

        var project = _currentProject();
        var includeProject = project is not null
            && _actions.Confirm(Loc.T("진단 정보 내보내기"), Loc.F("현재 프로젝트 파일도 넣을까요? 문제를 재현하는 데 도움이 됩니다.\n{0}", project));
        var path = _actions.PickFileToSave(Loc.T("진단 정보 저장"), Loc.T("ZIP 파일 (*.zip)|*.zip"), DiagnosticsBundle.DefaultFileName(DateTime.Now));
        if (path is null)
        {
            return null;
        }

        try
        {
            DiagnosticsBundle.Create(path, _paths, _product, _context(), includeProject ? project : null, DateTime.Now);
            _actions.Reveal(path);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _actions.Inform(Loc.T("진단 정보를 만들 수 없습니다"), ex.Message);
            return null;
        }
    }

    private void ReportProblem()
    {
        var destination = SupportDestination;
        var message = Loc.F("문제를 알려 주셔서 감사합니다.\n\n1. 진단 정보 파일을 만듭니다. 버전, 설정, 최근 로그가 들어 있어 원인을 찾는 데 필요합니다.\n2. 무엇을 하다가 어떤 일이 생겼는지 적고, 진단 정보 파일과 함께 다음으로 보내 주세요: {0}\n\n지금 진단 정보 파일을 만들까요?", destination);
        if (_actions.Confirm(Loc.T("문제 보고"), message))
        {
            ExportDiagnostics();
        }
    }

    private void OpenDocument(string name)
    {
        if (_files.Document(name, Loc.Language) is { } path)
        {
            _actions.Open(path);
        }
        else
        {
            _actions.Inform(Loc.T("문서를 찾을 수 없습니다"), Loc.F("설치 폴더에 문서가 없습니다: {0}", name));
        }
    }

    private void OpenNotices()
    {
        if (_files.ThirdPartyNotices() is { } path)
        {
            _actions.Open(path);
        }
        else
        {
            _actions.Inform(Loc.T("문서를 찾을 수 없습니다"), Loc.F("설치 폴더에 문서가 없습니다: {0}", "THIRD-PARTY-NOTICES.txt"));
        }
    }

    private void SetLanguage(string? language)
    {
        _saveLanguage(LanguageChange.Normalize(language));
        LanguageChange.AnnounceRestart(_actions);
    }
}
