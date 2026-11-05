using System.Globalization;
using VirtualVision.Abstractions;

namespace VirtualVision.Engine;

/// <summary>SplitMix64 generator. Written out here because its output must never change between .NET versions.</summary>
public sealed class DeterministicRandom : IDeterministicRandom
{
    private ulong _state;

    /// <summary>Creates a generator.</summary>
    /// <param name="seed">The seed.</param>
    public DeterministicRandom(ulong seed) => _state = seed;

    /// <summary>Combines a master seed with a name, giving each device its own independent sequence.</summary>
    /// <param name="masterSeed">The run's seed.</param>
    /// <param name="name">The device id.</param>
    /// <returns>The derived seed.</returns>
    public static ulong DeriveSeed(ulong masterSeed, string name)
    {
        // FNV-1a: string.GetHashCode is randomized per process, so it cannot be used here.
        var hash = 14695981039346656037UL;
        foreach (var c in name)
        {
            hash = (hash ^ c) * 1099511628211UL;
        }

        return masterSeed ^ hash;
    }

    /// <inheritdoc />
    public ulong NextUInt64()
    {
        var z = _state += 0x9E3779B97F4A7C15UL;
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <inheritdoc />
    public double NextDouble() => (NextUInt64() >> 11) * (1.0 / (1UL << 53));
}

/// <summary>Default fault plan. Keeps armed faults in insertion order so the random draws stay repeatable.</summary>
public sealed class FaultPlan : IFaultPlan
{
    private readonly List<ArmedFault> _armed = [];
    private readonly IDeterministicRandom _random;
    private readonly IEventPublisher _events;

    /// <summary>Creates a plan.</summary>
    /// <param name="random">The device's random source.</param>
    /// <param name="events">Where fired faults are reported.</param>
    public FaultPlan(IDeterministicRandom random, IEventPublisher events)
    {
        _random = random;
        _events = events;
    }

    /// <inheritdoc />
    public IReadOnlyCollection<FaultSpec> Armed => _armed.ConvertAll(a => a.Spec);

    /// <inheritdoc />
    public void Arm(FaultSpec fault)
    {
        ArgumentNullException.ThrowIfNull(fault);
        _armed.RemoveAll(a => a.Spec.Kind == fault.Kind);
        _armed.Add(new ArmedFault(fault, fault.Count));
        _events.Publish("fault.armed", fault.Kind, SimEventSeverity.Warning);
    }

    /// <inheritdoc />
    public void Clear(string? kind = null)
    {
        _armed.RemoveAll(a => kind is null || a.Spec.Kind == kind);
    }

    /// <inheritdoc />
    public bool TryFire(string kind, out FaultSpec? fault)
    {
        fault = null;
        var armed = _armed.Find(a => a.Spec.Kind == kind);
        if (armed is null)
        {
            return false;
        }

        // Always draw when a fault is armed, so a change of probability does not shift unrelated decisions.
        var roll = _random.NextDouble();
        if (roll >= armed.Spec.Probability)
        {
            return false;
        }

        if (armed.Remaining is { } left)
        {
            armed.Remaining = left - 1;
            if (armed.Remaining <= 0)
            {
                _armed.Remove(armed);
            }
        }

        fault = armed.Spec;
        _events.Publish("fault.fired", kind + " " + roll.ToString("0.000", CultureInfo.InvariantCulture), SimEventSeverity.Warning);
        return true;
    }

    private sealed class ArmedFault(FaultSpec spec, int? remaining)
    {
        public FaultSpec Spec { get; } = spec;

        public int? Remaining { get; set; } = remaining;
    }
}
