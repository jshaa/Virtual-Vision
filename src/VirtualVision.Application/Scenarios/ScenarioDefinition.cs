using System.Text.Json;
using System.Text.Json.Serialization;
using VirtualVision.Application.Projects;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Application.Scenarios;

/// <summary>One action of a scenario.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(DelayStep), "delay")]
[JsonDerivedType(typeof(SetTagStep), "setTag")]
[JsonDerivedType(typeof(WaitTagStep), "waitTag")]
[JsonDerivedType(typeof(TriggerStep), "trigger")]
[JsonDerivedType(typeof(HomeStep), "home")]
[JsonDerivedType(typeof(MoveStep), "move")]
[JsonDerivedType(typeof(SetIoStep), "setIo")]
[JsonDerivedType(typeof(WaitIoStep), "waitIo")]
[JsonDerivedType(typeof(SendStep), "send")]
[JsonDerivedType(typeof(WaitMessageStep), "waitMessage")]
[JsonDerivedType(typeof(InjectStep), "inject")]
[JsonDerivedType(typeof(WaitSignalStep), "waitSignal")]
[JsonDerivedType(typeof(FaultStep), "fault")]
[JsonDerivedType(typeof(ParallelStep), "parallel")]
[JsonDerivedType(typeof(LaunchStep), "launch")]
[JsonDerivedType(typeof(UiStep), "ui")]
[JsonDerivedType(typeof(WaitLogStep), "waitLog")]
[JsonDerivedType(typeof(StopProgramStep), "stopProgram")]
public abstract class ScenarioStep
{
    /// <summary>Name shown in reports. Defaults to the position and type.</summary>
    public string? Id { get; set; }

    /// <summary>Time limit overriding the cycle's step limit.</summary>
    public double? TimeoutMs { get; set; }

    /// <summary>
    /// Marks the step that begins a cycle, such as waiting for a part. It may wait indefinitely, and cycle time is
    /// measured from when it completes, so idle time between parts does not count as tact time.
    /// </summary>
    public bool StartsCycle { get; set; }

    /// <summary>The device this step acts on, if any.</summary>
    [JsonIgnore]
    public virtual string? TargetDevice => null;
}

/// <summary>Base of steps that act on a device.</summary>
public abstract class DeviceStep : ScenarioStep
{
    /// <summary>The device id.</summary>
    public string Device { get; set; } = string.Empty;

    /// <inheritdoc />
    [JsonIgnore]
    public override string? TargetDevice => Device;
}

/// <summary>Waits for a fixed time.</summary>
public sealed class DelayStep : ScenarioStep
{
    /// <summary>The time to wait.</summary>
    public double Ms { get; set; }
}

/// <summary>Writes a PLC tag.</summary>
public sealed class SetTagStep : DeviceStep
{
    /// <summary>The tag name.</summary>
    public string Tag { get; set; } = string.Empty;

    /// <summary>The value to write.</summary>
    public double Value { get; set; }
}

/// <summary>Waits until a PLC tag holds a value.</summary>
public sealed class WaitTagStep : DeviceStep
{
    /// <summary>The tag name.</summary>
    public string Tag { get; set; } = string.Empty;

    /// <summary>The value to wait for.</summary>
    public double EqualsValue { get; set; }
}

/// <summary>Triggers a camera and waits for the frame.</summary>
public sealed class TriggerStep : DeviceStep
{
    /// <summary>The required result: "ok" or "ng". Null accepts either.</summary>
    public string? Expect { get; set; }
}

/// <summary>Homes an axis and waits until done.</summary>
public sealed class HomeStep : DeviceStep
{
    /// <summary>The axis name.</summary>
    public string Axis { get; set; } = string.Empty;
}

/// <summary>Moves one or more axes and waits until done. Several axes move in a straight line.</summary>
public sealed class MoveStep : DeviceStep
{
    /// <summary>Target position by axis name, in millimeters.</summary>
    public Dictionary<string, double> Targets { get; set; } = [];

    /// <summary>Speed limit along the path.</summary>
    public double VelocityMmPerS { get; set; } = 100;

    /// <summary>Acceleration along the path.</summary>
    public double AccelerationMmPerS2 { get; set; } = 500;
}

/// <summary>Drives a digital input or output.</summary>
public sealed class SetIoStep : DeviceStep
{
    /// <summary>The zero-based channel.</summary>
    public int Channel { get; set; }

    /// <summary>True for an output, false for an input.</summary>
    public bool Output { get; set; } = true;

    /// <summary>The level to drive.</summary>
    public bool Level { get; set; } = true;
}

/// <summary>Waits until a digital channel holds a level.</summary>
public sealed class WaitIoStep : DeviceStep
{
    /// <summary>The zero-based channel.</summary>
    public int Channel { get; set; }

    /// <summary>True for an output, false for an input.</summary>
    public bool Output { get; set; }

    /// <summary>The level to wait for.</summary>
    public bool Level { get; set; } = true;
}

/// <summary>Sends a text message to a device's peer.</summary>
public sealed class SendStep : DeviceStep
{
    /// <summary>The text to send.</summary>
    public string Payload { get; set; } = string.Empty;
}

/// <summary>Waits for a text message. Messages arriving early are kept, so a fast reply cannot be lost.</summary>
public sealed class WaitMessageStep : DeviceStep
{
    /// <summary>The text to wait for.</summary>
    [JsonPropertyName("equals")]
    public string EqualsText { get; set; } = string.Empty;

    /// <summary>
    /// Another message that also satisfies this step without being consumed, for an intermediate reply that may be
    /// skipped because a later reply supersedes it.
    /// </summary>
    public string? AlsoCompletedBy { get; set; }

    /// <summary>When set, the step checks the opposite: no such message for this long, or it fails.</summary>
    public double? AbsentForMs { get; set; }

    /// <summary>When set, any message starting with this text completes the step, for messages carrying values.</summary>
    public string? StartsWith { get; set; }
}

/// <summary>Simulates a message from a device's peer, so that a scenario can run without external programs.</summary>
public sealed class InjectStep : DeviceStep
{
    /// <summary>The text the peer would have sent.</summary>
    public string Payload { get; set; } = string.Empty;
}

/// <summary>Waits for an external program to report something through the bridge.</summary>
public sealed class WaitSignalStep : ScenarioStep
{
    /// <summary>The signal name.</summary>
    public string Name { get; set; } = string.Empty;
}

/// <summary>Arms a fault on a device.</summary>
public sealed class FaultStep : DeviceStep
{
    /// <summary>Device-defined fault name.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Chance of firing per opportunity.</summary>
    public double Probability { get; set; } = 1;

    /// <summary>Firings before the fault disarms. Null means unlimited.</summary>
    public int? Count { get; set; }

    /// <summary>Fault-specific number.</summary>
    public double Magnitude { get; set; }

    /// <summary>Fault-specific text.</summary>
    public string? Text { get; set; }

    /// <summary>When set, the fault is armed only in this cycle (1-based).</summary>
    public int? OnlyInCycle { get; set; }
}

/// <summary>Runs branches at the same time and continues once all have finished. The first failure stops the others.</summary>
public sealed class ParallelStep : ScenarioStep
{
    /// <summary>The branches, each a sequence of steps.</summary>
    public List<List<ScenarioStep>> Branches { get; set; } = [];
}

/// <summary>
/// Base of steps that act on the program under test, started by a <see cref="LaunchStep"/>. These steps need real time:
/// they run in <c>vv serve --mode realtime</c> and from the screen, not in <c>vv run</c>.
/// </summary>
public abstract class ProgramStep : ScenarioStep
{
    /// <summary>The name a launch step gave the program.</summary>
    public string Program { get; set; } = string.Empty;
}

/// <summary>Starts the program under test and waits until it shows its main window.</summary>
public sealed class LaunchStep : ProgramStep
{
    /// <summary>The executable, relative to the scenario file when not rooted.</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>Command-line arguments.</summary>
    public string? Arguments { get; set; }

    /// <summary>Working directory; the executable's folder when absent.</summary>
    public string? WorkingDirectory { get; set; }

    /// <summary>False for a program without a window (a console or background program): ready once started.</summary>
    public bool? WaitForWindow { get; set; }

    /// <summary>Dialogs to answer by themselves for as long as the program runs, such as a missing camera notice.</summary>
    public List<VirtualVision.Infrastructure.Programs.DialogRule>? Dialogs { get; set; }
}

/// <summary>
/// Operates a control of the program under test: "click" presses a button, "setText" replaces a field's text. A control
/// is named "name:txtIp" (WinForms control name), "class:EDIT#2" (second control whose window class contains EDIT) or by
/// its text, such as "Connect".
/// </summary>
public sealed class UiStep : ProgramStep
{
    /// <summary>"click" or "setText".</summary>
    public string Action { get; set; } = "click";

    /// <summary>The control.</summary>
    public string Control { get; set; } = string.Empty;

    /// <summary>The text for "setText".</summary>
    public string? Text { get; set; }
}

/// <summary>
/// Waits until the program under test writes a log line containing a text. Lines read by one step are not read again by
/// the next, as with <see cref="WaitMessageStep"/>. The log is a control on screen or a file.
/// </summary>
public sealed class WaitLogStep : ProgramStep
{
    /// <summary>Text the line must contain.</summary>
    public string Contains { get; set; } = string.Empty;

    /// <summary>A text box or list box showing the log.</summary>
    public string? Control { get; set; }

    /// <summary>A log file, relative to the program's working directory when not rooted.</summary>
    public string? File { get; set; }

    /// <summary>The file's encoding, such as "ks_c_5601-1987" for Korean ANSI. UTF-8 when absent.</summary>
    public string? Encoding { get; set; }

    /// <summary>When set, the step checks the opposite: no such line for this long, or it fails.</summary>
    public double? AbsentForMs { get; set; }
}

/// <summary>
/// Closes the program under test as a user would and waits for it to end. Without <see cref="Force"/>, a program that does
/// not close by itself fails the step and is left running.
/// </summary>
public sealed class StopProgramStep : ProgramStep
{
    /// <summary>Ends the process when it has not closed in time.</summary>
    public bool Force { get; set; }

    /// <summary>How long to wait for it to close.</summary>
    public double WaitMs { get; set; } = 5000;
}

/// <summary>Timing rules of a cycle.</summary>
public sealed class CycleOptions
{
    /// <summary>Number of cycles to run.</summary>
    public int Count { get; set; } = 1;

    /// <summary>Target cycle time for pass/fail statistics. Zero disables the comparison.</summary>
    public double TargetMs { get; set; }

    /// <summary>Time limit of a whole cycle.</summary>
    public double TimeoutMs { get; set; } = 35_000;

    /// <summary>Default time limit of each step.</summary>
    public double StepTimeoutMs { get; set; } = 10_000;

    /// <summary>Pause between cycles.</summary>
    public double IntervalMs { get; set; }

    /// <summary>What to do after a failed cycle: "continue" or "stop".</summary>
    public string OnFailure { get; set; } = "continue";
}

/// <summary>Ends the current cycle when a device receives a given message. An in-band reset, as used by real protocols.</summary>
public sealed class AbortCondition
{
    /// <summary>The device to watch.</summary>
    public string Device { get; set; } = string.Empty;

    /// <summary>The message that aborts the cycle.</summary>
    [JsonPropertyName("equals")]
    public string EqualsText { get; set; } = string.Empty;
}

/// <summary>A repeatable automatic test of a line.</summary>
public sealed class ScenarioDefinition
{
    /// <summary>The schema version this code reads and writes.</summary>
    public const string CurrentSchema = "vv.scenario/1";

    /// <summary>The format name in <see cref="Schema"/>.</summary>
    public const string SchemaKind = "vv.scenario";

    /// <summary>The format version this code reads and writes.</summary>
    public const int CurrentVersion = 1;

    /// <summary>
    /// Upgrade steps keyed by the format version they upgrade from (see <see cref="FileFormat"/>). Empty while the
    /// format is at version 1.
    /// </summary>
    internal static readonly IReadOnlyDictionary<int, Action<System.Text.Json.Nodes.JsonObject>> Upgrades =
        new Dictionary<int, Action<System.Text.Json.Nodes.JsonObject>>();

    /// <summary>Schema version of the file.</summary>
    public string Schema { get; set; } = CurrentSchema;

    /// <summary>Scenario name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Seed overriding the project's. Null uses the project's.</summary>
    public ulong? Seed { get; set; }

    /// <summary>Timing rules.</summary>
    public CycleOptions Cycle { get; set; } = new();

    /// <summary>Steps run once before the first cycle, such as homing.</summary>
    public List<ScenarioStep> Setup { get; set; } = [];

    /// <summary>Steps of one cycle.</summary>
    public List<ScenarioStep> Steps { get; set; } = [];

    /// <summary>Optional in-band abort.</summary>
    public AbortCondition? AbortOn { get; set; }

    /// <summary>The folder of the file this scenario was read from, for relative paths in steps. Not saved.</summary>
    [JsonIgnore]
    public string? BaseDirectory { get; set; }

    /// <summary>Reads a scenario file.</summary>
    /// <param name="path">The file to read.</param>
    /// <returns>The scenario.</returns>
    /// <exception cref="DefinitionException">The file is malformed.</exception>
    public static ScenarioDefinition Load(string path)
    {
        var scenario = Parse(File.ReadAllText(path), path);
        scenario.BaseDirectory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path));
        return scenario;
    }

    /// <summary>Reads scenario text, upgrading it first if it was written by an earlier version.</summary>
    /// <param name="json">The scenario's JSON.</param>
    /// <param name="path">Where it came from, for error messages.</param>
    /// <returns>The scenario.</returns>
    /// <exception cref="DefinitionException">The text is malformed or from an unsupported version.</exception>
    public static ScenarioDefinition Parse(string json, string path)
    {
        ArgumentNullException.ThrowIfNull(json);
        ScenarioDefinition? scenario;
        try
        {
            json = FileFormat.UpgradeIfOlder(json, path, SchemaKind, CurrentVersion, Upgrades, Loc.T("시나리오")) ?? json;
            scenario = JsonSerializer.Deserialize<ScenarioDefinition>(json, DefinitionJson.Options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            throw new DefinitionException(path, [Loc.T("JSON 오류: ") + ex.Message]);
        }

        if (scenario is null)
        {
            throw new DefinitionException(path, [Loc.T("파일이 비어 있습니다.")]);
        }

        if (scenario.Schema != CurrentSchema)
        {
            throw new DefinitionException(path, [Loc.F("지원하지 않는 시나리오 버전입니다: {0}", scenario.Schema)]);
        }

        return scenario;
    }
}
