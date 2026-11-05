using System.Threading.Channels;
using VirtualVision.Abstractions;

namespace VirtualVision.Engine;

/// <summary>One external program taking part in lockstep execution.</summary>
public sealed class LockstepParticipant
{
    private readonly Channel<(long Tick, SimTime Time)> _ticks = Channel.CreateUnbounded<(long, SimTime)>();
    private readonly LockstepCoordinator _owner;
    private long _lastAcknowledged;

    internal LockstepParticipant(string name, LockstepCoordinator owner)
    {
        Name = name;
        _owner = owner;
    }

    /// <summary>Name of the participant, for diagnostics.</summary>
    public string Name { get; }

    /// <summary>Ticks to process. After handling one, send commands through the gateway and then call <see cref="Acknowledge"/>.</summary>
    public ChannelReader<(long Tick, SimTime Time)> Ticks => _ticks.Reader;

    /// <summary>Lets the simulation advance past a tick. Commands sent before this call take effect before time moves.</summary>
    /// <param name="tick">The tick being acknowledged.</param>
    public void Acknowledge(long tick)
    {
        Volatile.Write(ref _lastAcknowledged, tick);
        _owner.NotifyAcknowledged();
    }

    /// <summary>Leaves lockstep, so the simulation stops waiting for this participant.</summary>
    public void Leave() => _owner.Remove(this);

    internal long LastAcknowledged => Volatile.Read(ref _lastAcknowledged);

    internal void Send(long tick, SimTime time) => _ticks.Writer.TryWrite((tick, time));

    internal void Complete() => _ticks.Writer.TryComplete();
}

/// <summary>Holds simulation time until every joined participant has acknowledged the current quantum.</summary>
public sealed class LockstepCoordinator
{
    private readonly SimulationEngine _engine;
    private readonly object _gate = new();
    private readonly List<LockstepParticipant> _participants = [];
    private long _tick;

    internal LockstepCoordinator(SimulationEngine engine) => _engine = engine;

    /// <summary>How long to wait for one participant before removing it, so a dead client cannot hang the run.</summary>
    public TimeSpan ParticipantTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Number of joined participants.</summary>
    public int ParticipantCount
    {
        get
        {
            lock (_gate)
            {
                return _participants.Count;
            }
        }
    }

    /// <summary>Joins a program to the simulation clock. Time does not advance in lockstep mode until someone joins.</summary>
    /// <param name="name">Name of the program.</param>
    /// <returns>The participant handle.</returns>
    public LockstepParticipant Join(string name)
    {
        var participant = new LockstepParticipant(name, this);
        lock (_gate)
        {
            _participants.Add(participant);
        }

        return participant;
    }

    internal void NotifyAcknowledged()
    {
        lock (_gate)
        {
            Monitor.PulseAll(_gate);
        }
    }

    internal void Remove(LockstepParticipant participant)
    {
        lock (_gate)
        {
            _participants.Remove(participant);
            Monitor.PulseAll(_gate);
        }

        participant.Complete();
    }

    internal void ReleaseAll()
    {
        lock (_gate)
        {
            Monitor.PulseAll(_gate);
        }
    }

    internal void Tick(SimTime now, Func<bool> stopRequested)
    {
        LockstepParticipant[] snapshot;
        long tick;
        lock (_gate)
        {
            tick = ++_tick;
            snapshot = [.. _participants];
        }

        foreach (var participant in snapshot)
        {
            participant.Send(tick, now);
        }

        foreach (var participant in snapshot)
        {
            if (!WaitForAcknowledge(participant, tick, stopRequested))
            {
                _engine.Publish(SimulationEngine.EngineSource, "lockstep.timeout", participant.Name, SimEventSeverity.Warning);
                Remove(participant);
            }
        }
    }

    private bool WaitForAcknowledge(LockstepParticipant participant, long tick, Func<bool> stopRequested)
    {
        // Timing out only affects a dead client; it never decides anything in a healthy deterministic run.
        var remaining = (long)ParticipantTimeout.TotalMilliseconds;
        const int SliceMs = 20;
        lock (_gate)
        {
            while (participant.LastAcknowledged < tick && _participants.Contains(participant))
            {
                if (stopRequested())
                {
                    return true;
                }

                if (remaining <= 0)
                {
                    return false;
                }

                Monitor.Wait(_gate, SliceMs);
                remaining -= SliceMs;
            }
        }

        return true;
    }
}
