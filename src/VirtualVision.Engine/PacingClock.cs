using VirtualVision.Abstractions;

namespace VirtualVision.Engine;

/// <summary>How closely real-time mode tracked the wall clock.</summary>
/// <param name="Samples">Number of callbacks measured.</param>
/// <param name="MeanLatenessMs">Average wall-clock lateness.</param>
/// <param name="MaxLatenessMs">Worst wall-clock lateness.</param>
public readonly record struct PacingStatistics(long Samples, double MeanLatenessMs, double MaxLatenessMs);

/// <summary>Maps wall-clock time to simulation time. This is the one place in the engine allowed to read the wall clock.</summary>
#pragma warning disable RS0030 // Real-time pacing has to read the wall clock. It never feeds a model decision in deterministic modes.
internal sealed class PacingClock
{
    private readonly System.Diagnostics.Stopwatch _stopwatch = new();
    private SimTime _anchor = SimTime.Zero;
    private long _samples;
    private double _totalLatenessMs;
    private double _maxLatenessMs;

    public PacingStatistics Statistics
    {
        get
        {
            var samples = Interlocked.Read(ref _samples);
            return new PacingStatistics(samples, samples == 0 ? 0 : Volatile.Read(ref _totalLatenessMs) / samples, Volatile.Read(ref _maxLatenessMs));
        }
    }

    public void Rebase(SimTime now)
    {
        _anchor = now;
        _stopwatch.Restart();
    }

    public SimTime CurrentSimTime(double rate) =>
        _anchor + SimDuration.FromSeconds(_stopwatch.Elapsed.TotalSeconds * rate);

    public void RecordLateness(SimDuration lateness, double rate)
    {
        var ms = lateness.TotalMilliseconds / rate;
        Volatile.Write(ref _totalLatenessMs, _totalLatenessMs + ms);
        if (ms > _maxLatenessMs)
        {
            Volatile.Write(ref _maxLatenessMs, ms);
        }

        Interlocked.Increment(ref _samples);
    }

    /// <summary>Sleeps until shortly before the deadline, then spins. Windows sleep granularity alone would add milliseconds of jitter.</summary>
    public void WaitFor(double milliseconds, SemaphoreSlim wake)
    {
        const double SpinWindowMs = 1.5;
        if (milliseconds > SpinWindowMs)
        {
            wake.Wait(TimeSpan.FromMilliseconds(Math.Min(milliseconds - SpinWindowMs, 50.0)));
            return;
        }

        if (milliseconds > 0)
        {
            var start = _stopwatch.Elapsed.TotalMilliseconds;
            var spinner = default(SpinWait);
            while (_stopwatch.Elapsed.TotalMilliseconds - start < milliseconds)
            {
                spinner.SpinOnce(sleep1Threshold: -1);
            }
        }
    }
}
#pragma warning restore RS0030
