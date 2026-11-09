using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Scenarios;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Application.Running;

/// <summary>
/// Writes run reports as JSON for tools and as a self-contained HTML page for people. The JSON holds the run's data as
/// recorded, in Korean where the run produced Korean text; the HTML and console summary are in the screen language.
/// </summary>
public static class ReportWriter
{
    /// <summary>Writes a scenario run's result as JSON.</summary>
    /// <param name="path">The file to write.</param>
    /// <param name="result">The result.</param>
    public static void WriteJson(string path, ScenarioRunResult result) => WriteAll(path, JsonSerializer.Serialize(result, DefinitionJson.Options));

    /// <summary>Writes a soak report as JSON.</summary>
    /// <param name="path">The file to write.</param>
    /// <param name="report">The report.</param>
    public static void WriteJson(string path, SoakReport report) => WriteAll(path, JsonSerializer.Serialize(report, DefinitionJson.Options));

    /// <summary>Writes a scenario run's result as HTML.</summary>
    /// <param name="path">The file to write.</param>
    /// <param name="result">The result.</param>
    public static void WriteHtml(string path, ScenarioRunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var html = Page(result.ScenarioName, sb => AppendRun(sb, result));
        WriteAll(path, html);
    }

    /// <summary>Writes a soak report as HTML.</summary>
    /// <param name="path">The file to write.</param>
    /// <param name="report">The report.</param>
    public static void WriteHtml(string path, SoakReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var html = Page(Loc.F("{0} 안정화 시험", report.Run.ScenarioName), sb =>
        {
            var verdict = report.Passed ? Loc.T("합격") : Loc.T("불합격");
            sb.Append(CultureInfo.InvariantCulture, $"<p class=\"verdict {(report.Passed ? "ok" : "ng")}\">{E(verdict)}</p>");
            foreach (var violation in report.Violations)
            {
                sb.Append(CultureInfo.InvariantCulture, $"<p class=\"ng\">{E(violation)}</p>");
            }

            sb.Append(CultureInfo.InvariantCulture, $"<p>{E(Loc.F("실행 시간 {0:0.0}초, 시뮬레이션 시간 {1:0.0}초", report.WallSeconds, report.Run.SimulatedSeconds))}</p>");
            AppendRun(sb, report.Run);
            sb.Append(CultureInfo.InvariantCulture, $"<h2>{E(Loc.T("자원 추이"))}</h2><table><tr>{Headers("사이클", "관리 힙 (MB)", "작업 집합 (MB)", "핸들", "스레드")}</tr>");
            foreach (var s in report.Samples)
            {
                sb.Append(CultureInfo.InvariantCulture, $"<tr><td>{s.Cycle}</td><td>{s.HeapMb:0.0}</td><td>{s.WorkingSetMb:0.0}</td><td>{s.Handles}</td><td>{s.Threads}</td></tr>");
            }

            sb.Append("</table>");
            foreach (var failure in report.Failures)
            {
                sb.Append(CultureInfo.InvariantCulture, $"<h3>{E(Loc.F("사이클 {0}: {1}", failure.Cycle.Index, failure.Cycle.Status))}</h3><p>{E(Loc.TranslateText(failure.Cycle.Failure))}</p><pre>{E(string.Join('\n', failure.TraceTail))}</pre>");
            }
        });
        WriteAll(path, html);
    }

    /// <summary>Formats a one-screen summary for the console.</summary>
    /// <param name="result">The result.</param>
    /// <returns>The text.</returns>
    public static string Summarize(ScenarioRunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var s = result.Statistics;
        var c = s.CycleTime;
        var text = new StringBuilder();
        void Line(string label, string value) => text.Append(Loc.T(label).PadRight(12)).Append(": ").AppendLine(value);
        Line("시나리오", result.ScenarioName);
        Line("사이클", Loc.F("{0} (성공 {1}, 실패율 {2:P2})", s.TotalCycles, s.OkCycles, s.FailureRate));
        foreach (var (status, count) in s.CountsByStatus.Where(k => k.Key != CycleStatus.Ok).OrderBy(k => k.Key))
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"  - {status}: {count}");
        }

        Line("사이클 타임", Loc.F("평균 {0:0.0}ms, P50 {1:0.0}ms, P95 {2:0.0}ms, P99 {3:0.0}ms, 최대 {4:0.0}ms, 표준편차 {5:0.00}ms", c.Mean, c.P50, c.P95, c.P99, c.Max, c.StdDev));
        if (s.TargetMs > 0)
        {
            Line("목표", Loc.F("{0:0.0}ms, 달성률 {1:P1}", s.TargetMs, s.WithinTargetRate));
        }

        foreach (var step in s.Steps)
        {
            var mark = step.Id == s.Bottleneck ? Loc.T(" <- 병목") : string.Empty;
            text.AppendLine(Loc.F("  {0,-20} 평균 {1,9:0.0}ms  P95 {2,9:0.0}ms{3}", step.Id, step.Duration.Mean, step.Duration.P95, mark));
        }

        Line("시뮬레이션", Loc.F("{0:0.0}초", result.SimulatedSeconds));
        if (result.Pacing.Samples > 0)
        {
            Line("타이밍 지터", Loc.F("평균 {0:0.00}ms, 최대 {1:0.00}ms", result.Pacing.MeanLatenessMs, result.Pacing.MaxLatenessMs));
        }

        Line("트레이스", result.TraceHash);
        if (result.StoppedEarly is not null)
        {
            Line("조기 종료", Loc.TranslateText(result.StoppedEarly));
        }

        foreach (var failure in result.Failures.Take(5))
        {
            text.AppendLine(Loc.F("  실패 사이클 {0}: {1} @ {2}: {3}", failure.Index, failure.Status, failure.FailedStep, Loc.TranslateText(failure.Failure)));
        }

        return text.ToString();
    }

    private static string E(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

    private static string Headers(params string[] labels) => string.Concat(labels.Select(l => "<th>" + E(Loc.T(l)) + "</th>"));

    private static void WriteAll(string path, string content)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, content);
    }

    private static string Page(string title, Action<StringBuilder> body)
    {
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"").Append(Loc.Language).Append("\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><title>");
        sb.Append(E(title));
        sb.Append("</title><style>");
        sb.Append(":root{color-scheme:light dark}body{font-family:system-ui,'Malgun Gothic',sans-serif;margin:24px;max-width:1000px}");
        sb.Append("table{border-collapse:collapse;margin:8px 0;width:100%}th,td{border:1px solid #8884;padding:4px 8px;text-align:right}th:first-child,td:first-child{text-align:left}");
        sb.Append(".ok{color:#1a7f37}.ng{color:#cf222e}.verdict{font-size:1.5em;font-weight:600}pre{overflow-x:auto;background:#8881;padding:8px}");
        sb.Append(".bar{display:inline-block;height:10px;background:#3572b0}.bn{font-weight:600}");
        sb.Append("</style></head><body><h1>");
        sb.Append(E(title));
        sb.Append("</h1>");
        body(sb);
        sb.Append("</body></html>");
        return sb.ToString();
    }

    private static void AppendRun(StringBuilder sb, ScenarioRunResult result)
    {
        var s = result.Statistics;
        var c = s.CycleTime;
        sb.Append(CultureInfo.InvariantCulture, $"<p>{E(Loc.F("사이클 {0}회, 성공 {1}회, 실패율 {2:P2}", s.TotalCycles, s.OkCycles, s.FailureRate))}</p>");
        if (result.StoppedEarly is not null)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<p class=\"ng\">{E(Loc.T("조기 종료: ") + Loc.TranslateText(result.StoppedEarly))}</p>");
        }

        sb.Append(CultureInfo.InvariantCulture, $"<h2>{E(Loc.T("사이클 타임 (ms)"))}</h2><table><tr>{Headers("평균", "P50", "P95", "P99", "최소", "최대", "표준편차")}");
        if (s.TargetMs > 0)
        {
            sb.Append(Headers("목표", "달성률"));
        }

        sb.Append(CultureInfo.InvariantCulture, $"</tr><tr><td>{c.Mean:0.0}</td><td>{c.P50:0.0}</td><td>{c.P95:0.0}</td><td>{c.P99:0.0}</td><td>{c.Min:0.0}</td><td>{c.Max:0.0}</td><td>{c.StdDev:0.00}</td>");
        if (s.TargetMs > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<td>{s.TargetMs:0.0}</td><td>{s.WithinTargetRate:P1}</td>");
        }

        sb.Append(CultureInfo.InvariantCulture, $"</tr></table><h2>{E(Loc.T("단계별 시간 (ms)"))}</h2><table><tr>{Headers("단계", "평균", "P95", "최대")}<th style=\"text-align:left\">{E(Loc.T("비중"))}</th></tr>");
        var total = s.Steps.Sum(x => x.Duration.Mean);
        foreach (var step in s.Steps)
        {
            var share = total > 0 ? step.Duration.Mean / total : 0;
            var css = step.Id == s.Bottleneck ? " class=\"bn\"" : string.Empty;
            sb.Append(CultureInfo.InvariantCulture, $"<tr{css}><td>{E(step.Id)}</td><td>{step.Duration.Mean:0.0}</td><td>{step.Duration.P95:0.0}</td><td>{step.Duration.Max:0.0}</td><td style=\"text-align:left\"><span class=\"bar\" style=\"width:{share * 200:0}px\"></span> {share:P0}</td></tr>");
        }

        sb.Append("</table>");
        if (result.Failures.Count > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<h2>{E(Loc.T("실패 사이클"))}</h2><table><tr>{Headers("사이클", "상태", "단계")}<th style=\"text-align:left\">{E(Loc.T("원인"))}</th></tr>");
            foreach (var f in result.Failures.Take(50))
            {
                sb.Append(CultureInfo.InvariantCulture, $"<tr><td>{f.Index}</td><td>{f.Status}</td><td>{E(f.FailedStep)}</td><td style=\"text-align:left\">{E(Loc.TranslateText(f.Failure))}</td></tr>");
            }

            sb.Append("</table>");
        }

        if (result.Pacing.Samples > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<p>{E(Loc.F("실시간 타이밍 지터: 평균 {0:0.00}ms, 최대 {1:0.00}ms", result.Pacing.MeanLatenessMs, result.Pacing.MaxLatenessMs))}</p>");
        }

        sb.Append(CultureInfo.InvariantCulture, $"<p><small>{E(Loc.T("트레이스 해시"))} {E(result.TraceHash)}</small></p>");
    }
}
