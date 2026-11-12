using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using System.Text;
using VirtualVision.Application.Scenarios;
using VirtualVision.Infrastructure.Programs;

namespace VirtualVision.Application.Running;

/// <summary>A process whose evidence is collected.</summary>
/// <param name="Name">The scenario's name for it, or its process name.</param>
/// <param name="ProcessId">Its process id.</param>
public sealed record EvidenceTarget(string Name, int ProcessId);

/// <summary>
/// Records the programs under test while a scenario runs: after every cycle, their threads, handles and memory
/// (resources.csv); after a failed cycle, their managed stacks taken twice a second apart and a picture of each of their
/// windows, in a folder named after the cycle. The work runs off the engine thread so devices keep answering.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class EvidenceCollector
{
    private readonly string _folder;
    private readonly Func<IReadOnlyList<EvidenceTarget>> _targets;
    private readonly IProgramHost? _programs;
    private readonly int _maxFailures;
    private readonly object _gate = new();
    private readonly List<Task> _pending = [];
    private int _captured;

    /// <summary>Creates a collector.</summary>
    /// <param name="folder">Where evidence goes.</param>
    /// <param name="targets">The processes to watch, read again at every cycle.</param>
    /// <param name="programs">The program host, for the windows of programs it started.</param>
    /// <param name="maxFailures">Failed cycles to capture in full; later failures get resources only.</param>
    public EvidenceCollector(string folder, Func<IReadOnlyList<EvidenceTarget>> targets, IProgramHost? programs = null, int maxFailures = 3)
    {
        _folder = folder;
        _targets = targets;
        _programs = programs;
        _maxFailures = maxFailures;
        Directory.CreateDirectory(folder);
        File.WriteAllText(ResourcesFile, "cycle,status,program,pid,threads,handles,workingSetMb,privateMb\n");
    }

    /// <summary>The resource table.</summary>
    public string ResourcesFile => Path.Combine(_folder, "resources.csv");

    /// <summary>Folders written for failed cycles.</summary>
    public IReadOnlyList<string> FailureFolders
    {
        get
        {
            lock (_gate)
            {
                return [.. _failureFolders];
            }
        }
    }

    private readonly List<string> _failureFolders = [];

    /// <summary>
    /// The processes to watch: those the program host started, and others by process name or id (for programs started by
    /// hand or by another tool).
    /// </summary>
    /// <param name="programs">The program host, if any.</param>
    /// <param name="watch">Process names (with or without .exe) or ids.</param>
    /// <returns>A function listing the current targets.</returns>
    public static Func<IReadOnlyList<EvidenceTarget>> Targets(IProgramHost? programs, IReadOnlyList<string> watch) => () =>
    {
        var targets = new List<EvidenceTarget>();
        if (programs is not null)
        {
            targets.AddRange(programs.Running.Select(p => new EvidenceTarget(p.Name, p.ProcessId)));
        }

        foreach (var entry in watch)
        {
            if (int.TryParse(entry, NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                targets.Add(new EvidenceTarget(entry, id));
                continue;
            }

            var name = entry.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? entry[..^4] : entry;
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    targets.Add(new EvidenceTarget(name, process.Id));
                }
            }
        }

        return targets.DistinctBy(t => t.ProcessId).ToList();
    };

    /// <summary>Starts recording a runner's cycles. Call on the engine thread, before the runner starts.</summary>
    /// <param name="runner">The runner.</param>
    public void Attach(ScenarioRunner runner)
    {
        ArgumentNullException.ThrowIfNull(runner);
        runner.CycleCompleted += OnCycle;
    }

    /// <summary>Waits for evidence still being written, so it is complete before the programs are closed.</summary>
    /// <returns>A task that completes when all work is done.</returns>
    public Task WhenIdleAsync()
    {
        lock (_gate)
        {
            return Task.WhenAll(_pending);
        }
    }

    private void OnCycle(CycleResult cycle)
    {
        var failed = cycle.Status != CycleStatus.Ok;
        var capture = false;
        if (failed)
        {
            lock (_gate)
            {
                capture = _captured < _maxFailures;
                if (capture)
                {
                    _captured++;
                }
            }
        }

        // Pictures are taken here, at the moment of failure: the next cycle starts at once and may change the screen
        // within milliseconds. A window that does not answer is skipped rather than waited for.
        string? folder = null;
        IReadOnlyList<EvidenceTarget>? targets = null;
        if (capture)
        {
            targets = _targets();
            folder = Path.Combine(_folder, $"failure-cycle-{cycle.Index:D4}");
            Directory.CreateDirectory(folder);
            foreach (var target in targets)
            {
                ProcessEvidence.SaveScreenshots(WindowsOf(target), folder, "screen-" + Safe(target.Name), skipHung: true);
            }
        }

        var task = Task.Run(() => Collect(cycle, targets ?? _targets(), folder));
        lock (_gate)
        {
            _pending.RemoveAll(t => t.IsCompleted);
            _pending.Add(task);
        }
    }

    private IReadOnlyList<IntPtr> WindowsOf(EvidenceTarget target) =>
        _programs is Win32ProgramHost host && host.Running.Any(p => p.ProcessId == target.ProcessId)
            ? host.Windows(target.Name)
            : ProcessEvidence.WindowsOf(target.ProcessId);

    private void Collect(CycleResult cycle, IReadOnlyList<EvidenceTarget> targets, string? folder)
    {
        var lines = new StringBuilder();
        foreach (var target in targets)
        {
            if (ProcessEvidence.Sample(target.ProcessId) is { } sample)
            {
                lines.Append(CultureInfo.InvariantCulture, $"{cycle.Index},{cycle.Status},{target.Name},{target.ProcessId},{sample.Threads},{sample.Handles},{sample.WorkingSetMb:0.0},{sample.PrivateMb:0.0}\n");
            }
        }

        lock (_gate)
        {
            File.AppendAllText(ResourcesFile, lines.ToString());
        }

        if (folder is null)
        {
            return;
        }

        File.WriteAllText(Path.Combine(folder, "failure.txt"),
            $"cycle {cycle.Index}\nstatus {cycle.Status}\nstep {cycle.FailedStep}\nfailure {cycle.Failure}\nprograms {string.Join(", ", targets.Select(t => $"{t.Name} ({t.ProcessId})"))}\n");

        // Twice, a second apart: a thread on the same line both times is stuck there, not passing through.
        for (var round = 1; round <= 2; round++)
        {
            var stacks = new StringBuilder();
            foreach (var target in targets)
            {
                stacks.AppendLine($"=== {target.Name}");
                stacks.AppendLine(ProcessEvidence.ManagedStacks(target.ProcessId));
            }

            File.WriteAllText(Path.Combine(folder, $"stacks-{round}.txt"), stacks.ToString());
            if (round == 1)
            {
#pragma warning disable RS0030 // Wall-clock by nature: the second look is a real second later in a real process, off the engine thread.
                Thread.Sleep(1000);
#pragma warning restore RS0030
            }
        }

        lock (_gate)
        {
            _failureFolders.Add(folder);
        }
    }

    private static string Safe(string name) => string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}
