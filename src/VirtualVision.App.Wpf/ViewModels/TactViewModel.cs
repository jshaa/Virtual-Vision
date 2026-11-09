using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using VirtualVision.Application.Scenarios;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.ViewModels;

/// <summary>One step's row on the tact dashboard.</summary>
/// <param name="Name">The step's name.</param>
/// <param name="MeanText">Average time.</param>
/// <param name="P95Text">95th percentile time.</param>
/// <param name="BarWidth">Width of the bar showing its share of the cycle, in pixels.</param>
/// <param name="ShareText">Its share of the cycle.</param>
/// <param name="IsBottleneck">True for the slowest step.</param>
public sealed record StepRow(string Name, string MeanText, string P95Text, double BarWidth, string ShareText, bool IsBottleneck);

/// <summary>One failed cycle's row on the tact dashboard.</summary>
/// <param name="Cycle">The cycle number.</param>
/// <param name="Status">How it ended.</param>
/// <param name="Step">The step that failed.</param>
/// <param name="Reason">Why.</param>
public sealed record FailureRow(int Cycle, string Status, string Step, string Reason);

/// <summary>The tact dashboard. Recomputed from accumulated results on the UI thread, at most a few times per second.</summary>
public sealed partial class TactViewModel : ObservableObject
{
    private const double MaxBarWidth = 260;

    private StatisticsCollector _collector = new();

    [ObservableProperty]
    private string _cyclesText = "-";

    [ObservableProperty]
    private string _meanText = "-";

    [ObservableProperty]
    private string _p95Text = "-";

    [ObservableProperty]
    private string _p99Text = "-";

    [ObservableProperty]
    private string _targetText = "-";

    [ObservableProperty]
    private string _achievementText = "-";

    [ObservableProperty]
    private string _bottleneckText = "-";

    [ObservableProperty]
    private string _failureRateText = "-";

    /// <summary>Per-step timing, in scenario order.</summary>
    public ObservableCollection<StepRow> Steps { get; } = [];

    /// <summary>The first failed cycles.</summary>
    public ObservableCollection<FailureRow> Failures { get; } = [];

    /// <summary>The latest statistics.</summary>
    public RunStatistics? Latest { get; private set; }

    /// <summary>The first failed cycles' results, for reports.</summary>
    public IReadOnlyList<CycleResult> RetainedFailures => _collector.RetainedFailures;

    /// <summary>Starts a new measurement.</summary>
    /// <param name="targetMs">The target cycle time.</param>
    public void Reset(double targetMs)
    {
        _collector = new StatisticsCollector(targetMs);
        Latest = null;
        Steps.Clear();
        Failures.Clear();
        CyclesText = MeanText = P95Text = P99Text = AchievementText = BottleneckText = FailureRateText = "-";
        TargetText = targetMs > 0 ? Ms(targetMs) : "-";
    }

    /// <summary>Adds a finished cycle.</summary>
    /// <param name="result">The cycle's result.</param>
    public void Add(CycleResult result) => _collector.Add(result);

    /// <summary>Recomputes everything shown.</summary>
    public void Refresh()
    {
        var stats = _collector.Compute();
        Latest = stats;
        var c = stats.CycleTime;
        CyclesText = string.Format(CultureInfo.InvariantCulture, "{0:N0} / {1:N0}", stats.OkCycles, stats.TotalCycles);
        MeanText = c.Count > 0 ? Ms(c.Mean) : "-";
        P95Text = c.Count > 0 ? Ms(c.P95) : "-";
        P99Text = c.Count > 0 ? Ms(c.P99) : "-";
        AchievementText = stats.TargetMs > 0 && c.Count > 0 ? stats.WithinTargetRate.ToString("P1", CultureInfo.InvariantCulture) : "-";
        FailureRateText = stats.TotalCycles > 0 ? stats.FailureRate.ToString("P2", CultureInfo.InvariantCulture) : "-";
        BottleneckText = stats.Bottleneck ?? "-";

        var total = stats.Steps.Sum(s => s.Duration.Mean);
        Steps.Clear();
        foreach (var step in stats.Steps)
        {
            var share = total > 0 ? step.Duration.Mean / total : 0;
            Steps.Add(new StepRow(step.Id, Ms(step.Duration.Mean), Ms(step.Duration.P95), share * MaxBarWidth, share.ToString("P0", CultureInfo.InvariantCulture), step.Id == stats.Bottleneck));
        }

        for (var i = Failures.Count; i < _collector.RetainedFailures.Count; i++)
        {
            var f = _collector.RetainedFailures[i];
            Failures.Add(new FailureRow(f.Index, f.Status.ToString(), f.FailedStep ?? "-", Loc.TranslateText(f.Failure)));
        }
    }

    private static string Ms(double value) => value.ToString("N1", CultureInfo.InvariantCulture) + " ms";
}
