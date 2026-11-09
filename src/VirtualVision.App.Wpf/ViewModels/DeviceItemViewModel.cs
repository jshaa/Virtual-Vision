using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VirtualVision.Abstractions;
using VirtualVision.Application.Projects;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.ViewModels;

/// <summary>One named value shown for a running device.</summary>
/// <param name="Name">The value's name.</param>
/// <param name="Value">The value's text.</param>
public sealed record LiveValue(string Name, string Value);

/// <summary>An input of a manual command.</summary>
public sealed partial class ManualParameterViewModel : ObservableObject
{
    [ObservableProperty]
    private string _value;

    /// <summary>Creates the input.</summary>
    /// <param name="parameter">Its description.</param>
    public ManualParameterViewModel(ManualParameter parameter)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        Name = parameter.Name;
        DisplayName = Loc.T(parameter.DisplayName);
        _value = parameter.DefaultValue;
    }

    /// <summary>The argument key.</summary>
    public string Name { get; }

    /// <summary>The label.</summary>
    public string DisplayName { get; }
}

/// <summary>A button and its inputs in the manual operation panel, built from the driver's description of the command.</summary>
public sealed partial class ManualCommandViewModel : ObservableObject
{
    private readonly Func<string, IReadOnlyDictionary<string, string>, Task<string>> _execute;

    [ObservableProperty]
    private string _result = string.Empty;

    /// <summary>Creates the command.</summary>
    /// <param name="command">Its description.</param>
    /// <param name="execute">Runs a command id with arguments and returns its result text.</param>
    public ManualCommandViewModel(ManualCommand command, Func<string, IReadOnlyDictionary<string, string>, Task<string>> execute)
    {
        ArgumentNullException.ThrowIfNull(command);
        Id = command.Id;
        DisplayName = Loc.T(command.DisplayName);
        Parameters = command.Parameters.Select(p => new ManualParameterViewModel(p)).ToList();
        _execute = execute;
        ExecuteCommand = new AsyncRelayCommand(RunAsync);
    }

    /// <summary>The command id.</summary>
    public string Id { get; }

    /// <summary>The button label.</summary>
    public string DisplayName { get; }

    /// <summary>The inputs.</summary>
    public IReadOnlyList<ManualParameterViewModel> Parameters { get; }

    /// <summary>Runs the command.</summary>
    public IAsyncRelayCommand ExecuteCommand { get; }

    private async Task RunAsync()
    {
        try
        {
            // Plugins answer in Korean; answers matching a known pattern are shown translated.
            Result = Loc.TranslateText(await _execute(Id, Parameters.ToDictionary(p => p.Name, p => p.Value)));
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or KeyNotFoundException or InvalidOperationException or OverflowException)
        {
            // Operator input errors belong next to the button, not in a crash report.
            Result = Loc.T("오류: ") + ex.Message;
        }
    }
}

/// <summary>A device placed on the line: its layout properties, plus live state while running.</summary>
public sealed partial class DeviceItemViewModel : ObservableObject
{
    /// <summary>The event kind a device publishes when its health changes.</summary>
    public const string HealthEventKind = "device.health";

    private readonly ProjectEditor _editor;
    private bool _reasonFromHealth;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private DeviceHealth _health = DeviceHealth.Stopped;

    [ObservableProperty]
    private bool _hasLayoutIssue;

    [ObservableProperty]
    private string _settingsText = string.Empty;

    [ObservableProperty]
    private string _settingsError = string.Empty;

    [ObservableProperty]
    private string _faultKind = string.Empty;

    [ObservableProperty]
    private string _faultProbability = "1";

    [ObservableProperty]
    private string _faultCount = string.Empty;

    [ObservableProperty]
    private string _faultMagnitude = "0";

    [ObservableProperty]
    private string _faultText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusReasonText))]
    private string _statusReason = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasModelError))]
    private string _modelError = string.Empty;

    /// <summary>Creates the item.</summary>
    /// <param name="definition">The device in the project.</param>
    /// <param name="type">Its type, or null if no plugin provides it.</param>
    /// <param name="editor">The editor all changes go through.</param>
    public DeviceItemViewModel(DeviceDefinition definition, DeviceTypeDescriptor? type, ProjectEditor editor)
    {
        Definition = definition;
        Type = type;
        _editor = editor;
        KnownFaults = FaultCatalog.For(definition.Type);
        _faultKind = KnownFaults.FirstOrDefault() ?? string.Empty;
        RefreshSettingsText();
        ApplySettingsCommand = new RelayCommand(ApplySettings);
    }

    /// <summary>The device in the project.</summary>
    public DeviceDefinition Definition { get; private set; }

    /// <summary>The device's type, or null if no plugin provides it.</summary>
    public DeviceTypeDescriptor? Type { get; }

    /// <summary>The device id.</summary>
    public string Id => Definition.Id;

    /// <summary>The type's display name, or a warning if its plugin is missing.</summary>
    public string TypeName => Type is not null ? Loc.T(Type.DisplayName) : Loc.F("{0} (플러그인 없음)", Definition.Type);

    /// <summary>The display name.</summary>
    public string DisplayName
    {
        get => Definition.DisplayName;
        set => _editor.Rename(Id, value ?? string.Empty);
    }

    /// <summary>The size used everywhere: the CAD model's real size when there is one, otherwise the type's nominal size.</summary>
    public Dimensions3D RealSize => Definition.RealSize(Type?.Footprint ?? new Dimensions3D(300, 300, 300));

    /// <summary>Real width, in millimeters.</summary>
    public double WidthMm => RealSize.WidthMm;

    /// <summary>Real depth, in millimeters.</summary>
    public double DepthMm => RealSize.DepthMm;

    /// <summary>Real height, in millimeters.</summary>
    public double HeightMm => RealSize.HeightMm;

    /// <summary>The real size in mm, cm and m.</summary>
    public string SizeText => VirtualVision.Application.Cad.LengthUnits.DescribeSize(RealSize);

    /// <summary>True when the size comes from a CAD model rather than the type's nominal size.</summary>
    public bool HasCadModel => Definition.Model is not null;

    /// <summary>The palette category.</summary>
    public DeviceCategory Category => Type?.Category ?? DeviceCategory.Other;

    /// <summary>Position along X, in millimeters.</summary>
    public double X
    {
        get => Definition.Pose.X;
        set => EditPose(p => p.X = value);
    }

    /// <summary>Position along Y, in millimeters.</summary>
    public double Y
    {
        get => Definition.Pose.Y;
        set => EditPose(p => p.Y = value);
    }

    /// <summary>Height, in millimeters.</summary>
    public double Z
    {
        get => Definition.Pose.Z;
        set => EditPose(p => p.Z = value);
    }

    /// <summary>Rotation, in degrees.</summary>
    public double YawDeg
    {
        get => Definition.Pose.YawDeg;
        set => EditPose(p => p.YawDeg = value);
    }

    /// <summary>Position and rotation in one line, such as "X 1200, Y 0, Z 700 mm · 회전 90°".</summary>
    public string PlacementText => Loc.F("X {0:0.#}, Y {1:0.#}, Z {2:0.#} mm · 회전 {3:0.#}°", X, Y, Z, YawDeg);

    /// <summary>The state shown during an operation test.</summary>
    public DeviceStatusKind StatusKind => DeviceStatus.From(Health);

    /// <summary>The state's label, such as "비정상 작동 (알람)".</summary>
    public string StatusText => DeviceStatus.Describe(Health);

    /// <summary>The state's symbol.</summary>
    public string StatusGlyph => DeviceStatus.Glyph(StatusKind);

    /// <summary>True when there is a reason worth showing: the device is abnormal and something said why.</summary>
    public bool HasStatusReason => StatusKind == DeviceStatusKind.Abnormal;

    /// <summary>Why the device is abnormal, or a pointer to the log when it did not say.</summary>
    public string StatusReasonText => StatusReason.Length > 0 ? Loc.T("원인: ") + StatusReason : Loc.T("원인을 보고받지 못했습니다. 로그 탭을 확인하세요.");

    /// <summary>True when the device's CAD model could not be shown.</summary>
    public bool HasModelError => ModelError.Length > 0;

    /// <summary>The 3D model file name, or a note that the default shape is used.</summary>
    public string ModelText => Definition.Model is { } model ? Path.GetFileName(model.Path) : Loc.T("기본 형상");

    /// <summary>Protocol faces, as text.</summary>
    public string FacesText => Definition.Faces.Count == 0 ? Loc.T("없음 (gRPC로 접근)") : string.Join(", ", Definition.Faces.Select(f => f.Protocol));

    /// <summary>Live values while running.</summary>
    public ObservableCollection<LiveValue> Values { get; } = [];

    /// <summary>Manual commands while running.</summary>
    public ObservableCollection<ManualCommandViewModel> ManualCommands { get; } = [];

    /// <summary>Fault kinds this device is known to support.</summary>
    public IReadOnlyList<string> KnownFaults { get; }

    /// <summary>Applies the settings text.</summary>
    public IRelayCommand ApplySettingsCommand { get; }

    /// <summary>Notifies that the underlying definition may have changed.</summary>
    public void Refresh()
    {
        OnPropertyChanged(string.Empty);
        RefreshSettingsText();
    }

    /// <summary>Shows the latest values from the engine.</summary>
    /// <param name="snapshot">The device's state.</param>
    public void Update(DeviceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        Health = snapshot.Health;
        for (var i = 0; i < snapshot.Values.Count; i++)
        {
            var value = new LiveValue(Loc.T(snapshot.Values[i].Key), Loc.T(snapshot.Values[i].Value));
            if (i >= Values.Count)
            {
                Values.Add(value);
            }
            else if (Values[i] != value)
            {
                Values[i] = value;
            }
        }

        while (Values.Count > snapshot.Values.Count)
        {
            Values.RemoveAt(Values.Count - 1);
        }
    }

    /// <summary>Returns to the state before a run.</summary>
    public void ClearLiveState()
    {
        Health = DeviceHealth.Stopped;
        StatusReason = string.Empty;
        _reasonFromHealth = false;
        Values.Clear();
        ManualCommands.Clear();
    }

    /// <summary>Records the latest warning or error the device reported, shown as the reason while it is abnormal.</summary>
    /// <param name="time">When it happened, in simulation time.</param>
    /// <param name="kind">The event kind, such as "device.health".</param>
    /// <param name="detail">What the device said.</param>
    public void NoteProblem(string time, string kind, string detail)
    {
        // The device's own word on why it changed state outranks warnings around it, such as the injected fault that
        // caused it, which can arrive in the same batch just after.
        var fromHealth = kind == HealthEventKind;
        if (!fromHealth && _reasonFromHealth)
        {
            return;
        }

        _reasonFromHealth = fromHealth;
        var text = string.IsNullOrWhiteSpace(detail) ? kind : $"{detail} ({kind})";
        StatusReason = string.IsNullOrEmpty(time) ? Loc.TranslateText(text) : $"{time} {Loc.TranslateText(text)}";
    }

    partial void OnHealthChanged(DeviceHealth value)
    {
        OnPropertyChanged(nameof(StatusKind));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusGlyph));
        OnPropertyChanged(nameof(HasStatusReason));
        if (DeviceStatus.From(value) == DeviceStatusKind.Working)
        {
            // Recovered: an old reason would only mislead the next time something goes wrong.
            StatusReason = string.Empty;
            _reasonFromHealth = false;
        }
    }

    private void EditPose(Action<Pose> change)
    {
        var pose = Definition.Pose.Clone();
        change(pose);
        _editor.SetPoses(new Dictionary<string, Pose> { [Id] = pose }, Loc.T("위치 변경"));
    }

    private void RefreshSettingsText()
    {
        var text = Definition.Settings is { } settings ? JsonSerializer.Serialize(settings, DefinitionJson.Options) : string.Empty;
        if (text != SettingsText)
        {
            SettingsText = text;
        }
    }

    private void ApplySettings()
    {
        try
        {
            _editor.SetSettings(Id, SettingsText);
            SettingsError = string.Empty;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            SettingsError = Loc.T("JSON 오류: ") + ex.Message;
        }
    }
}

/// <summary>Fault kinds of the built-in drivers, offered as suggestions. Other kinds can still be typed in.</summary>
public static class FaultCatalog
{
    /// <summary>Gets the suggestions for a device type.</summary>
    /// <param name="typeId">The device type id.</param>
    /// <returns>The fault kinds.</returns>
    public static IReadOnlyList<string> For(string typeId) => typeId switch
    {
        "camera.virtual" => ["drop-frame", "frame-delay", "wrong-result", "reject-trigger"],
        "motion.virtual" => ["servo-alarm", "following-error", "limit-trip", "home-failure", "settle-delay"],
        "plc.modbus" => ["modbus-delay", "modbus-exception", "modbus-no-response", "modbus-disconnect", "stuck-tag"],
        "plc.melsec" or "io.melsec" => ["mc-delay", "mc-error", "mc-no-response", "mc-disconnect", "stuck-tag"],
        "io.virtual" => ["stuck-input"],
        "tcp.text" => ["drop-inbound", "inbound-delay"],
        _ => [],
    };
}
