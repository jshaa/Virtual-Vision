using System.Collections;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Scenarios;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.ViewModels;

/// <summary>A step type the user can add: its file name and how it is shown.</summary>
/// <param name="Type">The type name in the scenario file, such as setTag.</param>
/// <param name="Label">How it is shown.</param>
/// <param name="ClrType">The step class.</param>
public sealed record StepKind(string Type, string Label, Type ClrType)
{
    /// <inheritdoc />
    public override string ToString() => Label;
}

/// <summary>
/// Edits a scenario as a form instead of JSON: name, cycle rules, and the steps of the setup and of a cycle, with each
/// step's settings. The JSON stays the file; every change in the form rewrites it, and the form reloads whenever the JSON
/// is edited by hand. Steps it cannot show as a form (parallel branches) are kept exactly and edited in the JSON.
/// </summary>
public sealed partial class ScenarioEditorViewModel : ObservableObject
{
    private static IReadOnlyDictionary<string, string> KindLabels => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["delay"] = Loc.T("대기"),
        ["setTag"] = Loc.T("PLC 태그 쓰기"),
        ["waitTag"] = Loc.T("PLC 태그 기다리기"),
        ["trigger"] = Loc.T("카메라 촬영"),
        ["home"] = Loc.T("원점 복귀"),
        ["move"] = Loc.T("축 이동"),
        ["setIo"] = Loc.T("IO 켜기/끄기"),
        ["waitIo"] = Loc.T("IO 기다리기"),
        ["send"] = Loc.T("메시지 보내기"),
        ["waitMessage"] = Loc.T("메시지 기다리기"),
        ["inject"] = Loc.T("메시지 받은 것으로 하기"),
        ["waitSignal"] = Loc.T("외부 신호 기다리기"),
        ["fault"] = Loc.T("고장 주입"),
        ["parallel"] = Loc.T("동시 실행"),
        ["launch"] = Loc.T("대상 프로그램 실행"),
        ["ui"] = Loc.T("대상 프로그램 조작"),
        ["waitLog"] = Loc.T("대상 프로그램 로그 기다리기"),
        ["stopProgram"] = Loc.T("대상 프로그램 닫기"),
    };

    private readonly Func<IReadOnlyList<string>> _devices;
    private ScenarioDefinition? _scenario;
    private bool _loading;

    [ObservableProperty]
    private bool _editingSetup;

    [ObservableProperty]
    private StepRowViewModel? _selected;

    [ObservableProperty]
    private StepKind _newKind;

    [ObservableProperty]
    private string _error = string.Empty;

    [ObservableProperty]
    private bool _isLoaded;

    /// <summary>Creates the editor.</summary>
    /// <param name="devices">The ids of the project's devices, offered for each step's device.</param>
    public ScenarioEditorViewModel(Func<IReadOnlyList<string>> devices)
    {
        _devices = devices;
        Kinds = typeof(ScenarioStep).GetCustomAttributes<JsonDerivedTypeAttribute>()
            .Select(a => new StepKind((string)a.TypeDiscriminator!, KindLabels.GetValueOrDefault((string)a.TypeDiscriminator!, (string)a.TypeDiscriminator!), a.DerivedType))
            .ToList();
        _newKind = Kinds[0];
        AddCommand = new RelayCommand(Add, () => IsLoaded);
        RemoveCommand = new RelayCommand(Remove, () => Selected is not null);
        MoveUpCommand = new RelayCommand(() => Move(-1), () => Selected is not null && Steps.IndexOf(Selected) > 0);
        MoveDownCommand = new RelayCommand(() => Move(1), () => Selected is not null && Steps.IndexOf(Selected) < Steps.Count - 1);
        DuplicateCommand = new RelayCommand(Duplicate, () => Selected is not null);
        Error = Loc.T("시나리오를 열거나 [새 시나리오]로 시작하세요.");
    }

    /// <summary>Raised with the new JSON after every change made in the form.</summary>
    public event Action<string>? Changed;

    /// <summary>The step types that can be added.</summary>
    public IReadOnlyList<StepKind> Kinds { get; }

    /// <summary>The scenario's own settings: name and cycle rules.</summary>
    public ObservableCollection<StepFieldViewModel> ScenarioFields { get; } = [];

    /// <summary>The steps of the list being edited: a cycle's, or the setup's.</summary>
    public ObservableCollection<StepRowViewModel> Steps { get; } = [];

    /// <summary>Adds a step of <see cref="NewKind"/> after the selected one.</summary>
    public IRelayCommand AddCommand { get; }

    /// <summary>Removes the selected step.</summary>
    public IRelayCommand RemoveCommand { get; }

    /// <summary>Moves the selected step up.</summary>
    public IRelayCommand MoveUpCommand { get; }

    /// <summary>Moves the selected step down.</summary>
    public IRelayCommand MoveDownCommand { get; }

    /// <summary>Copies the selected step below itself.</summary>
    public IRelayCommand DuplicateCommand { get; }

    /// <summary>Shows a scenario's JSON in the form.</summary>
    /// <param name="json">The scenario text.</param>
    /// <returns>False when the text is not a valid scenario; <see cref="Error"/> says why and the form keeps its last state.</returns>
    public bool Load(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            _scenario = null;
            ScenarioFields.Clear();
            Steps.Clear();
            IsLoaded = false;
            Error = Loc.T("시나리오를 열거나 [새 시나리오]로 시작하세요.");
            NotifyCommands();
            return false;
        }

        ScenarioDefinition scenario;
        try
        {
            scenario = ScenarioDefinition.Parse(json ?? string.Empty, "scenario");
        }
        catch (DefinitionException ex)
        {
            Error = Loc.T("JSON에 오류가 있어 양식에 표시하지 못했습니다: ") + string.Join(" ", ex.Errors);
            return false;
        }

        _loading = true;
        try
        {
            _scenario = scenario;
            ScenarioFields.Clear();
            foreach (var field in StepFieldViewModel.For(scenario, ["Name", "Seed"], _devices, Commit))
            {
                ScenarioFields.Add(field);
            }

            foreach (var field in StepFieldViewModel.For(scenario.Cycle, null, _devices, Commit))
            {
                ScenarioFields.Add(field);
            }

            ShowList();
            Error = string.Empty;
            IsLoaded = true;
            return true;
        }
        finally
        {
            _loading = false;
            NotifyCommands();
        }
    }

    /// <summary>The scenario as JSON, as it would be saved.</summary>
    /// <returns>The text, or empty before anything was loaded.</returns>
    public string ToJson() => _scenario is null ? string.Empty : JsonSerializer.Serialize(_scenario, DefinitionJson.Options);

    partial void OnEditingSetupChanged(bool value) => ShowList();

    partial void OnSelectedChanged(StepRowViewModel? value) => NotifyCommands();

    private List<ScenarioStep> CurrentList => EditingSetup ? _scenario!.Setup : _scenario!.Steps;

    private void ShowList()
    {
        if (_scenario is null)
        {
            return;
        }

        var keep = Selected is null ? -1 : Steps.IndexOf(Selected);
        Steps.Clear();
        var list = CurrentList;
        for (var i = 0; i < list.Count; i++)
        {
            Steps.Add(new StepRowViewModel(list[i], i + 1, Kind(list[i]), _devices, Commit));
        }

        Selected = keep >= 0 && keep < Steps.Count ? Steps[keep] : Steps.FirstOrDefault();
    }

    /// <summary>Starts an empty scenario of ten cycles and announces its text through <see cref="Changed"/>.</summary>
    public void StartNew()
    {
        var scenario = new ScenarioDefinition { Name = Loc.T("새 시나리오"), Cycle = new CycleOptions { Count = 10 } };
        if (Load(JsonSerializer.Serialize(scenario, DefinitionJson.Options)))
        {
            Commit();
        }
    }

    private void Add()
    {
        var step = (ScenarioStep)Activator.CreateInstance(NewKind.ClrType)!;
        if (step is DeviceStep device && _devices().FirstOrDefault() is { } first)
        {
            device.Device = first;
        }

        var at = Selected is null ? CurrentList.Count : Steps.IndexOf(Selected) + 1;
        CurrentList.Insert(at, step);
        ShowList();
        Selected = Steps[at];
        Commit();
    }

    private void Remove()
    {
        var at = Steps.IndexOf(Selected!);
        CurrentList.RemoveAt(at);
        Selected = null;
        ShowList();
        Selected = Steps.Count == 0 ? null : Steps[Math.Min(at, Steps.Count - 1)];
        Commit();
    }

    private void Move(int by)
    {
        var at = Steps.IndexOf(Selected!);
        var list = CurrentList;
        (list[at], list[at + by]) = (list[at + by], list[at]);
        ShowList();
        Selected = Steps[at + by];
        Commit();
    }

    private void Duplicate()
    {
        var at = Steps.IndexOf(Selected!);
        var copy = JsonSerializer.Deserialize<ScenarioStep>(JsonSerializer.Serialize(CurrentList[at], DefinitionJson.Options), DefinitionJson.Options)!;
        CurrentList.Insert(at + 1, copy);
        ShowList();
        Selected = Steps[at + 1];
        Commit();
    }

    private StepKind Kind(ScenarioStep step) => Kinds.FirstOrDefault(k => k.ClrType == step.GetType()) ?? new StepKind(step.GetType().Name, step.GetType().Name, step.GetType());

    private void Commit()
    {
        if (_loading || _scenario is null)
        {
            return;
        }

        foreach (var row in Steps)
        {
            row.Refresh();
        }

        Changed?.Invoke(ToJson());
        NotifyCommands();
    }

    private void NotifyCommands()
    {
        AddCommand.NotifyCanExecuteChanged();
        RemoveCommand.NotifyCanExecuteChanged();
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
        DuplicateCommand.NotifyCanExecuteChanged();
    }
}

/// <summary>One step in the list, with its settings.</summary>
public sealed partial class StepRowViewModel : ObservableObject
{
    private readonly int _number;

    /// <summary>Creates the row.</summary>
    /// <param name="step">The step, edited in place.</param>
    /// <param name="number">Its position, from 1.</param>
    /// <param name="kind">Its type.</param>
    /// <param name="devices">The project's device ids.</param>
    /// <param name="changed">Called after a setting changes.</param>
    public StepRowViewModel(ScenarioStep step, int number, StepKind kind, Func<IReadOnlyList<string>> devices, Action changed)
    {
        Step = step;
        _number = number;
        Kind = kind;
        Fields = new ObservableCollection<StepFieldViewModel>(StepFieldViewModel.For(step, null, devices, changed));
    }

    /// <summary>The step.</summary>
    public ScenarioStep Step { get; }

    /// <summary>Its type.</summary>
    public StepKind Kind { get; }

    /// <summary>Its settings.</summary>
    public ObservableCollection<StepFieldViewModel> Fields { get; }

    /// <summary>One line for the list: position, type, name and device.</summary>
    public string Title
    {
        get
        {
            var name = string.IsNullOrWhiteSpace(Step.Id) ? string.Empty : " · " + Step.Id;
            var device = Step.TargetDevice is { Length: > 0 } d ? $" [{d}]" : string.Empty;
            var start = Step.StartsCycle ? " ⏵" : string.Empty;
            return $"{_number.ToString(CultureInfo.InvariantCulture)}. {Kind.Label}{name}{device}{start}";
        }
    }

    /// <summary>Updates the title after a setting changed.</summary>
    public void Refresh() => OnPropertyChanged(nameof(Title));
}

/// <summary>How a setting is edited.</summary>
public enum FieldKind
{
    /// <summary>Free text.</summary>
    Text,

    /// <summary>A number.</summary>
    Number,

    /// <summary>On or off.</summary>
    Flag,

    /// <summary>A device of the project, or any id typed in.</summary>
    Device,

    /// <summary>Shown only; edited in the JSON.</summary>
    ReadOnly,
}

/// <summary>One setting of a step or of the scenario, edited as text and written back to the object at once.</summary>
public sealed partial class StepFieldViewModel : ObservableObject
{
    private static IReadOnlyDictionary<string, string> Labels => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Name"] = Loc.T("이름"),
        ["Seed"] = Loc.T("시드 (비우면 프로젝트 값)"),
        ["Count"] = Loc.T("횟수"),
        ["TargetMs"] = Loc.T("목표 사이클 타임 (ms)"),
        ["TimeoutMs"] = Loc.T("제한 시간 (ms)"),
        ["StepTimeoutMs"] = Loc.T("단계 기본 제한 시간 (ms)"),
        ["IntervalMs"] = Loc.T("사이클 사이 대기 (ms)"),
        ["OnFailure"] = Loc.T("실패하면 (continue 또는 stop)"),
        ["Id"] = Loc.T("이름"),
        ["StartsCycle"] = Loc.T("사이클 시작 단계 (이 단계가 끝난 때부터 사이클 시간을 잼)"),
        ["Device"] = Loc.T("장비"),
        ["Ms"] = Loc.T("시간 (ms)"),
        ["Tag"] = Loc.T("태그"),
        ["Value"] = Loc.T("값"),
        ["EqualsValue"] = Loc.T("기다릴 값"),
        ["Expect"] = Loc.T("기대 결과 (ok, ng, 비우면 상관없음)"),
        ["Axis"] = Loc.T("축"),
        ["Targets"] = Loc.T("목표 위치 (축=mm, 쉼표로 구분)"),
        ["VelocityMmPerS"] = Loc.T("속도 (mm/s)"),
        ["AccelerationMmPerS2"] = Loc.T("가속도 (mm/s²)"),
        ["Channel"] = Loc.T("채널 (0부터)"),
        ["Output"] = Loc.T("출력 (끄면 입력)"),
        ["Level"] = Loc.T("켜짐"),
        ["Payload"] = Loc.T("내용"),
        ["EqualsText"] = Loc.T("기다릴 메시지"),
        ["AlsoCompletedBy"] = Loc.T("이 메시지도 완료로 인정"),
        ["Kind"] = Loc.T("고장 종류"),
        ["Probability"] = Loc.T("확률 (0~1)"),
        ["Magnitude"] = Loc.T("크기"),
        ["Text"] = Loc.T("텍스트"),
        ["OnlyInCycle"] = Loc.T("이 사이클에서만 (1부터, 비우면 매번)"),
        ["Branches"] = Loc.T("동시에 실행할 가지"),
        ["Program"] = Loc.T("대상 프로그램 이름"),
        ["Path"] = Loc.T("실행 파일 (시나리오 파일 기준)"),
        ["Arguments"] = Loc.T("실행 인자"),
        ["WorkingDirectory"] = Loc.T("작업 폴더 (비우면 실행 파일 폴더)"),
        ["Environment"] = Loc.T("환경 변수"),
        ["Action"] = Loc.T("동작 (click 또는 setText)"),
        ["Control"] = Loc.T("컨트롤 (name:이름, class:EDIT#1, 또는 버튼 글자)"),
        ["Contains"] = Loc.T("기다릴 문구"),
        ["File"] = Loc.T("로그 파일 (작업 폴더 기준)"),
        ["Encoding"] = Loc.T("로그 파일 인코딩 (비우면 UTF-8)"),
        ["Force"] = Loc.T("안 닫히면 강제 종료"),
        ["WaitMs"] = Loc.T("닫힐 때까지 기다릴 시간 (ms)"),

        // Where one name means different things on different objects.
        ["CycleOptions.Count"] = Loc.T("사이클 수"),
        ["CycleOptions.TimeoutMs"] = Loc.T("사이클 제한 시간 (ms)"),
        ["FaultStep.Count"] = Loc.T("발생 횟수 (비우면 제한 없음)"),
        ["WaitSignalStep.Name"] = Loc.T("신호 이름"),
        ["SendStep.Payload"] = Loc.T("보낼 내용"),
        ["InjectStep.Payload"] = Loc.T("받은 것으로 할 내용"),
        ["UiStep.Text"] = Loc.T("입력할 텍스트 (setText)"),
        ["SetTagStep.Text"] = Loc.T("문자열 값 (문자열 태그에 쓸 때)"),
        ["AtLeast"] = Loc.T("이 값 이상"),
        ["AtMost"] = Loc.T("이 값 이하"),
        ["NotEquals"] = Loc.T("이 값이 아님"),
        ["BitsSet"] = Loc.T("켜져 있어야 할 비트 (마스크)"),
        ["BitsClear"] = Loc.T("꺼져 있어야 할 비트 (마스크)"),
        ["WaitTagStep.EqualsText"] = Loc.T("기다릴 문자열"),
        ["StartsWith"] = Loc.T("이 문자열로 시작"),
        ["WaitTagStep.Contains"] = Loc.T("이 문자열을 포함"),
        ["WaitMessageStep.Contains"] = Loc.T("이 문자열을 포함"),
        ["Matches"] = Loc.T("정규식"),
        ["WaitLogStep.Control"] = Loc.T("로그를 보여 주는 컨트롤 (file과 둘 중 하나)"),
    };

    /// <summary>Common settings shown first and last, around a step's own.</summary>
    private static readonly string[] First = ["Id", "Device", "Program"];
    private static readonly string[] Last = ["TimeoutMs", "StartsCycle"];

    private readonly object _target;
    private readonly PropertyInfo _property;
    private readonly Action _changed;
    private readonly bool _nullable;
    private string _text;
    private bool _flag;

    [ObservableProperty]
    private string _error = string.Empty;

    private StepFieldViewModel(object target, PropertyInfo property, FieldKind kind, IReadOnlyList<string> options, Action changed)
    {
        _target = target;
        _property = property;
        _changed = changed;
        Kind = kind;
        Options = options;
        var labels = Labels;
        Label = labels.GetValueOrDefault($"{target.GetType().Name}.{property.Name}") ?? labels.GetValueOrDefault(property.Name, property.Name);
        _nullable = Nullable.GetUnderlyingType(property.PropertyType) is not null
            // A context per use: NullabilityInfoContext caches without locking, so a shared one breaks when two forms load at once.
            || (property.PropertyType == typeof(string) && new NullabilityInfoContext().Create(property).WriteState == NullabilityState.Nullable);
        var value = property.GetValue(target);
        _flag = value is true;
        _text = Format(value);
    }

    /// <summary>How it is edited.</summary>
    public FieldKind Kind { get; }

    /// <summary>What it is, for the label.</summary>
    public string Label { get; }

    /// <summary>The property's name in code, for tests.</summary>
    public string Name => _property.Name;

    /// <summary>Choices offered for a device.</summary>
    public IReadOnlyList<string> Options { get; }

    /// <summary>The value as text. Setting it checks and stores it, or sets <see cref="Error"/>.</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (Kind == FieldKind.ReadOnly || !SetProperty(ref _text, value ?? string.Empty))
            {
                return;
            }

            if (TryParse(_text, out var parsed, out var problem))
            {
                Error = string.Empty;
                _property.SetValue(_target, parsed);
                _changed();
            }
            else
            {
                Error = problem;
            }
        }
    }

    /// <summary>The value of an on/off setting.</summary>
    public bool Flag
    {
        get => _flag;
        set
        {
            if (SetProperty(ref _flag, value))
            {
                _property.SetValue(_target, value);
                _changed();
            }
        }
    }

    /// <summary>The settings of an object that can be edited here, in a sensible order.</summary>
    /// <param name="target">The step, scenario or cycle options.</param>
    /// <param name="only">Property names to include, or null for all.</param>
    /// <param name="devices">The project's device ids.</param>
    /// <param name="changed">Called after a value is stored.</param>
    /// <returns>The fields.</returns>
    public static IEnumerable<StepFieldViewModel> For(object target, IReadOnlyCollection<string>? only, Func<IReadOnlyList<string>> devices, Action changed)
    {
        ArgumentNullException.ThrowIfNull(target);
        var properties = target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.CanWrite && p.GetCustomAttribute<JsonIgnoreAttribute>() is null && p.Name != "Schema")
            .Where(p => only is null || only.Contains(p.Name))
            .OrderBy(p => Array.IndexOf(First, p.Name) is var f and >= 0 ? f : Array.IndexOf(Last, p.Name) is var l and >= 0 ? 100 + l : 10);
        foreach (var property in properties)
        {
            var kind = KindOf(property);
            yield return new StepFieldViewModel(target, property, kind, kind == FieldKind.Device ? devices() : [], changed);
        }
    }

    private static FieldKind KindOf(PropertyInfo property)
    {
        var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        return property.Name == "Device" ? FieldKind.Device
            : type == typeof(bool) ? FieldKind.Flag
            : type == typeof(string) ? FieldKind.Text
            : type == typeof(double) || type == typeof(int) || type == typeof(ulong) ? FieldKind.Number
            : type == typeof(Dictionary<string, double>) ? FieldKind.Text
            : FieldKind.ReadOnly;
    }

    private static string Format(object? value) => value switch
    {
        null => string.Empty,
        double d => d.ToString("0.###", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        Dictionary<string, double> targets => string.Join(", ", targets.Select(t => $"{t.Key}={t.Value.ToString("0.###", CultureInfo.InvariantCulture)}")),
        string s => s,
        ICollection c => Loc.F("{0}개 (JSON에서 편집)", c.Count),
        _ => value.ToString() ?? string.Empty,
    };

    private bool TryParse(string text, out object? value, out string problem)
    {
        value = null;
        problem = string.Empty;
        var type = Nullable.GetUnderlyingType(_property.PropertyType) ?? _property.PropertyType;
        var trimmed = text.Trim();
        if (trimmed.Length == 0 && (_nullable || type == typeof(string)))
        {
            value = type == typeof(string) && !_nullable ? string.Empty : null;
            return true;
        }

        if (type == typeof(string))
        {
            value = text;
            return true;
        }

        if (type == typeof(double) && double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d))
        {
            value = d;
            return true;
        }

        if (type == typeof(int) && int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
        {
            value = i;
            return true;
        }

        if (type == typeof(ulong) && ulong.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var u))
        {
            value = u;
            return true;
        }

        if (type == typeof(Dictionary<string, double>))
        {
            var targets = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var part in trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var pair = part.Split('=', 2, StringSplitOptions.TrimEntries);
                if (pair.Length != 2 || pair[0].Length == 0 || !double.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var mm))
                {
                    problem = Loc.T("축=위치 형식으로 쓰세요. 예: X=100, Z=200");
                    return false;
                }

                targets[pair[0]] = mm;
            }

            value = targets;
            return true;
        }

        problem = type == typeof(int) || type == typeof(ulong) ? Loc.T("정수를 입력하세요.") : Loc.T("숫자를 입력하세요. 소수점은 마침표(.)로 씁니다.");
        return false;
    }
}
