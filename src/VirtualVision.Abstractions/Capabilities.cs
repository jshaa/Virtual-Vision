namespace VirtualVision.Abstractions;

/// <summary>Generic manual operation, used by the UI to build a device panel without knowing the device type.</summary>
public interface IManualControl
{
    /// <summary>The commands this device offers.</summary>
    IReadOnlyList<ManualCommand> ManualCommands { get; }

    /// <summary>Runs a manual command.</summary>
    /// <param name="commandId">The command's <see cref="ManualCommand.Id"/>.</param>
    /// <param name="arguments">Values by parameter name.</param>
    /// <returns>A short result for the operator.</returns>
    string Execute(string commandId, IReadOnlyDictionary<string, string> arguments);
}

/// <summary>Logical PLC memory. Scenarios and clients use tag names, never vendor addresses.</summary>
public interface IPlcMemory
{
    /// <summary>The defined tag names.</summary>
    IReadOnlyList<string> TagNames { get; }

    /// <summary>Reads a tag. Booleans read as 0 or 1.</summary>
    /// <param name="tag">The tag name.</param>
    /// <returns>The current value.</returns>
    double ReadTag(string tag);

    /// <summary>Writes a tag.</summary>
    /// <param name="tag">The tag name.</param>
    /// <param name="value">The new value. Booleans treat non-zero as true.</param>
    void WriteTag(string tag, double value);

    /// <summary>Raised when any tag's value changes, whichever side wrote it.</summary>
    event Action<string, double>? TagChanged;
}

/// <summary>
/// String tags of a PLC memory: text kept in consecutive words, such as a model code or a barcode. A string tag is listed in
/// <see cref="IPlcMemory.TagNames"/>, reads as NaN through <see cref="IPlcMemory.ReadTag"/>, refuses numeric writes, and
/// reports its changes through <see cref="TextChanged"/> rather than <see cref="IPlcMemory.TagChanged"/>.
/// </summary>
public interface IPlcText
{
    /// <summary>Asks whether a tag holds text.</summary>
    /// <param name="tag">The tag name.</param>
    /// <returns>True for a string tag.</returns>
    bool IsText(string tag);

    /// <summary>Reads a string tag, up to its first NUL character.</summary>
    /// <param name="tag">The tag name.</param>
    /// <returns>The text.</returns>
    string ReadText(string tag);

    /// <summary>Writes a string tag; the rest of its words are filled with NUL.</summary>
    /// <param name="tag">The tag name.</param>
    /// <param name="value">The text: ASCII, no longer than the tag.</param>
    void WriteText(string tag, string value);

    /// <summary>Raised when a string tag's text changes, whichever side wrote it.</summary>
    event Action<string, string>? TextChanged;
}

/// <summary>Number conversions shared by the PLC models.</summary>
public static class PlcNumber
{
    /// <summary>
    /// A float32 word pair's value as the decimal it was written as: 0.1 stored as float32 reads 0.1, not
    /// 0.10000000149011612, so comparing it with the number a user typed finds them equal.
    /// </summary>
    /// <param name="value">The stored single-precision value.</param>
    /// <returns>The shortest double that converts back to the same single.</returns>
    public static double FromSingle(float value) =>
        float.IsFinite(value)
            ? double.Parse(value.ToString("R", System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture)
            : value;
}

/// <summary>Packs text into PLC words, two ASCII characters per word, as PLC string instructions store it.</summary>
public static class PlcText
{
    /// <summary>Words needed for a number of characters.</summary>
    /// <param name="characters">The tag's length in characters.</param>
    /// <returns>The word count.</returns>
    public static int WordsFor(int characters) => (characters + 1) / 2;

    /// <summary>Writes text into words, filling the rest with NUL.</summary>
    /// <param name="words">The tag's words.</param>
    /// <param name="characters">The tag's length in characters.</param>
    /// <param name="value">The text.</param>
    /// <param name="lowByteFirst">True when the first character is in a word's low byte (MELSEC), false for the high byte.</param>
    /// <exception cref="ArgumentException">The text is longer than the tag or is not ASCII.</exception>
    public static void Encode(Span<ushort> words, int characters, string value, bool lowByteFirst)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length > characters)
        {
            throw new ArgumentException($"'{value}' has {value.Length} characters; the tag holds {characters}.", nameof(value));
        }

        if (value.Any(c => c is < ' ' or > '~'))
        {
            throw new ArgumentException($"'{value}' has a character that is not printable ASCII.", nameof(value));
        }

        for (var i = 0; i < words.Length; i++)
        {
            var first = 2 * i < value.Length ? (byte)value[2 * i] : (byte)0;
            var second = 2 * i + 1 < value.Length ? (byte)value[2 * i + 1] : (byte)0;
            words[i] = lowByteFirst ? (ushort)(first | (second << 8)) : (ushort)((first << 8) | second);
        }
    }

    /// <summary>Reads text from words, up to the first NUL.</summary>
    /// <param name="words">The tag's words.</param>
    /// <param name="characters">The tag's length in characters.</param>
    /// <param name="lowByteFirst">True when the first character is in a word's low byte (MELSEC), false for the high byte.</param>
    /// <returns>The text.</returns>
    public static string Decode(ReadOnlySpan<ushort> words, int characters, bool lowByteFirst)
    {
        var text = new System.Text.StringBuilder(characters);
        for (var i = 0; i < characters; i++)
        {
            var word = words[i / 2];
            var low = (i % 2 == 0) == lowByteFirst;
            var b = low ? (byte)word : (byte)(word >> 8);
            if (b == 0)
            {
                break;
            }

            text.Append((char)b);
        }

        return text.ToString();
    }
}

/// <summary>Result of an inspection simulated by a camera.</summary>
public enum InspectionResult
{
    /// <summary>Passed.</summary>
    Ok,

    /// <summary>Failed.</summary>
    Ng,
}

/// <summary>A delivered camera frame.</summary>
/// <param name="CameraId">The camera that produced the frame.</param>
/// <param name="FrameNumber">Frame counter, starting at 1.</param>
/// <param name="TriggerTime">When the trigger was accepted.</param>
/// <param name="ReadyTime">When the frame became available.</param>
/// <param name="Width">Width in pixels. Zero for encoded images.</param>
/// <param name="Height">Height in pixels. Zero for encoded images.</param>
/// <param name="PixelFormat">"Mono8", or the file extension of an encoded image such as "png".</param>
/// <param name="Result">Simulated inspection result.</param>
/// <param name="Score">Simulated inspection score from 0 to 1.</param>
/// <param name="ReadPixels">Produces the pixel data on demand. Repeatable: the same frame yields the same bytes.</param>
public sealed record CameraFrame(
    string CameraId,
    long FrameNumber,
    SimTime TriggerTime,
    SimTime ReadyTime,
    int Width,
    int Height,
    string PixelFormat,
    InspectionResult Result,
    double Score,
    Func<byte[]> ReadPixels);

/// <summary>A triggered camera.</summary>
public interface ICamera
{
    /// <summary>Requests one frame. When accepted, <see cref="FrameReady"/> fires after exposure and processing time.</summary>
    /// <returns>False when the trigger is rejected, for example while the previous frame is still processing.</returns>
    bool Trigger();

    /// <summary>Raised when a frame is available.</summary>
    event Action<CameraFrame>? FrameReady;
}

/// <summary>Velocity and acceleration limits of a move.</summary>
/// <param name="VelocityMmPerS">Maximum speed.</param>
/// <param name="AccelerationMmPerS2">Acceleration.</param>
/// <param name="DecelerationMmPerS2">Deceleration. Zero means equal to acceleration.</param>
public readonly record struct MotionProfile(double VelocityMmPerS, double AccelerationMmPerS2, double DecelerationMmPerS2 = 0);

/// <summary>Condition of one axis.</summary>
public enum AxisStatus
{
    /// <summary>Stationary and ready.</summary>
    Idle,

    /// <summary>Executing a move.</summary>
    Moving,

    /// <summary>Executing a home sequence.</summary>
    Homing,

    /// <summary>Stopped by an alarm. Needs a reset.</summary>
    Alarm,
}

/// <summary>A state reading of one axis.</summary>
/// <param name="PositionMm">Position at the moment of reading.</param>
/// <param name="VelocityMmPerS">Signed velocity at the moment of reading.</param>
/// <param name="Status">Condition of the axis.</param>
/// <param name="IsHomed">True once a home sequence has completed.</param>
/// <param name="AlarmCode">Alarm name, or an empty string.</param>
public readonly record struct AxisState(double PositionMm, double VelocityMmPerS, AxisStatus Status, bool IsHomed, string AlarmCode);

/// <summary>How a motion operation ended.</summary>
public enum MotionOutcome
{
    /// <summary>Still running.</summary>
    Running,

    /// <summary>Reached the target.</summary>
    Completed,

    /// <summary>Stopped by a stop command.</summary>
    Stopped,

    /// <summary>Refused before starting, for example outside a soft limit.</summary>
    Rejected,

    /// <summary>Ended by an alarm.</summary>
    Alarmed,
}

/// <summary>A running motion command. Completion callbacks run on the engine thread.</summary>
public sealed class MotionOperation
{
    private readonly List<Action<MotionOperation>> _callbacks = [];

    /// <summary>How the operation ended, or <see cref="MotionOutcome.Running"/>.</summary>
    public MotionOutcome Outcome { get; private set; } = MotionOutcome.Running;

    /// <summary>Why the operation did not complete normally.</summary>
    public string Message { get; private set; } = string.Empty;

    /// <summary>Runs a callback when the operation ends, immediately if it already has.</summary>
    /// <param name="callback">The callback.</param>
    public void OnFinished(Action<MotionOperation> callback)
    {
        if (Outcome != MotionOutcome.Running)
        {
            callback(this);
        }
        else
        {
            _callbacks.Add(callback);
        }
    }

    /// <summary>Ends the operation. Later calls are ignored. Called by the motion model.</summary>
    /// <param name="outcome">How it ended.</param>
    /// <param name="message">Why, when not completed.</param>
    public void Finish(MotionOutcome outcome, string message = "")
    {
        if (Outcome != MotionOutcome.Running)
        {
            return;
        }

        Outcome = outcome;
        Message = message;
        foreach (var callback in _callbacks)
        {
            callback(this);
        }

        _callbacks.Clear();
    }
}

/// <summary>How to stop an axis.</summary>
public enum StopMode
{
    /// <summary>Decelerate using the move's deceleration.</summary>
    Decelerate,

    /// <summary>Stop instantly.</summary>
    Immediate,
}

/// <summary>A multi-axis motion controller.</summary>
public interface IMotionController
{
    /// <summary>The axis names.</summary>
    IReadOnlyList<string> Axes { get; }

    /// <summary>Runs the home sequence of one axis.</summary>
    /// <param name="axis">The axis name.</param>
    /// <returns>The running operation.</returns>
    MotionOperation Home(string axis);

    /// <summary>Moves one axis to a position with a trapezoidal profile.</summary>
    /// <param name="axis">The axis name.</param>
    /// <param name="positionMm">Target position.</param>
    /// <param name="profile">Velocity and acceleration limits.</param>
    /// <returns>The running operation.</returns>
    MotionOperation MoveAbsolute(string axis, double positionMm, MotionProfile profile);

    /// <summary>Moves several axes in a straight line, arriving together. The profile applies along the path.</summary>
    /// <param name="targetsMm">Target position by axis name.</param>
    /// <param name="profile">Velocity and acceleration limits along the path.</param>
    /// <returns>The running operation.</returns>
    MotionOperation MoveLinear(IReadOnlyDictionary<string, double> targetsMm, MotionProfile profile);

    /// <summary>Stops one axis, and any linear move that includes it.</summary>
    /// <param name="axis">The axis name.</param>
    /// <param name="mode">How to stop.</param>
    void Stop(string axis, StopMode mode);

    /// <summary>Reads the state of one axis at the current simulation time.</summary>
    /// <param name="axis">The axis name.</param>
    /// <returns>The reading.</returns>
    AxisState GetState(string axis);
}

/// <summary>A bank of digital inputs and outputs.</summary>
public interface IDigitalIo
{
    /// <summary>Number of input channels.</summary>
    int InputCount { get; }

    /// <summary>Number of output channels.</summary>
    int OutputCount { get; }

    /// <summary>Reads an input.</summary>
    /// <param name="channel">Zero-based channel.</param>
    /// <returns>The level.</returns>
    bool ReadInput(int channel);

    /// <summary>Reads back an output.</summary>
    /// <param name="channel">Zero-based channel.</param>
    /// <returns>The level.</returns>
    bool ReadOutput(int channel);

    /// <summary>Drives an input, as the field wiring would.</summary>
    /// <param name="channel">Zero-based channel.</param>
    /// <param name="level">The new level.</param>
    void SetInput(int channel, bool level);

    /// <summary>Drives an output, as the control program would.</summary>
    /// <param name="channel">Zero-based channel.</param>
    /// <param name="level">The new level.</param>
    void SetOutput(int channel, bool level);

    /// <summary>Raised when a level changes. Arguments: is-output, channel, level.</summary>
    event Action<bool, int, bool>? LevelChanged;
}

/// <summary>A device that exchanges text messages, such as a vision-to-robot socket protocol.</summary>
public interface IMessageChannel
{
    /// <summary>Sends a message to the primary peer.</summary>
    /// <param name="message">The text, without a line terminator.</param>
    /// <returns>False when no peer is connected.</returns>
    bool Send(string message);

    /// <summary>Treats a message as if the primary peer had sent it. Lets scenarios simulate the peer.</summary>
    /// <param name="message">The text.</param>
    void InjectInbound(string message);

    /// <summary>Raised for each message accepted from the primary peer.</summary>
    event Action<string>? MessageReceived;
}
