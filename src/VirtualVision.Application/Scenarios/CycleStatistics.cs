namespace VirtualVision.Application.Scenarios;

/// <summary>Distribution of a set of durations, in milliseconds.</summary>
/// <param name="Count">Number of samples.</param>
/// <param name="Mean">Average.</param>
/// <param name="P50">Median.</param>
/// <param name="P95">95th percentile.</param>
/// <param name="P99">99th percentile.</param>
/// <param name="Min">Shortest.</param>
/// <param name="Max">Longest.</param>
/// <param name="StdDev">Standard deviation.</param>
public sealed record DurationSummary(int Count, double Mean, double P50, double P95, double P99, double Min, double Max, double StdDev)
{
    /// <summary>The summary of no samples.</summary>
    public static readonly DurationSummary Empty = new(0, 0, 0, 0, 0, 0, 0, 0);

    /// <summary>Summarizes a set of durations.</summary>
    /// <param name="samples">The durations. Reordered in place.</param>
    /// <returns>The summary.</returns>
    public static DurationSummary From(List<double> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        if (samples.Count == 0)
        {
            return Empty;
        }

        samples.Sort();
        var mean = samples.Average();
        var variance = samples.Sum(s => (s - mean) * (s - mean)) / samples.Count;
        return new DurationSummary(samples.Count, mean, Percentile(samples, 0.50), Percentile(samples, 0.95), Percentile(samples, 0.99), samples[0], samples[^1], Math.Sqrt(variance));
    }

    private static double Percentile(List<double> sorted, double fraction)
    {
        // Nearest-rank definition: the value at or above which the given fraction of samples fall.
        var rank = (int)Math.Ceiling(fraction * sorted.Count);
        return sorted[Math.Clamp(rank - 1, 0, sorted.Count - 1)];
    }
}

/// <summary>Statistics of one step across cycles.</summary>
/// <param name="Id">The step's name.</param>
/// <param name="Duration">Its timing distribution.</param>
public sealed record StepStatistics(string Id, DurationSummary Duration);

/// <summary>Statistics of a whole run.</summary>
/// <param name="TotalCycles">All completed cycles.</param>
/// <param name="OkCycles">Cycles where every step succeeded.</param>
/// <param name="CountsByStatus">Cycle count per status.</param>
/// <param name="CycleTime">Timing distribution of successful cycles.</param>
/// <param name="TargetMs">The configured target. Zero when none.</param>
/// <param name="WithinTargetRate">Share of successful cycles at or under target, from 0 to 1. Zero when no target.</param>
/// <param name="Steps">Timing per step, in scenario order.</param>
/// <param name="Bottleneck">The step with the highest average time.</param>
public sealed record RunStatistics(
    int TotalCycles,
    int OkCycles,
    IReadOnlyDictionary<CycleStatus, int> CountsByStatus,
    DurationSummary CycleTime,
    double TargetMs,
    double WithinTargetRate,
    IReadOnlyList<StepStatistics> Steps,
    string? Bottleneck)
{
    /// <summary>Share of cycles that did not succeed, from 0 to 1.</summary>
    public double FailureRate => TotalCycles == 0 ? 0 : (TotalCycles - OkCycles) / (double)TotalCycles;
}

/// <summary>Accumulates cycle results with bounded memory, so a run of millions of cycles stays cheap.</summary>
public sealed class StatisticsCollector
{
    private const int MaxRetainedFailures = 200;

    private readonly double _targetMs;
    private readonly List<double> _cycleDurations = [];
    private readonly Dictionary<CycleStatus, int> _counts = [];
    private readonly List<string> _stepOrder = [];
    private readonly Dictionary<string, List<double>> _stepDurations = new(StringComparer.Ordinal);
    private readonly List<CycleResult> _failures = [];
    private int _total;
    private int _withinTarget;

    /// <summary>Creates a collector.</summary>
    /// <param name="targetMs">Target cycle time. Zero disables the comparison.</param>
    public StatisticsCollector(double targetMs = 0) => _targetMs = targetMs;

    /// <summary>The first failed cycles, up to a fixed limit.</summary>
    public IReadOnlyList<CycleResult> RetainedFailures => _failures;

    /// <summary>Adds a cycle.</summary>
    /// <param name="result">The cycle's result.</param>
    public void Add(CycleResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        _total++;
        _counts[result.Status] = _counts.GetValueOrDefault(result.Status) + 1;
        if (result.Status != CycleStatus.Ok)
        {
            if (_failures.Count < MaxRetainedFailures)
            {
                _failures.Add(result);
            }

            return;
        }

        _cycleDurations.Add(result.DurationMs);
        if (_targetMs > 0 && result.DurationMs <= _targetMs)
        {
            _withinTarget++;
        }

        foreach (var step in result.Steps)
        {
            if (!_stepDurations.TryGetValue(step.Id, out var durations))
            {
                durations = [];
                _stepDurations[step.Id] = durations;
                _stepOrder.Add(step.Id);
            }

            durations.Add(step.DurationMs);
        }
    }

    /// <summary>Computes the statistics so far. Safe to call repeatedly.</summary>
    /// <returns>The statistics.</returns>
    public RunStatistics Compute()
    {
        var steps = _stepOrder.ConvertAll(id => new StepStatistics(id, DurationSummary.From(_stepDurations[id])));
        var bottleneck = steps.Count == 0 ? null : steps.MaxBy(s => s.Duration.Mean)!.Id;
        var ok = _counts.GetValueOrDefault(CycleStatus.Ok);
        return new RunStatistics(
            _total,
            ok,
            new Dictionary<CycleStatus, int>(_counts),
            DurationSummary.From(_cycleDurations),
            _targetMs,
            _targetMs > 0 && ok > 0 ? _withinTarget / (double)ok : 0,
            steps,
            bottleneck);
    }
}
