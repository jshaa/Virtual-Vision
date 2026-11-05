using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Scenarios;

namespace VirtualVision.Application.Running;

/// <summary>Writes run reports as JSON for tools and as a self-contained HTML page for people.</summary>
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
        var html = Page(report.Run.ScenarioName + " 안정화 시험", sb =>
        {
            sb.Append(CultureInfo.InvariantCulture, $"<p class=\"verdict {(report.Passed ? "ok" : "ng")}\">{(report.Passed ? "합격" : "불합격")}</p>");
            foreach (var violation in report.Violations)
            {
                sb.Append(CultureInfo.InvariantCulture, $"<p class=\"ng\">{E(violation)}</p>");
            }

            sb.Append(CultureInfo.InvariantCulture, $"<p>실행 시간 {report.WallSeconds:0.0}초, 시뮬레이션 시간 {report.Run.SimulatedSeconds:0.0}초</p>");
            AppendRun(sb, report.Run);
            sb.Append("<h2>자원 추이</h2><table><tr><th>사이클</th><th>관리 힙 (MB)</th><th>작업 집합 (MB)</th><th>핸들</th><th>스레드</th></tr>");
            foreach (var s in report.Samples)
            {
                sb.Append(CultureInfo.InvariantCulture, $"<tr><td>{s.Cycle}</td><td>{s.HeapMb:0.0}</td><td>{s.WorkingSetMb:0.0}</td><td>{s.Handles}</td><td>{s.Threads}</td></tr>");
            }

            sb.Append("</table>");
            foreach (var failure in report.Failures)
            {
                sb.Append(CultureInfo.InvariantCulture, $"<h3>사이클 {failure.Cycle.Index}: {failure.Cycle.Status}</h3><p>{E(failure.Cycle.Failure)}</p><pre>{E(string.Join('\n', failure.TraceTail))}</pre>");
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
        text.AppendLine(CultureInfo.InvariantCulture, $"시나리오    : {result.ScenarioName}");
        text.AppendLine(CultureInfo.InvariantCulture, $"사이클      : {s.TotalCycles} (성공 {s.OkCycles}, 실패율 {s.FailureRate:P2})");
        foreach (var (status, count) in s.CountsByStatus.Where(k => k.Key != CycleStatus.Ok).OrderBy(k => k.Key))
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"  - {status}: {count}");
        }

        text.AppendLine(CultureInfo.InvariantCulture, $"사이클 타임 : 평균 {c.Mean:0.0}ms, P50 {c.P50:0.0}ms, P95 {c.P95:0.0}ms, P99 {c.P99:0.0}ms, 최대 {c.Max:0.0}ms, 표준편차 {c.StdDev:0.00}ms");
        if (s.TargetMs > 0)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"목표        : {s.TargetMs:0.0}ms, 달성률 {s.WithinTargetRate:P1}");
        }

        foreach (var step in s.Steps)
        {
            var mark = step.Id == s.Bottleneck ? " <- 병목" : string.Empty;
            text.AppendLine(CultureInfo.InvariantCulture, $"  {step.Id,-20} 평균 {step.Duration.Mean,9:0.0}ms  P95 {step.Duration.P95,9:0.0}ms{mark}");
        }

        text.AppendLine(CultureInfo.InvariantCulture, $"시뮬레이션  : {result.SimulatedSeconds:0.0}초");
        if (result.Pacing.Samples > 0)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"타이밍 지터 : 평균 {result.Pacing.MeanLatenessMs:0.00}ms, 최대 {result.Pacing.MaxLatenessMs:0.00}ms");
        }

        text.AppendLine(CultureInfo.InvariantCulture, $"트레이스    : {result.TraceHash}");
        if (result.StoppedEarly is not null)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"조기 종료   : {result.StoppedEarly}");
        }

        foreach (var failure in result.Failures.Take(5))
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"  실패 사이클 {failure.Index}: {failure.Status} @ {failure.FailedStep}: {failure.Failure}");
        }

        return text.ToString();
    }

    private static string E(string? text) => WebUtility.HtmlEncode(text ?? string.Empty);

    private static void WriteAll(string path, string content)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        File.WriteAllText(path, content);
    }

    private static string Page(string title, Action<StringBuilder> body)
    {
        var sb = new StringBuilder();
        sb.Append("<!doctype html><html lang=\"ko\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><title>");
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
        sb.Append(CultureInfo.InvariantCulture, $"<p>사이클 {s.TotalCycles}회, 성공 {s.OkCycles}회, 실패율 {s.FailureRate:P2}</p>");
        if (result.StoppedEarly is not null)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<p class=\"ng\">조기 종료: {E(result.StoppedEarly)}</p>");
        }

        sb.Append("<h2>사이클 타임 (ms)</h2><table><tr><th>평균</th><th>P50</th><th>P95</th><th>P99</th><th>최소</th><th>최대</th><th>표준편차</th>");
        if (s.TargetMs > 0)
        {
            sb.Append("<th>목표</th><th>달성률</th>");
        }

        sb.Append(CultureInfo.InvariantCulture, $"</tr><tr><td>{c.Mean:0.0}</td><td>{c.P50:0.0}</td><td>{c.P95:0.0}</td><td>{c.P99:0.0}</td><td>{c.Min:0.0}</td><td>{c.Max:0.0}</td><td>{c.StdDev:0.00}</td>");
        if (s.TargetMs > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<td>{s.TargetMs:0.0}</td><td>{s.WithinTargetRate:P1}</td>");
        }

        sb.Append("</tr></table><h2>단계별 시간 (ms)</h2><table><tr><th>단계</th><th>평균</th><th>P95</th><th>최대</th><th style=\"text-align:left\">비중</th></tr>");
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
            sb.Append("<h2>실패 사이클</h2><table><tr><th>사이클</th><th>상태</th><th>단계</th><th style=\"text-align:left\">원인</th></tr>");
            foreach (var f in result.Failures.Take(50))
            {
                sb.Append(CultureInfo.InvariantCulture, $"<tr><td>{f.Index}</td><td>{f.Status}</td><td>{E(f.FailedStep)}</td><td style=\"text-align:left\">{E(f.Failure)}</td></tr>");
            }

            sb.Append("</table>");
        }

        if (result.Pacing.Samples > 0)
        {
            sb.Append(CultureInfo.InvariantCulture, $"<p>실시간 타이밍 지터: 평균 {result.Pacing.MeanLatenessMs:0.00}ms, 최대 {result.Pacing.MaxLatenessMs:0.00}ms</p>");
        }

        sb.Append(CultureInfo.InvariantCulture, $"<p><small>트레이스 해시 {E(result.TraceHash)}</small></p>");
    }
}
