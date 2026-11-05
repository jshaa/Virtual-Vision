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

namespace VirtualVision.Cli;

/// <summary>Command line entry point. Exit codes: 0 success, 1 run or soak failed, 2 usage or definition error.</summary>
public static class Program
{
    private const string Usage = """
        사용법:
          vv run  <프로젝트.vvproj> <시나리오.json> [--cycles N] [--seed N] [--report 출력경로(확장자 제외)]
          vv soak <프로젝트.vvproj> <시나리오.json> [--cycles N] [--seed N] [--report 출력경로] [--max-failure-rate 0.01]
                                                    [--max-heap-growth-mb 50] [--max-handle-growth 200]
          vv serve <프로젝트.vvproj> [--scenario 시나리오.json] [--port 50051] [--mode realtime|lockstep] [--rate 1]
                                     [--cycles N] [--seed N] [--report 출력경로]
          vv plugins
          vv import <config.json> <출력폴더>
          vv cad setup
          vv cad inspect <파일> [--unit mm|cm|inch|ft|m] [--up plusZ|plusY|plusX|minusZ|minusY|minusX]
          vv license id
          vv license keygen <개인키.pem> <공개키.pem>
          vv license sign <개인키.pem> <출력.vvlic> <사용자> <에디션> [--machine ID] [--expires yyyy-MM-dd] [--feature 이름]...
        """;

    /// <summary>Runs the command line.</summary>
    /// <param name="args">Command line arguments.</param>
    /// <returns>The process exit code.</returns>
    public static int Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        Console.OutputEncoding = Encoding.UTF8;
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
                Console.Error.WriteLine("오류: " + error);
            }

            return 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or FormatException)
        {
            return Fail("오류: " + ex.Message);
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
                return Run(options);
            case "soak" when options.Positional.Count == 2:
                return Soak(options);
            case "serve" when options.Positional.Count == 1:
                return Serve(options).GetAwaiter().GetResult();
            case "plugins":
                return ListPlugins();
            case "import" when options.Positional.Count == 2:
                return Import(options);
            case "cad" when options.Positional.Count >= 1:
                return CadCommand(options).GetAwaiter().GetResult();
            case "license" when options.Positional.Count >= 1:
                return LicenseCommand(options);
            default:
                return Fail(Usage);
        }
    }

    private static PluginLoadResult LoadPlugins()
    {
        var paths = VirtualVision.Infrastructure.Hosting.AppPaths.Default();
        var license = new SignedLicenseService(paths.LicenseFile, ProductLicenseKey.PublicKeyPem, MachineIdentity.Current(), DateTimeOffset.UtcNow);
        var result = new PluginLoader(SignedLicenseService.PluginPolicy(license)).LoadAll(Path.Combine(AppContext.BaseDirectory, "plugins"));
        foreach (var failure in result.Failures)
        {
            Console.Error.WriteLine($"경고: 플러그인을 불러오지 못했습니다 ({failure.Directory}): {failure.Reason}");
        }

        return result;
    }

    private static SimulationSession OpenSession(Options options, ulong? scenarioSeed)
    {
        var path = options.Positional[0];
        var project = ProjectStore.Load(path);
        var registry = new DriverRegistry(LoadPlugins().Plugins.Select(p => p.Driver));
        return SimulationSession.Create(project, registry, options.Seed ?? scenarioSeed, Path.GetDirectoryName(Path.GetFullPath(path)));
    }

    private static int Run(Options options)
    {
        var scenario = ScenarioDefinition.Load(options.Positional[1]);
        var session = OpenSession(options, scenario.Seed);
        try
        {
            var result = session.RunToCompletion(scenario, options.Cycles);
            Console.WriteLine(ReportWriter.Summarize(result));
            if (options.Report is { } report)
            {
                ReportWriter.WriteJson(report + ".json", result);
                ReportWriter.WriteHtml(report + ".html", result);
                Console.WriteLine($"리포트: {report}.html");
            }

            return result.Statistics.FailureRate > 0 || result.StoppedEarly is not null ? 1 : 0;
        }
        finally
        {
            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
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
        try
        {
            var report = SoakRunner.Run(session, scenario, soakOptions, done => Console.Error.WriteLine($"  진행: {done}/{soakOptions.Cycles}"));
            Console.WriteLine(ReportWriter.Summarize(report.Run));
            Console.WriteLine(report.Passed ? "판정: 합격" : "판정: 불합격");
            foreach (var violation in report.Violations)
            {
                Console.WriteLine("  - " + violation);
            }

            var first = report.Samples[0];
            var last = report.Samples[^1];
            Console.WriteLine($"자원: 힙 {first.HeapMb:0.0} -> {last.HeapMb:0.0}MB, 핸들 {first.Handles} -> {last.Handles}, 실행 {report.WallSeconds:0.0}초");
            if (options.Report is { } path)
            {
                ReportWriter.WriteJson(path + ".json", report);
                ReportWriter.WriteHtml(path + ".html", report);
                Console.WriteLine($"리포트: {path}.html");
            }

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
        var session = OpenSession(options, scenario?.Seed);
        await using (session)
        {
            foreach (var failure in await session.Host.StartFacesAsync())
            {
                Console.Error.WriteLine($"경고: {failure.DeviceId}의 {failure.Protocol} 면을 시작하지 못했습니다: {failure.Reason}");
            }

            var mode = string.Equals(options.Mode, "lockstep", StringComparison.OrdinalIgnoreCase) ? ClockMode.Lockstep : ClockMode.RealTime;
            session.Engine.Start(mode, options.Rate ?? 1.0);
            await using var bridge = await GrpcBridgeHost.StartAsync(session, options.Port ?? 50051);

            Console.WriteLine($"gRPC: {bridge.Address} ({mode})");
            foreach (var device in session.Project.Devices)
            {
                foreach (var face in session.Host.FacesOf(device.Id))
                {
                    Console.WriteLine($"{device.Id}: {face.Protocol}://{face.Endpoint}");
                }
            }

            using var cancel = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cancel.Cancel();
            };

            if (scenario is null)
            {
                Console.WriteLine("Ctrl+C로 종료합니다.");
                try
                {
                    await Task.Delay(Timeout.Infinite, cancel.Token);
                }
                catch (OperationCanceledException)
                {
                    // Normal exit.
                }

                return 0;
            }

            var collector = new StatisticsCollector(scenario.Cycle.TargetMs);
            var finished = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            await session.Engine.InvokeAsync(() => session.StartScenario(scenario, options.Cycles, runner =>
            {
                runner.CycleCompleted += collector.Add;
                runner.Finished += reason => finished.TrySetResult(reason);
            }));
            Console.WriteLine($"시나리오 시작: {scenario.Name}");

            using (cancel.Token.Register(() => session.Engine.Post(() => session.CurrentRunner?.Abort("사용자 중단"))))
            {
                var stopped = await finished.Task;
                var hash = await session.Engine.InvokeAsync(session.Engine.GetTraceHash);
                var seconds = await session.Engine.InvokeAsync(() => new VirtualVision.Abstractions.SimDuration(session.Engine.Now.Nanoseconds).TotalSeconds);
                var result = await session.Engine.InvokeAsync(() => new ScenarioRunResult(scenario.Name, collector.Compute(), stopped, hash, seconds, collector.RetainedFailures, session.Engine.Pacing));
                Console.WriteLine(ReportWriter.Summarize(result));
                if (options.Report is { } report)
                {
                    ReportWriter.WriteJson(report + ".json", result);
                    ReportWriter.WriteHtml(report + ".html", result);
                    Console.WriteLine($"리포트: {report}.html");
                }

                return result.Statistics.FailureRate > 0 || stopped is not null ? 1 : 0;
            }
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
                Console.WriteLine($"형식     : {found.FormatName} ({found.OriginatingSystem})");
                Console.WriteLine($"선언 단위: {found.DeclaredUnitName}");
                Console.WriteLine($"메시     : {found.TriangleCount:N0}개 삼각형, 원시 범위 {found.Bounds.SizeX:0.###} x {found.Bounds.SizeY:0.###} x {found.Bounds.SizeZ:0.###}");
                Console.WriteLine($"적용     : 1단위 = {perUnit} mm, 위쪽 {up}");
                Console.WriteLine("실제 크기:");
                Console.WriteLine(LengthUnits.DescribeSize(size));
                if (CadLibrary.PlausibilityWarning(size) is { } warning)
                {
                    Console.WriteLine("경고: " + warning);
                }

                return 0;
            default:
                return Fail(Usage);
        }
    }

    private static async Task<int> SetupCadKernel(string userRoot)
    {
        var target = Path.Combine(userRoot, "cad-python");
        Console.WriteLine($"CAD 변환기를 설치합니다: {target}");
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
                return Fail($"설치에 실패했습니다. Python 3.10 이상이 설치되어 있는지 확인하세요. ({file})");
            }
        }

        Console.WriteLine("설치했습니다. 이제 STEP과 IGES를 불러올 수 있습니다.");
        return 0;
    }

    /// <summary>Vendor tooling. The private key must stay outside the repository and off customer machines.</summary>
    private static int LicenseCommand(Options options)
    {
        switch (options.Positional[0])
        {
            case "id":
                Console.WriteLine(MachineIdentity.Current());
                return 0;
            case "keygen" when options.Positional.Count == 3:
                if (File.Exists(options.Positional[1]))
                {
                    return Fail("개인키 파일이 이미 있습니다. 덮어쓰면 발급된 라이선스가 모두 무효가 되므로 중단합니다.");
                }

                var (privateKey, publicKey) = SignedLicenseService.GenerateKeyPair();
                File.WriteAllText(options.Positional[1], privateKey);
                File.WriteAllText(options.Positional[2], publicKey);
                Console.WriteLine("키를 생성했습니다. 공개키를 ProductLicenseKey.PublicKeyPem에 넣고, 개인키는 저장소 밖에 안전하게 보관하세요.");
                return 0;
            case "sign" when options.Positional.Count == 5:
                var payload = new LicensePayload
                {
                    Licensee = options.Positional[3],
                    Edition = options.Positional[4],
                    Features = options.Features,
                    MachineId = options.Machine,
                    ExpiresUtc = options.Expires is { } expires
                        ? DateTimeOffset.ParseExact(expires, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal)
                        : null,
                };
                File.WriteAllText(options.Positional[2], SignedLicenseService.Issue(payload, File.ReadAllText(options.Positional[1])));
                Console.WriteLine($"발급: {options.Positional[2]}");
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
        Console.WriteLine($"프로젝트: {projectPath}");
        Console.WriteLine($"시나리오: {scenarioPath}");
        return 0;
    }

    private sealed class Options
    {
        public List<string> Positional { get; } = [];

        public int? Cycles { get; private set; }

        public ulong? Seed { get; private set; }

        public string? Report { get; private set; }

        public string? Scenario { get; private set; }

        public string? Mode { get; private set; }

        public int? Port { get; private set; }

        public double? Rate { get; private set; }

        public string? Machine { get; private set; }

        public string? Unit { get; private set; }

        public string? Up { get; private set; }

        public string? Expires { get; private set; }

        public List<string> Features { get; } = [];

        public double? MaxFailureRate { get; private set; }

        public double? MaxHeapGrowthMb { get; private set; }

        public int? MaxHandleGrowth { get; private set; }

        public static Options Parse(string[] args)
        {
            var options = new Options();
            for (var i = 0; i < args.Length; i++)
            {
                string Value() => ++i < args.Length ? args[i] : throw new ArgumentException($"{args[i - 1]} 뒤에 값이 필요합니다.");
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
                    case "--machine":
                        options.Machine = Value();
                        break;
                    case "--expires":
                        options.Expires = Value();
                        break;
                    case "--feature":
                        options.Features.Add(Value());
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
                            throw new ArgumentException($"알 수 없는 옵션입니다: {args[i]}");
                        }

                        options.Positional.Add(args[i]);
                        break;
                }
            }

            return options;
        }
    }
}
