using System.Diagnostics;

namespace VirtualVision.Views;

/// <summary>
/// Times the expensive view work (2D drawing, 3D scene rebuilds) so a slow screen on a large line shows up in the log that
/// a problem report carries. Slow passes are always logged; every pass is logged when the environment variable
/// <c>VIRTUALVISION_PERF_LOG</c> is 1, which tools/perf/layout_perf.ps1 uses to measure.
/// </summary>
public static class ViewTimings
{
    /// <summary>Passes slower than this are logged as warnings: a few frames of a 60 Hz screen.</summary>
    public const double SlowMilliseconds = 50;

    private static readonly bool Verbose = Environment.GetEnvironmentVariable("VIRTUALVISION_PERF_LOG") == "1";

    /// <summary>The last duration of each kind of pass, for tests.</summary>
    public static IReadOnlyDictionary<string, double> Last => LastByKind;

    private static Dictionary<string, double> LastByKind { get; } = [];

    /// <summary>Starts timing a pass.</summary>
    /// <returns>A timestamp for <see cref="Stop"/>.</returns>
    public static long Start() => Stopwatch.GetTimestamp();

    /// <summary>Records a finished pass.</summary>
    /// <param name="started">The timestamp from <see cref="Start"/>.</param>
    /// <param name="kind">What was done, such as 3d-rebuild.</param>
    /// <param name="devices">How many devices it covered.</param>
    public static void Stop(long started, string kind, int devices)
    {
        var milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        LastByKind[kind] = milliseconds;
        if (milliseconds >= SlowMilliseconds)
        {
            Serilog.Log.Warning("Slow view pass {Kind}: {Devices} devices, {Milliseconds:0.0} ms", kind, devices, milliseconds);
        }
        else if (Verbose)
        {
            Serilog.Log.Information("View pass {Kind}: {Devices} devices, {Milliseconds:0.0} ms", kind, devices, milliseconds);
        }
    }
}
