using System.Globalization;
using System.Text;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Application.Running;

/// <summary>One run of a scenario repeated with <c>--repeat</c>.</summary>
/// <param name="Index">1-based run number.</param>
/// <param name="Result">The run's result.</param>
/// <param name="WallSeconds">Wall-clock time it took.</param>
/// <param name="Seed">The seed it used.</param>
/// <param name="Folder">Where its report, events and evidence are.</param>
public sealed record RepeatRun(int Index, ScenarioRunResult Result, double WallSeconds, ulong Seed, string Folder)
{
    /// <summary>True when every cycle passed and the run reached its end.</summary>
    public bool Passed => Result.Statistics.TotalCycles > 0 && Result.Statistics.OkCycles == Result.Statistics.TotalCycles && Result.StoppedEarly is null;

    /// <summary>Where it first failed: the step, or "-" when the run ended early outside a step.</summary>
    public string FailedStep => Result.Failures.Count > 0 ? Result.Failures[0].FailedStep ?? "-" : "-";

    /// <summary>Why it first failed, as recorded (Korean, untranslated).</summary>
    public string Failure => Result.Failures.Count > 0 ? Result.Failures[0].Failure ?? string.Empty : Result.StoppedEarly ?? string.Empty;
}

/// <summary>
/// Sums up a repeated scenario: how many runs passed, and the failures grouped by step and reason, which gives the
/// intermittent failure rate of each problem.
/// </summary>
public static class RepeatSummary
{
    /// <summary>Writes one line per run as CSV.</summary>
    /// <param name="path">The file.</param>
    /// <param name="runs">The runs.</param>
    public static void WriteCsv(string path, IReadOnlyList<RepeatRun> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var text = new StringBuilder("run,result,okCycles,totalCycles,failedStep,failure,seed,traceHash,wallSeconds,folder\n");
        foreach (var run in runs)
        {
            var s = run.Result.Statistics;
            text.Append(CultureInfo.InvariantCulture,
                $"{run.Index},{(run.Passed ? "PASS" : "FAIL")},{s.OkCycles},{s.TotalCycles},{Csv(run.FailedStep)},{Csv(run.Failure)},{run.Seed},{run.Result.TraceHash},{run.WallSeconds:0.0},{Csv(run.Folder)}\n");
        }

        File.WriteAllText(path, text.ToString(), new UTF8Encoding(true));
    }

    /// <summary>Describes the runs for the console, in the screen language.</summary>
    /// <param name="runs">The runs.</param>
    /// <returns>Lines of text.</returns>
    public static string Describe(IReadOnlyList<RepeatRun> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var failed = runs.Where(r => !r.Passed).ToList();
        var text = new StringBuilder();
        text.AppendLine(Loc.F("반복 {0}회: 통과 {1}, 실패 {2} (실패율 {3:P1})", runs.Count, runs.Count - failed.Count, failed.Count, runs.Count == 0 ? 0 : (double)failed.Count / runs.Count));
        foreach (var group in failed.GroupBy(r => (r.FailedStep, r.Failure)).OrderByDescending(g => g.Count()))
        {
            text.AppendLine(Loc.F("  {0}/{1}회: {2}: {3} (실행 {4})", group.Count(), runs.Count, group.Key.FailedStep, Loc.TranslateText(group.Key.Failure), string.Join(", ", group.Select(r => r.Index))));
        }

        return text.ToString().TrimEnd();
    }

    private static string Csv(string value) =>
        value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : value;
}
