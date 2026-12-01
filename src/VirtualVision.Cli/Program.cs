using System.Globalization;
using System.Text;
using VirtualVision.Application.Cad;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Running;
using VirtualVision.Application.Scenarios;
using VirtualVision.Bridge.Grpc;
using VirtualVision.Engine;
using VirtualVision.Infrastructure.Licensing;
using VirtualVision.Infrastructure.Plugins;
using VirtualVision.Infrastructure.Localization;
using VirtualVision.Infrastructure.Programs;

namespace VirtualVision.Cli;

/// <summary>Command line entry point. Exit codes: 0 success, 1 run or soak failed, 2 usage or definition error.</summary>
public static class Program
{
    private const string UsageKorean = """
        사용법:
          vv run  <프로젝트.vvproj> <시나리오.json> [--cycles N] [--seed N] [--report 출력경로(확장자 제외)] [--junit 결과.xml] [--events 이벤트.jsonl]
                                                   [--repeat N --evidence 폴더]
          vv soak <프로젝트.vvproj> <시나리오.json> [--cycles N] [--seed N] [--report 출력경로] [--junit 결과.xml] [--events 이벤트.jsonl]
                                                    [--max-failure-rate 0.01] [--max-heap-growth-mb 50] [--max-handle-growth 200]
          vv serve <프로젝트.vvproj> [--scenario 시나리오.json] [--port 50051] [--mode realtime|lockstep] [--rate 1]
                                     [--cycles N] [--seed N] [--report 출력경로] [--junit 결과.xml] [--events 이벤트.jsonl]
                                     [--repeat N] [--evidence 폴더] [--watch 프로세스이름]... [--no-mx]
          vv plugins
          vv plugins trust <플러그인 폴더>
          vv import <config.json> <출력폴더>
          vv import-source <소스폴더> <출력폴더>
          vv cad setup
          vv cad inspect <파일> [--unit mm|cm|inch|ft|m] [--up plusZ|plusY|plusX|minusZ|minusY|minusX]
          vv mx install [--all-users] [--endpoint 127.0.0.1:5000] [--station 번호=host:port]...
          vv mx uninstall [--all-users]
          vv mx status [--all-users]
          vv cdio install <프로그램폴더> [--endpoint 127.0.0.1:50300] [--arch x86|x64]
          vv cdio uninstall <프로그램폴더>
          vv cdio status <프로그램폴더>
          vv realsense install <프로그램폴더> --frames <이미지폴더> [--set 키=값]...
          vv realsense uninstall <프로그램폴더>
          vv realsense status <프로그램폴더>
          vv sapera install <프로그램폴더> --frames <이미지폴더> [--endpoint 127.0.0.1:30100] [--set 키=값]...
          vv sapera uninstall <프로그램폴더>
          vv sapera status <프로그램폴더>
          vv dvp install <프로그램폴더> --frames <이미지폴더> [--endpoint 127.0.0.1:30200] [--set 키=값]...
          vv dvp uninstall <프로그램폴더>
          vv dvp status <프로그램폴더>
          vv version
          vv diag [출력.zip] [--project 프로젝트.vvproj]
          vv license id
          vv license status
          vv license install <라이선스.vvlic>
        """;

    private const string UsageEnglish = """
        Usage:
          vv run  <project.vvproj> <scenario.json> [--cycles N] [--seed N] [--report output-path-without-extension] [--junit results.xml] [--events events.jsonl]
                                                  [--repeat N --evidence folder]
          vv soak <project.vvproj> <scenario.json> [--cycles N] [--seed N] [--report output-path] [--junit results.xml] [--events events.jsonl]
                                                  [--max-failure-rate 0.01] [--max-heap-growth-mb 50] [--max-handle-growth 200]
          vv serve <project.vvproj> [--scenario scenario.json] [--port 50051] [--mode realtime|lockstep] [--rate 1]
                                    [--cycles N] [--seed N] [--report output-path] [--junit results.xml] [--events events.jsonl]
                                    [--repeat N] [--evidence folder] [--watch process-name]... [--no-mx]
          vv plugins
          vv plugins trust <plugin-folder>
          vv import <config.json> <output-folder>
          vv import-source <source-folder> <output-folder>
          vv cad setup
          vv cad inspect <file> [--unit mm|cm|inch|ft|m] [--up plusZ|plusY|plusX|minusZ|minusY|minusX]
          vv mx install [--all-users] [--endpoint 127.0.0.1:5000] [--station number=host:port]...
          vv mx uninstall [--all-users]
          vv mx status [--all-users]
          vv cdio install <program-folder> [--endpoint 127.0.0.1:50300] [--arch x86|x64]
          vv cdio uninstall <program-folder>
          vv cdio status <program-folder>
          vv realsense install <program-folder> --frames <image-folder> [--set key=value]...
          vv realsense uninstall <program-folder>
          vv realsense status <program-folder>
          vv sapera install <program-folder> --frames <image-folder> [--endpoint 127.0.0.1:30100] [--set key=value]...
          vv sapera uninstall <program-folder>
          vv sapera status <program-folder>
          vv dvp install <program-folder> --frames <image-folder> [--endpoint 127.0.0.1:30200] [--set key=value]...
          vv dvp uninstall <program-folder>
          vv dvp status <program-folder>
          vv version
          vv diag [output.zip] [--project project.vvproj]
          vv license id
          vv license status
          vv license install <license.vvlic>
        """;

    private static string Usage => Loc.Language == Loc.English ? UsageEnglish : UsageKorean;

    /// <summary>Runs the command line.</summary>
    /// <param name="args">Command line arguments.</param>
    /// <returns>The process exit code.</returns>
    public static int Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        Console.OutputEncoding = Encoding.UTF8;

        // The same language as the application: the setting, or the Windows display language.
        var settings = VirtualVision.Infrastructure.Hosting.AppSettings.Load(VirtualVision.Infrastructure.Hosting.AppPaths.Default().SettingsFile, out _);
        Loc.Use(Loc.Resolve(settings.Language, CultureInfo.CurrentUICulture));
        try
        {
            return args.Length == 0 ? Fail(Usage) : Dispatch(args);
        }
        catch (CadFormatException ex)
        {
            return Fail(ex.Message);
        }
        catch (DefinitionException ex)
        {
            foreach (var error in ex.Errors)
            {
                Console.Error.WriteLine(Loc.T("오류: ") + error);
            }

            return 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            return Fail(Loc.T("오류: ") + ex.Message);
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 2;
    }

    private static int Dispatch(string[] args)
    {
        var options = Options.Parse(args.Skip(1).ToArray());
        switch (args[0])
        {
            case "run" when options.Positional.Count == 2:
                return CheckTestPeriod() ?? CheckEdition(ProductFeatures.Headless) ?? Run(options);
            case "soak" when options.Positional.Count == 2:
                return CheckTestPeriod() ?? CheckEdition(ProductFeatures.Headless) ?? Soak(options);
            case "serve" when options.Positional.Count == 1:
                return CheckTestPeriod() ?? CheckEdition(ProductFeatures.Headless) ?? Serve(options).GetAwaiter().GetResult();
            case "diag" when options.Positional.Count <= 1:
                return Diagnostics(options);
            case "version" or "--version":
                return PrintVersion();
            case "plugins" when options.Positional.Count == 0:
                return ListPlugins();
            case "plugins" when options.Positional.Count == 2 && options.Positional[0] == "trust":
                return TrustPlugin(options.Positional[1]);
            case "import" when options.Positional.Count == 2:
                return Import(options);
            case "import-source" when options.Positional.Count == 2:
                return ImportSource(options);
            case "cad" when options.Positional.Count >= 1:
                return CadCommand(options).GetAwaiter().GetResult();
            case "license" when options.Positional.Count >= 1:
                return LicenseCommand(options);
            case "mx" when options.Positional.Count == 1 && OperatingSystem.IsWindows():
                return MxCommand(options);
            case "cdio" when options.Positional.Count == 2:
                return CdioCommand(options);
            case "realsense" when options.Positional.Count == 2:
                return RealSenseCommand(options);
            case "sapera" when options.Positional.Count == 2:
                return SaperaCommand(options);
            case "dvp" when options.Positional.Count == 2:
                return DvpCommand(options);
            default:
                return Fail(Usage);
        }
    }

    private static int PrintVersion()
    {
        var product = VirtualVision.Infrastructure.Hosting.ProductInfo.Current;
        Console.WriteLine($"VirtualVision {product.DisplayVersion}");
        Console.WriteLine(Loc.F("채널: {0}", product.Channel));
        if (product.BuildDate is { } built)
        {
            Console.WriteLine(Loc.F("빌드: {0:yyyy-MM-dd}", built));
        }

        if (product.TestExpires is { } expires)
        {
            Console.WriteLine(Loc.F("사용 기한: {0:yyyy-MM-dd}", expires));
        }

        return 0;
    }

    /// <summary>Refuses to run simulations once a test build has ended, and warns as the end approaches.</summary>
    private static int? CheckTestPeriod()
    {
        var status = TestBuildPolicy.Evaluate(VirtualVision.Infrastructure.Hosting.ProductInfo.Current, DateTimeOffset.UtcNow);
        if (status.Message.Length > 0)
        {
            Console.Error.WriteLine((status.CanRun ? Loc.T("경고: ") : Loc.T("오류: ")) + status.Message);
        }

        return status.CanRun ? null : 2;
    }

    /// <summary>This copy's edition, with the installed license.</summary>
    private static ProductEdition Edition()
    {
        var product = VirtualVision.Infrastructure.Hosting.ProductInfo.Current;
        return ProductEdition.For(product, SignedLicenseService.ForProduct(VirtualVision.Infrastructure.Hosting.AppPaths.Default(), product));
    }

    /// <summary>Refuses a command the edition does not include, and says why an installed license does not apply.</summary>
    private static int? CheckEdition(string feature)
    {
        var edition = Edition();
        if (edition.LicenseProblem is { } problem)
        {
            Console.Error.WriteLine(Loc.T("경고: ") + problem);
        }

        return edition.Check(feature) is { } refused ? Fail(Loc.T("오류: ") + refused) : null;
    }

    /// <summary>
    /// Stops a long <c>vv serve</c> once a test build's last day has passed, the same way Ctrl+C does. Checked every
    /// minute; does nothing for builds without an end date.
    /// </summary>
    private static async Task StopWhenTestPeriodEndsAsync(CancellationTokenSource stop)
    {
        var product = VirtualVision.Infrastructure.Hosting.ProductInfo.Current;
        if (!product.IsTestBuild || product.TestExpires is null)
        {
            return;
        }

        try
        {
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMinutes(1), stop.Token).ConfigureAwait(false);
                var status = TestBuildPolicy.Evaluate(product, DateTimeOffset.UtcNow);
                if (!status.CanRun)
                {
                    Console.Error.WriteLine(Loc.T("오류: ") + status.Message);
                    await stop.CancelAsync().ConfigureAwait(false);
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped for another reason.
        }
    }

    private static int Diagnostics(Options options)
    {
        var paths = VirtualVision.Infrastructure.Hosting.AppPaths.Default();
        var output = options.Positional.Count == 1
            ? options.Positional[0]
            : Path.Combine(Environment.CurrentDirectory, VirtualVision.Infrastructure.Hosting.DiagnosticsBundle.DefaultFileName(DateTime.Now));
        var license = SignedLicenseService.ForProduct(paths, VirtualVision.Infrastructure.Hosting.ProductInfo.Current);
        // The same plugins the application loads, so refusals of machine-wide plugins show up in the report.
        var plugins = ProductPlugins.Load(paths, SignedLicenseService.PluginPolicy(license));
        var context = new VirtualVision.Infrastructure.Hosting.DiagnosticsContext(
            license.Current.Message,
            MachineIdentity.Current(),
            plugins.Plugins.Select(p => $"{p.Manifest.Id} {p.Manifest.Version}").ToList(),
            plugins.Failures.Select(f => $"{f.Directory}: {f.Reason}").ToList());
        VirtualVision.Infrastructure.Hosting.DiagnosticsBundle.Create(
            output, paths, VirtualVision.Infrastructure.Hosting.ProductInfo.Current, context, options.Project, DateTime.Now);
        Console.WriteLine(VirtualVision.Infrastructure.Hosting.DiagnosticsBundle.ContentNotice);
        Console.WriteLine(Loc.F("진단 정보: {0}", Path.GetFullPath(output)));
        return 0;
    }

    private static PluginLoadResult LoadPlugins()
    {
        var paths = VirtualVision.Infrastructure.Hosting.AppPaths.Default();
        var license = SignedLicenseService.ForProduct(paths, VirtualVision.Infrastructure.Hosting.ProductInfo.Current);
        var result = ProductPlugins.Load(paths, SignedLicenseService.PluginPolicy(license));
        foreach (var failure in result.Failures)
        {
            Console.Error.WriteLine(Loc.F("경고: 플러그인을 불러오지 못했습니다 ({0}): {1}", failure.Directory, failure.Reason));
        }

        return result;
    }

    private static SimulationSession OpenSession(Options options, ulong? scenarioSeed, ulong? forcedSeed = null)
    {
        var path = options.Positional[0];
        var project = ProjectStore.Load(path);
        if (Edition().CheckRun(project.Devices.Count) is { } tooMany)
        {
            throw new ArgumentException(tooMany);
        }

        var registry = new DriverRegistry(LoadPlugins().Plugins.Select(p => p.Driver));
        return SimulationSession.Create(project, registry, forcedSeed ?? options.Seed ?? scenarioSeed, Path.GetDirectoryName(Path.GetFullPath(path)));
    }

    /// <summary>Starts writing every event to a JSON-lines file, if a path is given.</summary>
    private static EventLogWriter? OpenEventLog(string? path, SimulationSession session) =>
        path is not null ? EventLogWriter.Open(session.Engine, path) : null;

    /// <summary>Where one run writes its files.</summary>
    private sealed record RunOutputs(string? Report, string? JUnit, string? Events, string? Evidence);

    /// <summary>How many times to run, checking that repeated runs have a folder to collect into.</summary>
    private static int RepeatCount(Options options)
    {
        var count = options.Repeat ?? 1;
        if (count < 1)
        {
            throw new ArgumentException(Loc.T("--repeat는 1 이상이어야 합니다."));
        }

        if (count > 1 && options.Evidence is null)
        {
            throw new ArgumentException(Loc.T("--repeat에는 실행별 결과를 모을 --evidence 폴더가 필요합니다."));
        }

        return count;
    }

    /// <summary>
    /// The files of run <paramref name="index"/>. With --evidence, a single run writes into that folder and repeated runs
    /// each into a numbered folder below it; without it, the paths given on the command line are used as they are.
    /// </summary>
    private static RunOutputs OutputsFor(Options options, int index, int count)
    {
        if (options.Evidence is not { } evidence)
        {
            return new RunOutputs(options.Report, options.JUnit, options.Events, null);
        }

        if (count == 1)
        {
            return new RunOutputs(options.Report ?? Path.Combine(evidence, "report"), options.JUnit ?? Path.Combine(evidence, "junit.xml"), options.Events ?? Path.Combine(evidence, "events.jsonl"), evidence);
        }

        var folder = Path.Combine(evidence, index.ToString("D2", CultureInfo.InvariantCulture));
        return new RunOutputs(Path.Combine(folder, "report"), Path.Combine(folder, "junit.xml"), Path.Combine(folder, "events.jsonl"), folder);
    }

    /// <summary>Writes a run's report and JUnit file.</summary>
    private static void WriteOutputs(RunOutputs outputs, ScenarioRunResult result, double wallSeconds, bool quiet)
    {
        if (outputs.Report is { } report)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(report))!);
            ReportWriter.WriteJson(report + ".json", result);
            ReportWriter.WriteHtml(report + ".html", result);
            if (!quiet)
            {
                Console.WriteLine(Loc.F("리포트: {0}.html", report));
            }
        }

        if (outputs.JUnit is { } junit)
        {
            JUnitWriter.Write(junit, result, wallSeconds);
            if (!quiet)
            {
                Console.WriteLine(Loc.F("JUnit 결과: {0}", junit));
            }
        }
    }

    /// <summary>After repeated runs: the summary table, the console summary and the combined JUnit file.</summary>
    private static int FinishRepeat(Options options, string scenarioName, List<RepeatRun> runs)
    {
        var summary = Path.Combine(options.Evidence!, "summary.csv");
        RepeatSummary.WriteCsv(summary, runs);
        Console.WriteLine(RepeatSummary.Describe(runs));
        Console.WriteLine(Loc.F("실행별 결과: {0}", summary));
        if (options.JUnit is { } junit)
        {
            JUnitWriter.Write(junit, scenarioName, runs);
            Console.WriteLine(Loc.F("JUnit 결과: {0}", junit));
        }

        return runs.TrueForAll(r => r.Passed) ? 0 : 1;
    }

    private static string RunLine(RepeatRun run, int count) =>
        run.Passed
            ? Loc.F("실행 {0}/{1}: 통과 ({2}/{3} 사이클)", run.Index, count, run.Result.Statistics.OkCycles, run.Result.Statistics.TotalCycles)
            : Loc.F("실행 {0}/{1}: 실패 @ {2}: {3}", run.Index, count, run.FailedStep, Loc.TranslateText(run.Failure));

    private static int Run(Options options)
    {
        var scenario = ScenarioDefinition.Load(options.Positional[1]);
        var count = RepeatCount(options);
        var runs = new List<RepeatRun>();
        ulong? baseSeed = null;
        for (var index = 1; index <= count; index++)
        {
            var outputs = OutputsFor(options, index, count);

            // Simulation time repeats exactly, so each repetition takes the next seed to vary the random parts.
            var session = OpenSession(options, scenario.Seed, baseSeed is { } first ? first + (ulong)(index - 1) : null);
            baseSeed ??= session.Engine.Seed;
            using var events = OpenEventLog(outputs.Events, session);
            try
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var result = session.RunToCompletion(scenario, options.Cycles);
                if (count == 1)
                {
                    Console.WriteLine(ReportWriter.Summarize(result));
                }

                WriteOutputs(outputs, result, clock.Elapsed.TotalSeconds, quiet: count > 1);
                runs.Add(new RepeatRun(index, result, clock.Elapsed.TotalSeconds, session.Engine.Seed, outputs.Evidence ?? string.Empty));
                if (count > 1)
                {
                    Console.WriteLine(RunLine(runs[^1], count));
                }
            }
            finally
            {
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }

        if (count > 1)
        {
            return FinishRepeat(options, scenario.Name, runs);
        }

        var single = runs[0].Result;
        return single.Statistics.FailureRate > 0 || single.StoppedEarly is not null ? 1 : 0;
    }

    private static int Soak(Options options)
    {
        var scenario = ScenarioDefinition.Load(options.Positional[1]);
        var soakOptions = new SoakOptions
        {
            Cycles = options.Cycles ?? 10_000,
            MaxFailureRate = options.MaxFailureRate ?? 0,
            MaxHeapGrowthMb = options.MaxHeapGrowthMb ?? 50,
            MaxHandleGrowth = options.MaxHandleGrowth ?? 200,
        };
        var session = OpenSession(options, scenario.Seed);
        using var events = OpenEventLog(options.Events, session);
        try
        {
            var report = SoakRunner.Run(session, scenario, soakOptions, done => Console.Error.WriteLine(Loc.F("  진행: {0}/{1}", done, soakOptions.Cycles)));
            Console.WriteLine(ReportWriter.Summarize(report.Run));
            Console.WriteLine(report.Passed ? Loc.T("판정: 합격") : Loc.T("판정: 불합격"));
            foreach (var violation in report.Violations)
            {
                Console.WriteLine("  - " + violation);
            }

            var first = report.Samples[0];
            var last = report.Samples[^1];
            Console.WriteLine(Loc.F("자원: 힙 {0:0.0} -> {1:0.0}MB, 핸들 {2} -> {3}, 실행 {4:0.0}초", first.HeapMb, last.HeapMb, first.Handles, last.Handles, report.WallSeconds));
            if (options.Report is { } path)
            {
                ReportWriter.WriteJson(path + ".json", report);
                ReportWriter.WriteHtml(path + ".html", report);
                Console.WriteLine(Loc.F("리포트: {0}.html", path));
            }

            WriteJUnit(options, junit => JUnitWriter.Write(junit, report));
            return report.Passed ? 0 : 1;
        }
        finally
        {
            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    /// <summary>Runs in real time so external programs can connect, until the scenario ends or Ctrl+C.</summary>
    private static async Task<int> Serve(Options options)
    {
        var scenario = options.Scenario is { } scenarioPath ? ScenarioDefinition.Load(scenarioPath) : null;
        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };
        _ = StopWhenTestPeriodEndsAsync(cancel);

        if (scenario is null)
        {
            await ServeOnce(options, null, OutputsFor(options, 1, 1), cancel.Token, announce: true);
            return 0;
        }

        var count = RepeatCount(options);
        var runs = new List<RepeatRun>();
        for (var index = 1; index <= count && !cancel.IsCancellationRequested; index++)
        {
            var outcome = await ServeOnce(options, scenario, OutputsFor(options, index, count), cancel.Token, announce: index == 1);
            if (outcome is null)
            {
                break;
            }

            if (count == 1)
            {
                return outcome.ExitCode;
            }

            runs.Add(outcome.Run with { Index = index });
            Console.WriteLine(RunLine(runs[^1], count));
        }

        return runs.Count == 0 ? 1 : FinishRepeat(options, scenario.Name, runs);
    }

    private sealed record ServeOutcome(RepeatRun Run, int ExitCode);

    /// <summary>
    /// Connects MX Component programs to the run's virtual MELSEC PLC (per user, removed when the run ends), unless --no-mx
    /// was given or the edition does not include it. A connection left by a run that crashed is removed first. When MX
    /// Component programs are not routed to the run, launch steps refuse to start them (<see cref="SimulationSession.MxNotRouted"/>).
    /// </summary>
    private static VirtualVision.Infrastructure.Mx.MxAutoConnect? ConnectMx(Options options, SimulationSession session, bool announce)
    {
        if (MxConnection.Endpoints(session).Count == 0)
        {
            return null;
        }

        if (options.NoMx)
        {
            // Asked for, so said only when it matters: when vv mx install does not route MX Component either.
            var reason = Loc.T("--no-mx로 MX Component 자동 연결을 껐습니다.");
            if (MxConnection.NoteNotRouted(session, reason) && announce)
            {
                Console.WriteLine(reason + " " + MxConnection.NotRoutedWarning);
            }

            return null;
        }

        if (MxConnection.RecoverLeftover() is { } recovered)
        {
            Console.WriteLine(recovered);
        }

        if (Edition().Check(ProductFeatures.MxComponent) is { } refused)
        {
            NotRouted(session, Loc.T("MX Component 자동 연결 안 함: ") + refused, announce);
            return null;
        }

        var connection = MxConnection.Begin(session);
        if (connection is { Connected: false, Message.Length: > 0 })
        {
            NotRouted(session, connection.Message, announce);
        }
        else if (announce && connection is { Message.Length: > 0 })
        {
            Console.WriteLine(connection.Message);
        }

        return connection;
    }

    /// <summary>Records that MX Component programs do not reach this run and says so, with the warning when it applies.</summary>
    private static void NotRouted(SimulationSession session, string reason, bool announce)
    {
        var warn = MxConnection.NoteNotRouted(session, reason);
        if (announce)
        {
            Console.WriteLine(warn ? reason + " " + MxConnection.NotRoutedWarning : reason);
        }
    }

    /// <summary>
    /// One real-time run: devices, faces, the program host and the gRPC bridge, then the scenario (or, without one, until
    /// Ctrl+C). Evidence is collected when --evidence was given.
    /// </summary>
    private static async Task<ServeOutcome?> ServeOnce(Options options, ScenarioDefinition? scenario, RunOutputs outputs, CancellationToken cancel, bool announce)
    {
        var session = OpenSession(options, scenario?.Seed);
        await using (session)
        {
            using var events = OpenEventLog(outputs.Events, session);
            foreach (var failure in await session.Host.StartFacesAsync())
            {
                Console.Error.WriteLine(Loc.F("경고: {0}의 {1} 면을 시작하지 못했습니다: {2}", failure.DeviceId, failure.Protocol, failure.Reason));
            }

            var mode = string.Equals(options.Mode, "lockstep", StringComparison.OrdinalIgnoreCase) ? ClockMode.Lockstep : ClockMode.RealTime;

            // MX Component programs reach the virtual PLC for this run, and no longer once it ends. Declared before the
            // program host, so the programs are closed first.
            using var mx = ConnectMx(options, session, announce);

            // Program steps need real time. Programs a scenario started are closed when the run ends.
            using var programs = mode == ClockMode.RealTime && OperatingSystem.IsWindows() ? new Win32ProgramHost() : null;
            session.Programs = programs;
            session.Engine.Start(mode, options.Rate ?? 1.0);
            await using var bridge = await GrpcBridgeHost.StartAsync(session, options.Port ?? 50051);

            if (announce)
            {
                Console.WriteLine($"gRPC: {bridge.Address} ({mode})");
                foreach (var device in session.Project.Devices)
                {
                    foreach (var face in session.Host.FacesOf(device.Id))
                    {
                        Console.WriteLine($"{device.Id}: {face.Protocol}://{face.Endpoint}");
                    }
                }
            }

            if (scenario is null)
            {
                Console.WriteLine(Loc.T("Ctrl+C로 종료합니다."));
                try
                {
                    await Task.Delay(Timeout.Infinite, cancel);
                }
                catch (OperationCanceledException)
                {
                    // Normal exit.
                }

                return null;
            }

            var evidence = outputs.Evidence is { } folder && OperatingSystem.IsWindows()
                ? new EvidenceCollector(folder, EvidenceCollector.Targets(programs, options.Watch), programs)
                : null;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var collector = new StatisticsCollector(scenario.Cycle.TargetMs);
            var finished = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            await session.Engine.InvokeAsync(() => session.StartScenario(scenario, options.Cycles, runner =>
            {
                runner.CycleCompleted += collector.Add;
                runner.Finished += reason => finished.TrySetResult(reason);
                if (evidence is not null && OperatingSystem.IsWindows())
                {
                    evidence.Attach(runner);
                }
            }));
            if (announce)
            {
                Console.WriteLine(Loc.F("시나리오 시작: {0}", scenario.Name));
            }

            using (cancel.Register(() => session.Engine.Post(() => session.CurrentRunner?.Abort("사용자 중단" /* NoLoc: recorded in the trace, identical in every language */))))
            {
                var stopped = await finished.Task;
                if (evidence is not null && OperatingSystem.IsWindows())
                {
                    // Before the programs are closed, so the last failure's stacks and pictures are of the running program.
                    await evidence.WhenIdleAsync();
                }

                var hash = await session.Engine.InvokeAsync(session.Engine.GetTraceHash);
                var seconds = await session.Engine.InvokeAsync(() => new VirtualVision.Abstractions.SimDuration(session.Engine.Now.Nanoseconds).TotalSeconds);
                var result = await session.Engine.InvokeAsync(() => new ScenarioRunResult(scenario.Name, collector.Compute(), stopped, hash, seconds, collector.RetainedFailures, session.Engine.Pacing));
                var repeated = options.Repeat is > 1;
                if (!repeated)
                {
                    Console.WriteLine(ReportWriter.Summarize(result));
                }

                WriteOutputs(outputs, result, clock.Elapsed.TotalSeconds, quiet: repeated);
                var exitCode = result.Statistics.FailureRate > 0 || stopped is not null ? 1 : 0;
                return new ServeOutcome(new RepeatRun(1, result, clock.Elapsed.TotalSeconds, session.Engine.Seed, outputs.Evidence ?? string.Empty), exitCode);
            }
        }
    }

    /// <summary>Writes the JUnit XML file CI servers read, when <c>--junit</c> was given.</summary>
    private static void WriteJUnit(Options options, Action<string> write)
    {
        if (options.JUnit is { } path)
        {
            write(path);
            Console.WriteLine(Loc.F("JUnit 결과: {0}", path));
        }
    }

    /// <summary>
    /// Puts VirtualVision's cdio.dll next to a program that drives a CONTEC DIO board (use a copy of the program), takes it
    /// out, or reports how a folder stands. Nothing outside the folder changes.
    /// </summary>
    private static int CdioCommand(Options options)
    {
        var folder = Path.GetFullPath(options.Positional[1]);
        if (!Directory.Exists(folder))
        {
            return Fail(Loc.F("폴더가 없습니다: {0}", folder));
        }

        VirtualVision.Infrastructure.Dio.CdioStatus status;
        switch (options.Positional[0])
        {
            case "install":
                var arch = options.Arch ?? VirtualVision.Infrastructure.Dio.CdioInstaller.DetectArchitecture(folder);
                var source = VirtualVision.Infrastructure.Dio.CdioInstaller.FindSource(arch);
                if (source is null)
                {
                    return Fail(Loc.F("{0}용 cdio.dll을 찾을 수 없습니다. 개발 환경이면 tools/cdio/build.ps1로 먼저 빌드하세요.", arch));
                }

                status = VirtualVision.Infrastructure.Dio.CdioInstaller.Install(folder, source, options.Endpoint ?? VirtualVision.Infrastructure.Dio.CdioInstaller.DefaultEndpoint);
                Console.WriteLine(Loc.F("설치했습니다 ({0}): 프로그램이 cdio.dll 대신 {1}의 가상 IO에 연결합니다.", arch, status.Endpoint));
                if (status.OriginalKept)
                {
                    Console.WriteLine(Loc.F("원래 있던 cdio.dll은 {0}으로 보관했고, 제거하면 되돌립니다.", VirtualVision.Infrastructure.Dio.CdioInstaller.BackupName));
                }

                return 0;
            case "uninstall":
                status = VirtualVision.Infrastructure.Dio.CdioInstaller.Uninstall(folder);
                Console.WriteLine(status.Installed ? Loc.T("제거하지 못했습니다.") : Loc.T("제거했습니다."));
                return status.Installed ? 1 : 0;
            case "status":
                status = VirtualVision.Infrastructure.Dio.CdioInstaller.Status(folder);
                Console.WriteLine(Loc.F("폴더: {0} ({1})", status.Folder, status.Architecture));
                Console.WriteLine(status.Installed ? Loc.F("VirtualVision cdio.dll 설치됨, 연결: {0}", status.Endpoint ?? VirtualVision.Infrastructure.Dio.CdioInstaller.DefaultEndpoint) : Loc.T("설치되어 있지 않습니다."));
                return 0;
            default:
                return Fail(Usage);
        }
    }

    /// <summary>
    /// Puts VirtualVision's DVPCamera64.dll next to a program built against the Do3think DVP2 SDK (use a copy of the program),
    /// so it receives image files as camera frames; takes it out, or reports how a folder stands.
    /// </summary>
    private static int DvpCommand(Options options)
    {
        var folder = Path.GetFullPath(options.Positional[1]);
        if (!Directory.Exists(folder))
        {
            return Fail(Loc.F("폴더가 없습니다: {0}", folder));
        }

        VirtualVision.Infrastructure.Camera.DvpStatus status;
        switch (options.Positional[0])
        {
            case "install":
                if (options.Frames is null || !Directory.Exists(options.Frames))
                {
                    return Fail(Loc.T("--frames에 이미지 폴더를 지정하세요."));
                }

                var source = VirtualVision.Infrastructure.Camera.DvpInstaller.FindSource();
                if (source is null)
                {
                    return Fail(Loc.T("DVPCamera64.dll 대체본을 찾을 수 없습니다. 개발 환경이면 tools/dvp/build.ps1로 먼저 빌드하세요."));
                }

                var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["frames"] = Path.GetFullPath(options.Frames) };
                if (options.Endpoint is { Length: > 0 } endpoint)
                {
                    settings["endpoint"] = endpoint;
                }

                foreach (var (key, value) in options.Settings)
                {
                    settings[key] = value;
                }

                status = VirtualVision.Infrastructure.Camera.DvpInstaller.Install(folder, source, settings);
                Console.WriteLine(Loc.F("설치했습니다: 프로그램이 카메라 대신 {0}의 이미지를 받습니다.", settings["frames"]));
                Console.WriteLine(status.Settings.GetValueOrDefault("mode") == "real"
                    ? Loc.T("실카메라 연결과 트리거는 원본 SDK를 사용합니다. 실제 취득 프레임의 영상만 대체하며 가상 트리거 명령은 사용하지 않습니다.")
                    : settings.TryGetValue("endpoint", out var trigger)
                    ? Loc.F("트리거: 카메라가 외부(라인) 트리거로 취득 중일 때 {0}의 텍스트 장치가 TRIGGER를 보내면 다음 이미지를 보냅니다.", trigger)
                    : Loc.T("트리거: 프로그램의 소프트웨어 트리거마다 다음 이미지를 보냅니다. 외부 트리거를 VirtualVision에서 주려면 --endpoint를 주세요."));
                if (status.OriginalKept)
                {
                    Console.WriteLine(Loc.F("원래 있던 DVPCamera64.dll은 {0}으로 보관했고, 제거하면 되돌립니다.", VirtualVision.Infrastructure.Camera.DvpInstaller.BackupName));
                }

                Console.WriteLine(Loc.F("어떤 이미지가 언제 전달됐는지는 {0}에 기록됩니다.", Path.Combine(folder, VirtualVision.Infrastructure.Camera.DvpInstaller.LogName)));
                return 0;
            case "uninstall":
                status = VirtualVision.Infrastructure.Camera.DvpInstaller.Uninstall(folder);
                Console.WriteLine(status.Installed ? Loc.T("제거하지 못했습니다.") : Loc.T("제거했습니다."));
                return status.Installed ? 1 : 0;
            case "status":
                status = VirtualVision.Infrastructure.Camera.DvpInstaller.Status(folder);
                Console.WriteLine(Loc.F("폴더: {0}", status.Folder));
                if (!status.Installed)
                {
                    Console.WriteLine(Loc.T("설치되어 있지 않습니다."));
                    return 0;
                }

                Console.WriteLine(Loc.F("VirtualVision DVPCamera64.dll 대체본 설치됨, 이미지: {0}", status.Settings.TryGetValue("frames", out var frames) ? frames : "-"));
                foreach (var (key, value) in status.Settings.Where(s => !s.Key.Equals("frames", StringComparison.OrdinalIgnoreCase)))
                {
                    Console.WriteLine($"  {key}={value}");
                }

                return 0;
            default:
                return Fail(Usage);
        }
    }

    /// <summary>
    /// Puts VirtualVision's DALSA.SaperaLT.SapClassBasic.dll next to a program built against Teledyne DALSA Sapera LT (use a
    /// copy of the program), so it receives image files as camera frames; takes it out, or reports how a folder stands.
    /// </summary>
    private static int SaperaCommand(Options options)
    {
        var folder = Path.GetFullPath(options.Positional[1]);
        if (!Directory.Exists(folder))
        {
            return Fail(Loc.F("폴더가 없습니다: {0}", folder));
        }

        VirtualVision.Infrastructure.Camera.SaperaStatus status;
        switch (options.Positional[0])
        {
            case "install":
                if (options.Frames is null || !Directory.Exists(options.Frames))
                {
                    return Fail(Loc.T("--frames에 이미지 폴더를 지정하세요."));
                }

                var source = VirtualVision.Infrastructure.Camera.SaperaInstaller.FindSource();
                if (source is null)
                {
                    return Fail(Loc.T("DALSA.SaperaLT.SapClassBasic.dll 대체본을 찾을 수 없습니다. 개발 환경이면 src/VirtualVision.Sapera를 먼저 빌드하세요."));
                }

                var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["frames"] = Path.GetFullPath(options.Frames) };
                if (options.Endpoint is { Length: > 0 } endpoint)
                {
                    settings["endpoint"] = endpoint;
                }

                foreach (var (key, value) in options.Settings)
                {
                    settings[key] = value;
                }

                status = VirtualVision.Infrastructure.Camera.SaperaInstaller.Install(folder, source, settings);
                Console.WriteLine(Loc.F("설치했습니다: 프로그램이 카메라 대신 {0}의 이미지를 받습니다.", settings["frames"]));
                Console.WriteLine(settings.TryGetValue("endpoint", out var trigger)
                    ? Loc.F("트리거: {0}의 텍스트 장치가 TRIGGER를 보낼 때마다 다음 이미지를 보냅니다.", trigger)
                    : Loc.T("트리거: 프로그램의 소프트웨어 트리거마다 다음 이미지를 보냅니다. VirtualVision에서 트리거하려면 --endpoint를 주세요."));
                if (status.OriginalKept)
                {
                    Console.WriteLine(Loc.F("원래 있던 DALSA.SaperaLT.SapClassBasic.dll은 {0}으로 보관했고, 제거하면 되돌립니다.", VirtualVision.Infrastructure.Camera.SaperaInstaller.BackupName));
                }

                Console.WriteLine(Loc.F("어떤 이미지가 언제 전달됐는지는 {0}에 기록됩니다.", Path.Combine(folder, VirtualVision.Infrastructure.Camera.SaperaInstaller.LogName)));
                return 0;
            case "uninstall":
                status = VirtualVision.Infrastructure.Camera.SaperaInstaller.Uninstall(folder);
                Console.WriteLine(status.Installed ? Loc.T("제거하지 못했습니다.") : Loc.T("제거했습니다."));
                return status.Installed ? 1 : 0;
            case "status":
                status = VirtualVision.Infrastructure.Camera.SaperaInstaller.Status(folder);
                Console.WriteLine(Loc.F("폴더: {0}", status.Folder));
                if (!status.Installed)
                {
                    Console.WriteLine(Loc.T("설치되어 있지 않습니다."));
                    return 0;
                }

                Console.WriteLine(Loc.F("VirtualVision Sapera 대체 DLL 설치됨, 이미지: {0}", status.Settings.TryGetValue("frames", out var frames) ? frames : "-"));
                foreach (var (key, value) in status.Settings.Where(s => !s.Key.Equals("frames", StringComparison.OrdinalIgnoreCase)))
                {
                    Console.WriteLine($"  {key}={value}");
                }

                return 0;
            default:
                return Fail(Usage);
        }
    }

    /// <summary>
    /// Puts VirtualVision's Intel.RealSense.dll next to a program built against the Intel RealSense .NET wrapper (use a copy
    /// of the program), so it streams image files instead of a camera; takes it out, or reports how a folder stands.
    /// </summary>
    private static int RealSenseCommand(Options options)
    {
        var folder = Path.GetFullPath(options.Positional[1]);
        if (!Directory.Exists(folder))
        {
            return Fail(Loc.F("폴더가 없습니다: {0}", folder));
        }

        VirtualVision.Infrastructure.Camera.RealSenseStatus status;
        switch (options.Positional[0])
        {
            case "install":
                if (options.Frames is null || !Directory.Exists(options.Frames))
                {
                    return Fail(Loc.T("--frames에 이미지 폴더를 지정하세요."));
                }

                var source = VirtualVision.Infrastructure.Camera.RealSenseInstaller.FindSource();
                if (source is null)
                {
                    return Fail(Loc.T("Intel.RealSense.dll 대체본을 찾을 수 없습니다. 개발 환경이면 src/VirtualVision.RealSense를 먼저 빌드하세요."));
                }

                var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["frames"] = Path.GetFullPath(options.Frames) };
                foreach (var (key, value) in options.Settings)
                {
                    settings[key] = value;
                }

                status = VirtualVision.Infrastructure.Camera.RealSenseInstaller.Install(folder, source, settings);
                Console.WriteLine(Loc.F("설치했습니다: 프로그램이 카메라 대신 {0}의 이미지를 받습니다.", settings["frames"]));
                if (status.OriginalKept)
                {
                    Console.WriteLine(Loc.F("원래 있던 Intel.RealSense.dll은 {0}으로 보관했고, 제거하면 되돌립니다.", VirtualVision.Infrastructure.Camera.RealSenseInstaller.BackupName));
                }

                return 0;
            case "uninstall":
                status = VirtualVision.Infrastructure.Camera.RealSenseInstaller.Uninstall(folder);
                Console.WriteLine(status.Installed ? Loc.T("제거하지 못했습니다.") : Loc.T("제거했습니다."));
                return status.Installed ? 1 : 0;
            case "status":
                status = VirtualVision.Infrastructure.Camera.RealSenseInstaller.Status(folder);
                Console.WriteLine(Loc.F("폴더: {0}", status.Folder));
                if (!status.Installed)
                {
                    Console.WriteLine(Loc.T("설치되어 있지 않습니다."));
                    return 0;
                }

                Console.WriteLine(Loc.F("VirtualVision Intel.RealSense.dll 설치됨, 이미지: {0}", status.Settings.TryGetValue("frames", out var frames) ? frames : "-"));
                foreach (var (key, value) in status.Settings.Where(s => !s.Key.Equals("frames", StringComparison.OrdinalIgnoreCase)))
                {
                    Console.WriteLine($"  {key}={value}");
                }

                return 0;
            default:
                return Fail(Usage);
        }
    }

    /// <summary>Drafts a project and scenarios from the C# source of a program under test. The source is only read.</summary>
    private static int ImportSource(Options options)
    {
        var result = VirtualVision.Application.Importing.SourceImport.Import(options.Positional[0], options.Positional[1]);
        Console.WriteLine(Loc.F("프로젝트: {0}", result.Project));
        Console.WriteLine(Loc.F("시나리오 {0}개: {1}", result.Scenarios.Count, Path.GetDirectoryName(result.Scenarios[0])));
        Console.WriteLine(Loc.F("보고서: {0}", result.Report));
        Console.WriteLine(Loc.F("확인할 항목 {0}개가 보고서에 있습니다. 판정 기준은 직접 넣어야 합니다.", result.ToCheck));
        return 0;
    }

    /// <summary>Approves a plugin in the machine-wide folder, exactly as its files are now.</summary>
    private static int TrustPlugin(string directory)
    {
        var manifestFile = Path.Combine(directory, "plugin.json");
        if (!File.Exists(manifestFile))
        {
            return Fail(Loc.F("플러그인 폴더가 아닙니다 (plugin.json 없음): {0}", directory));
        }

        var manifest = System.Text.Json.JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(manifestFile), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        if (manifest is null || string.IsNullOrWhiteSpace(manifest.Id))
        {
            return Fail(Loc.T("plugin.json에 id가 없습니다."));
        }

        var paths = VirtualVision.Infrastructure.Hosting.AppPaths.Default();
        try
        {
            var approved = new PluginAllowList(paths.PluginAllowListFile).Allow(directory, manifest.Id, DateTime.UtcNow);
            Console.WriteLine(Loc.F("허용했습니다: {0} (지문 {1}...)", approved.Id, approved.Digest[..16]));
            Console.WriteLine(Loc.T("폴더의 파일이 하나라도 바뀌면 다시 허용해야 합니다."));
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return Fail(Loc.F("허용 목록에 쓸 권한이 없습니다: {0}\n관리자 권한 명령창에서 다시 실행하세요.", paths.PluginAllowListFile));
        }
    }

    private static int ListPlugins()
    {
        var plugins = LoadPlugins();
        foreach (var plugin in plugins.Plugins)
        {
            Console.WriteLine($"{plugin.Manifest.Id} {plugin.Manifest.Version}");
            foreach (var type in plugin.Driver.DeviceTypes)
            {
                Console.WriteLine($"  {type.Id}: {type.DisplayName} [{type.Category}]");
            }
        }

        return plugins.Failures.Count > 0 ? 1 : 0;
    }

    private static async Task<int> CadCommand(Options options)
    {
        var paths = VirtualVision.Infrastructure.Hosting.AppPaths.Default();
        switch (options.Positional[0])
        {
            case "setup":
                return await SetupCadKernel(paths.UserRoot);
            case "inspect" when options.Positional.Count == 2:
                var library = new CadLibrary(Path.Combine(paths.UserRoot, "cad-cache"), PythonCadConverter.Locate(paths.UserRoot));
                var found = await library.InspectAsync(options.Positional[1]);
                var perUnit = options.Unit is { } unit ? LengthUnits.All.First(u => u.Name == unit).MillimetersPerUnit : found.SuggestedMillimetersPerUnit;
                var up = options.Up is { } upText ? Enum.Parse<UpAxis>(upText, ignoreCase: true) : found.SuggestedUp;
                var size = CadTransform.RealSize(found.Bounds, perUnit, up);
                Console.WriteLine(Loc.F("형식     : {0} ({1})", found.FormatName, found.OriginatingSystem));
                Console.WriteLine(Loc.F("선언 단위: {0}", found.DeclaredUnitName));
                Console.WriteLine(Loc.F("메시     : {0:N0}개 삼각형, 원시 범위 {1:0.###} x {2:0.###} x {3:0.###}", found.TriangleCount, found.Bounds.SizeX, found.Bounds.SizeY, found.Bounds.SizeZ));
                Console.WriteLine(Loc.F("적용     : 1단위 = {0} mm, 위쪽 {1}", perUnit, up));
                Console.WriteLine(Loc.T("실제 크기:"));
                Console.WriteLine(LengthUnits.DescribeSize(size));
                if (CadLibrary.PlausibilityWarning(size) is { } warning)
                {
                    Console.WriteLine(Loc.T("경고: ") + warning);
                }

                return 0;
            default:
                return Fail(Usage);
        }
    }

    private static async Task<int> SetupCadKernel(string userRoot)
    {
        var target = Path.Combine(userRoot, "cad-python");
        Console.WriteLine(Loc.F("CAD 변환기를 설치합니다: {0}", target));
        foreach (var (file, arguments) in new (string, string[])[]
        {
            ("python", ["-m", "venv", target]),
            (Path.Combine(target, "Scripts", "python.exe"), ["-m", "pip", "install", "-r", Path.Combine(AppContext.BaseDirectory, "tools", "cad", "requirements.txt")]),
        })
        {
            var start = new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = false };
            foreach (var argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException(file);
            await process.WaitForExitAsync();
            if (process.ExitCode != 0)
            {
                return Fail(Loc.F("설치에 실패했습니다. Python 3.10 이상이 설치되어 있는지 확인하세요. ({0})", file));
            }
        }

        Console.WriteLine(Loc.T("설치했습니다. 이제 STEP과 IGES를 불러올 수 있습니다."));
        return 0;
    }

    /// <summary>
    /// Connects programs that use MX Component to the virtual PLC without changing them. Per user by default, which needs no
    /// administrator rights; programs running as administrator only see an install made with --all-users.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static int MxCommand(Options options)
    {
        var target = VirtualVision.Infrastructure.Mx.MxShimFiles.TargetFolder(options.AllUsers);
        var installer = new VirtualVision.Infrastructure.Mx.MxShimInstaller(new VirtualVision.Infrastructure.Mx.WindowsClassRegistry(options.AllUsers));
        switch (options.Positional[0])
        {
            case "install":
                if (CheckEdition(ProductFeatures.MxComponent) is { } refused)
                {
                    return refused;
                }

                var source = VirtualVision.Infrastructure.Mx.MxShimFiles.FindSource();
                if (source is null)
                {
                    return Fail(Loc.T("MX 대체 DLL을 찾을 수 없습니다. 개발 환경이면 tools/mxshim/build.ps1로 먼저 빌드하세요."));
                }

                if (!options.AllUsers && VirtualVision.Infrastructure.Mx.MxAutoConnect.IsHeldByRun(target) && !VirtualVision.Infrastructure.Mx.MxAutoConnect.IsLeftBehind(target))
                {
                    return Fail(Loc.T("실행 중인 VirtualVision이 MX Component를 자동으로 연결해 두었습니다. 실행이 끝난 뒤 다시 시도하세요."));
                }

                if (VirtualVision.Infrastructure.Mx.MxShimFiles.Deploy(source, target) is { } busy)
                {
                    return Fail(Loc.F("{0}을(를) 사용 중인 프로그램이 있어 바꿀 수 없습니다. MX Component를 쓰는 프로그램을 종료한 뒤 다시 실행하세요.", busy));
                }

                var settings = Path.Combine(target, "mxshim.ini");
                if (!File.Exists(settings) || options.Endpoint is not null || options.Stations.Count > 0)
                {
                    VirtualVision.Infrastructure.Mx.MxShimInstaller.WriteSettings(settings, options.Endpoint ?? "127.0.0.1:5000", options.Stations);
                }

                var problems = installer.Install(VirtualVision.Infrastructure.Mx.MxShimFiles.DllIn(target, "x86"), VirtualVision.Infrastructure.Mx.MxShimFiles.DllIn(target, "x64"));
                if (problems.Count > 0)
                {
                    return Fail(string.Join(Environment.NewLine, problems));
                }

                Console.WriteLine(Loc.T("MX Component 호출을 VirtualVision 가상 PLC로 연결했습니다."));
                Console.WriteLine(Loc.F("연결 설정: {0}", settings));
                Console.WriteLine(Loc.T("되돌리려면: vv mx uninstall") + (options.AllUsers ? " --all-users" : string.Empty));
                if (!options.AllUsers)
                {
                    Console.WriteLine(Loc.T("주의: 관리자 권한으로 실행되는 프로그램에는 적용되지 않습니다. 그 경우 관리자 권한으로 --all-users를 붙여 설치하세요."));
                }

                return 0;
            case "uninstall":
                installer.Uninstall();
                Console.WriteLine(Loc.T("연결을 해제했습니다. MX Component 호출은 다시 실제 제품으로 갑니다."));

                // The DLL copies go too. mxshim.ini stays, so a later install keeps the routes.
                foreach (var left in VirtualVision.Infrastructure.Mx.MxShimFiles.Remove(target))
                {
                    Console.WriteLine(Loc.F("{0}은(는) 사용 중이라 남겨 두었습니다. 등록은 해제되었으므로 새로 시작하는 프로그램은 사용하지 않습니다.", left));
                }

                // A run's automatic connection is gone with the registration.
                File.Delete(Path.Combine(target, VirtualVision.Infrastructure.Mx.MxAutoConnect.MarkerName));

                return 0;
            case "status":
                foreach (var status in installer.Status())
                {
                    var state = status.Redirected ? Loc.T("가상 PLC로 연결됨") : status.OtherRedirect is { } other ? Loc.F("다른 클래스로 연결됨 {0:B}", other) : Loc.T("연결 안 됨");
                    Console.WriteLine(Loc.F("{0,-14} 제품 {1}  {2}  {3}", status.Class.Name, status.ProductInstalled ? Loc.T("설치됨") : Loc.T("없음"), state, status.ShimPath));
                }

                Console.WriteLine(Loc.F("연결 설정: {0}", Path.Combine(target, "mxshim.ini")));
                if (VirtualVision.Infrastructure.Mx.MxAutoConnect.IsLeftBehind(target))
                {
                    Console.WriteLine(Loc.T("정상적으로 끝나지 않은 실행이 남긴 자동 연결입니다. 다음 실행 때 해제되며, 바로 해제하려면 vv mx uninstall을 실행하세요."));
                }
                else if (VirtualVision.Infrastructure.Mx.MxAutoConnect.IsHeldByRun(target))
                {
                    Console.WriteLine(Loc.T("실행 중인 VirtualVision이 자동으로 연결한 상태이며, 실행이 끝나면 해제됩니다."));
                }

                Console.WriteLine(Loc.F("호출 기록: {0}", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VirtualVision", "logs", "mxshim-*.log")));
                return 0;
            default:
                return Fail(Usage);
        }
    }

    /// <summary>The built DLLs: next to vv.exe in a release, or in artifacts/mxshim in a source tree.</summary>
    /// <summary>The customer's license commands. Issuing licenses is in the separate vendor tool, vvlic.</summary>
    private static int LicenseCommand(Options options)
    {
        switch (options.Positional[0])
        {
            case "id":
                Console.WriteLine(MachineIdentity.Current());
                return 0;
            case "status":
                var paths = VirtualVision.Infrastructure.Hosting.AppPaths.Default();
                var product = VirtualVision.Infrastructure.Hosting.ProductInfo.Current;
                var service = SignedLicenseService.ForProduct(paths, product);
                var license = service.Current;
                Console.WriteLine(Loc.F("상태    : {0}", license.DisplayText));
                Console.WriteLine(Loc.F("내용    : {0}", license.Message));
                if (license.Payload is { } granted)
                {
                    Console.WriteLine(Loc.F("기능    : {0}", string.Join(", ", granted.Features)));
                    Console.WriteLine(Loc.F("만료    : {0}", granted.ExpiresUtc is { } until ? until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : Loc.T("없음")));
                }

                Console.WriteLine();
                Console.WriteLine(ProductEdition.For(product, service).Summary);
                Console.WriteLine();
                Console.WriteLine($"PC ID   : {MachineIdentity.Current()}");
                Console.WriteLine(Loc.F("파일    : {0}", paths.LicenseFile));
                return 0;
            case "install" when options.Positional.Count == 2:
                var result = LicenseInstaller.Install(
                    options.Positional[1],
                    VirtualVision.Infrastructure.Hosting.AppPaths.Default().LicenseFile,
                    ProductLicenseKey.PublicKeyPem,
                    MachineIdentity.Current(),
                    DateTimeOffset.UtcNow);
                if (!result.Installed)
                {
                    return Fail(result.Message);
                }

                Console.WriteLine(result.Message);
                return 0;
            default:
                return Fail(Usage);
        }
    }

    private static int Import(Options options)
    {
        var (project, scenario) = LegacyConfigImporter.Import(options.Positional[0]);
        var folder = options.Positional[1];
        Directory.CreateDirectory(folder);
        var projectPath = Path.Combine(folder, project.Name + ProjectStore.Extension);
        ProjectStore.Save(projectPath, project);
        var scenarioPath = Path.Combine(folder, "sequence.scenario.json");
        File.WriteAllText(scenarioPath, System.Text.Json.JsonSerializer.Serialize(scenario, DefinitionJson.Options));
        Console.WriteLine(Loc.F("프로젝트: {0}", projectPath));
        Console.WriteLine(Loc.F("시나리오: {0}", scenarioPath));
        return 0;
    }

    private sealed class Options
    {
        public List<string> Positional { get; } = [];

        public int? Cycles { get; private set; }

        public ulong? Seed { get; private set; }

        public string? Report { get; private set; }

        public string? Scenario { get; private set; }

        public string? JUnit { get; private set; }

        public string? Events { get; private set; }

        public string? Mode { get; private set; }

        public int? Port { get; private set; }

        public double? Rate { get; private set; }

        public string? Unit { get; private set; }

        public string? Up { get; private set; }

        public bool AllUsers { get; private set; }

        public string? Endpoint { get; private set; }

        public string? Project { get; private set; }

        public Dictionary<int, string> Stations { get; } = [];

        public double? MaxFailureRate { get; private set; }

        public int? Repeat { get; private set; }

        public string? Arch { get; private set; }

        public string? Evidence { get; private set; }

        public string? Frames { get; private set; }

        public bool NoMx { get; private set; }

        public Dictionary<string, string> Settings { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<string> Watch { get; } = [];

        public double? MaxHeapGrowthMb { get; private set; }

        public int? MaxHandleGrowth { get; private set; }

        public static Options Parse(string[] args)
        {
            var options = new Options();
            for (var i = 0; i < args.Length; i++)
            {
                string Value() => ++i < args.Length ? args[i] : throw new ArgumentException(Loc.F("{0} 뒤에 값이 필요합니다.", args[i - 1]));
                switch (args[i])
                {
                    case "--cycles":
                        options.Cycles = int.Parse(Value(), CultureInfo.InvariantCulture);
                        break;
                    case "--seed":
                        options.Seed = ulong.Parse(Value(), CultureInfo.InvariantCulture);
                        break;
                    case "--report":
                        options.Report = Value();
                        break;
                    case "--junit":
                        options.JUnit = Value();
                        break;
                    case "--events":
                        options.Events = Value();
                        break;
                    case "--scenario":
                        options.Scenario = Value();
                        break;
                    case "--mode":
                        options.Mode = Value();
                        break;
                    case "--port":
                        options.Port = int.Parse(Value(), CultureInfo.InvariantCulture);
                        break;
                    case "--rate":
                        options.Rate = double.Parse(Value(), CultureInfo.InvariantCulture);
                        break;
                    case "--unit":
                        options.Unit = Value();
                        break;
                    case "--up":
                        options.Up = Value();
                        break;
                    case "--all-users":
                        options.AllUsers = true;
                        break;
                    case "--endpoint":
                        options.Endpoint = Value();
                        break;
                    case "--project":
                        options.Project = Value();
                        break;
                    case "--station":
                        var station = Value().Split('=', 2);
                        if (station.Length != 2 || !int.TryParse(station[0], NumberStyles.None, CultureInfo.InvariantCulture, out var number))
                        {
                            throw new ArgumentException(Loc.T("--station은 번호=host:port 형식입니다. 예: --station 1=127.0.0.1:5000"));
                        }

                        options.Stations[number] = station[1];
                        break;
                    case "--arch":
                        options.Arch = Value() is "x86" or "x64" ? args[i] : throw new ArgumentException(Loc.T("--arch는 x86 또는 x64입니다."));
                        break;
                    case "--repeat":
                        options.Repeat = int.Parse(Value(), CultureInfo.InvariantCulture);
                        break;
                    case "--evidence":
                        options.Evidence = Value();
                        break;
                    case "--watch":
                        options.Watch.Add(Value());
                        break;
                    case "--frames":
                        options.Frames = Value();
                        break;
                    case "--no-mx":
                        options.NoMx = true;
                        break;
                    case "--set":
                        var setting = Value().Split('=', 2);
                        if (setting.Length != 2 || setting[0].Trim().Length == 0)
                        {
                            throw new ArgumentException(Loc.T("--set은 키=값 형식입니다. 예: --set holdMs=2000"));
                        }

                        options.Settings[setting[0].Trim()] = setting[1].Trim();
                        break;
                    case "--max-failure-rate":
                        options.MaxFailureRate = double.Parse(Value(), CultureInfo.InvariantCulture);
                        break;
                    case "--max-heap-growth-mb":
                        options.MaxHeapGrowthMb = double.Parse(Value(), CultureInfo.InvariantCulture);
                        break;
                    case "--max-handle-growth":
                        options.MaxHandleGrowth = int.Parse(Value(), CultureInfo.InvariantCulture);
                        break;
                    default:
                        if (args[i].StartsWith("--", StringComparison.Ordinal))
                        {
                            throw new ArgumentException(Loc.F("알 수 없는 옵션입니다: {0}", args[i]));
                        }

                        options.Positional.Add(args[i]);
                        break;
                }
            }

            return options;
        }
    }
}
