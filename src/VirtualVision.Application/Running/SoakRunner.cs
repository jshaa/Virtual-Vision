// Wall-clock and process metrics describe the run. They never feed the simulation, so they cannot change a trace.
#pragma warning disable RS0030

using VirtualVision.Abstractions;
using VirtualVision.Application.Scenarios;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Application.Running;

/// <summary>Pass criteria of a soak run.</summary>
public sealed class SoakOptions
{
    /// <summary>Cycles to run.</summary>
    public int Cycles { get; set; } = 10_000;

    /// <summary>Largest acceptable share of failed cycles.</summary>
    public double MaxFailureRate { get; set; }

    /// <summary>Largest acceptable growth of the managed heap after warm-up, in megabytes.</summary>
    public double MaxHeapGrowthMb { get; set; } = 50;

    /// <summary>Largest acceptable growth of OS handles after warm-up.</summary>
    public int MaxHandleGrowth { get; set; } = 200;

    /// <summary>Share of the run ignored before taking the baseline, while caches fill up.</summary>
    public double WarmUpFraction { get; set; } = 0.2;

    /// <summary>Cycles between resource samples. Zero picks about 50 samples per run.</summary>
    public int SampleEveryCycles { get; set; }

    /// <summary>Trace events kept before each failure, for diagnosis.</summary>
    public int TraceTailLength { get; set; } = 100;
}

/// <summary>One resource reading.</summary>
/// <param name="Cycle">Cycles completed at the time.</param>
/// <param name="HeapMb">Managed heap after a full collection.</param>
/// <param name="WorkingSetMb">Process working set.</param>
/// <param name="Handles">OS handles.</param>
/// <param name="Threads">OS threads.</param>
public readonly record struct ResourceSample(int Cycle, double HeapMb, double WorkingSetMb, int Handles, int Threads);

/// <summary>A failed cycle with the trace leading up to it.</summary>
/// <param name="Cycle">The cycle's result.</param>
/// <param name="TraceTail">The last trace events before the failure.</param>
public sealed record SoakFailure(CycleResult Cycle, IReadOnlyList<string> TraceTail);

/// <summary>The outcome of a soak run.</summary>
/// <param name="Passed">True when every criterion held.</param>
/// <param name="Violations">The criteria that did not hold.</param>
/// <param name="Run">The run's result.</param>
/// <param name="Samples">Resource readings over the run.</param>
/// <param name="Failures">The first failed cycles with their traces.</param>
/// <param name="WallSeconds">Real time the run took.</param>
public sealed record SoakReport(bool Passed, IReadOnlyList<string> Violations, ScenarioRunResult Run, IReadOnlyList<ResourceSample> Samples, IReadOnlyList<SoakFailure> Failures, double WallSeconds);

/// <summary>
/// Runs a scenario for many cycles and decides pass or fail from failure rate and resource growth, so slow leaks are
/// caught. Sampling the process happens outside the deterministic trace, so it cannot change the trace hash.
/// </summary>
public static class SoakRunner
{
    private const int MaxDetailedFailures = 20;

    /// <summary>Runs the soak on the calling thread in simulation time.</summary>
    /// <param name="session">The session to run in.</param>
    /// <param name="scenario">The scenario.</param>
    /// <param name="options">The pass criteria.</param>
    /// <param name="onProgress">Called after each sample with the cycles completed.</param>
    /// <returns>The report.</returns>
    public static SoakReport Run(SimulationSession session, ScenarioDefinition scenario, SoakOptions options, Action<int>? onProgress = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(options);
        var wall = System.Diagnostics.Stopwatch.StartNew();

        var sampleEvery = options.SampleEveryCycles > 0 ? options.SampleEveryCycles : Math.Max(1, options.Cycles / 50);
        var samples = new List<ResourceSample> { TakeSample(0) };
        var detailed = new List<SoakFailure>();
        var tail = new Queue<string>(options.TraceTailLength);

        void Record(SimEvent e)
        {
            if (tail.Count >= options.TraceTailLength)
            {
                tail.Dequeue();
            }

            tail.Enqueue($"{e.Time} [{e.Source}] {e.Kind} {e.Detail}");
        }

        session.Engine.EventPublished += Record;
        ScenarioRunResult result;
        try
        {
            result = session.RunToCompletion(scenario, options.Cycles, cycle =>
            {
                if (cycle.Status != CycleStatus.Ok && detailed.Count < MaxDetailedFailures)
                {
                    detailed.Add(new SoakFailure(cycle, [.. tail]));
                }

                if (cycle.Index % sampleEvery == 0)
                {
                    samples.Add(TakeSample(cycle.Index));
                    onProgress?.Invoke(cycle.Index);
                }
            });
        }
        finally
        {
            session.Engine.EventPublished -= Record;
        }

        samples.Add(TakeSample(result.Statistics.TotalCycles));
        var violations = Evaluate(options, result, samples);
        return new SoakReport(violations.Count == 0, violations, result, samples, detailed, wall.Elapsed.TotalSeconds);
    }

    private static List<string> Evaluate(SoakOptions options, ScenarioRunResult result, List<ResourceSample> samples)
    {
        var violations = new List<string>();
        if (result.StoppedEarly is { } stopped)
        {
            violations.Add(Loc.T("런이 조기 종료됨: ") + stopped);
        }

        if (result.Statistics.TotalCycles < options.Cycles)
        {
            violations.Add(Loc.F("사이클 {0}회 중 {1}회만 수행됨", options.Cycles, result.Statistics.TotalCycles));
        }

        if (result.Statistics.FailureRate > options.MaxFailureRate)
        {
            violations.Add(Loc.F("실패율 {0:P2}가 허용치 {1:P2}를 초과함", result.Statistics.FailureRate, options.MaxFailureRate));
        }

        var warmUpCycle = (int)(options.Cycles * options.WarmUpFraction);
        var baseline = samples.Find(s => s.Cycle >= warmUpCycle);
        var last = samples[^1];
        var heapGrowth = last.HeapMb - baseline.HeapMb;
        if (heapGrowth > options.MaxHeapGrowthMb)
        {
            violations.Add(Loc.F("관리 힙 증가 {0:0.0}MB가 허용치 {1:0.0}MB를 초과함", heapGrowth, options.MaxHeapGrowthMb));
        }

        var handleGrowth = last.Handles - baseline.Handles;
        if (handleGrowth > options.MaxHandleGrowth)
        {
            violations.Add(Loc.F("핸들 증가 {0}개가 허용치 {1}개를 초과함", handleGrowth, options.MaxHandleGrowth));
        }

        return violations;
    }

    private static ResourceSample TakeSample(int cycle)
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        var heap = GC.GetTotalMemory(forceFullCollection: true) / (1024.0 * 1024.0);
        return new ResourceSample(cycle, heap, process.WorkingSet64 / (1024.0 * 1024.0), process.HandleCount, process.Threads.Count);
    }
}
