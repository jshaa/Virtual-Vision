using System.Xml.Linq;
using VirtualVision.Application.Running;
using VirtualVision.Application.Scenarios;
using Xunit;

namespace VirtualVision.Application.Tests;

/// <summary>The test result file CI servers read.</summary>
public sealed class JUnitWriterTests
{
    private static string TempFile() => Path.Combine(Directory.CreateTempSubdirectory("vv-junit").FullName, "out", "results.xml");

    private static ScenarioRunResult Run(int total, int ok, string? stoppedEarly = null, IReadOnlyList<CycleResult>? failures = null)
    {
        var collector = new StatisticsCollector(100);
        var index = 0;
        foreach (var status in Enumerable.Repeat(CycleStatus.Ok, ok).Concat(Enumerable.Repeat(CycleStatus.Timeout, total - ok)))
        {
            collector.Add(new CycleResult(index++, status, 80, default, status == CycleStatus.Ok ? null : "wait", status == CycleStatus.Ok ? null : "카메라: 제한 시간 500ms 초과", []));
        }

        return new ScenarioRunResult("라인 A, 픽앤플레이스", collector.Compute(), stoppedEarly, "abc123", 12.5, failures ?? [], default!);
    }

    [Fact]
    public void PassingRun_IsTwoPassedTests_WithTheTraceHash()
    {
        var path = TempFile();

        JUnitWriter.Write(path, Run(10, 10), 0.25);

        var xml = XDocument.Load(path);
        var suite = xml.Root!.Element("testsuite")!;
        Assert.Equal("2", suite.Attribute("tests")!.Value);
        Assert.Equal("0", suite.Attribute("failures")!.Value);
        Assert.Equal("0.25", suite.Attribute("time")!.Value);
        Assert.Empty(xml.Descendants("failure"));
        Assert.Equal("abc123", suite.Descendants("property").Single(p => p.Attribute("name")!.Value == "traceHash").Attribute("value")!.Value);
        Assert.All(suite.Elements("testcase"), c => Assert.Equal("VirtualVision.라인_A__픽앤플레이스", c.Attribute("classname")!.Value));
    }

    [Fact]
    public void FailedCycles_AndEarlyStop_AreFailedTests_WithTheCause()
    {
        var path = TempFile();
        var failed = new CycleResult(3, CycleStatus.Timeout, 500, default, "wait", "카메라: 제한 시간 500ms 초과", []);

        JUnitWriter.Write(path, Run(10, 8, "사용자 중단", [failed]), 1);

        var xml = XDocument.Load(path);
        var failures = xml.Descendants("failure").ToList();
        Assert.Equal(2, failures.Count);
        Assert.Equal("2", xml.Root!.Attribute("failures")!.Value);
        Assert.Contains("wait", failures[0].Value, StringComparison.Ordinal);
        Assert.Contains("사이클 3", failures[0].Value, StringComparison.Ordinal);
        Assert.Contains("사용자 중단", failures[1].Attribute("message")!.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void Soak_AddsItsLimits_AsATest()
    {
        var path = TempFile();
        var report = new SoakReport(false, ["관리 힙 증가 80MB > 50MB"], Run(10, 10), [], [], 3);

        JUnitWriter.Write(path, report);

        var xml = XDocument.Load(path);
        var limits = xml.Descendants("testcase").Single(c => c.Attribute("name")!.Value == "soak.limits");
        Assert.Contains("80MB", limits.Element("failure")!.Value, StringComparison.Ordinal);
        Assert.Equal("3", xml.Root!.Attribute("tests")!.Value);
    }
}
