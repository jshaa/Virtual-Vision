using System.Globalization;
using System.Text;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Running;
using VirtualVision.Application.Scenarios;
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
          vv plugins
          vv import <config.json> <출력폴더>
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
            case "plugins":
                return ListPlugins();
            case "import" when options.Positional.Count == 2:
                return Import(options);
            default:
                return Fail(Usage);
        }
    }

    private static PluginLoadResult LoadPlugins()
    {
        var result = new PluginLoader().LoadAll(Path.Combine(AppContext.BaseDirectory, "plugins"));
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
