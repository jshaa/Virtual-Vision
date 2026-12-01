using System.Text.Json.Serialization;

namespace VirtualVision.Application.Rules;

/// <summary>
/// A reaction that runs by itself for as long as the project runs, independent of any scenario: when its trigger fires,
/// after an optional delay, its actions run in order. Rules make a virtual PLC answer like a real one (a done bit after
/// a request, a heartbeat, an echo), connect devices (a PLC bit triggers a camera, PLC registers drive an axis), and
/// keep scenarios to what is being tested.
/// </summary>
public sealed class RuleDefinition
{
    /// <summary>Unique name, shown in the trace.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>False keeps the rule in the file without running it.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>What starts the rule.</summary>
    public RuleTrigger? When { get; set; }

    /// <summary>Time between the trigger and the first action.</summary>
    public double DelayMs { get; set; }

    /// <summary>The actions, run in order. Motion and camera actions wait until they finish.</summary>
    public List<RuleAction> Then { get; set; } = [];
}

/// <summary>What starts a rule.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(TagTrigger), "tag")]
[JsonDerivedType(typeof(IoTrigger), "io")]
[JsonDerivedType(typeof(MessageTrigger), "message")]
[JsonDerivedType(typeof(EveryTrigger), "every")]
public abstract class RuleTrigger
{
}

/// <summary>
/// Fires when a PLC tag's condition becomes true, not while it stays true. A condition already true when the run starts
/// does not fire. Every setting given must hold; string tags take the text settings.
/// </summary>
public sealed class TagTrigger : RuleTrigger
{
    /// <summary>The PLC.</summary>
    public string Device { get; set; } = string.Empty;

    /// <summary>The tag name.</summary>
    public string Tag { get; set; } = string.Empty;

    /// <summary>The value must equal this.</summary>
    public double? EqualsValue { get; set; }

    /// <summary>The value must be at least this.</summary>
    public double? AtLeast { get; set; }

    /// <summary>The value must be at most this.</summary>
    public double? AtMost { get; set; }

    /// <summary>The value must differ from this.</summary>
    public double? NotEquals { get; set; }

    /// <summary>Every bit of this mask must be on.</summary>
    public int? BitsSet { get; set; }

    /// <summary>Every bit of this mask must be off.</summary>
    public int? BitsClear { get; set; }

    /// <summary>For a string tag: the text must equal this.</summary>
    public string? EqualsText { get; set; }

    /// <summary>For a string tag: the text must start with this.</summary>
    public string? StartsWith { get; set; }

    /// <summary>For a string tag: the text must contain this.</summary>
    public string? Contains { get; set; }

    /// <summary>True when a text setting is given.</summary>
    [JsonIgnore]
    public bool IsText => EqualsText is not null || StartsWith is not null || Contains is not null;

    /// <summary>True when any setting is given.</summary>
    [JsonIgnore]
    public bool HasCondition => IsText || EqualsValue is not null || AtLeast is not null || AtMost is not null || NotEquals is not null || BitsSet is not null || BitsClear is not null;

    /// <summary>Checks a numeric value.</summary>
    /// <param name="value">The value.</param>
    /// <returns>True when every setting holds.</returns>
    public bool Holds(double value)
    {
        var bits = double.IsFinite(value) ? (long)value : 0;
        return (EqualsValue is not { } equal || value.Equals(equal))
            && (AtLeast is not { } min || value >= min)
            && (AtMost is not { } max || value <= max)
            && (NotEquals is not { } other || !value.Equals(other))
            && (BitsSet is not { } set || (bits & set) == set)
            && (BitsClear is not { } clear || (bits & clear) == 0);
    }

    /// <summary>Checks a string tag's text.</summary>
    /// <param name="text">The text.</param>
    /// <returns>True when every setting holds.</returns>
    public bool Holds(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return (EqualsText is null || text == EqualsText)
            && (StartsWith is null || text.StartsWith(StartsWith, StringComparison.Ordinal))
            && (Contains is null || text.Contains(Contains, StringComparison.Ordinal));
    }
}

/// <summary>Fires when a digital IO point changes to a level.</summary>
public sealed class IoTrigger : RuleTrigger
{
    /// <summary>The IO device.</summary>
    public string Device { get; set; } = string.Empty;

    /// <summary>The point, from 0.</summary>
    public int Channel { get; set; }

    /// <summary>True for an output point, false for an input point (as in waitIo).</summary>
    public bool Output { get; set; }

    /// <summary>The level that fires the rule.</summary>
    public bool Level { get; set; } = true;
}

/// <summary>Fires when a text device receives a matching message. Exactly one of the settings is given.</summary>
public sealed class MessageTrigger : RuleTrigger
{
    /// <summary>The text device.</summary>
    public string Device { get; set; } = string.Empty;

    /// <summary>The whole message.</summary>
    [JsonPropertyName("equals")]
    public string? EqualsText { get; set; }

    /// <summary>The message starts with this.</summary>
    public string? StartsWith { get; set; }

    /// <summary>The message contains this.</summary>
    public string? Contains { get; set; }

    /// <summary>The message matches this regular expression (.NET syntax).</summary>
    public string? Matches { get; set; }

    /// <summary>Longest time a regular expression may take on one message.</summary>
    internal static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(200);

    /// <summary>The settings given.</summary>
    [JsonIgnore]
    public int PatternCount => new[] { EqualsText, StartsWith, Contains, Matches }.Count(p => p is { Length: > 0 });

    /// <summary>The message test.</summary>
    /// <returns>The test.</returns>
    public Func<string, bool> Test()
    {
        if (StartsWith is { Length: > 0 } prefix)
        {
            return m => m.StartsWith(prefix, StringComparison.Ordinal);
        }

        if (Contains is { Length: > 0 } part)
        {
            return m => m.Contains(part, StringComparison.Ordinal);
        }

        if (Matches is { Length: > 0 } pattern)
        {
            return new System.Text.RegularExpressions.Regex(pattern, System.Text.RegularExpressions.RegexOptions.CultureInvariant, MatchTimeout).IsMatch;
        }

        var whole = EqualsText ?? string.Empty;
        return m => m == whole;
    }
}

/// <summary>Fires every period of simulation time, the first time one period after the run starts.</summary>
public sealed class EveryTrigger : RuleTrigger
{
    /// <summary>The period.</summary>
    public double Ms { get; set; }
}

/// <summary>One action of a rule.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(DelayAction), "delay")]
[JsonDerivedType(typeof(SetTagAction), "setTag")]
[JsonDerivedType(typeof(AddTagAction), "addTag")]
[JsonDerivedType(typeof(CopyTagAction), "copyTag")]
[JsonDerivedType(typeof(SetIoAction), "setIo")]
[JsonDerivedType(typeof(SendAction), "send")]
[JsonDerivedType(typeof(InjectAction), "inject")]
[JsonDerivedType(typeof(TriggerAction), "trigger")]
[JsonDerivedType(typeof(HomeAction), "home")]
[JsonDerivedType(typeof(MoveAction), "move")]
public abstract class RuleAction
{
}

/// <summary>Waits before the next action.</summary>
public sealed class DelayAction : RuleAction
{
    /// <summary>The time to wait.</summary>
    public double Ms { get; set; }
}

/// <summary>Writes a PLC tag: a number, or text for a string tag.</summary>
public sealed class SetTagAction : RuleAction
{
    /// <summary>The PLC.</summary>
    public string Device { get; set; } = string.Empty;

    /// <summary>The tag name.</summary>
    public string Tag { get; set; } = string.Empty;

    /// <summary>The value.</summary>
    public double Value { get; set; }

    /// <summary>The text for a string tag, instead of <see cref="Value"/>.</summary>
    public string? Text { get; set; }
}

/// <summary>Adds to a numeric tag, such as a heartbeat counter, optionally wrapping back to 0.</summary>
public sealed class AddTagAction : RuleAction
{
    /// <summary>The PLC.</summary>
    public string Device { get; set; } = string.Empty;

    /// <summary>The tag name.</summary>
    public string Tag { get; set; } = string.Empty;

    /// <summary>The amount to add.</summary>
    public double Value { get; set; } = 1;

    /// <summary>When set, the result wraps: it is kept from 0 up to (not including) this.</summary>
    public double? Modulo { get; set; }
}

/// <summary>Copies one tag to another, such as echoing a request code back; both numeric or both text.</summary>
public sealed class CopyTagAction : RuleAction
{
    /// <summary>The PLC written to.</summary>
    public string Device { get; set; } = string.Empty;

    /// <summary>The tag written to.</summary>
    public string Tag { get; set; } = string.Empty;

    /// <summary>The PLC read from; the same PLC when absent.</summary>
    public string? FromDevice { get; set; }

    /// <summary>The tag read from.</summary>
    public string FromTag { get; set; } = string.Empty;
}

/// <summary>Sets a digital IO point.</summary>
public sealed class SetIoAction : RuleAction
{
    /// <summary>The IO device.</summary>
    public string Device { get; set; } = string.Empty;

    /// <summary>The point, from 0.</summary>
    public int Channel { get; set; }

    /// <summary>True for an output point, false for an input point (as in setIo).</summary>
    public bool Output { get; set; } = true;

    /// <summary>The level.</summary>
    public bool Level { get; set; } = true;
}

/// <summary>Sends a message from a text device to its peer.</summary>
public sealed class SendAction : RuleAction
{
    /// <summary>The text device.</summary>
    public string Device { get; set; } = string.Empty;

    /// <summary>The message.</summary>
    public string Payload { get; set; } = string.Empty;
}

/// <summary>Acts as if a text device received a message from its peer.</summary>
public sealed class InjectAction : RuleAction
{
    /// <summary>The text device.</summary>
    public string Device { get; set; } = string.Empty;

    /// <summary>The message.</summary>
    public string Payload { get; set; } = string.Empty;
}

/// <summary>Triggers a camera; the next action runs once its frame is ready.</summary>
public sealed class TriggerAction : RuleAction
{
    /// <summary>The camera.</summary>
    public string Device { get; set; } = string.Empty;
}

/// <summary>Homes an axis; the next action runs once it is done.</summary>
public sealed class HomeAction : RuleAction
{
    /// <summary>The motion controller.</summary>
    public string Device { get; set; } = string.Empty;

    /// <summary>The axis.</summary>
    public string Axis { get; set; } = string.Empty;
}

/// <summary>
/// Moves axes, several together in a straight line; the next action runs once they arrive. Targets are fixed, or read
/// from PLC tags when the move starts, as a positioning module reads them from its PLC.
/// </summary>
public sealed class MoveAction : RuleAction
{
    /// <summary>The motion controller.</summary>
    public string Device { get; set; } = string.Empty;

    /// <summary>Fixed targets by axis, in mm.</summary>
    public Dictionary<string, double> Targets { get; set; } = [];

    /// <summary>Targets read from numeric tags by axis, each written "device:tag", such as "plc1:Target.X".</summary>
    public Dictionary<string, string> TargetsFromTags { get; set; } = [];

    /// <summary>Speed.</summary>
    public double VelocityMmPerS { get; set; } = 100;

    /// <summary>Acceleration and deceleration.</summary>
    public double AccelerationMmPerS2 { get; set; } = 500;
}
