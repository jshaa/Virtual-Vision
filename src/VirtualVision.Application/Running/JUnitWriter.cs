using System.Globalization;
using System.Text;
using System.Xml;
using VirtualVision.Application.Scenarios;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Application.Running;

/// <summary>
/// Writes run results as JUnit XML, the test result format CI servers (Jenkins, GitHub Actions, GitLab, Azure DevOps)
/// read and show as passed and failed tests. A run is one test suite: whether its cycles all passed, whether it ran to the
/// end, and for a soak test each acceptance limit. Test names are fixed English identifiers so a CI history stays
/// comparable across screen languages; messages are in the screen language.
/// </summary>
public static class JUnitWriter
{
    /// <summary>Writes a scenario run.</summary>
    /// <param name="path">The XML file.</param>
    /// <param name="result">The run.</param>
    /// <param name="wallSeconds">Wall-clock time the run took, shown by CI servers.</param>
    public static void Write(string path, ScenarioRunResult result, double wallSeconds)
    {
        ArgumentNullException.ThrowIfNull(result);
        Save(path, Suite(result, wallSeconds, []));
    }

    /// <summary>Writes a soak test, with one test per acceptance limit.</summary>
    /// <param name="path">The XML file.</param>
    /// <param name="report">The soak report.</param>
    public static void Write(string path, SoakReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var verdict = new Case("soak.limits", report.Passed ? null : Loc.T("안정화 시험 기준을 넘었습니다."), string.Join('\n', report.Violations));
        Save(path, Suite(report.Run, report.WallSeconds, [verdict]));
    }

    /// <summary>Writes a repeated scenario, one test per run.</summary>
    /// <param name="path">The XML file.</param>
    /// <param name="scenarioName">The scenario.</param>
    /// <param name="runs">The runs.</param>
    public static void Write(string path, string scenarioName, IReadOnlyList<RepeatRun> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        var cases = runs.Select(r => new Case(
            "run." + r.Index.ToString("D2", CultureInfo.InvariantCulture),
            r.Passed ? null : $"{r.FailedStep}: {Loc.TranslateText(r.Failure)}",
            r.Folder)).ToList();
        var failed = runs.Count(r => !r.Passed);
        var properties = new List<(string, string)>
        {
            ("runs", runs.Count.ToString(CultureInfo.InvariantCulture)),
            ("failedRuns", failed.ToString(CultureInfo.InvariantCulture)),
            ("failureRate", (runs.Count == 0 ? 0 : (double)failed / runs.Count).ToString("0.####", CultureInfo.InvariantCulture)),
        };
        Save(path, new SuiteData(scenarioName, runs.Sum(r => r.WallSeconds), cases, properties));
    }

    private static SuiteData Suite(ScenarioRunResult result, double wallSeconds, IReadOnlyList<Case> extra)
    {
        var s = result.Statistics;
        var cycleDetail = new StringBuilder();
        foreach (var failure in result.Failures)
        {
            cycleDetail.AppendLine(Loc.F("사이클 {0}: {1} @ {2}: {3}", failure.Index, failure.Status, failure.FailedStep, Loc.TranslateText(failure.Failure)));
        }

        var cases = new List<Case>
        {
            new("cycles", s.TotalCycles > s.OkCycles ? Loc.F("{0}사이클 중 {1}사이클 실패 (실패율 {2:P2})", s.TotalCycles, s.TotalCycles - s.OkCycles, s.FailureRate) : null, cycleDetail.ToString()),
            new("run.completed", result.StoppedEarly is { } stopped ? Loc.T("조기 종료: ") + Loc.TranslateText(stopped) : null, string.Empty),
        };
        cases.AddRange(extra);

        var properties = new List<(string, string)>
        {
            ("traceHash", result.TraceHash),
            ("totalCycles", s.TotalCycles.ToString(CultureInfo.InvariantCulture)),
            ("okCycles", s.OkCycles.ToString(CultureInfo.InvariantCulture)),
            ("cycleTimeMeanMs", s.CycleTime.Mean.ToString("0.###", CultureInfo.InvariantCulture)),
            ("cycleTimeP95Ms", s.CycleTime.P95.ToString("0.###", CultureInfo.InvariantCulture)),
            ("cycleTimeMaxMs", s.CycleTime.Max.ToString("0.###", CultureInfo.InvariantCulture)),
            ("simulatedSeconds", result.SimulatedSeconds.ToString("0.###", CultureInfo.InvariantCulture)),
        };
        if (s.TargetMs > 0)
        {
            properties.Add(("targetMs", s.TargetMs.ToString("0.###", CultureInfo.InvariantCulture)));
            properties.Add(("withinTargetRate", s.WithinTargetRate.ToString("0.####", CultureInfo.InvariantCulture)));
        }

        if (s.Bottleneck is { } bottleneck)
        {
            properties.Add(("bottleneck", bottleneck));
        }

        return new SuiteData(result.ScenarioName, wallSeconds, cases, properties);
    }

    private static void Save(string path, SuiteData suite)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var settings = new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) };
        using var xml = XmlWriter.Create(path, settings);
        var failures = suite.Cases.Count(c => c.Failure is not null).ToString(CultureInfo.InvariantCulture);
        var time = suite.WallSeconds.ToString("0.###", CultureInfo.InvariantCulture);
        xml.WriteStartElement("testsuites");
        xml.WriteAttributeString("name", "VirtualVision");
        xml.WriteAttributeString("tests", suite.Cases.Count.ToString(CultureInfo.InvariantCulture));
        xml.WriteAttributeString("failures", failures);
        xml.WriteAttributeString("time", time);
        xml.WriteStartElement("testsuite");
        xml.WriteAttributeString("name", suite.Name);
        xml.WriteAttributeString("tests", suite.Cases.Count.ToString(CultureInfo.InvariantCulture));
        xml.WriteAttributeString("failures", failures);
        xml.WriteAttributeString("errors", "0");
        xml.WriteAttributeString("skipped", "0");
        xml.WriteAttributeString("time", time);
        xml.WriteStartElement("properties");
        foreach (var (name, value) in suite.Properties)
        {
            xml.WriteStartElement("property");
            xml.WriteAttributeString("name", name);
            xml.WriteAttributeString("value", value);
            xml.WriteEndElement();
        }

        xml.WriteEndElement();
        foreach (var test in suite.Cases)
        {
            xml.WriteStartElement("testcase");
            xml.WriteAttributeString("classname", "VirtualVision." + Identifier(suite.Name));
            xml.WriteAttributeString("name", test.Name);
            if (test.Failure is { } message)
            {
                xml.WriteStartElement("failure");
                xml.WriteAttributeString("message", message);
                xml.WriteAttributeString("type", test.Name);
                xml.WriteString(test.Detail.Length > 0 ? test.Detail : message);
                xml.WriteEndElement();
            }

            xml.WriteEndElement();
        }

        xml.WriteEndElement();
        xml.WriteEndElement();
    }

    /// <summary>A class name CI servers group by: the scenario name without spaces or dots.</summary>
    private static string Identifier(string name)
    {
        var text = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            text.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_');
        }

        return text.Length == 0 ? "scenario" : text.ToString();
    }

    private sealed record Case(string Name, string? Failure, string Detail);

    private sealed record SuiteData(string Name, double WallSeconds, IReadOnlyList<Case> Cases, IReadOnlyList<(string Name, string Value)> Properties);
}
