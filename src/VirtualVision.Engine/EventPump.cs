using System.Threading.Channels;
using VirtualVision.Abstractions;

namespace VirtualVision.Engine;

/// <summary>
/// Hands trace events to a slow consumer such as the UI without ever blocking the engine thread. When the consumer falls
/// behind, the oldest events are dropped and counted, so timing measurements stay unaffected by display speed.
/// </summary>
public sealed class EventPump : IDisposable
{
    private readonly SimulationEngine _engine;
    private readonly Channel<SimEvent> _channel;
    private readonly Func<SimEvent, bool> _filter;
    private long _published;
    private long _read;

    /// <summary>Subscribes to an engine.</summary>
    /// <param name="engine">The engine to observe.</param>
    /// <param name="capacity">Events held before the oldest are dropped.</param>
    /// <param name="filter">Selects events of interest. Runs on the engine thread, so it must be fast.</param>
    public EventPump(SimulationEngine engine, int capacity = 20_000, Func<SimEvent, bool>? filter = null)
    {
        _engine = engine;
        _filter = filter ?? (static _ => true);
        _channel = Channel.CreateBounded<SimEvent>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = true,
        });
        _engine.EventPublished += OnEvent;
    }

    /// <summary>Events dropped because the consumer fell behind.</summary>
    public long Dropped => Math.Max(0, Interlocked.Read(ref _published) - Interlocked.Read(ref _read) - _channel.Reader.Count);

    /// <summary>Takes up to <paramref name="max"/> waiting events without blocking.</summary>
    /// <param name="max">Largest batch to return.</param>
    /// <returns>The events, oldest first.</returns>
    public IReadOnlyList<SimEvent> ReadBatch(int max = 2000)
    {
        var batch = new List<SimEvent>(Math.Min(max, 256));
        while (batch.Count < max && _channel.Reader.TryRead(out var e))
        {
            batch.Add(e);
        }

        Interlocked.Add(ref _read, batch.Count);
        return batch;
    }

    /// <inheritdoc />
    public void Dispose() => _engine.EventPublished -= OnEvent;

    private void OnEvent(SimEvent e)
    {
        if (_filter(e))
        {
            Interlocked.Increment(ref _published);
            _channel.Writer.TryWrite(e);
        }
    }
}
