using System.IO.Compression;
using VirtualVision.Infrastructure.Hosting;
using VirtualVision.Infrastructure.Licensing;
using Xunit;

namespace VirtualVision.Infrastructure.Tests;

/// <summary>What testers outside the company get: a test period and a way to send support what it needs.</summary>
public sealed class SupportTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);

    private static ProductInfo TestBuild(string lastDay) =>
        new("0.1.0-test.3", "abcdef1234", ProductInfo.TestChannel, new DateOnly(2026, 11, 1), DateOnly.Parse(lastDay, System.Globalization.CultureInfo.InvariantCulture));

    [Fact]
    public void DevBuild_HasNoTestPeriod()
    {
        var status = TestBuildPolicy.Evaluate(new ProductInfo("0.1.0-dev.0", null, ProductInfo.DevChannel, null, null), Now);

        Assert.Equal(TestBuildState.Unlimited, status.State);
        Assert.True(status.CanRun);
        Assert.Empty(status.Message);
    }

    [Fact]
    public void TestBuild_WellInsideItsPeriod_SaysNothing()
    {
        var status = TestBuildPolicy.Evaluate(TestBuild("2027-01-31"), Now);

        Assert.Equal(TestBuildState.Active, status.State);
        Assert.Empty(status.Message);
    }

    [Theory]
    [InlineData("2026-11-22", 14)]
    [InlineData("2026-11-09", 1)]
    public void TestBuild_NearItsEnd_WarnsWithDaysLeft(string lastDay, int daysLeft)
    {
        var status = TestBuildPolicy.Evaluate(TestBuild(lastDay), Now);

        Assert.Equal(TestBuildState.EndingSoon, status.State);
        Assert.Equal(daysLeft, status.DaysLeft);
        Assert.True(status.CanRun);
        Assert.Contains($"{daysLeft}일 남았습니다", status.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TestBuild_AfterItsLastDay_StopsRunning_ButSaysWorkIsSafe()
    {
        var status = TestBuildPolicy.Evaluate(TestBuild("2026-11-08"), Now);

        Assert.Equal(TestBuildState.Ended, status.State);
        Assert.False(status.CanRun);
        Assert.Contains("저장할 수는 있지만", status.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Diagnostics_CollectBuildSettingsLogsCrashesAndProject()
    {
        var root = Directory.CreateTempSubdirectory("vv-diag").FullName;
        var paths = new AppPaths(Path.Combine(root, "machine"), Path.Combine(root, "user"));
        Directory.CreateDirectory(paths.LogDirectory);
        Directory.CreateDirectory(paths.CrashDirectory);
        File.WriteAllText(paths.SettingsFile, """{ "bridgePort": 50051 }""");
        File.WriteAllText(Path.Combine(paths.CrashDirectory, "crash-1.txt"), "boom");
        var project = Path.Combine(root, "line.vvproj");
        File.WriteAllText(project, "{}");
        var zip = Path.Combine(root, "out", DiagnosticsBundle.DefaultFileName(new DateTime(2026, 11, 9, 15, 30, 0)));

        // Today's log is held open by the running application, exactly as Serilog does.
        var log = Path.Combine(paths.LogDirectory, "virtualvision-20261109.log");
        using (var writer = new FileStream(log, FileMode.Create, FileAccess.Write, FileShare.ReadWrite))
        {
            writer.Write("started\n"u8);
            writer.Flush();
            var context = new DiagnosticsContext("평가판", "machine-a", ["plc.modbus 1.0.0"], ["broken: missing dll"]);

            DiagnosticsBundle.Create(zip, paths, TestBuild("2027-01-31"), context, project, new DateTime(2026, 11, 9, 15, 30, 0));
        }

        Assert.EndsWith("virtualvision-diag-20261109-153000.zip", zip, StringComparison.Ordinal);
        using var archive = ZipFile.OpenRead(zip);
        var names = archive.Entries.Select(e => e.FullName).ToList();
        Assert.Contains("summary.txt", names);
        Assert.Contains("settings.json", names);
        Assert.Contains("logs/virtualvision-20261109.log", names);
        Assert.Contains("crash/crash-1.txt", names);
        Assert.Contains("project/line.vvproj", names);
        using var summary = new StreamReader(archive.GetEntry("summary.txt")!.Open());
        var text = summary.ReadToEnd();
        Assert.Contains("0.1.0-test.3 (abcdef1)", text, StringComparison.Ordinal);
        Assert.Contains("2027-01-31", text, StringComparison.Ordinal);
        Assert.Contains("plc.modbus 1.0.0", text, StringComparison.Ordinal);
        Assert.Contains("broken: missing dll", text, StringComparison.Ordinal);
        Assert.False(File.Exists(zip + ".tmp"));
    }

    [Fact]
    public void Diagnostics_OnAFreshPc_StillProduceASummary()
    {
        var root = Directory.CreateTempSubdirectory("vv-diag").FullName;
        var paths = new AppPaths(Path.Combine(root, "machine"), Path.Combine(root, "user"));
        var zip = Path.Combine(root, "diag.zip");

        var names = DiagnosticsBundle.Create(zip, paths, ProductInfo.Current, new DiagnosticsContext("평가판", "m", [], []), null, DateTime.Now);

        Assert.Contains("summary.txt", names);
        Assert.Contains("settings.json.missing.txt", names);
        Assert.DoesNotContain(names, n => n.StartsWith("project/", StringComparison.Ordinal));
    }

    [Fact]
    public void Diagnostics_ThatFail_LeaveNoHalfWrittenFile()
    {
        var root = Directory.CreateTempSubdirectory("vv-diag").FullName;
        var paths = new AppPaths(Path.Combine(root, "machine"), Path.Combine(root, "user"));

        // A folder already stands where the zip should go, so putting the finished file in place fails.
        var zip = Path.Combine(root, "diag.zip");
        Directory.CreateDirectory(zip);

        var error = Record.Exception(() => DiagnosticsBundle.Create(zip, paths, ProductInfo.Current, new DiagnosticsContext("평가판", "m", [], []), null, DateTime.Now));

        // The failure still reaches the caller, which reports it; Windows says access denied for a folder in the way.
        Assert.True(error is IOException or UnauthorizedAccessException, error?.GetType().Name);
        Assert.False(File.Exists(zip + ".tmp"));
    }
}
