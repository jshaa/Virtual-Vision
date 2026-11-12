using System.Globalization;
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

/// <summary>
/// A message on its way to a peer, with how its bytes are to be written. Splitting and merging imitate what TCP does to
/// writes on a real network, so a receiver that treats one read as one message can be tested.
/// </summary>
/// <param name="Text">The message.</param>
/// <param name="Split">Write the bytes in several pieces with a pause between them.</param>
/// <param name="PieceBytes">Size of each piece. Zero splits the message in half.</param>
/// <param name="SplitGapMs">Pause between pieces, long enough for the receiver to read each piece on its own.</param>
/// <param name="Merge">Hold the bytes and write them together with the next message in one write.</param>
/// <param name="MergeWaitMs">How long to wait for the next message before writing the held bytes alone.</param>
public sealed record OutboundMessage(string Text, bool Split = false, int PieceBytes = 0, int SplitGapMs = 50, bool Merge = false, int MergeWaitMs = 1000)
{
    /// <summary>Cuts encoded bytes into the pieces a split write sends.</summary>
    /// <param name="bytes">The encoded message.</param>
    /// <param name="pieceBytes">Size of each piece. Zero or less splits in half.</param>
    /// <returns>The pieces, in order. A single piece when the message is too short to split.</returns>
    public static IReadOnlyList<ReadOnlyMemory<byte>> Pieces(ReadOnlyMemory<byte> bytes, int pieceBytes)
    {
        var size = pieceBytes > 0 ? pieceBytes : Math.Max(1, (bytes.Length + 1) / 2);
        var pieces = new List<ReadOnlyMemory<byte>>();
        for (var offset = 0; offset < bytes.Length; offset += size)
        {
            pieces.Add(bytes.Slice(offset, Math.Min(size, bytes.Length - offset)));
        }

        return pieces;
    }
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

/// <summary>
/// Treats whatever one socket read returns as one message, and sends text with no terminator. This matches programs
/// that write bare words such as <c>READY</c> and handle each received buffer as one command. Two messages sent close
/// together can arrive in one read and then show as one message, exactly as the real program would see them.
/// </summary>
public sealed class ChunkMessageFramer : IMessageFramer<string>
{
    private readonly Encoding _encoding;

    /// <summary>Creates a framer.</summary>
    /// <param name="encoding">The text encoding of the wire. UTF-8 when null.</param>
    public ChunkMessageFramer(Encoding? encoding = null)
    {
        _encoding = encoding ?? Encoding.UTF8;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Feed(ReadOnlySpan<byte> data) => data.IsEmpty ? [] : [_encoding.GetString(data)];

    /// <inheritdoc />
    public byte[] Encode(string message) => _encoding.GetBytes(message);
}

/// <summary>One field of a fixed-size binary frame.</summary>
public sealed class StructField
{
    /// <summary>The name used in message text, such as messageIndex.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>int8, uint8, int16, uint16, int32, uint32, int64, float32, float64, text (fixed bytes, trailing zeros trimmed) or bytes (fixed bytes, as hex).</summary>
    public string Type { get; set; } = "int32";

    /// <summary>Byte length of a text or bytes field. Ignored for numbers.</summary>
    public int Length { get; set; }

    /// <summary>
    /// The value when a sent message leaves the field out (0 or empty when not stated). A received number is left out of
    /// the text only when it equals a stated default, so fields such as a message number always show.
    /// </summary>
    public string? Default { get; set; }
}

/// <summary>
/// Frames a binary protocol of fixed-size records, such as a C struct sent as is (<c>[StructLayout(Sequential)]</c>), and
/// shows each record as text: <c>name=value;name=value</c> in field order, leaving out empty text and numbers at a stated
/// default. Messages to send are written the same way; fields left out take their default. This keeps scenarios, traces and reports in
/// text while the wire carries the exact bytes the real equipment exchanges.
/// </summary>
public sealed class StructMessageFramer : IMessageFramer<string>
{
    private readonly IReadOnlyList<StructField> _fields;
    private readonly bool _bigEndian;
    private readonly Encoding _text;
    private readonly byte[] _buffer;
    private int _count;

    /// <summary>Creates the framer.</summary>
    /// <param name="fields">The record's fields in wire order.</param>
    /// <param name="bigEndian">True for big-endian numbers. Windows programs sending structs as is use little-endian.</param>
    /// <param name="textEncoding">How text fields are encoded. Defaults to UTF-8.</param>
    /// <exception cref="ArgumentException">A field is invalid.</exception>
    public StructMessageFramer(IReadOnlyList<StructField> fields, bool bigEndian = false, Encoding? textEncoding = null)
    {
        ArgumentNullException.ThrowIfNull(fields);
        if (fields.Count == 0)
        {
            throw new ArgumentException("A struct frame needs at least one field.", nameof(fields));
        }

        foreach (var field in fields)
        {
            if (string.IsNullOrWhiteSpace(field.Name) || fields.Count(f => f.Name == field.Name) > 1)
            {
                throw new ArgumentException($"Field names must be present and unique: '{field.Name}'.", nameof(fields));
            }

            _ = SizeOf(field);
        }

        _fields = fields;
        _bigEndian = bigEndian;
        _text = textEncoding ?? Encoding.UTF8;
        FrameLength = fields.Sum(SizeOf);
        _buffer = new byte[FrameLength];
    }

    /// <summary>Bytes in one record.</summary>
    public int FrameLength { get; }

    /// <inheritdoc />
    public IReadOnlyList<string> Feed(ReadOnlySpan<byte> data)
    {
        var messages = new List<string>();
        while (data.Length > 0)
        {
            var take = Math.Min(FrameLength - _count, data.Length);
            data[..take].CopyTo(_buffer.AsSpan(_count));
            _count += take;
            data = data[take..];
            if (_count == FrameLength)
            {
                messages.Add(Decode(_buffer));
                _count = 0;
            }
        }

        return messages;
    }

    /// <inheritdoc />
    /// <exception cref="FormatException">The text names an unknown field or holds a value that does not fit.</exception>
    public byte[] Encode(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in message.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=', StringComparison.Ordinal);
            var name = (equals < 0 ? part : part[..equals]).Trim();
            if (equals < 0 || !_fields.Any(f => f.Name == name))
            {
                throw new FormatException($"'{part.Trim()}' is not name=value for a field of this frame ({string.Join(", ", _fields.Select(f => f.Name))}).");
            }

            values[name] = part[(equals + 1)..].Trim();
        }

        var frame = new byte[FrameLength];
        var offset = 0;
        foreach (var field in _fields)
        {
            var size = SizeOf(field);
            var text = values.TryGetValue(field.Name, out var given) ? given : field.Default ?? string.Empty;
            Write(field, text, frame.AsSpan(offset, size));
            offset += size;
        }

        return frame;
    }

    private static int SizeOf(StructField field) => field.Type switch
    {
        "int8" or "uint8" => 1,
        "int16" or "uint16" => 2,
        "int32" or "uint32" or "float32" => 4,
        "int64" or "float64" => 8,
        "text" or "bytes" when field.Length > 0 => field.Length,
        "text" or "bytes" => throw new ArgumentException($"Field '{field.Name}' of type {field.Type} needs a length."),
        _ => throw new ArgumentException($"Field '{field.Name}' has an unknown type '{field.Type}'."),
    };

    private string Decode(byte[] frame)
    {
        var parts = new List<string>();
        var offset = 0;
        foreach (var field in _fields)
        {
            var size = SizeOf(field);
            var value = Read(field, frame.AsSpan(offset, size));
            offset += size;
            if (!IsDefault(field, value))
            {
                parts.Add($"{field.Name}={value}");
            }
        }

        return string.Join(';', parts);
    }

    /// <summary>
    /// Whether a received value is left out of the text. A number is left out only at a default the layout states, so a
    /// message number of 0 still shows; empty text and all-zero bytes are left out unless the layout states otherwise.
    /// </summary>
    private static bool IsDefault(StructField field, string value)
    {
        if (field.Type is "text" or "bytes")
        {
            return field.Default is { } stated ? value == stated : value.Length == 0 || (field.Type == "bytes" && value.Trim('0').Length == 0);
        }

        return field.Default is { Length: > 0 } standardText
            && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var actual)
            && double.TryParse(standardText, NumberStyles.Float, CultureInfo.InvariantCulture, out var standard)
            && actual.Equals(standard);
    }

    private string Read(StructField field, ReadOnlySpan<byte> bytes)
    {
        switch (field.Type)
        {
            case "text":
                return _text.GetString(bytes).TrimEnd('\0');
            case "bytes":
                return Convert.ToHexString(bytes);
        }

        Span<byte> ordered = stackalloc byte[8];
        bytes.CopyTo(ordered);
        if (_bigEndian != !BitConverter.IsLittleEndian)
        {
            ordered[..bytes.Length].Reverse();
        }

        return field.Type switch
        {
            "int8" => ((sbyte)ordered[0]).ToString(CultureInfo.InvariantCulture),
            "uint8" => ordered[0].ToString(CultureInfo.InvariantCulture),
            "int16" => BitConverter.ToInt16(ordered).ToString(CultureInfo.InvariantCulture),
            "uint16" => BitConverter.ToUInt16(ordered).ToString(CultureInfo.InvariantCulture),
            "int32" => BitConverter.ToInt32(ordered).ToString(CultureInfo.InvariantCulture),
            "uint32" => BitConverter.ToUInt32(ordered).ToString(CultureInfo.InvariantCulture),
            "int64" => BitConverter.ToInt64(ordered).ToString(CultureInfo.InvariantCulture),
            "float32" => BitConverter.ToSingle(ordered).ToString("R", CultureInfo.InvariantCulture),
            _ => BitConverter.ToDouble(ordered).ToString("R", CultureInfo.InvariantCulture),
        };
    }

    private void Write(StructField field, string text, Span<byte> target)
    {
        if (field.Type is "text" or "bytes")
        {
            byte[] raw;
            try
            {
                raw = field.Type == "text" ? _text.GetBytes(text) : text.Length == 0 ? [] : Convert.FromHexString(text);
            }
            catch (FormatException)
            {
                throw new FormatException($"'{text}' is not hexadecimal bytes for field '{field.Name}'.");
            }

            if (raw.Length > target.Length)
            {
                throw new FormatException($"'{field.Name}' holds {raw.Length} bytes; the field has {target.Length}.");
            }

            raw.CopyTo(target);
            return;
        }

        try
        {
            var number = string.IsNullOrEmpty(text) ? "0" : text;
            byte[] bytes = field.Type switch
            {
                "int8" => [(byte)sbyte.Parse(number, CultureInfo.InvariantCulture)],
                "uint8" => [byte.Parse(number, CultureInfo.InvariantCulture)],
                "int16" => BitConverter.GetBytes(short.Parse(number, CultureInfo.InvariantCulture)),
                "uint16" => BitConverter.GetBytes(ushort.Parse(number, CultureInfo.InvariantCulture)),
                "int32" => BitConverter.GetBytes(int.Parse(number, CultureInfo.InvariantCulture)),
                "uint32" => BitConverter.GetBytes(uint.Parse(number, CultureInfo.InvariantCulture)),
                "int64" => BitConverter.GetBytes(long.Parse(number, CultureInfo.InvariantCulture)),
                "float32" => BitConverter.GetBytes(float.Parse(number, CultureInfo.InvariantCulture)),
                _ => BitConverter.GetBytes(double.Parse(number, CultureInfo.InvariantCulture)),
            };
            if (_bigEndian == BitConverter.IsLittleEndian)
            {
                Array.Reverse(bytes);
            }

            bytes.CopyTo(target);
        }
        catch (Exception ex) when (ex is FormatException or OverflowException)
        {
            throw new FormatException($"'{text}' is not a valid {field.Type} for field '{field.Name}'.");
        }
    }
}
