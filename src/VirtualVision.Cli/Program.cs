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
          vv plugins trust <플러그인 폴더>
          vv import <config.json> <출력폴더>
          vv cad setup
          vv cad inspect <파일> [--unit mm|cm|inch|ft|m] [--up plusZ|plusY|plusX|minusZ|minusY|minusX]
          vv mx install [--all-users] [--endpoint 127.0.0.1:5000] [--station 번호=host:port]...
          vv mx uninstall [--all-users]
          vv mx status [--all-users]
          vv version
          vv diag [출력.zip] [--project 프로젝트.vvproj]
          vv license id
          vv license status
          vv license install <라이선스.vvlic>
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
                return CheckTestPeriod() ?? Run(options);
            case "soak" when options.Positional.Count == 2:
                return CheckTestPeriod() ?? Soak(options);
            case "serve" when options.Positional.Count == 1:
                return CheckTestPeriod() ?? Serve(options).GetAwaiter().GetResult();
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
            case "cad" when options.Positional.Count >= 1:
                return CadCommand(options).GetAwaiter().GetResult();
            case "license" when options.Positional.Count >= 1:
                return LicenseCommand(options);
            case "mx" when options.Positional.Count == 1 && OperatingSystem.IsWindows():
                return MxCommand(options);
            default:
                return Fail(Usage);
        }
    }

    private static int PrintVersion()
    {
        var product = VirtualVision.Infrastructure.Hosting.ProductInfo.Current;
        Console.WriteLine($"VirtualVision {product.DisplayVersion}");
        Console.WriteLine($"채널: {product.Channel}");
        if (product.BuildDate is { } built)
        {
            Console.WriteLine($"빌드: {built:yyyy-MM-dd}");
        }

        if (product.TestExpires is { } expires)
        {
            Console.WriteLine($"사용 기한: {expires:yyyy-MM-dd}");
        }

        return 0;
    }

    /// <summary>Refuses to run simulations once a test build has ended, and warns as the end approaches.</summary>
    private static int? CheckTestPeriod()
    {
        var status = TestBuildPolicy.Evaluate(VirtualVision.Infrastructure.Hosting.ProductInfo.Current, DateTimeOffset.UtcNow);
        if (status.Message.Length > 0)
        {
            Console.Error.WriteLine((status.CanRun ? "경고: " : "오류: ") + status.Message);
        }

        return status.CanRun ? null : 2;
    }

    private static int Diagnostics(Options options)
    {
        var paths = VirtualVision.Infrastructure.Hosting.AppPaths.Default();
        var output = options.Positional.Count == 1
            ? options.Positional[0]
            : Path.Combine(Environment.CurrentDirectory, VirtualVision.Infrastructure.Hosting.DiagnosticsBundle.DefaultFileName(DateTime.Now));
        var license = new SignedLicenseService(paths.LicenseFile, ProductLicenseKey.PublicKeyPem, MachineIdentity.Current(), DateTimeOffset.UtcNow);
        var plugins = new PluginLoader(SignedLicenseService.PluginPolicy(license)).LoadAll(Path.Combine(AppContext.BaseDirectory, "plugins"));
        var context = new VirtualVision.Infrastructure.Hosting.DiagnosticsContext(
            license.Current.Message,
            MachineIdentity.Current(),
            plugins.Plugins.Select(p => $"{p.Manifest.Id} {p.Manifest.Version}").ToList(),
            plugins.Failures.Select(f => $"{f.Directory}: {f.Reason}").ToList());
        VirtualVision.Infrastructure.Hosting.DiagnosticsBundle.Create(
            output, paths, VirtualVision.Infrastructure.Hosting.ProductInfo.Current, context, options.Project, DateTime.Now);
        Console.WriteLine(VirtualVision.Infrastructure.Hosting.DiagnosticsBundle.ContentNotice);
        Console.WriteLine($"진단 정보: {Path.GetFullPath(output)}");
        return 0;
    }

    private static PluginLoadResult LoadPlugins()
    {
        var paths = VirtualVision.Infrastructure.Hosting.AppPaths.Default();
        var license = new SignedLicenseService(paths.LicenseFile, ProductLicenseKey.PublicKeyPem, MachineIdentity.Current(), DateTimeOffset.UtcNow);
        var loader = new PluginLoader(SignedLicenseService.PluginPolicy(license));
        var bundled = loader.LoadAll(Path.Combine(AppContext.BaseDirectory, "plugins"));
        var machineWide = loader.LoadAll(paths.MachinePluginDirectory, new PluginAllowList(paths.PluginAllowListFile));
        var result = new PluginLoadResult([.. bundled.Plugins, .. machineWide.Plugins], [.. bundled.Failures, .. machineWide.Failures]);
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

    /// <summary>Approves a plugin in the machine-wide folder, exactly as its files are now.</summary>
    private static int TrustPlugin(string directory)
    {
        var manifestFile = Path.Combine(directory, "plugin.json");
        if (!File.Exists(manifestFile))
        {
            return Fail($"플러그인 폴더가 아닙니다 (plugin.json 없음): {directory}");
        }

        var manifest = System.Text.Json.JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(manifestFile), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        if (manifest is null || string.IsNullOrWhiteSpace(manifest.Id))
        {
            return Fail("plugin.json에 id가 없습니다.");
        }

        var paths = VirtualVision.Infrastructure.Hosting.AppPaths.Default();
        try
        {
            var approved = new PluginAllowList(paths.PluginAllowListFile).Allow(directory, manifest.Id, DateTime.UtcNow);
            Console.WriteLine($"허용했습니다: {approved.Id} (지문 {approved.Digest[..16]}...)");
            Console.WriteLine("폴더의 파일이 하나라도 바뀌면 다시 허용해야 합니다.");
            return 0;
        }
        catch (UnauthorizedAccessException)
        {
            return Fail($"허용 목록에 쓸 권한이 없습니다: {paths.PluginAllowListFile}\n관리자 권한 명령창에서 다시 실행하세요.");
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

    /// <summary>
    /// Connects programs that use MX Component to the virtual PLC without changing them. Per user by default, which needs no
    /// administrator rights; programs running as administrator only see an install made with --all-users.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static int MxCommand(Options options)
    {
        var target = options.AllUsers
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "VirtualVision", "mxshim")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VirtualVision", "mxshim");
        var installer = new VirtualVision.Infrastructure.Mx.MxShimInstaller(new VirtualVision.Infrastructure.Mx.WindowsClassRegistry(options.AllUsers));
        switch (options.Positional[0])
        {
            case "install":
                var source = FindShim();
                if (source is null)
                {
                    return Fail("MX 대체 DLL을 찾을 수 없습니다. 개발 환경이면 tools/mxshim/build.ps1로 먼저 빌드하세요.");
                }

                foreach (var arch in new[] { "x86", "x64" })
                {
                    Directory.CreateDirectory(Path.Combine(target, arch));
                    var dll = Path.Combine(target, arch, VirtualVision.Infrastructure.Mx.MxShimInstaller.DllName);
                    try
                    {
                        File.Copy(Path.Combine(source, arch, VirtualVision.Infrastructure.Mx.MxShimInstaller.DllName), dll, overwrite: true);
                    }
                    catch (IOException) when (File.Exists(dll))
                    {
                        return Fail($"{dll}을(를) 사용 중인 프로그램이 있어 바꿀 수 없습니다. MX Component를 쓰는 프로그램을 종료한 뒤 다시 실행하세요.");
                    }
                }

                var settings = Path.Combine(target, "mxshim.ini");
                if (!File.Exists(settings) || options.Endpoint is not null || options.Stations.Count > 0)
                {
                    VirtualVision.Infrastructure.Mx.MxShimInstaller.WriteSettings(settings, options.Endpoint ?? "127.0.0.1:5000", options.Stations);
                }

                var problems = installer.Install(Path.Combine(target, "x86", VirtualVision.Infrastructure.Mx.MxShimInstaller.DllName), Path.Combine(target, "x64", VirtualVision.Infrastructure.Mx.MxShimInstaller.DllName));
                if (problems.Count > 0)
                {
                    return Fail(string.Join(Environment.NewLine, problems));
                }

                Console.WriteLine("MX Component 호출을 VirtualVision 가상 PLC로 연결했습니다.");
                Console.WriteLine($"연결 설정: {settings}");
                Console.WriteLine("되돌리려면: vv mx uninstall" + (options.AllUsers ? " --all-users" : string.Empty));
                if (!options.AllUsers)
                {
                    Console.WriteLine("주의: 관리자 권한으로 실행되는 프로그램에는 적용되지 않습니다. 그 경우 관리자 권한으로 --all-users를 붙여 설치하세요.");
                }

                return 0;
            case "uninstall":
                installer.Uninstall();
                Console.WriteLine("연결을 해제했습니다. MX Component 호출은 다시 실제 제품으로 갑니다.");

                // The DLL copies go too. mxshim.ini stays, so a later install keeps the routes.
                foreach (var arch in new[] { "x86", "x64" })
                {
                    try
                    {
                        Directory.Delete(Path.Combine(target, arch), recursive: true);
                    }
                    catch (DirectoryNotFoundException)
                    {
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        Console.WriteLine($"{Path.Combine(target, arch)}은(는) 사용 중이라 남겨 두었습니다. 등록은 해제되었으므로 새로 시작하는 프로그램은 사용하지 않습니다.");
                    }
                }

                return 0;
            case "status":
                foreach (var status in installer.Status())
                {
                    var state = status.Redirected ? "가상 PLC로 연결됨" : status.OtherRedirect is { } other ? $"다른 클래스로 연결됨 {other:B}" : "연결 안 됨";
                    Console.WriteLine($"{status.Class.Name,-14} 제품 {(status.ProductInstalled ? "설치됨" : "없음  ")}  {state}  {status.ShimPath}");
                }

                Console.WriteLine($"연결 설정: {Path.Combine(target, "mxshim.ini")}");
                Console.WriteLine($"호출 기록: {Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VirtualVision", "logs")}\\mxshim-*.log");
                return 0;
            default:
                return Fail(Usage);
        }
    }

    /// <summary>The built DLLs: next to vv.exe in a release, or in artifacts/mxshim in a source tree.</summary>
    private static string? FindShim()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            foreach (var candidate in new[] { Path.Combine(dir.FullName, "mxshim"), Path.Combine(dir.FullName, "artifacts", "mxshim") })
            {
                if (File.Exists(Path.Combine(candidate, "x86", VirtualVision.Infrastructure.Mx.MxShimInstaller.DllName))
                    && File.Exists(Path.Combine(candidate, "x64", VirtualVision.Infrastructure.Mx.MxShimInstaller.DllName)))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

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
                var license = new SignedLicenseService(paths.LicenseFile, ProductLicenseKey.PublicKeyPem, MachineIdentity.Current(), DateTimeOffset.UtcNow).Current;
                Console.WriteLine($"상태    : {license.DisplayText}");
                Console.WriteLine($"내용    : {license.Message}");
                if (license.Payload is { } granted)
                {
                    Console.WriteLine($"기능    : {string.Join(", ", granted.Features)}");
                    Console.WriteLine($"만료    : {(granted.ExpiresUtc is { } until ? until.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "없음")}");
                }

                Console.WriteLine($"PC ID   : {MachineIdentity.Current()}");
                Console.WriteLine($"파일    : {paths.LicenseFile}");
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

        public string? Unit { get; private set; }

        public string? Up { get; private set; }

        public bool AllUsers { get; private set; }

        public string? Endpoint { get; private set; }

        public string? Project { get; private set; }

        public Dictionary<int, string> Stations { get; } = [];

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
                            throw new ArgumentException("--station은 번호=host:port 형식입니다. 예: --station 1=127.0.0.1:5000");
                        }

                        options.Stations[number] = station[1];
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
