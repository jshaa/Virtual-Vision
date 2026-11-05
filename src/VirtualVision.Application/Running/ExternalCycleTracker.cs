using System.Globalization;
using VirtualVision.Abstractions;
using VirtualVision.Application.Scenarios;
using VirtualVision.Engine;

namespace VirtualVision.Application.Running;

/// <summary>
/// Measures cycles reported by an external program instead of a scenario. Each named line is measured separately. All
/// members must be called on the engine thread.
/// </summary>
public sealed class ExternalCycleTracker
{
    private readonly SimulationEngine _engine;
    private readonly Dictionary<string, Line> _lines = new(StringComparer.Ordinal);

    /// <summary>Creates a tracker.</summary>
    /// <param name="engine">The engine providing simulation time.</param>
    public ExternalCycleTracker(SimulationEngine engine) => _engine = engine;

    /// <summary>Starts a cycle. A cycle already running on the line is discarded.</summary>
    /// <param name="line">The line name.</param>
    public void Begin(string line)
    {
        var entry = GetLine(line);
        entry.BeganAt = _engine.Now;
        _engine.Publish("report", "cycle.begin", line);
    }

    /// <summary>Ends a cycle.</summary>
    /// <param name="line">The line name.</param>
    /// <param name="ok">Whether the cycle succeeded.</param>
    /// <param name="detail">Why it failed, if it did.</param>
    /// <returns>The cycle time in milliseconds, or zero when no cycle was running.</returns>
    public double End(string line, bool ok, string detail)
    {
        var entry = GetLine(line);
        if (entry.BeganAt is not { } began)
        {
            return 0;
        }

        entry.BeganAt = null;
        entry.Index++;
        var duration = (_engine.Now - began).TotalMilliseconds;
        var status = ok ? CycleStatus.Ok : CycleStatus.Failed;
        entry.Collector.Add(new CycleResult(entry.Index, status, duration, began, null, ok ? null : detail, []));
        _engine.Publish("report", "cycle.end", $"{line} {status} {duration.ToString("0.###", CultureInfo.InvariantCulture)}ms {detail}".TrimEnd(), ok ? SimEventSeverity.Info : SimEventSeverity.Warning);
        return duration;
    }

    /// <summary>Computes the statistics of a line.</summary>
    /// <param name="line">The line name.</param>
    /// <returns>The statistics.</returns>
    public RunStatistics GetStatistics(string line) => GetLine(line).Collector.Compute();

    private Line GetLine(string name)
    {
        if (!_lines.TryGetValue(name, out var line))
        {
            line = new Line();
            _lines[name] = line;
        }

        return line;
    }

    private sealed class Line
    {
        public StatisticsCollector Collector { get; } = new();

        public SimTime? BeganAt { get; set; }

        public int Index { get; set; }
    }
}
