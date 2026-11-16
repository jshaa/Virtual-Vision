using VirtualVision.Application.Cad;
using VirtualVision.Application.Running;
using VirtualVision.Application.Scenarios;
using VirtualVision.Drivers;
using VirtualVision.Infrastructure.Plugins;
using VirtualVision.Services;
using VirtualVision.ViewModels;
using Xunit;

namespace VirtualVision.App.Tests;

/// <summary>Editing a scenario as a form, with the JSON kept in step.</summary>
public sealed class ScenarioEditorTests
{
    private const string Sample = """
        {
          // A comment the form cannot keep.
          "schema": "vv.scenario/1",
          "name": "검사 후 이송",
          "cycle": { "count": 100, "targetMs": 5200, "timeoutMs": 20000, "stepTimeoutMs": 8000 },
          "setup": [ { "type": "home", "id": "원점 X", "device": "gantry", "axis": "X" } ],
          "steps": [
            { "type": "setTag", "id": "제품 도착", "device": "plc1", "tag": "Part.Present", "value": 1 },
            { "type": "trigger", "id": "검사", "device": "cam1", "expect": "ok" },
            { "type": "move", "id": "이송", "device": "gantry", "targets": { "X": 1200 }, "velocityMmPerS": 800 },
            { "type": "parallel", "id": "복귀", "branches": [ [ { "type": "delay", "ms": 5 } ], [ { "type": "delay", "ms": 7 } ] ] }
          ]
        }
        """;

    private static (ScenarioEditorViewModel Editor, List<string> Saved) Editor()
    {
        var editor = new ScenarioEditorViewModel(() => ["plc1", "cam1", "gantry"]);
        var saved = new List<string>();
        editor.Changed += saved.Add;
        Assert.True(editor.Load(Sample));
        return (editor, saved);
    }

    private static StepFieldViewModel Field(StepRowViewModel row, string name) => row.Fields.Single(f => f.Name == name);

    [Fact]
    public void Load_ShowsTheCycleSteps_WithTheirSettingsInOrder()
    {
        var (editor, saved) = Editor();

        Assert.Equal(4, editor.Steps.Count);
        Assert.Equal("1. PLC 태그 쓰기 · 제품 도착 [plc1]", editor.Steps[0].Title);
        Assert.Equal(["Id", "Device", "Tag", "Value", "Text", "TimeoutMs", "StartsCycle"], editor.Steps[0].Fields.Select(f => f.Name));
        Assert.Equal(FieldKind.Device, Field(editor.Steps[0], "Device").Kind);
        Assert.Equal(["plc1", "cam1", "gantry"], Field(editor.Steps[0], "Device").Options);
        Assert.Contains(editor.ScenarioFields, f => f.Name == "Count" && f.Text == "100");
        Assert.Empty(saved);
    }

    [Fact]
    public void EditingASetting_RewritesTheJson_AndKeepsWhatTheFormDoesNotShow()
    {
        var (editor, saved) = Editor();

        Field(editor.Steps[0], "Value").Text = "0";
        Field(editor.Steps[2], "Targets").Text = "X=10, Z=5.5";

        var scenario = ScenarioDefinition.Parse(saved[^1], "test");
        Assert.Equal(0, ((SetTagStep)scenario.Steps[0]).Value);
        Assert.Equal(new Dictionary<string, double> { ["X"] = 10, ["Z"] = 5.5 }, ((MoveStep)scenario.Steps[2]).Targets);
        Assert.Equal(800, ((MoveStep)scenario.Steps[2]).VelocityMmPerS);
        var parallel = (ParallelStep)scenario.Steps[3];
        Assert.Equal(2, parallel.Branches.Count);
        Assert.Equal(7, ((DelayStep)parallel.Branches[1][0]).Ms);
        Assert.Equal("원점 X", scenario.Setup[0].Id);
        Assert.Equal(FieldKind.ReadOnly, Field(editor.Steps[3], "Branches").Kind);
    }

    [Fact]
    public void InvalidInput_IsShownAtTheField_AndNotWritten()
    {
        var (editor, saved) = Editor();
        var value = Field(editor.Steps[0], "Value");

        value.Text = "1,5";
        Assert.NotEmpty(value.Error);
        Assert.Empty(saved);

        value.Text = "1.5";
        Assert.Empty(value.Error);
        Assert.Single(saved);

        var targets = Field(editor.Steps[2], "Targets");
        targets.Text = "X 10";
        Assert.NotEmpty(targets.Error);
    }

    [Fact]
    public void EmptyOptionalSettings_AreLeftOut()
    {
        var (editor, saved) = Editor();

        Field(editor.Steps[1], "Expect").Text = string.Empty;
        Field(editor.Steps[1], "TimeoutMs").Text = "500";
        Field(editor.Steps[1], "TimeoutMs").Text = string.Empty;

        var trigger = (TriggerStep)ScenarioDefinition.Parse(saved[^1], "test").Steps[1];
        Assert.Null(trigger.Expect);
        Assert.Null(trigger.TimeoutMs);
    }

    [Fact]
    public void Steps_CanBeAdded_Moved_Copied_AndRemoved()
    {
        var (editor, saved) = Editor();
        editor.Selected = editor.Steps[0];
        editor.NewKind = editor.Kinds.Single(k => k.Type == "delay");

        editor.AddCommand.Execute(null);
        Assert.Equal("2. 대기", editor.Steps[1].Title);
        Assert.Same(editor.Steps[1], editor.Selected);

        editor.MoveUpCommand.Execute(null);
        Assert.Equal("1. 대기", editor.Steps[0].Title);
        editor.DuplicateCommand.Execute(null);
        Assert.Equal(6, editor.Steps.Count);
        Field(editor.Steps[1], "Ms").Text = "40";
        Assert.Equal(0, ((DelayStep)ScenarioDefinition.Parse(saved[^1], "test").Steps[0]).Ms);

        editor.RemoveCommand.Execute(null);
        editor.Selected = editor.Steps[0];
        editor.RemoveCommand.Execute(null);
        Assert.Equal("1. PLC 태그 쓰기 · 제품 도착 [plc1]", editor.Steps[0].Title);
        Assert.Equal(4, ScenarioDefinition.Parse(saved[^1], "test").Steps.Count);
        Assert.False(editor.MoveUpCommand.CanExecute(null));
    }

    [Fact]
    public void NewDeviceSteps_StartOnTheFirstDevice()
    {
        var (editor, saved) = Editor();
        editor.NewKind = editor.Kinds.Single(k => k.Type == "trigger");

        // Added after the selected step, which is the first after loading.
        editor.AddCommand.Execute(null);

        Assert.Equal("plc1", ((TriggerStep)ScenarioDefinition.Parse(saved[^1], "test").Steps[1]).Device);
    }

    [Fact]
    public void SetupSteps_AreEditedTheSameWay()
    {
        var (editor, saved) = Editor();

        editor.EditingSetup = true;
        Assert.Single(editor.Steps);
        Field(editor.Steps[0], "Axis").Text = "Z";

        Assert.Equal("Z", ((HomeStep)ScenarioDefinition.Parse(saved[^1], "test").Setup[0]).Axis);
    }

    [Fact]
    public void BrokenJson_KeepsTheForm_AndSaysWhy()
    {
        var (editor, _) = Editor();

        Assert.False(editor.Load("{ \"schema\": \"vv.scenario/1\", "));

        Assert.NotEmpty(editor.Error);
        Assert.Equal(4, editor.Steps.Count);
    }

    private sealed class Dialogs : IUserDialogs
    {
        public int Asked { get; private set; }

        public SaveChoice Choice { get; set; } = SaveChoice.Cancel;

        public string? PickFileToOpen(string title, string filter) => null;

        public string? PickFileToSave(string title, string filter, string suggestedName) => null;

        public void ShowError(string title, string message)
        {
        }

        public SaveChoice AskToSave(string projectName)
        {
            Asked++;
            return Choice;
        }

        public bool ConfirmCadImport(CadImportViewModel settings, CadLibrary library) => false;
    }

    private sealed class NoConverter : ICadConverter
    {
        public bool IsAvailable => false;

        public Task ConvertAsync(string source, string output, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }

    private static (ShellViewModel Shell, Dialogs Dialogs) Shell()
    {
        var registry = new DriverRegistry([new VirtualCameraDriver()]);
        var dialogs = new Dialogs();
        var cad = new CadLibrary(Directory.CreateTempSubdirectory("vv-scenario-editor").FullName, new NoConverter());
        return (new ShellViewModel(registry, new RunController(registry), dialogs, [], cad), dialogs);
    }

    [Fact]
    public void Shell_ShowsTypedJsonInTheForm_AndTheFormsChangesInTheJson()
    {
        var (shell, _) = Shell();

        shell.ScenarioText = Sample;
        Assert.Equal(4, shell.ScenarioEditor.Steps.Count);

        var row = shell.ScenarioEditor.Steps[0];
        row.Fields.Single(f => f.Name == "Tag").Text = "Part.Ready";

        Assert.Contains("Part.Ready", shell.ScenarioText, StringComparison.Ordinal);
        Assert.Same(row, shell.ScenarioEditor.Steps[0]);
    }

    [Fact]
    public void NewScenario_AsksBeforeDroppingUnsavedText_AndNeverReusesTheOldFile()
    {
        var (shell, dialogs) = Shell();
        var file = Path.Combine(Directory.CreateTempSubdirectory("vv-scenario-new").FullName, "line.scenario.json");
        File.WriteAllText(file, Sample);
        shell.LoadScenarioFile(file);

        shell.NewScenarioCommand.Execute(null);
        Assert.Equal(0, dialogs.Asked);
        Assert.Empty(shell.ScenarioPath);
        Assert.Contains("새 시나리오", shell.ScenarioText, StringComparison.Ordinal);

        shell.ScenarioEditor.NewKind = shell.ScenarioEditor.Kinds[0];
        shell.ScenarioEditor.AddCommand.Execute(null);
        var edited = shell.ScenarioText;
        shell.NewScenarioCommand.Execute(null);
        Assert.Equal(1, dialogs.Asked);
        Assert.Equal(edited, shell.ScenarioText);
        Assert.Equal(Sample, File.ReadAllText(file));
    }
}
