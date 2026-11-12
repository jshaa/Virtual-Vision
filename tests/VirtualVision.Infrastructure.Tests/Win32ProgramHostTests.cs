using System.Runtime.Versioning;
using VirtualVision.Infrastructure.Programs;
using Xunit;

namespace VirtualVision.Infrastructure.Tests;

/// <summary>Operates a real WinForms program (tests/VirtualVision.TestTarget) through window messages.</summary>
[SupportedOSPlatform("windows")]
public sealed class Win32ProgramHostTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "vv-target-" + Environment.ProcessId + "-" + Environment.TickCount64);

    public Win32ProgramHostTests()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "VirtualVision.sln")))
        {
            root = root.Parent!;
        }

        var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ? "Release" : "Debug";
        var built = Path.Combine(root.FullName, "tests", "VirtualVision.TestTarget", "bin", configuration, "net10.0-windows");
        Directory.CreateDirectory(_folder);
        foreach (var file in Directory.EnumerateFiles(built))
        {
            File.Copy(file, Path.Combine(_folder, Path.GetFileName(file)));
        }
    }

    private string Exe => Path.Combine(_folder, "VirtualVision.TestTarget.exe");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A process still closing holds a file; the temp folder is cleaned later.
        }
    }

    private static void Eventually(Func<bool> condition, int timeoutMs = 20000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("The condition did not become true in time.");
            }

            Thread.Sleep(50);
        }
    }

    private static List<string> Collect(Win32ProgramHost host, LogSource source, string until)
    {
        var lines = new List<string>();
        Eventually(() =>
        {
            lines.AddRange(host.ReadNewLogLines("t", source));
            return lines.Exists(l => l.Contains(until, StringComparison.Ordinal));
        });
        return lines;
    }

    private Win32ProgramHost Started(string? arguments = null)
    {
        var host = new Win32ProgramHost();
        host.Launch("t", Exe, arguments, null);
        Eventually(() => host.GetState("t").HasWindow);
        return host;
    }

    [Fact]
    public void FillsAField_PressesAButton_AndReadsTheLogFromScreenAndFile()
    {
        using var host = Started("ks_c_5601-1987");
        var textBox = new LogSource("name:txtLog", null);
        var listBox = new LogSource("name:lstLog", null);
        var file = new LogSource(null, "target.log", "ks_c_5601-1987");
        Assert.Equal(["시작"], Collect(host, textBox, "시작"));

        host.SetText("t", "name:txtIp", "127.0.0.1");
        host.Click("t", "연결(C)");

        Assert.Equal(["연결 시도: 127.0.0.1"], Collect(host, textBox, "연결 시도"));
        Assert.Equal(["시작", "연결 시도: 127.0.0.1"], Collect(host, listBox, "연결 시도"));
        Assert.Equal(["시작", "연결 시도: 127.0.0.1"], Collect(host, file, "연결 시도"));
        Assert.Empty(host.ReadNewLogLines("t", textBox));
        Assert.Single(host.Running);
        Assert.NotEmpty(host.Windows("t"));

        Assert.True(host.Stop("t", force: false, waitMs: 5000));
        Assert.Equal(default, host.GetState("t"));
    }

    [Fact]
    public void ReportsMissingAndDisabledControls()
    {
        using var host = Started();

        Assert.Equal("컨트롤을 찾을 수 없습니다: name:nothing", Assert.Throws<ProgramControlException>(() => host.Click("t", "name:nothing")).Message);
        Assert.StartsWith("비활성화된 컨트롤입니다", Assert.Throws<ProgramControlException>(() => host.Click("t", "Disabled")).Message, StringComparison.Ordinal);
        Assert.StartsWith("시작하지 않은 프로그램입니다", Assert.Throws<ProgramControlException>(() => host.Click("other", "Disabled")).Message, StringComparison.Ordinal);
        host.SetText("t", "class:EDIT#1", "x");
    }

    [Fact]
    public void AProgramThatRefusesToClose_IsLeftRunningUnlessForced()
    {
        using var host = Started();
        host.Click("t", "name:btnRefuse");
        Thread.Sleep(300);

        Assert.False(host.Stop("t", force: false, waitMs: 1000));
        Assert.False(host.GetState("t").Exited);
        Assert.False(host.Stop("t", force: true, waitMs: 1000));
        Assert.Empty(host.Running);
    }

    [Fact]
    public void AProgramThatExitsByItself_IsReported_WithItsExitCode()
    {
        using var host = new Win32ProgramHost();
        var exits = new List<(string, int)>();
        host.ExitedUnexpectedly += (name, code) =>
        {
            lock (exits)
            {
                exits.Add((name, code));
            }
        };
        host.Launch("t", Exe, null, null);
        Eventually(() => host.GetState("t").HasWindow);

        host.Click("t", "name:btnCrash");

        Eventually(() => { lock (exits) { return exits.Count == 1; } });
        Assert.Equal(("t", 7), exits[0]);
        Assert.True(host.GetState("t").Exited);
    }

    [Fact]
    public void Evidence_ReadsTheManagedStacks_PhotographsTheWindow_AndSamplesResources()
    {
        using var host = Started();
        var pid = host.GetState("t").ProcessId;

        var stacks = ProcessEvidence.ManagedStacks(pid, maxFrames: 500);
        var pictures = ProcessEvidence.SaveScreenshots(host.Windows("t"), _folder, "screen");
        var sample = ProcessEvidence.Sample(pid);

        Assert.True(stacks.Contains("VirtualVision.TestTarget.Program.Main", StringComparison.Ordinal), stacks);
        var png = File.ReadAllBytes(Assert.Single(pictures));
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], png[..4]);
        var width = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
        Assert.True(width >= 300, $"width {width}");
        Assert.True(sample is { Threads: > 0, Handles: > 0, WorkingSetMb: > 1 });
    }

    [Fact]
    public void Evidence_OfAProgramThatIsGone_SaysSo_InsteadOfFailing()
    {
        Assert.Null(ProcessEvidence.Sample(int.MaxValue - 1));
        Assert.Contains("Stacks not available", ProcessEvidence.ManagedStacks(int.MaxValue - 1), StringComparison.Ordinal);
    }

    [Fact]
    public void ADialogMatchingARule_IsAnsweredByItself()
    {
        using var host = Started();
        var answered = new List<string>();
        host.DialogAnswered += (_, dialog, button) =>
        {
            lock (answered)
            {
                answered.Add($"{dialog}|{button}");
            }
        };
        host.AnswerDialogs("t", [new DialogRule { Contains = "frame grabber", Click = "Skip" }]);

        host.Click("t", "name:btnDialog");

        Assert.Contains("dialog: skip", Collect(host, new LogSource("name:txtLog", null), "dialog:"));
        Assert.Equal("Camera SDK|Skip", Assert.Single(answered));
    }

    [Fact]
    public void AMissingExecutable_IsReportedBeforeAnythingStarts()
    {
        using var host = new Win32ProgramHost();

        Assert.StartsWith("실행 파일이 없습니다", Assert.Throws<ProgramControlException>(() => host.Launch("t", Path.Combine(_folder, "none.exe"), null, null)).Message, StringComparison.Ordinal);
    }
}
