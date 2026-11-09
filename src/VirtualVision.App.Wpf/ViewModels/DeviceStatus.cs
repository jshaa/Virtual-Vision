using VirtualVision.Abstractions;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.ViewModels;

/// <summary>
/// The three states an operator sees during an operation test. The engine reports four health values; the screen folds
/// them into three, so that every view (device list, properties, 2D, 3D) says the same thing in the same words.
/// </summary>
public enum DeviceStatusKind
{
    /// <summary>작동안함: not started, or stopped.</summary>
    NotWorking,

    /// <summary>정상적으로 작동: started and working normally.</summary>
    Working,

    /// <summary>비정상 작동: a simulated alarm, or the device model failed.</summary>
    Abnormal,
}

/// <summary>Maps device health to what the screen shows. Shape, word and color always go together, so color is never the only cue.</summary>
public static class DeviceStatus
{
    /// <summary>Folds the engine's health into the three displayed states.</summary>
    /// <param name="health">The device's health.</param>
    /// <returns>The displayed state.</returns>
    public static DeviceStatusKind From(DeviceHealth health) => health switch
    {
        DeviceHealth.Running => DeviceStatusKind.Working,
        DeviceHealth.Alarm or DeviceHealth.Faulted => DeviceStatusKind.Abnormal,
        _ => DeviceStatusKind.NotWorking,
    };

    /// <summary>The state's name, in the words the operation test uses.</summary>
    /// <param name="kind">The state.</param>
    /// <returns>The label.</returns>
    public static string Label(DeviceStatusKind kind) => kind switch
    {
        DeviceStatusKind.Working => Loc.T("정상적으로 작동"),
        DeviceStatusKind.Abnormal => Loc.T("비정상 작동"),
        _ => Loc.T("작동안함"),
    };

    /// <summary>A symbol whose shape alone tells the states apart, for readers who cannot rely on color.</summary>
    /// <param name="kind">The state.</param>
    /// <returns>A single character.</returns>
    public static string Glyph(DeviceStatusKind kind) => kind switch
    {
        DeviceStatusKind.Working => "✔",
        DeviceStatusKind.Abnormal => "✖",
        _ => "■",
    };

    /// <summary>The state's color as RGB: green, red or gray.</summary>
    /// <param name="kind">The state.</param>
    /// <returns>Red, green and blue components.</returns>
    public static (byte R, byte G, byte B) Rgb(DeviceStatusKind kind) => kind switch
    {
        DeviceStatusKind.Working => (0x2E, 0x9E, 0x5B),
        DeviceStatusKind.Abnormal => (0xD1, 0x34, 0x38),
        _ => (0x8A, 0x90, 0x99),
    };

    /// <summary>Which kind of abnormal state it is, or empty for the other states.</summary>
    /// <param name="health">The device's health.</param>
    /// <returns>"알람", "모델 오류" or empty.</returns>
    public static string Detail(DeviceHealth health) => health switch
    {
        DeviceHealth.Alarm => Loc.T("알람"),
        DeviceHealth.Faulted => Loc.T("모델 오류"),
        _ => string.Empty,
    };

    /// <summary>The full label, such as "비정상 작동 (알람)".</summary>
    /// <param name="health">The device's health.</param>
    /// <returns>The label.</returns>
    public static string Describe(DeviceHealth health)
    {
        var detail = Detail(health);
        var label = Label(From(health));
        return detail.Length == 0 ? label : $"{label} ({detail})";
    }
}
