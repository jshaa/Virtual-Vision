using System.Runtime.Versioning;
using System.Xml.Linq;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Running;
using VirtualVision.Application.Scenarios;
using VirtualVision.Engine;
using VirtualVision.Infrastructure.Programs;
using Xunit;

namespace VirtualVision.Application.Tests;

/// <summary>Repeated runs summed up, and evidence taken from a real program when a cycle fails.</summary>
public sealed class EvidenceTests
{
    private static ScenarioRunResult Result(int ok, int total, string? step = null, string? failure = null, string? stopped = null)
    {
        var collector = new StatisticsCollector(0);
        for (var i = 1; i <= total; i++)
        {
            var passed = i <= ok;
            collector.Add(new CycleResult(i, passed ? CycleStatus.Ok : CycleStatus.Failed, 10, default, passed ? null : step, passed ? null : failure, []));
        }

        return new ScenarioRunResult("s", collector.Compute(), stopped, "hash", 1, collector.RetainedFailures, default);
    }

    private static List<RepeatRun> Runs() =>
    [
        new(1, Result(3, 3), 1.5, 1, "01"),
        new(2, Result(2, 3, "재접속 C_CONNECT", "재접속 C_CONNECT: 제한 시간 5000ms 초과"), 2, 1, "02"),
        new(3, Result(3, 3), 1.5, 1, "03"),
        new(4, Result(2, 3, "재접속 C_CONNECT", "재접속 C_CONNECT: 제한 시간 5000ms 초과"), 2, 1, "04"),
    ];

    [Fact]
    public void Summary_GivesTheFailureRate_AndGroupsFailuresByStepAndReason()
    {
        var text = RepeatSummary.Describe(Runs());

        Assert.StartsWith("반복 4회: 통과 2, 실패 2 (실패율 50.0", text, StringComparison.Ordinal);
        Assert.Contains("2/4회: 재접속 C_CONNECT: 재접속 C_CONNECT: 제한 시간 5000ms 초과 (실행 2, 4)", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Summary_WritesOneCsvLinePerRun()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vv-summary-{Environment.ProcessId}-{Environment.TickCount64}.csv");
        try
        {
            RepeatSummary.WriteCsv(path, Runs());
            var lines = File.ReadAllLines(path);

            Assert.Equal(5, lines.Length);
            Assert.Equal("2,FAIL,2,3,재접속 C_CONNECT,재접속 C_CONNECT: 제한 시간 5000ms 초과,1,hash,2.0,02", lines[2]);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void JUnit_ForARepeat_HasOneTestPerRun()
    {
        var path = Path.Combine(Path.GetTempPath(), $"vv-repeat-{Environment.ProcessId}-{Environment.TickCount64}.xml");
        try
        {
            JUnitWriter.Write(path, "s", Runs());
            var suite = XDocument.Load(path).Root!.Element("testsuite")!;

            Assert.Equal("4", suite.Attribute("tests")!.Value);
            Assert.Equal("2", suite.Attribute("failures")!.Value);
            Assert.Equal(["run.01", "run.02", "run.03", "run.04"], suite.Elements("testcase").Select(c => c.Attribute("name")!.Value));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ARunThatEndedEarly_IsNotAPass()
    {
        var run = new RepeatRun(1, Result(0, 0, stopped: "초기화 실패: x"), 1, 1, "01");

        Assert.False(run.Passed);
        Assert.Equal("초기화 실패: x", run.Failure);
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public async Task AFailedCycle_LeavesStacksTwice_AWindowPicture_AndResourceLines()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "VirtualVision.sln")))
        {
            root = root.Parent!;
        }

        var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ? "Release" : "Debug";
        var target = Path.Combine(root.FullName, "tests", "VirtualVision.TestTarget", "bin", configuration, "net10.0-windows");
        var work = Path.Combine(Path.GetTempPath(), $"vv-evidence-{Environment.ProcessId}-{Environment.TickCount64}");
        var app = Path.Combine(work, "app");
        Directory.CreateDirectory(app);
        foreach (var file in Directory.EnumerateFiles(target))
        {
            File.Copy(file, Path.Combine(app, Path.GetFileName(file)));
        }

        var scenario = new ScenarioDefinition
        {
            Name = "evidence",
            Cycle = new CycleOptions { Count = 2, StepTimeoutMs = 1500, TimeoutMs = 10000 },
            Setup = [new LaunchStep { Program = "t", Path = Path.Combine(app, "VirtualVision.TestTarget.exe"), TimeoutMs = 20000 }],
            Steps =
            [
                new UiStep { Program = "t", Control = "name:btnConnect" },
                new WaitLogStep { Id = "wait", Program = "t", Control = "name:txtLog", Contains = "연결 시도" },
                new WaitLogStep { Id = "never", Program = "t", Control = "name:txtLog", Contains = "never written" },
            ],
        };

        var session = SimulationSession.Create(new ProjectDefinition { Name = "p", Devices = [] }, ScenarioTests.Registry());
        using var programs = new Win32ProgramHost();
        session.Programs = programs;
        try
        {
            var evidence = new EvidenceCollector(Path.Combine(work, "evidence"), EvidenceCollector.Targets(programs, []), programs);
            var finished = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            session.Engine.Start(ClockMode.RealTime);
            await session.Engine.InvokeAsync(() => session.StartScenario(scenario, configure: runner =>
            {
                evidence.Attach(runner);
                runner.Finished += reason => finished.TrySetResult(reason);
            }));
            await finished.Task.WaitAsync(TimeSpan.FromSeconds(60));
            await evidence.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(60));

            var folders = evidence.FailureFolders;
            Assert.Equal(2, folders.Count);
            var first = folders.Single(f => f.EndsWith("failure-cycle-0001", StringComparison.Ordinal));
            Assert.Contains("step never", File.ReadAllText(Path.Combine(first, "failure.txt")), StringComparison.Ordinal);
            Assert.Contains("--- managed thread", File.ReadAllText(Path.Combine(first, "stacks-1.txt")), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(first, "stacks-2.txt")));
            Assert.Single(Directory.GetFiles(first, "screen-t-*.png"));
            var resources = File.ReadAllLines(evidence.ResourcesFile);
            Assert.Equal(3, resources.Length);
            Assert.StartsWith("1,Timeout,t,", resources[1], StringComparison.Ordinal);
        }
        finally
        {
            await session.DisposeAsync();
            programs.Dispose();
            try
            {
                Directory.Delete(work, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A closing process may still hold a file.
            }
        }
    }
}
