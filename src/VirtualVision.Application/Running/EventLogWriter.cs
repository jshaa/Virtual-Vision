using System.Globalization;
using System.Text;
using System.Text.Json;
using VirtualVision.Abstractions;
using VirtualVision.Engine;

namespace VirtualVision.Application.Running;

/// <summary>
/// Writes every simulation event to a file, one JSON object per line: simulation time in milliseconds, the wall-clock
/// time, sequence number, source device, kind, detail and severity. A test run then keeps the exact messages each device
/// sent and received, to set beside the program's own logs. Writing does not touch the trace, so the trace hash is the
/// same with or without the file.
/// </summary>
public sealed class EventLogWriter : IDisposable
{
    private readonly SimulationEngine _engine;
    private readonly StreamWriter _writer;
    private readonly object _gate = new();
    private bool _disposed;

    private EventLogWriter(SimulationEngine engine, string path)
    {
        _engine = engine;
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _writer = new StreamWriter(path, append: false, new UTF8Encoding(false)) { AutoFlush = true };
        _engine.EventPublished += Write;
    }

    /// <summary>Starts writing the engine's events to a new file, replacing any file at that path.</summary>
    /// <param name="engine">The engine whose events to write.</param>
    /// <param name="path">The file to write.</param>
    /// <returns>The writer. Dispose it to stop writing and close the file.</returns>
    public static EventLogWriter Open(SimulationEngine engine, string path)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentException.ThrowIfNullOrEmpty(path);
        return new EventLogWriter(engine, path);
    }

    /// <summary>Formats one event as a line of the file.</summary>
    /// <param name="e">The event.</param>
    /// <param name="wallClock">The wall-clock time it was written.</param>
    /// <returns>A JSON object without a line ending.</returns>
    public static string Format(SimEvent e, DateTimeOffset wallClock)
    {
        ArgumentNullException.ThrowIfNull(e);
        var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            json.WriteStartObject();
            json.WriteNumber("simMs", Math.Round(new SimDuration(e.Time.Nanoseconds).TotalMilliseconds, 3));
            json.WriteString("wall", wallClock.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz", CultureInfo.InvariantCulture));
            json.WriteNumber("seq", e.Sequence);
            json.WriteString("source", e.Source);
            json.WriteString("kind", e.Kind);
            json.WriteString("detail", e.Detail);
            json.WriteString("severity", e.Severity.ToString());
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _engine.EventPublished -= Write;
        lock (_gate)
        {
            _disposed = true;
            _writer.Dispose();
        }
    }

    private void Write(SimEvent e)
    {
#pragma warning disable RS0030 // The wall-clock time is written beside the event to match it with other programs' logs; it never reaches the trace.
        var line = Format(e, DateTimeOffset.Now);
#pragma warning restore RS0030
        lock (_gate)
        {
            if (!_disposed)
            {
                _writer.WriteLine(line);
            }
        }
    }
}
