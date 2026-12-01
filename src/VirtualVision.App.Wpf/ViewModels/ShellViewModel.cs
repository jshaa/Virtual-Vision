using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VirtualVision.Abstractions;
using VirtualVision.Application.Cad;
using VirtualVision.Application.Importing;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Running;
using VirtualVision.Application.Scenarios;
using VirtualVision.Engine;
using VirtualVision.Infrastructure.Plugins;
using VirtualVision.Services;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.ViewModels;

/// <summary>What the workbench is being used for.</summary>
public enum WorkMode
{
    /// <summary>Editing the layout. Nothing is running.</summary>
    Design,

    /// <summary>Operating devices by hand while the simulation runs.</summary>
    Manual,

    /// <summary>Running scenarios and measuring tact.</summary>
    Auto,
}

/// <summary>A palette entry.</summary>
/// <param name="Type">The device type it creates.</param>
public sealed record PaletteItem(DeviceTypeDescriptor Type)
{
    /// <summary>The type's name in the screen language. Plugins name their types in Korean.</summary>
    public string DisplayName => Loc.T(Type.DisplayName);
}

/// <summary>A project offered on the start page.</summary>
/// <param name="Name">The file name without extension.</param>
/// <param name="Path">The project file.</param>
public sealed record StartItem(string Name, string Path);

/// <summary>A palette section.</summary>
/// <param name="Title">The section title.</param>
/// <param name="Items">The entries.</param>
public sealed record PaletteGroup(string Title, IReadOnlyList<PaletteItem> Items);

/// <summary>One line in a log panel.</summary>
/// <param name="Time">Simulation time.</param>
/// <param name="Source">Who reported it.</param>
/// <param name="Kind">What kind of event it is.</param>
/// <param name="Detail">Details.</param>
/// <param name="Severity">Its severity.</param>
public sealed record LogLine(string Time, string Source, string Kind, string Detail, SimEventSeverity Severity);

/// <summary>A clock mode choice for the toolbar.</summary>
/// <param name="Mode">The mode.</param>
/// <param name="DisplayName">Its label.</param>
public sealed record ClockChoice(ClockMode Mode, string DisplayName);

/// <summary>
/// The main screen's state and commands. Holds no UI types, so it can be tested without a window. The window calls
/// <see cref="TickAsync"/> on a timer, and that is the only place engine output reaches the display: a slow UI can
/// therefore never slow the simulation.
/// </summary>
public sealed partial class ShellViewModel : ObservableObject, IAsyncDisposable
{
    /// <summary>Filter for project file dialogs.</summary>
    public static string ProjectFilter => Loc.T("VirtualVision 프로젝트 (*.vvproj)|*.vvproj|모든 파일 (*.*)|*.*");

    private static string ScenarioFilter => Loc.T("시나리오 (*.json)|*.json|모든 파일 (*.*)|*.*");
    private static string ReportFilter => Loc.T("HTML 리포트 (*.html)|*.html");
    private static string LogFilter => Loc.T("텍스트 파일 (*.txt)|*.txt");
    private const int MaxLogLines = 2000;
    private const double PlacementGapMm = 300;
    private const int MaxLinesPerTick = 300;
    private const double StatisticsIntervalTicks = 10;

    private readonly DriverRegistry _registry;
    private readonly RunController _controller;
    private readonly IUserDialogs _dialogs;
    private readonly string _licenseText;
    private readonly ConcurrentQueue<CycleResult> _finishedCycles = new();
    private readonly ConcurrentQueue<string> _pendingScenarioEnd = new();
    private readonly List<string> _allLogLines = [];
    private EventPump? _pump;
    private string _connectionSummary = string.Empty;
    private ProjectEditor _editor = new(new ProjectDefinition());
    private int _ticksSinceStatistics;
    private bool _statisticsDirty;
    private bool _syncingSelection;
    private bool _busy;
    private string? _scenarioName;

    [ObservableProperty]
    private DeviceItemViewModel? _selectedDevice;

    [ObservableProperty]
    private string _simTimeText = "00:00:00.000";

    [ObservableProperty]
    private string _statusText = Loc.T("준비");

    [ObservableProperty]
    private string _jitterText = string.Empty;

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private bool _isPaused;

    [ObservableProperty]
    private double _rate = 1.0;

    [ObservableProperty]
    private ClockChoice _selectedClock;

    [ObservableProperty]
    private string _scenarioPath = string.Empty;

    [ObservableProperty]
    private string _scenarioText = string.Empty;

    private bool _scenarioFromForm;

    /// <summary>The scenario text as last opened or saved, to tell whether there are unsaved edits.</summary>
    private string _scenarioSavedText = string.Empty;

    [ObservableProperty]
    private string _scenarioCycles = string.Empty;

    [ObservableProperty]
    private string _scenarioStatus = string.Empty;

    [ObservableProperty]
    private bool _isScenarioRunning;

    [ObservableProperty]
    private string _externalAddress = Loc.T("실행 중이 아닙니다");

    [ObservableProperty]
    private bool _isCadBusy;

    [ObservableProperty]
    private string _bottomInfo = string.Empty;

    [ObservableProperty]
    private int _workingCount;

    [ObservableProperty]
    private int _abnormalCount;

    [ObservableProperty]
    private int _notWorkingCount;

    [ObservableProperty]
    private string _selectionSummary = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string _noticeText = string.Empty;

    private WorkMode _mode = WorkMode.Design;
    private bool _startDismissed;
    private int _autosavedRevision = -1;
    private DateTime _lastAutosaveUtc = DateTime.MinValue;

    /// <summary>Creates the view model.</summary>
    /// <param name="registry">The available device types.</param>
    /// <param name="controller">Starts and stops runs.</param>
    /// <param name="dialogs">Asks the user things.</param>
    /// <param name="pluginFailures">Plugins that failed to load, to show as alarms.</param>
    /// <param name="cad">Reads CAD files.</param>
    /// <param name="licenseText">Edition text for the title bar.</param>
    public ShellViewModel(DriverRegistry registry, RunController controller, IUserDialogs dialogs, IReadOnlyList<PluginLoadFailure> pluginFailures, CadLibrary cad, string licenseText = "")
    {
        Cad = cad;
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(pluginFailures);
        _registry = registry;
        _controller = controller;
        _dialogs = dialogs;
        _licenseText = licenseText;

        Palette = registry.DeviceTypes
            .GroupBy(t => t.Category)
            .OrderBy(g => g.Key)
            .Select(g => new PaletteGroup(CategoryTitle(g.Key), g.Select(t => new PaletteItem(t)).ToList()))
            .ToList();
        ClockChoices = [new(ClockMode.RealTime, Loc.T("실시간")), new(ClockMode.AsFastAsPossible, Loc.T("최대 속도")), new(ClockMode.Lockstep, "Lockstep")];
        _selectedClock = ClockChoices[0];
        Rates = [0.1, 0.5, 1, 2, 5, 10];

        NewProjectCommand = new RelayCommand(NewProject);
        OpenProjectCommand = new RelayCommand(() => OpenProject());
        SaveProjectCommand = new RelayCommand(() => SaveProject());
        SaveProjectAsCommand = new RelayCommand(() => SaveProjectAs());
        ImportLegacyCommand = new RelayCommand(ImportLegacy);
        ImportSourceCommand = new RelayCommand(ImportSource);
        UndoCommand = new RelayCommand(() => _editor.Undo(), () => CanEditLayout && _editor.CanUndo);
        RedoCommand = new RelayCommand(() => _editor.Redo(), () => CanEditLayout && _editor.CanRedo);
        DeleteSelectedCommand = new RelayCommand(DeleteSelected, () => CanEditLayout && Devices.Any(d => d.IsSelected));
        AddDeviceCommand = new RelayCommand<PaletteItem>(AddDeviceFromPalette, _ => CanEditLayout);
        StartCommand = new AsyncRelayCommand(StartAsync, () => !IsRunning && !_busy);
        StopCommand = new AsyncRelayCommand(StopAsync, () => IsRunning && !_busy);
        PauseCommand = new RelayCommand(TogglePause, () => IsRunning);
        BrowseScenarioCommand = new RelayCommand(BrowseScenario);
        SaveScenarioCommand = new RelayCommand(SaveScenario);
        ValidateScenarioCommand = new RelayCommand(() => ParseScenario());
        RunScenarioCommand = new AsyncRelayCommand(RunScenarioAsync, () => !IsScenarioRunning && !_busy);
        // The reason is recorded in the trace, which must be identical in every language, so it is never translated.
        AbortScenarioCommand = new RelayCommand(() => _controller.AbortScenario("사용자 중단" /* NoLoc */), () => IsScenarioRunning);
        SaveReportCommand = new RelayCommand(SaveReport, () => Tact.Latest is not null);
        SaveLogCommand = new RelayCommand(SaveLog);
        ClearLogCommand = new RelayCommand(ClearLogs);
        ScenarioEditor = new ScenarioEditorViewModel(() => Devices.Select(d => d.Id).ToList());
        ScenarioEditor.Changed += json =>
        {
            _scenarioFromForm = true;
            try
            {
                ScenarioText = json;
            }
            finally
            {
                _scenarioFromForm = false;
            }
        };
        NewScenarioCommand = new RelayCommand(NewScenario);
        CheckConnectionsCommand = new RelayCommand(CheckConnections);
        CopyConnectionsCommand = new RelayCommand(() => CopyText?.Invoke(ConnectionSummary + Environment.NewLine + ConnectionCheck.Describe(ConnectionFindings)), () => ConnectionFindings.Count > 0);
        ArmFaultCommand = new AsyncRelayCommand(ArmFaultAsync, () => IsRunning && SelectedDevice is not null);
        ClearFaultsCommand = new AsyncRelayCommand(ClearFaultsAsync, () => IsRunning && SelectedDevice is not null);
        ImportCadCommand = new AsyncRelayCommand(ImportCadAsNewDeviceAsync, () => CanEditLayout && !IsCadBusy);
        LoadModelCommand = new AsyncRelayCommand(LoadModelAsync, () => CanEditLayout && !IsCadBusy && SelectedDevice is not null);
        EditModelCommand = new AsyncRelayCommand(EditModelAsync, () => CanEditLayout && !IsCadBusy && SelectedDevice?.Definition.Model is not null);
        ClearModelCommand = new RelayCommand(ClearModel, () => CanEditLayout && SelectedDevice?.Definition.Model is not null);
        OpenStartItemCommand = new RelayCommand<StartItem>(item =>
        {
            if (item is not null && ConfirmDiscardChanges())
            {
                OpenProjectFile(item.Path);
            }
        });
        DismissStartCommand = new RelayCommand(() =>
        {
            _startDismissed = true;
            OnPropertyChanged(nameof(ShowStartPage));
        });

        foreach (var failure in pluginFailures)
        {
            AddAlarm("plugin", Path.GetFileName(failure.Directory), failure.Reason, SimEventSeverity.Error);
        }

        foreach (var conflict in registry.Conflicts)
        {
            AddAlarm("plugin", "registry", conflict, SimEventSeverity.Warning);
        }

        AttachEditor(_editor);
    }

    /// <summary>Raised when anything drawn on the canvas or in the 3D view may have changed.</summary>
    public event Action? LayoutChanged;

    /// <summary>Raised when the device list is replaced, so views can frame the new layout.</summary>
    public event Action? ProjectReplaced;

    /// <summary>Raised with the file path when a project file is opened or saved, for the recent projects list.</summary>
    public event Action<string>? ProjectOpened;

    /// <summary>The placed devices.</summary>
    public ObservableCollection<DeviceItemViewModel> Devices { get; } = [];

    /// <summary>The device palette.</summary>
    public IReadOnlyList<PaletteGroup> Palette { get; }

    /// <summary>All events.</summary>
    public ObservableCollection<LogLine> Logs { get; } = [];

    /// <summary>Communication traffic only.</summary>
    public ObservableCollection<LogLine> Traffic { get; } = [];

    /// <summary>Warnings and errors.</summary>
    public ObservableCollection<LogLine> Alarms { get; } = [];

    /// <summary>Layout problems.</summary>
    public ObservableCollection<string> LayoutIssues { get; } = [];

    /// <summary>Where each device can be reached from outside.</summary>
    public ObservableCollection<string> Endpoints { get; } = [];

    /// <summary>The scenario as a form. It writes <see cref="ScenarioText"/>, and reloads when the text is edited by hand.</summary>
    public ScenarioEditorViewModel ScenarioEditor { get; }

    /// <summary>Starts an empty scenario, offering to save unsaved edits first. It is saved under a new name.</summary>
    public IRelayCommand NewScenarioCommand { get; }

    /// <summary>The last connection check, one row per connection point.</summary>
    public ObservableCollection<ConnectionFinding> ConnectionFindings { get; } = [];

    /// <summary>When the connection check last ran and what it found, or empty before the first check.</summary>
    public string ConnectionSummary
    {
        get => _connectionSummary;
        private set => SetProperty(ref _connectionSummary, value);
    }

    /// <summary>Checks why programs can or cannot reach the virtual devices.</summary>
    public IRelayCommand CheckConnectionsCommand { get; }

    /// <summary>Copies the last connection check, for a problem report.</summary>
    public IRelayCommand CopyConnectionsCommand { get; }

    /// <summary>The gRPC port from the settings. Set by the application.</summary>
    public Func<int>? BridgePort { get; set; }

    /// <summary>Where MX Component programs are routed, or null when it cannot be read. Set by the application.</summary>
    public Func<MxRoutes?>? MxRoutes { get; set; }

    /// <summary>Puts text on the clipboard. Set by the application.</summary>
    public Action<string>? CopyText { get; set; }

    /// <summary>Reads the network for the connection check. Replaced in tests.</summary>
    public INetworkProbe NetworkProbe { get; set; } = new SystemNetworkProbe();

    /// <summary>The tact dashboard.</summary>
    public TactViewModel Tact { get; } = new();

    /// <summary>The clock mode choices.</summary>
    public IReadOnlyList<ClockChoice> ClockChoices { get; }

    /// <summary>The speed choices.</summary>
    public IReadOnlyList<double> Rates { get; }

    /// <summary>Reads CAD files.</summary>
    public CadLibrary Cad { get; }

    /// <summary>Starts an empty project.</summary>
    public IRelayCommand NewProjectCommand { get; }

    /// <summary>Opens a project file.</summary>
    public IRelayCommand OpenProjectCommand { get; }

    /// <summary>Saves the project.</summary>
    public IRelayCommand SaveProjectCommand { get; }

    /// <summary>Saves the project under a new name.</summary>
    public IRelayCommand SaveProjectAsCommand { get; }

    /// <summary>Imports a legacy config.json.</summary>
    public IRelayCommand ImportLegacyCommand { get; }

    /// <summary>Drafts a project and scenarios from the C# source of a program under test.</summary>
    public IRelayCommand ImportSourceCommand { get; }

    /// <summary>Undoes the last edit.</summary>
    public IRelayCommand UndoCommand { get; }

    /// <summary>Redoes the last undone edit.</summary>
    public IRelayCommand RedoCommand { get; }

    /// <summary>Deletes the selected devices.</summary>
    public IRelayCommand DeleteSelectedCommand { get; }

    /// <summary>Adds a device from the palette.</summary>
    public IRelayCommand<PaletteItem> AddDeviceCommand { get; }

    /// <summary>Starts the simulation.</summary>
    public IAsyncRelayCommand StartCommand { get; }

    /// <summary>Stops the simulation.</summary>
    public IAsyncRelayCommand StopCommand { get; }

    /// <summary>Pauses or resumes the simulation.</summary>
    public IRelayCommand PauseCommand { get; }

    /// <summary>Opens a scenario file.</summary>
    public IRelayCommand BrowseScenarioCommand { get; }

    /// <summary>Saves the scenario text.</summary>
    public IRelayCommand SaveScenarioCommand { get; }

    /// <summary>Checks the scenario text.</summary>
    public IRelayCommand ValidateScenarioCommand { get; }

    /// <summary>Runs the scenario.</summary>
    public IAsyncRelayCommand RunScenarioCommand { get; }

    /// <summary>Aborts the running scenario.</summary>
    public IRelayCommand AbortScenarioCommand { get; }

    /// <summary>Saves a report of the last run.</summary>
    public IRelayCommand SaveReportCommand { get; }

    /// <summary>Saves the event log.</summary>
    public IRelayCommand SaveLogCommand { get; }

    /// <summary>Clears the log panels.</summary>
    public IRelayCommand ClearLogCommand { get; }

    /// <summary>Arms the fault described in the properties panel.</summary>
    public IAsyncRelayCommand ArmFaultCommand { get; }

    /// <summary>Disarms the selected device's faults.</summary>
    public IAsyncRelayCommand ClearFaultsCommand { get; }

    /// <summary>Places a new device from a CAD file.</summary>
    public IAsyncRelayCommand ImportCadCommand { get; }

    /// <summary>Replaces the selected device's CAD model.</summary>
    public IAsyncRelayCommand LoadModelCommand { get; }

    /// <summary>Changes the unit or orientation of the selected device's CAD model.</summary>
    public IAsyncRelayCommand EditModelCommand { get; }

    /// <summary>Returns the selected device to its default shape.</summary>
    public IRelayCommand ClearModelCommand { get; }

    /// <summary>The project being edited.</summary>
    public ProjectEditor Editor => _editor;

    /// <summary>Keeps copies of unsaved work for recovery after a crash. Null turns autosave off. Set once at startup.</summary>
    public RecoveryStore? Recovery { get; set; }

    /// <summary>How often unsaved changes are copied for recovery.</summary>
    public TimeSpan AutosaveInterval { get; set; } = TimeSpan.FromMinutes(1);

    /// <summary>The settings window. Set once at startup.</summary>
    public SettingsViewModel? Settings { get; set; }

    /// <summary>Per-program DVP image substitution settings. Set once at startup.</summary>
    public DvpSettingsViewModel? Dvp { get; set; }

    /// <summary>The help menu. Set once at startup.</summary>
    public HelpViewModel? Help { get; set; }

    /// <summary>Recently opened projects that still exist, newest first.</summary>
    public ObservableCollection<StartItem> RecentProjects { get; } = [];

    /// <summary>The sample projects shipped with the product.</summary>
    public ObservableCollection<StartItem> SampleProjects { get; } = [];

    /// <summary>True when there are recent projects to list.</summary>
    public bool HasRecentProjects => RecentProjects.Count > 0;

    /// <summary>
    /// True while the start page covers the canvas: at startup with nothing opened, until the user opens a project, adds a
    /// device or chooses to start empty.
    /// </summary>
    public bool ShowStartPage => !_startDismissed && _editor.FilePath is null && Devices.Count == 0;

    /// <summary>Opens a project listed on the start page.</summary>
    public IRelayCommand<StartItem> OpenStartItemCommand { get; }

    /// <summary>Closes the start page and starts with an empty layout.</summary>
    public IRelayCommand DismissStartCommand { get; }

    /// <summary>True while the layout may be edited.</summary>
    public bool CanEditLayout => !IsRunning;

    /// <summary>True when <see cref="NoticeText"/> should be shown above the workspace.</summary>
    public bool HasNotice => NoticeText.Length > 0;

    /// <summary>
    /// Why simulations may not run, such as an ended test period, or null when they may. Projects still open, edit and
    /// save, so no work is lost.
    /// </summary>
    public string? RunBlockedReason { get; set; }

    /// <summary>
    /// Asked each time a run is about to start, and returns why it may not, or null. Checked at that moment rather than at
    /// startup, so an application left open past a test build's last day stops running new simulations.
    /// </summary>
    public Func<string?>? RunCheck { get; set; }

    /// <summary>The window title.</summary>
    public string WindowTitle
    {
        get
        {
            var name = _editor.Project.Name + (_editor.IsDirty ? " *" : string.Empty);
            return string.IsNullOrEmpty(_licenseText) ? $"VirtualVision - {name}" : $"VirtualVision - {name} [{_licenseText}]";
        }
    }

    /// <summary>The work mode. Changing it stops any active run first.</summary>
    public WorkMode Mode
    {
        get => _mode;
        set
        {
            if (_mode != value)
            {
                _mode = value;
                OnPropertyChanged();
                _ = SwitchModeAsync();
            }
        }
    }

    /// <summary>Adds a device where it was dropped on the canvas.</summary>
    /// <param name="typeId">The device type id.</param>
    /// <param name="xMm">Position along X.</param>
    /// <param name="yMm">Position along Y.</param>
    public void AddDeviceAt(string typeId, double xMm, double yMm)
    {
        if (!CanEditLayout)
        {
            return;
        }

        var type = _registry.DeviceTypes.FirstOrDefault(t => t.Id == typeId);
        if (type is null)
        {
            return;
        }

        var device = _editor.AddDevice(type, xMm, yMm);
        SelectOnly(device.Id);
    }

    /// <summary>Selects one device, or nothing.</summary>
    /// <param name="deviceId">The device to select, or null to clear.</param>
    public void SelectOnly(string? deviceId)
    {
        _syncingSelection = true;
        foreach (var device in Devices)
        {
            device.IsSelected = device.Id == deviceId;
        }

        _syncingSelection = false;
        UpdateSelection();
    }

    /// <summary>Sets the selection to exactly these devices.</summary>
    /// <param name="deviceIds">The devices to select.</param>
    public void SelectMany(IEnumerable<string> deviceIds)
    {
        var wanted = deviceIds.ToHashSet(StringComparer.Ordinal);
        _syncingSelection = true;
        foreach (var device in Devices)
        {
            device.IsSelected = wanted.Contains(device.Id);
        }

        _syncingSelection = false;
        UpdateSelection();
    }

    /// <summary>Moves the selected devices by an offset as one undoable step.</summary>
    /// <param name="dxMm">Offset along X.</param>
    /// <param name="dyMm">Offset along Y.</param>
    /// <param name="snapMm">Grid to snap the moved devices to. Zero disables snapping.</param>
    public void MoveSelected(double dxMm, double dyMm, double snapMm)
    {
        if (!CanEditLayout || (dxMm == 0 && dyMm == 0))
        {
            return;
        }

        var poses = new Dictionary<string, Pose>();
        foreach (var device in Devices.Where(d => d.IsSelected))
        {
            var pose = device.Definition.Pose.Clone();
            pose.X = Snap(pose.X + dxMm, snapMm);
            pose.Y = Snap(pose.Y + dyMm, snapMm);
            poses[device.Id] = pose;
        }

        _editor.SetPoses(poses);
    }

    /// <summary>Turns the selected devices to an absolute rotation as one undoable step, as the 2D rotation handle does.</summary>
    /// <param name="degrees">The rotation, in degrees. Any value is accepted and stored as 0 to 360.</param>
    public void SetSelectedYaw(double degrees)
    {
        if (!CanEditLayout || !double.IsFinite(degrees))
        {
            return;
        }

        var yaw = ((degrees % 360) + 360) % 360;
        var poses = new Dictionary<string, Pose>();
        foreach (var device in Devices.Where(d => d.IsSelected && d.YawDeg != yaw))
        {
            var pose = device.Definition.Pose.Clone();
            pose.YawDeg = yaw;
            poses[device.Id] = pose;
        }

        if (poses.Count > 0)
        {
            _editor.SetPoses(poses, Loc.T("회전"));
        }
    }

    /// <summary>Rotates the selected devices as one undoable step.</summary>
    /// <param name="degrees">The rotation to add.</param>
    public void RotateSelected(double degrees)
    {
        if (!CanEditLayout)
        {
            return;
        }

        var poses = new Dictionary<string, Pose>();
        foreach (var device in Devices.Where(d => d.IsSelected))
        {
            var pose = device.Definition.Pose.Clone();
            pose.YawDeg = ((pose.YawDeg + degrees) % 360 + 360) % 360;
            poses[device.Id] = pose;
        }

        if (poses.Count > 0)
        {
            _editor.SetPoses(poses, Loc.T("회전"));
        }
    }

    /// <summary>Opens a project file directly, such as from the command line.</summary>
    /// <param name="path">The file.</param>
    /// <returns>True when it opened.</returns>
    public bool OpenProjectFile(string path)
    {
        try
        {
            var project = ProjectStore.Load(path);
            ReplaceProject(new ProjectEditor(project, path));
            ProjectOpened?.Invoke(path);
            return true;
        }
        catch (Exception ex) when (ex is DefinitionException or IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError(Loc.T("프로젝트를 열 수 없습니다"), ex.Message);
            return false;
        }
    }

    /// <summary>Loads a scenario file directly.</summary>
    /// <param name="path">The file.</param>
    public void LoadScenarioFile(string path)
    {
        try
        {
            ScenarioText = File.ReadAllText(path);
            ScenarioPath = path;
            _scenarioSavedText = ScenarioText;
            ScenarioStatus = string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError(Loc.T("시나리오를 열 수 없습니다"), ex.Message);
        }
    }

    /// <summary>Moves engine output to the display. Called by the window's timer on the UI thread.</summary>
    /// <returns>A task that completes when the display is up to date.</returns>
    public async Task TickAsync()
    {
        DrainEvents();
        DrainCycles();
        DrainScenarioEnd();

        if (_controller.IsRunning)
        {
            try
            {
                var snapshot = await _controller.SnapshotAsync();
                ApplySnapshot(snapshot);
            }
            catch (InvalidOperationException)
            {
                // The run stopped while the snapshot was on its way.
            }
        }

        AutosaveIfDue(DateTime.UtcNow);
    }

    /// <summary>Copies unsaved changes for recovery when the interval has passed since the last copy.</summary>
    /// <param name="utcNow">The current time.</param>
    /// <returns>True when a copy was written.</returns>
    public bool AutosaveIfDue(DateTime utcNow)
    {
        if (Recovery is null || !_editor.IsDirty || _editor.Revision == _autosavedRevision || utcNow - _lastAutosaveUtc < AutosaveInterval)
        {
            return false;
        }

        try
        {
            Recovery.Save(_editor.Project, _editor.FilePath, utcNow);
            _autosavedRevision = _editor.Revision;
            _lastAutosaveUtc = utcNow;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Never interrupt work for this. Try again at the next interval.
            _lastAutosaveUtc = utcNow;
            AddAlarm("autosave", Loc.T("자동 저장 실패"), ex.Message, SimEventSeverity.Warning);
            return false;
        }
    }

    /// <summary>Reopens a project from its recovery copy, with its changes marked unsaved and under its original file.</summary>
    /// <param name="entry">The copy.</param>
    /// <returns>True when it opened.</returns>
    public bool RestoreRecovery(RecoveryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        try
        {
            var editor = new ProjectEditor(RecoveryStore.Load(entry), entry.OriginalPath);
            ReplaceProject(editor);
            editor.MarkUnsaved();

            // The copy belongs to the run that crashed; this run keeps its own from now on.
            Recovery?.Discard(entry);
            _autosavedRevision = -1;
            _lastAutosaveUtc = DateTime.MinValue;
            StatusText = Loc.F("복구했습니다: {0} ({1:yyyy-MM-dd HH:mm} 자동 저장). 저장해 두세요.", entry.ProjectName, entry.SavedAtUtc.ToLocalTime());
            return true;
        }
        catch (Exception ex) when (ex is DefinitionException or IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError(Loc.T("복구할 수 없습니다"), ex.Message);
            return false;
        }
    }

    /// <summary>Finds a model's file, wherever the project file is now.</summary>
    /// <param name="model">The model reference.</param>
    /// <returns>The full path.</returns>
    public string ResolveModelPath(ModelReference model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return ProjectStore.ResolveModelPath(model.Path, _editor.FilePath);
    }

    /// <summary>Reports that a device's 3D model could not be loaded. The view falls back to the default shape.</summary>
    /// <param name="deviceId">The device.</param>
    /// <param name="reason">Why it failed.</param>
    public void ReportModelFailure(string deviceId, string reason)
    {
        AddAlarm(deviceId, Loc.T("3D 모델"), reason, SimEventSeverity.Warning);
        if (Devices.FirstOrDefault(d => d.Id == deviceId) is { } device)
        {
            device.ModelError = Loc.T("3D 모델을 표시할 수 없어 기본 형상으로 대신합니다: ") + reason;
        }
    }

    /// <summary>Reports that a device's 3D model is shown, clearing an earlier failure.</summary>
    /// <param name="deviceId">The device.</param>
    public void ReportModelLoaded(string deviceId)
    {
        if (Devices.FirstOrDefault(d => d.Id == deviceId) is { } device)
        {
            device.ModelError = string.Empty;
        }
    }

    /// <summary>Asks about unsaved changes and stops any run before the window closes.</summary>
    /// <returns>False when the user chose to stay.</returns>
    public bool ConfirmClose()
    {
        if (!ConfirmDiscardChanges())
        {
            return false;
        }

        // Saved or deliberately discarded: nothing left to recover.
        Recovery?.Discard(_editor.FilePath);
        return true;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _pump?.Dispose();
        await _controller.DisposeAsync();
    }

    partial void OnSelectedDeviceChanged(DeviceItemViewModel? value)
    {
        ArmFaultCommand.NotifyCanExecuteChanged();
        ClearFaultsCommand.NotifyCanExecuteChanged();
        NotifyModelCommands();
    }

    partial void OnIsCadBusyChanged(bool value) => NotifyModelCommands();

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(CanEditLayout));
        NotifyCommands();
        CountStatuses();
        LayoutChanged?.Invoke();
    }

    partial void OnIsScenarioRunningChanged(bool value)
    {
        RunScenarioCommand.NotifyCanExecuteChanged();
        AbortScenarioCommand.NotifyCanExecuteChanged();
    }

    private static double Snap(double value, double grid) => grid > 0 ? Math.Round(value / grid) * grid : value;

    private static string CategoryTitle(DeviceCategory category) => category switch
    {
        DeviceCategory.Plc => "PLC",
        DeviceCategory.Camera => Loc.T("카메라"),
        DeviceCategory.Motion => Loc.T("모션"),
        DeviceCategory.DigitalIo => Loc.T("디지털 IO"),
        DeviceCategory.Robot => Loc.T("로봇"),
        DeviceCategory.Conveyor => Loc.T("컨베이어"),
        _ => Loc.T("기타 장비"),
    };

    private void NotifyCommands()
    {
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        AddDeviceCommand.NotifyCanExecuteChanged();
        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        PauseCommand.NotifyCanExecuteChanged();
        RunScenarioCommand.NotifyCanExecuteChanged();
        ArmFaultCommand.NotifyCanExecuteChanged();
        ClearFaultsCommand.NotifyCanExecuteChanged();
        NotifyModelCommands();
    }

    private void NotifyModelCommands()
    {
        ImportCadCommand.NotifyCanExecuteChanged();
        LoadModelCommand.NotifyCanExecuteChanged();
        EditModelCommand.NotifyCanExecuteChanged();
        ClearModelCommand.NotifyCanExecuteChanged();
    }

    private void AttachEditor(ProjectEditor editor)
    {
        _editor.Changed -= OnProjectChanged;
        _editor = editor;
        _editor.Changed += OnProjectChanged;
        OnProjectChanged();
        ProjectReplaced?.Invoke();
    }

    /// <summary>Fills the start page's lists. Files that no longer exist are left out.</summary>
    /// <param name="recent">Recent project files, newest first.</param>
    /// <param name="samples">Sample project files.</param>
    public void SetStartItems(IEnumerable<string> recent, IEnumerable<string> samples)
    {
        ArgumentNullException.ThrowIfNull(recent);
        ArgumentNullException.ThrowIfNull(samples);
        static StartItem Item(string path) => new(System.IO.Path.GetFileNameWithoutExtension(path), path);
        RecentProjects.Clear();
        foreach (var path in recent.Where(File.Exists))
        {
            RecentProjects.Add(Item(path));
        }

        SampleProjects.Clear();
        foreach (var path in samples.Where(File.Exists))
        {
            SampleProjects.Add(Item(path));
        }

        OnPropertyChanged(nameof(HasRecentProjects));
    }

    private void OnProjectChanged()
    {
        ReconcileDevices();
        OnPropertyChanged(nameof(ShowStartPage));
        ValidateLayout();
        OnPropertyChanged(nameof(WindowTitle));
        NotifyCommands();
        LayoutChanged?.Invoke();
    }

    private void ReconcileDevices()
    {
        var project = _editor.Project;
        var existing = Devices.ToDictionary(d => d.Definition);

        for (var i = Devices.Count - 1; i >= 0; i--)
        {
            if (!project.Devices.Contains(Devices[i].Definition))
            {
                Devices[i].PropertyChanged -= OnDevicePropertyChanged;
                Devices.RemoveAt(i);
            }
        }

        for (var i = 0; i < project.Devices.Count; i++)
        {
            var definition = project.Devices[i];
            if (!existing.TryGetValue(definition, out var item))
            {
                var type = _registry.DeviceTypes.FirstOrDefault(t => t.Id == definition.Type);
                item = new DeviceItemViewModel(definition, type, _editor);
                item.PropertyChanged += OnDevicePropertyChanged;
                Devices.Insert(i, item);
            }
            else
            {
                item.Refresh();
                var position = Devices.IndexOf(item);
                if (position != i)
                {
                    Devices.Move(position, i);
                }
            }
        }

        UpdateSelection();
    }

    private void OnDevicePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DeviceItemViewModel.IsSelected) && !_syncingSelection)
        {
            UpdateSelection();
        }
    }

    private void UpdateSelection()
    {
        var selected = Devices.Where(d => d.IsSelected).ToList();
        SelectedDevice = selected.Count == 1 ? selected[0] : null;
        SelectionSummary = selected.Count switch
        {
            0 => Loc.T("선택 없음: 장비를 클릭하면 크기와 위치가 표시됩니다"),
            1 => $"{selected[0].DisplayName} · {selected[0].WidthMm:0.#} × {selected[0].DepthMm:0.#} × {selected[0].HeightMm:0.#} mm · {selected[0].PlacementText}",
            _ => Loc.F("{0}개 선택 · 함께 이동하고 회전합니다", selected.Count),
        };
        DeleteSelectedCommand.NotifyCanExecuteChanged();
        CountStatuses();
        LayoutChanged?.Invoke();
    }

    private void CountStatuses()
    {
        WorkingCount = Devices.Count(d => d.StatusKind == DeviceStatusKind.Working);
        AbnormalCount = Devices.Count(d => d.StatusKind == DeviceStatusKind.Abnormal);
        NotWorkingCount = Devices.Count(d => d.StatusKind == DeviceStatusKind.NotWorking);
    }

    private void ValidateLayout()
    {
        var issues = LayoutValidator.Validate(_editor.Project, d => _registry.DeviceTypes.FirstOrDefault(t => t.Id == d.Type) is { } type ? d.RealSize(type.Footprint) : null);
        LayoutIssues.Clear();
        var involved = new HashSet<string>(StringComparer.Ordinal);
        foreach (var issue in issues)
        {
            LayoutIssues.Add(issue.Message);
            involved.Add(issue.DeviceA);
            involved.Add(issue.DeviceB);
        }

        foreach (var device in Devices)
        {
            device.HasLayoutIssue = involved.Contains(device.Id);
        }
    }

    private bool ConfirmDiscardChanges()
    {
        if (!_editor.IsDirty)
        {
            return true;
        }

        switch (_dialogs.AskToSave(_editor.Project.Name))
        {
            case SaveChoice.Save:
                return SaveProject();
            case SaveChoice.Discard:
                return true;
            default:
                return false;
        }
    }

    private void ReplaceProject(ProjectEditor editor)
    {
        foreach (var device in Devices)
        {
            device.PropertyChanged -= OnDevicePropertyChanged;
        }

        Devices.Clear();

        // The project being replaced was saved or its changes discarded on purpose, so its recovery copy goes too.
        Recovery?.Discard(_editor.FilePath);
        _autosavedRevision = -1;
        _lastAutosaveUtc = DateTime.MinValue;
        AttachEditor(editor);
        StatusText = Loc.F("{0}: 디바이스 {1}개", editor.Project.Name, editor.Project.Devices.Count);
    }

    private void NewProject()
    {
        if (ConfirmDiscardChanges())
        {
            // Asking for a new project means an empty layout, not the start page.
            _startDismissed = true;
            ReplaceProject(new ProjectEditor(new ProjectDefinition()));
        }
    }

    private void OpenProject()
    {
        if (!ConfirmDiscardChanges())
        {
            return;
        }

        var path = _dialogs.PickFileToOpen(Loc.T("프로젝트 열기"), ProjectFilter);
        if (path is not null)
        {
            OpenProjectFile(path);
        }
    }

    private bool SaveProject() => _editor.FilePath is { } path ? SaveTo(path) : SaveProjectAs();

    private bool SaveProjectAs()
    {
        var path = _dialogs.PickFileToSave(Loc.T("프로젝트 저장"), ProjectFilter, _editor.Project.Name + ProjectStore.Extension);
        return path is not null && SaveTo(path);
    }

    private bool SaveTo(string path)
    {
        try
        {
            var previous = _editor.FilePath;
            ProjectStore.Save(path, _editor.Project);
            _editor.MarkSaved(path);
            Recovery?.Discard(previous);
            Recovery?.Discard(path);
            ProjectOpened?.Invoke(path);
            StatusText = Loc.T("저장됨: ") + path;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError(Loc.T("저장할 수 없습니다"), ex.Message);
            return false;
        }
    }

    private void ImportLegacy()
    {
        if (!ConfirmDiscardChanges())
        {
            return;
        }

        var path = _dialogs.PickFileToOpen(Loc.T("기존 config.json 가져오기"), Loc.T("설정 파일 (config.json)|*.json"));
        if (path is null)
        {
            return;
        }

        try
        {
            var (project, scenario) = LegacyConfigImporter.Import(path);
            ReplaceProject(new ProjectEditor(project));
            ScenarioText = JsonSerializer.Serialize(scenario, DefinitionJson.Options);
            ScenarioPath = string.Empty;
            StatusText = Loc.T("가져옴: 디바이스와 시나리오가 준비되었습니다. 저장해 두세요.");
        }
        catch (Exception ex) when (ex is DefinitionException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _dialogs.ShowError(Loc.T("가져올 수 없습니다"), ex.Message);
        }
    }

    private void ImportSource()
    {
        if (!ConfirmDiscardChanges())
        {
            return;
        }

        var project = _dialogs.PickFileToOpen(Loc.T("시험할 프로그램의 프로젝트 선택"), Loc.T("C# 프로젝트 또는 솔루션 (*.csproj;*.sln)|*.csproj;*.sln"));
        if (project is null)
        {
            return;
        }

        var target = _dialogs.PickFileToSave(Loc.T("만들 VirtualVision 프로젝트 저장 위치 (원본 폴더 밖)"), Loc.T("VirtualVision 프로젝트 (*.vvproj)|*.vvproj"), Path.GetFileNameWithoutExtension(project) + ProjectStore.Extension);
        if (target is null)
        {
            return;
        }

        try
        {
            var result = SourceImport.Import(Path.GetDirectoryName(project)!, Path.GetDirectoryName(target)!);
            if (OpenProjectFile(result.Project))
            {
                LoadScenarioFile(result.Scenarios[0]);
                StatusText = Loc.F("소스에서 가져옴: 확인할 항목 {0}개. 보고서: {1}", result.ToCheck, result.Report);
            }
        }
        catch (Exception ex) when (ex is DefinitionException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            _dialogs.ShowError(Loc.T("가져올 수 없습니다"), ex.Message);
        }
    }

    private void AddDeviceFromPalette(PaletteItem? item)
    {
        if (item is null || !CanEditLayout)
        {
            return;
        }

        // Stagger by count so repeated clicks do not stack devices exactly on top of each other.
        var offset = Devices.Count * 400.0;
        AddDeviceAt(item.Type.Id, offset, 0);
    }

    private void DeleteSelected()
    {
        _editor.RemoveDevices(Devices.Where(d => d.IsSelected).Select(d => d.Id).ToList());
    }

    private async Task SwitchModeAsync()
    {
        if (IsRunning)
        {
            await StopAsync();
        }

        StatusText = _mode switch
        {
            WorkMode.Design => Loc.T("설계 모드: 배치를 편집합니다."),
            WorkMode.Manual => Loc.T("수동 모드: 시작하면 디바이스를 직접 조작할 수 있습니다."),
            _ => Loc.T("자동 모드: 시나리오를 실행하고 택타임을 측정합니다."),
        };
    }

    private async Task StartAsync()
    {
        if (_mode == WorkMode.Design)
        {
            _mode = WorkMode.Manual;
            OnPropertyChanged(nameof(Mode));
        }

        await StartRunAsync();
    }

    private async Task<bool> StartRunAsync()
    {
        if ((RunBlockedReason ?? RunCheck?.Invoke()) is { } blocked)
        {
            _dialogs.ShowError(Loc.T("시뮬레이션을 실행할 수 없습니다"), blocked);
            return false;
        }

        _busy = true;
        NotifyCommands();
        try
        {
            var baseDirectory = _editor.FilePath is { } path ? Path.GetDirectoryName(Path.GetFullPath(path)) : null;
            var result = await _controller.StartAsync(_editor.Project, baseDirectory, SelectedClock.Mode, Rate);

            _pump = new EventPump(_controller.Session!.Engine);
            IsRunning = true;
            IsPaused = false;
            Endpoints.Clear();
            if (result.BridgeAddress is { } address)
            {
                ExternalAddress = address;
                Endpoints.Add("gRPC: " + address);
            }
            else
            {
                ExternalAddress = SelectedClock.Mode == ClockMode.AsFastAsPossible
                    ? Loc.T("최대 속도 모드에서는 외부 프로그램을 연결할 수 없습니다")
                    : result.BridgeError ?? Loc.T("사용 안 함");
            }

            foreach (var failure in result.FaceFailures)
            {
                AddAlarm(failure.DeviceId, failure.Protocol + Loc.T(" 시작 실패"), failure.Reason, SimEventSeverity.Error);
            }

            if (result.BridgeError is { } bridgeError)
            {
                AddAlarm("gRPC", Loc.T("브리지 시작 실패"), bridgeError, SimEventSeverity.Error);
            }

            PopulateRunState();
            StatusText = result.FaceFailures.Count > 0
                ? Loc.F("실행 중 (통신 {0}건 시작 실패: 알람 탭 확인)", result.FaceFailures.Count)
                : Loc.T("실행 중");
            return true;
        }
        catch (Exception ex) when (ex is DefinitionException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError(Loc.T("실행할 수 없습니다"), ex.Message);
            StatusText = Loc.T("실행 실패");
            return false;
        }
        finally
        {
            _busy = false;
            NotifyCommands();
        }
    }

    partial void OnScenarioTextChanged(string value)
    {
        // Text typed in the JSON view, or a file just opened, is shown in the form; the form's own changes are not reloaded.
        if (!_scenarioFromForm && ScenarioEditor is not null)
        {
            ScenarioEditor.Load(value);
        }
    }

    /// <summary>
    /// Checks each connection point of the project: before a run whether its port is free, during a run whether it listens
    /// and who is connected; and where MX Component programs go. Reads only.
    /// </summary>
    public void CheckConnections()
    {
        var targets = ConnectionCheck.Targets(_editor.Project, BridgePort?.Invoke() ?? 50051).ToList();
        if (IsRunning && SelectedClock.Mode == ClockMode.AsFastAsPossible)
        {
            // In the fastest mode nothing is served to outside programs.
            targets.RemoveAll(t => t.Protocol == "grpc");
        }

        MxRoutes? mx = null;
        try
        {
            mx = MxRoutes?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // The check still covers the ports.
        }

        var findings = ConnectionCheck.Run(targets, IsRunning, NetworkProbe, mx);
        ConnectionFindings.Clear();
        foreach (var finding in findings)
        {
            ConnectionFindings.Add(finding);
        }

        var problems = findings.Count(f => f.Level is ConnectionLevel.Problem or ConnectionLevel.Warning);
        ConnectionSummary = Loc.F("{0:HH:mm:ss} {1}: {2}", DateTime.Now, IsRunning ? Loc.T("실행 중 점검") : Loc.T("실행 전 점검"),
            problems == 0 ? Loc.T("문제 없음") : Loc.F("확인할 항목 {0}개", problems));
        CopyConnectionsCommand.NotifyCanExecuteChanged();
    }

    private void PopulateRunState()
    {
        var session = _controller.Session!;
        foreach (var device in Devices)
        {
            foreach (var face in session.Host.FacesOf(device.Id))
            {
                if (!string.IsNullOrEmpty(face.Endpoint))
                {
                    Endpoints.Add($"{device.Id}: {face.Protocol}://{face.Endpoint}");
                }
            }

            device.ManualCommands.Clear();
            var id = device.Id;
            if (session.Host.Get(id).GetCapability<IManualControl>() is { } manual)
            {
                foreach (var command in manual.ManualCommands)
                {
                    device.ManualCommands.Add(new ManualCommandViewModel(command, (commandId, arguments) => _controller.ExecuteManualAsync(id, commandId, arguments)));
                }
            }
        }
    }

    private async Task StopAsync()
    {
        _busy = true;
        NotifyCommands();
        try
        {
            DrainEvents();
            _pump?.Dispose();
            _pump = null;
            await _controller.StopAsync();
            foreach (var device in Devices)
            {
                device.ClearLiveState();
            }

            IsRunning = false;
            IsPaused = false;
            IsScenarioRunning = false;
            Endpoints.Clear();
            ExternalAddress = Loc.T("실행 중이 아닙니다");
            JitterText = string.Empty;
            StatusText = Loc.T("정지됨");
            DrainCycles();
            RefreshTact();
        }
        finally
        {
            _busy = false;
            NotifyCommands();
        }
    }

    private void TogglePause()
    {
        if (IsPaused)
        {
            _controller.Resume();
            IsPaused = false;
            StatusText = Loc.T("실행 중");
        }
        else
        {
            _controller.Pause();
            IsPaused = true;
            StatusText = Loc.T("일시정지");
        }
    }

    private void NewScenario()
    {
        if (ScenarioText.Length > 0 && ScenarioText != _scenarioSavedText)
        {
            var name = string.IsNullOrEmpty(ScenarioPath) ? Loc.T("시나리오") : Path.GetFileName(ScenarioPath);
            switch (_dialogs.AskToSave(name))
            {
                case SaveChoice.Cancel:
                    return;
                case SaveChoice.Save:
                    SaveScenario();
                    if (ScenarioText != _scenarioSavedText)
                    {
                        return;
                    }

                    break;
            }
        }

        // A new scenario never takes the old one's file: saving it asks for a name.
        ScenarioPath = string.Empty;
        ScenarioEditor.StartNew();
        _scenarioSavedText = string.Empty;
        ScenarioStatus = Loc.T("새 시나리오입니다. 저장하면 파일 이름을 묻습니다.");
    }

    private void BrowseScenario()
    {
        var path = _dialogs.PickFileToOpen(Loc.T("시나리오 열기"), ScenarioFilter);
        if (path is not null)
        {
            LoadScenarioFile(path);
        }
    }

    private void SaveScenario()
    {
        var path = !string.IsNullOrEmpty(ScenarioPath)
            ? ScenarioPath
            : _dialogs.PickFileToSave(Loc.T("시나리오 저장"), ScenarioFilter, "scenario.json");
        if (path is null)
        {
            return;
        }

        try
        {
            File.WriteAllText(path, ScenarioText);
            ScenarioPath = path;
            _scenarioSavedText = ScenarioText;
            ScenarioStatus = Loc.T("저장됨");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError(Loc.T("저장할 수 없습니다"), ex.Message);
        }
    }

    private ScenarioDefinition? ParseScenario()
    {
        try
        {
            var scenario = ScenarioDefinition.Parse(ScenarioText, string.IsNullOrEmpty(ScenarioPath) ? "scenario" : ScenarioPath);
            ScenarioStatus = Loc.F("문법 정상: {0}, 단계 {1}개", scenario.Name, scenario.Steps.Count);
            return scenario;
        }
        catch (DefinitionException ex)
        {
            ScenarioStatus = Loc.T("오류: ") + string.Join(" ", ex.Errors);
            return null;
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
        {
            ScenarioStatus = Loc.T("오류: ") + ex.Message;
            return null;
        }
    }

    private int? ParseCycleOverride()
    {
        if (string.IsNullOrWhiteSpace(ScenarioCycles))
        {
            return null;
        }

        if (int.TryParse(ScenarioCycles, NumberStyles.Integer, CultureInfo.InvariantCulture, out var cycles) && cycles > 0)
        {
            return cycles;
        }

        ScenarioStatus = Loc.T("오류: 사이클 수는 양의 정수여야 합니다.");
        return -1;
    }

    private async Task RunScenarioAsync()
    {
        var scenario = ParseScenario();
        var cycles = ParseCycleOverride();
        if (scenario is null || cycles == -1)
        {
            return;
        }

        if (_mode != WorkMode.Auto)
        {
            _mode = WorkMode.Auto;
            OnPropertyChanged(nameof(Mode));
        }

        if (!IsRunning && !await StartRunAsync())
        {
            return;
        }

        Tact.Reset(scenario.Cycle.TargetMs);
        _statisticsDirty = false;
        _scenarioName = scenario.Name;
        while (_finishedCycles.TryDequeue(out _))
        {
        }

        try
        {
            IsScenarioRunning = true;
            ScenarioStatus = Loc.F("실행 중: {0}", scenario.Name);
            await _controller.StartScenarioAsync(
                scenario,
                cycles,
                _finishedCycles.Enqueue,
                reason => _pendingScenarioEnd.Enqueue(reason ?? string.Empty));
        }
        catch (DefinitionException ex)
        {
            IsScenarioRunning = false;
            ScenarioStatus = Loc.T("오류: ") + string.Join(" / ", ex.Errors);
        }
    }

    private void SaveReport()
    {
        if (Tact.Latest is not { } statistics)
        {
            return;
        }

        var path = _dialogs.PickFileToSave(Loc.T("리포트 저장"), ReportFilter, $"{_scenarioName ?? "report"}.html");
        if (path is null)
        {
            return;
        }

        try
        {
            var result = new ScenarioRunResult(_scenarioName ?? string.Empty, statistics, null, string.Empty, 0, Tact.RetainedFailures, default);
            ReportWriter.WriteHtml(path, result);
            StatusText = Loc.T("리포트 저장됨: ") + path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError(Loc.T("저장할 수 없습니다"), ex.Message);
        }
    }

    private void SaveLog()
    {
        var path = _dialogs.PickFileToSave(Loc.T("로그 저장"), LogFilter, $"virtualvision-log-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
        if (path is null)
        {
            return;
        }

        try
        {
            File.WriteAllLines(path, _allLogLines);
            StatusText = Loc.T("로그 저장됨: ") + path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _dialogs.ShowError(Loc.T("저장할 수 없습니다"), ex.Message);
        }
    }

    private void ClearLogs()
    {
        Logs.Clear();
        Traffic.Clear();
        Alarms.Clear();
        _allLogLines.Clear();
    }

    private async Task ArmFaultAsync()
    {
        if (SelectedDevice is not { } device || string.IsNullOrWhiteSpace(device.FaultKind))
        {
            return;
        }

        if (!double.TryParse(device.FaultProbability, NumberStyles.Float, CultureInfo.InvariantCulture, out var probability) || probability is < 0 or > 1)
        {
            StatusText = Loc.T("확률은 0에서 1 사이의 숫자여야 합니다.");
            return;
        }

        int? count = null;
        if (!string.IsNullOrWhiteSpace(device.FaultCount))
        {
            if (!int.TryParse(device.FaultCount, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
            {
                StatusText = Loc.T("횟수는 양의 정수이거나 비어 있어야 합니다.");
                return;
            }

            count = parsed;
        }

        _ = double.TryParse(device.FaultMagnitude, NumberStyles.Float, CultureInfo.InvariantCulture, out var magnitude);
        var text = string.IsNullOrWhiteSpace(device.FaultText) ? null : device.FaultText;
        await _controller.ArmFaultAsync(device.Id, new FaultSpec(device.FaultKind, probability, count, magnitude, text));
        StatusText = Loc.F("{0}: 오류 주입 {1}", device.DisplayName, device.FaultKind);
    }

    private async Task ClearFaultsAsync()
    {
        if (SelectedDevice is { } device)
        {
            await _controller.ClearFaultsAsync(device.Id);
            StatusText = Loc.F("{0}: 오류 주입 해제", device.DisplayName);
        }
    }

    private async Task<CadInspection?> InspectCadAsync(string path)
    {
        IsCadBusy = true;
        StatusText = Loc.F("CAD 읽는 중: {0}", Path.GetFileName(path));
        try
        {
            var inspection = await Cad.InspectAsync(path);
            StatusText = Loc.T("준비");
            return inspection;
        }
        catch (Exception ex) when (ex is CadFormatException or IOException or UnauthorizedAccessException)
        {
            StatusText = Loc.T("CAD를 불러오지 못했습니다");
            _dialogs.ShowError(Loc.T("CAD를 불러올 수 없습니다"), ex.Message);
            return null;
        }
        finally
        {
            IsCadBusy = false;
        }
    }

    private async Task ImportCadAsNewDeviceAsync()
    {
        var path = _dialogs.PickFileToOpen(Loc.T("CAD 불러오기"), CadLibrary.FileFilter);
        if (path is null || await InspectCadAsync(path) is not { } inspection)
        {
            return;
        }

        var defaultType = _registry.DeviceTypes.FirstOrDefault(t => t.Id == "equipment.static") ?? _registry.DeviceTypes.FirstOrDefault();
        var settings = new CadImportViewModel(inspection, _registry.DeviceTypes, defaultType);
        if (settings.SelectedType is null || !_dialogs.ConfirmCadImport(settings, Cad))
        {
            return;
        }

        // Placed beside what is already there, so a new device never lands on top of another.
        var size = settings.RealSize;
        var right = Devices.Count == 0 ? 0 : Devices.Max(d => d.X + (Math.Max(d.WidthMm, d.DepthMm) / 2)) + PlacementGapMm;
        var device = _editor.AddDeviceWithModel(settings.SelectedType, settings.BuildReference(), settings.DisplayName, right + (size.WidthMm / 2), size.DepthMm / 2);
        SelectOnly(device.Id);
        ProjectReplaced?.Invoke();
    }

    private async Task LoadModelAsync()
    {
        if (SelectedDevice is not { } device)
        {
            return;
        }

        var path = _dialogs.PickFileToOpen(Loc.T("CAD 불러오기"), CadLibrary.FileFilter);
        if (path is null || await InspectCadAsync(path) is not { } inspection)
        {
            return;
        }

        var settings = new CadImportViewModel(inspection, [], null);
        if (_dialogs.ConfirmCadImport(settings, Cad))
        {
            _editor.SetModel(device.Id, settings.BuildReference());
        }
    }

    private async Task EditModelAsync()
    {
        if (SelectedDevice is not { Definition.Model: { } current } device)
        {
            return;
        }

        if (await InspectCadAsync(ResolveModelPath(current)) is not { } inspection)
        {
            return;
        }

        var settings = new CadImportViewModel(inspection, [], null, current);
        if (_dialogs.ConfirmCadImport(settings, Cad))
        {
            var updated = settings.BuildReference();
            updated.Path = current.Path;
            _editor.SetModel(device.Id, updated);
        }
    }

    private void ClearModel()
    {
        if (SelectedDevice is { } device)
        {
            _editor.SetModel(device.Id, null);
        }
    }

    private void DrainEvents()
    {
        if (_pump is null)
        {
            return;
        }

        var batch = _pump.ReadBatch(20_000);
        var start = Math.Max(0, batch.Count - MaxLinesPerTick);
        Dictionary<string, DeviceItemViewModel>? byId = null;
        for (var i = 0; i < batch.Count; i++)
        {
            var e = batch[i];
            var line = new LogLine(e.Time.ToString(), e.Source, e.Kind, Loc.TranslateText(e.Detail), e.Severity);
            Remember(line);

            // Kept even for lines dropped from the display below, so the device always shows its latest reason.
            if (e.Severity != SimEventSeverity.Info)
            {
                byId ??= Devices.ToDictionary(d => d.Id, StringComparer.Ordinal);
                if (byId.TryGetValue(e.Source, out var device))
                {
                    device.NoteProblem(line.Time, e.Kind, e.Detail);
                }
            }

            if (i < start)
            {
                continue; // Too fast to read anyway. The saved log still has it.
            }

            AddBounded(Logs, line);
            if (e.Kind.StartsWith("tcp.", StringComparison.Ordinal) || e.Kind.StartsWith("plc.", StringComparison.Ordinal))
            {
                AddBounded(Traffic, line);
            }

            if (e.Severity != SimEventSeverity.Info)
            {
                AddBounded(Alarms, line);
            }
        }
    }

    private void Remember(LogLine line)
    {
        _allLogLines.Add($"{line.Time} [{line.Source}] {line.Kind} {line.Detail}");
        if (_allLogLines.Count > 200_000)
        {
            _allLogLines.RemoveRange(0, 50_000);
        }
    }

    private static void AddBounded(ObservableCollection<LogLine> target, LogLine line)
    {
        target.Add(line);
        if (target.Count > MaxLogLines)
        {
            target.RemoveAt(0);
        }
    }

    private void AddAlarm(string source, string kind, string detail, SimEventSeverity severity)
    {
        var line = new LogLine(string.Empty, source, kind, Loc.TranslateText(detail), severity);
        Remember(line);
        AddBounded(Alarms, line);
        AddBounded(Logs, line);
    }

    private void DrainCycles()
    {
        while (_finishedCycles.TryDequeue(out var cycle))
        {
            Tact.Add(cycle);
            _statisticsDirty = true;
        }

        if (_statisticsDirty && ++_ticksSinceStatistics >= StatisticsIntervalTicks)
        {
            RefreshTact();
        }
    }

    private void RefreshTact()
    {
        _ticksSinceStatistics = 0;
        if (_statisticsDirty)
        {
            _statisticsDirty = false;
            Tact.Refresh();
            SaveReportCommand.NotifyCanExecuteChanged();
        }
    }

    private void DrainScenarioEnd()
    {
        while (_pendingScenarioEnd.TryDequeue(out var reason))
        {
            DrainCycles();
            RefreshTact();
            IsScenarioRunning = false;
            ScenarioStatus = string.IsNullOrEmpty(reason) ? Loc.T("완료") : Loc.T("종료: ") + Loc.TranslateText(reason);
        }
    }

    private void ApplySnapshot(RunSnapshot snapshot)
    {
        SimTimeText = snapshot.Now.ToString();
        JitterText = snapshot.Pacing.Samples > 0
            ? string.Format(CultureInfo.InvariantCulture, Loc.T("지터 평균 {0:0.00}ms, 최대 {1:0.0}ms"), snapshot.Pacing.MeanLatenessMs, snapshot.Pacing.MaxLatenessMs)
            : string.Empty;
        var changed = false;
        foreach (var state in snapshot.Devices)
        {
            var device = Devices.FirstOrDefault(d => d.Id == state.DeviceId);
            if (device is not null)
            {
                changed |= device.Health != state.Health;
                device.Update(state);
            }
        }

        if (changed)
        {
            CountStatuses();
            LayoutChanged?.Invoke();
        }
    }
}
