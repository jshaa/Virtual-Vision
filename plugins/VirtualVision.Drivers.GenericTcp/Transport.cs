using System.Net.Sockets;
using System.Text;

namespace VirtualVision.Drivers;

/// <summary>A connection that moves bytes. Separated from sockets so sessions can be tested without a network.</summary>
public interface IByteTransport : IDisposable
{
    /// <summary>Description of the remote side, for display.</summary>
    string RemoteDescription { get; }

    /// <summary>Reads available bytes.</summary>
    /// <param name="buffer">Destination.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>Bytes read. Zero means the remote side closed.</returns>
    ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken);

    /// <summary>Writes all the bytes.</summary>
    /// <param name="data">The bytes to send.</param>
    /// <param name="cancellationToken">Cancels the write.</param>
    /// <returns>A task that completes when the bytes are handed to the transport.</returns>
    ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);
}

/// <summary>A TCP implementation of <see cref="IByteTransport"/>.</summary>
public sealed class TcpByteTransport : IByteTransport
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;

    /// <summary>Wraps a connected client and takes ownership of it.</summary>
    /// <param name="client">The connected client.</param>
    public TcpByteTransport(TcpClient client)
    {
        _client = client;
        _client.NoDelay = true;
        _stream = client.GetStream();
        RemoteDescription = client.Client.RemoteEndPoint?.ToString() ?? "unknown";
    }

    /// <inheritdoc />
    public string RemoteDescription { get; }

    /// <inheritdoc />
    public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) => _stream.ReadAsync(buffer, cancellationToken);

    /// <inheritdoc />
    public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => _stream.WriteAsync(data, cancellationToken);

    /// <inheritdoc />
    public void Dispose() => _client.Dispose();
}

/// <summary>
/// Converts between a byte stream and application messages. Generic over the message type, unlike the old string-only
/// framer, so binary protocols can share the session and transport code.
/// </summary>
/// <typeparam name="TMessage">The application message type.</typeparam>
public interface IMessageFramer<TMessage>
{
    /// <summary>Buffers received bytes and returns any messages they complete.</summary>
    /// <param name="data">The received bytes.</param>
    /// <returns>The completed messages, in order.</returns>
    /// <exception cref="InvalidDataException">The stream broke the framing rules.</exception>
    IReadOnlyList<TMessage> Feed(ReadOnlySpan<byte> data);

    /// <summary>Encodes a message for sending.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The bytes to send.</returns>
    byte[] Encode(TMessage message);
}

/// <summary>Frames UTF-8 text lines. Accepts LF or CRLF on receive. Sends the terminator chosen by <see cref="AppendCrLf"/>.</summary>
public sealed class LineMessageFramer : IMessageFramer<string>
{
    private readonly int _maxLineBytes;
    private byte[] _buffer = new byte[1024];
    private int _count;

    /// <summary>Creates a framer.</summary>
    /// <param name="appendCrLf">Whether <see cref="Encode"/> appends CRLF.</param>
    /// <param name="maxLineBytes">Largest accepted line, so a misbehaving peer cannot consume unbounded memory.</param>
    public LineMessageFramer(bool appendCrLf = true, int maxLineBytes = 1024 * 1024)
    {
        AppendCrLf = appendCrLf;
        _maxLineBytes = maxLineBytes;
    }

    /// <summary>Whether <see cref="Encode"/> appends CRLF.</summary>
    public bool AppendCrLf { get; set; }

    /// <inheritdoc />
    public IReadOnlyList<string> Feed(ReadOnlySpan<byte> data)
    {
        if (_count + data.Length > _buffer.Length)
        {
            Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _count + data.Length));
        }

        data.CopyTo(_buffer.AsSpan(_count));
        _count += data.Length;

        var lines = new List<string>();
        var start = 0;
        for (int i = Array.IndexOf(_buffer, (byte)'\n', 0, _count); i >= 0; i = Array.IndexOf(_buffer, (byte)'\n', start, _count - start))
        {
            var end = i > start && _buffer[i - 1] == (byte)'\r' ? i - 1 : i;
            lines.Add(Encoding.UTF8.GetString(_buffer, start, end - start));
            start = i + 1;
        }

        if (start > 0)
        {
            Buffer.BlockCopy(_buffer, start, _buffer, 0, _count - start);
            _count -= start;
        }

        if (_count > _maxLineBytes)
        {
            _count = 0;
            throw new InvalidDataException($"A line exceeded the {_maxLineBytes} byte limit without a terminator.");
        }

        return lines;
    }

    /// <inheritdoc />
    public byte[] Encode(string message) => Encoding.UTF8.GetBytes(AppendCrLf ? message + "\r\n" : message);
}
