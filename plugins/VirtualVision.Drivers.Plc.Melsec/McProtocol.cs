using System.Globalization;
using System.Text;

namespace VirtualVision.Drivers;

/// <summary>MC protocol end codes returned to clients.</summary>
public static class McEndCode
{
    /// <summary>Success.</summary>
    public const ushort Ok = 0;

    /// <summary>The number of points is out of range.</summary>
    public const ushort PointsOutOfRange = 0xC051;

    /// <summary>The device number is out of range.</summary>
    public const ushort DeviceOutOfRange = 0xC056;

    /// <summary>The data length does not match the request.</summary>
    public const ushort LengthMismatch = 0xC058;

    /// <summary>The command or subcommand is not supported.</summary>
    public const ushort UnsupportedCommand = 0xC059;

    /// <summary>The device code is not supported.</summary>
    public const ushort UnsupportedDevice = 0xC05C;
}

/// <summary>A malformed or unsupported request, with the end code to answer it with.</summary>
public sealed class McProtocolException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="endCode">The end code.</param>
    /// <param name="message">What was wrong.</param>
    public McProtocolException(ushort endCode, string message)
        : base(message)
    {
        EndCode = endCode;
    }

    /// <summary>The end code to send.</summary>
    public ushort EndCode { get; }
}

/// <summary>MELSEC device memory, grouped into bit devices and word devices.</summary>
public sealed class MelsecMemory
{
    private const int DefaultPoints = 65536;
    private const int ExtendedPoints = 2 * 1024 * 1024;

    private readonly Dictionary<string, bool[]> _bits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ushort[]> _words = new(StringComparer.Ordinal);

    /// <summary>True when a device stores bits.</summary>
    /// <param name="device">The device name, such as "M".</param>
    /// <returns>True for bit devices.</returns>
    public static bool IsBitDevice(string device) => device is "X" or "Y" or "M" or "L" or "F" or "V" or "B" or "SM"
        or "TS" or "TC" or "CS" or "CC" or "SS" or "SC" or "SB" or "DX" or "DY";

    /// <summary>True when a device stores words.</summary>
    /// <param name="device">The device name, such as "D".</param>
    /// <returns>True for word devices.</returns>
    public static bool IsWordDevice(string device) => device is "D" or "W" or "R" or "ZR" or "SD" or "TN" or "CN" or "SN" or "SW" or "Z";

    /// <summary>True when a device's addresses are written in hexadecimal.</summary>
    /// <param name="device">The device name.</param>
    /// <returns>True for hexadecimal devices.</returns>
    public static bool IsHexAddressed(string device) => device is "X" or "Y" or "B" or "W" or "SB" or "SW" or "DX" or "DY";

    /// <summary>True when the first two letters of an address name one device, as in "TN10" or "SB1F".</summary>
    /// <param name="prefix">The first two letters, upper case.</param>
    /// <returns>True for two-letter devices.</returns>
    public static bool IsTwoLetterDevice(string prefix) => prefix.Length == 2 && (IsBitDevice(prefix) || IsWordDevice(prefix));

    /// <summary>Gets a bit device's storage.</summary>
    /// <param name="device">The device name.</param>
    /// <returns>The bits.</returns>
    public bool[] Bits(string device)
    {
        if (!_bits.TryGetValue(device, out var bits))
        {
            bits = new bool[DefaultPoints];
            _bits[device] = bits;
        }

        return bits;
    }

    /// <summary>Gets a word device's storage.</summary>
    /// <param name="device">The device name.</param>
    /// <returns>The words.</returns>
    public ushort[] Words(string device)
    {
        if (!_words.TryGetValue(device, out var words))
        {
            words = new ushort[device == "ZR" ? ExtendedPoints : DefaultPoints];
            _words[device] = words;
        }

        return words;
    }

    /// <summary>Clears all devices.</summary>
    public void Clear()
    {
        _bits.Clear();
        _words.Clear();
    }
}

/// <summary>
/// MC protocol (SLMP) 3E and 4E frames, binary and ASCII. Pure request to response: no sockets and no time, so every part
/// of the protocol can be tested directly against frames from the manual.
/// </summary>
public static class McProtocol
{
    /// <summary>Largest number of points in one batch request.</summary>
    public const int MaxBatchPoints = 7168;

    private static readonly Dictionary<byte, string> DeviceByCode = new()
    {
        [0x91] = "SM", [0xA9] = "SD", [0x9C] = "X", [0x9D] = "Y", [0x90] = "M", [0x92] = "L", [0x93] = "F", [0x94] = "V",
        [0xA0] = "B", [0xA8] = "D", [0xB4] = "W", [0xAF] = "R", [0xB0] = "ZR",
        [0xC1] = "TS", [0xC0] = "TC", [0xC2] = "TN", [0xC4] = "CS", [0xC3] = "CC", [0xC5] = "CN",
        [0xC7] = "SS", [0xC6] = "SC", [0xC8] = "SN", [0xA1] = "SB", [0xB5] = "SW", [0xA2] = "DX", [0xA3] = "DY", [0xCC] = "Z",
    };

    /// <summary>The framing a client used. The response always uses the same.</summary>
    public enum FrameKind
    {
        /// <summary>3E binary.</summary>
        Binary3E,

        /// <summary>4E binary.</summary>
        Binary4E,

        /// <summary>3E ASCII.</summary>
        Ascii3E,

        /// <summary>4E ASCII.</summary>
        Ascii4E,
    }

    /// <summary>Identifies the framing from the first two bytes of a request.</summary>
    /// <param name="first">First byte.</param>
    /// <param name="second">Second byte.</param>
    /// <returns>The framing, or null when this is not MC protocol.</returns>
    public static FrameKind? Identify(byte first, byte second) => (first, second) switch
    {
        (0x50, 0x00) => FrameKind.Binary3E,
        (0x54, 0x00) => FrameKind.Binary4E,
        ((byte)'5', (byte)'0') => FrameKind.Ascii3E,
        ((byte)'5', (byte)'4') => FrameKind.Ascii4E,
        _ => null,
    };

    /// <summary>Bytes from the start of a frame through the length field.</summary>
    /// <param name="kind">The framing.</param>
    /// <returns>The header size.</returns>
    public static int HeaderLength(FrameKind kind) => kind switch
    {
        FrameKind.Binary3E => 9,
        FrameKind.Binary4E => 13,
        FrameKind.Ascii3E => 18,
        _ => 26,
    };

    /// <summary>Reads the length field: the number of bytes that follow the header.</summary>
    /// <param name="kind">The framing.</param>
    /// <param name="header">The header.</param>
    /// <returns>The remaining length.</returns>
    public static int BodyLength(FrameKind kind, ReadOnlySpan<byte> header)
    {
        var at = HeaderLength(kind);
        if (kind is FrameKind.Binary3E or FrameKind.Binary4E)
        {
            return header[at - 2] | (header[at - 1] << 8);
        }

        var text = Encoding.ASCII.GetString(header[(at - 4)..at]);
        return int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var length)
            ? length
            : throw new McProtocolException(McEndCode.LengthMismatch, "Bad ASCII length field.");
    }

    /// <summary>Handles a complete request.</summary>
    /// <param name="kind">The framing.</param>
    /// <param name="header">The header.</param>
    /// <param name="body">The bytes after the header.</param>
    /// <param name="memory">The device memory.</param>
    /// <param name="modelName">The name reported for the CPU model query.</param>
    /// <param name="wrote">Set to true when the request changed memory.</param>
    /// <returns>The response frame.</returns>
    public static byte[] Process(FrameKind kind, ReadOnlySpan<byte> header, ReadOnlySpan<byte> body, MelsecMemory memory, string modelName, out bool wrote)
    {
        ArgumentNullException.ThrowIfNull(memory);
        wrote = false;
        var isBinary = kind is FrameKind.Binary3E or FrameKind.Binary4E;
        var route = isBinary ? header[(kind == FrameKind.Binary3E ? 2 : 6)..(kind == FrameKind.Binary3E ? 7 : 11)].ToArray() : header[(kind == FrameKind.Ascii3E ? 4 : 12)..(kind == FrameKind.Ascii3E ? 14 : 22)].ToArray();
        var serial = kind switch
        {
            FrameKind.Binary4E => header[2..6].ToArray(),
            FrameKind.Ascii4E => header[4..12].ToArray(),
            _ => [],
        };

        ushort endCode;
        byte[] payload = [];
        var errorDetail = body.Length >= (isBinary ? 6 : 12) ? body[(isBinary ? 2 : 4)..(isBinary ? 6 : 12)].ToArray() : [];
        try
        {
            var reader = new Reader(body.ToArray(), isBinary);
            reader.ReadUInt16(); // Monitoring timer: there is no real scan to wait for.
            var command = reader.ReadUInt16();
            var subcommand = reader.ReadUInt16();
            var writer = new Writer(isBinary);
            Execute(command, subcommand, reader, writer, memory, modelName, ref wrote);
            payload = writer.ToArray();
            endCode = McEndCode.Ok;
        }
        catch (McProtocolException ex)
        {
            endCode = ex.EndCode;
        }

        return BuildResponse(kind, route, serial, endCode, payload, errorDetail);
    }

    private static byte[] BuildResponse(FrameKind kind, byte[] route, byte[] serial, ushort endCode, byte[] payload, byte[] errorDetail)
    {
        var isBinary = kind is FrameKind.Binary3E or FrameKind.Binary4E;

        // A failed request also echoes its route and command, as the error information block.
        var error = endCode == McEndCode.Ok ? [] : route.Concat(errorDetail).ToArray();
        var output = new List<byte>();
        if (isBinary)
        {
            output.AddRange(kind == FrameKind.Binary3E ? [0xD0, 0x00] : [0xD4, 0x00]);
            output.AddRange(serial);
            output.AddRange(route);
            var length = 2 + payload.Length + error.Length;
            output.Add((byte)length);
            output.Add((byte)(length >> 8));
            output.Add((byte)endCode);
            output.Add((byte)(endCode >> 8));
        }
        else
        {
            output.AddRange(Encoding.ASCII.GetBytes(kind == FrameKind.Ascii3E ? "D000" : "D400"));
            output.AddRange(serial);
            output.AddRange(route);
            var length = 4 + payload.Length + error.Length;
            output.AddRange(Encoding.ASCII.GetBytes(length.ToString("X4", CultureInfo.InvariantCulture)));
            output.AddRange(Encoding.ASCII.GetBytes(endCode.ToString("X4", CultureInfo.InvariantCulture)));
        }

        output.AddRange(error);
        output.AddRange(payload);
        return [.. output];
    }

    private static void Execute(ushort command, ushort subcommand, Reader reader, Writer writer, MelsecMemory memory, string modelName, ref bool wrote)
    {
        // Checked first: a request refused with an end code must leave memory as it was.
        if (subcommand is not (0 or 1 or 2 or 3))
        {
            throw new McProtocolException(McEndCode.UnsupportedCommand, $"Subcommand {subcommand:X4} is not supported.");
        }

        var extended = subcommand is 0x0002 or 0x0003;
        var bitUnit = subcommand is 0x0001 or 0x0003;
        switch (command)
        {
            case 0x0401:
                BatchRead(reader, writer, memory, bitUnit, extended);
                break;
            case 0x1401:
                BatchWrite(reader, memory, bitUnit, extended);
                wrote = true;
                break;
            case 0x0403 when !bitUnit:
                RandomRead(reader, writer, memory, extended);
                break;
            case 0x1402:
                RandomWrite(reader, memory, bitUnit, extended);
                wrote = true;
                break;
            case 0x0101:
                writer.WriteText(modelName.PadRight(16)[..16]);
                writer.WriteUInt16(0x4800);
                break;
            default:
                throw new McProtocolException(McEndCode.UnsupportedCommand, $"Command {command:X4}/{subcommand:X4} is not supported.");
        }
    }

    private static void CheckRange(string device, int start, int points, MelsecMemory memory)
    {
        var capacity = MelsecMemory.IsBitDevice(device) ? memory.Bits(device).Length : memory.Words(device).Length;
        if (start < 0 || start + (long)points > capacity)
        {
            throw new McProtocolException(McEndCode.DeviceOutOfRange, $"{device}{start} + {points} is out of range.");
        }
    }

    private static void BatchRead(Reader reader, Writer writer, MelsecMemory memory, bool bitUnit, bool extended)
    {
        var (device, start) = reader.ReadDevice(extended);
        var points = reader.ReadUInt16();
        if (points is 0 or > MaxBatchPoints)
        {
            throw new McProtocolException(McEndCode.PointsOutOfRange, $"{points} points.");
        }

        if (bitUnit)
        {
            if (!MelsecMemory.IsBitDevice(device))
            {
                throw new McProtocolException(McEndCode.UnsupportedCommand, $"{device} cannot be read in bit units.");
            }

            CheckRange(device, start, points, memory);
            writer.WriteBits(memory.Bits(device).AsSpan(start, points));
            return;
        }

        if (MelsecMemory.IsBitDevice(device))
        {
            CheckRange(device, start, points * 16, memory);
            var bits = memory.Bits(device);
            for (var w = 0; w < points; w++)
            {
                writer.WriteUInt16(PackWord(bits, start + (w * 16)));
            }

            return;
        }

        CheckRange(device, start, points, memory);
        var words = memory.Words(device);
        for (var i = 0; i < points; i++)
        {
            writer.WriteUInt16(words[start + i]);
        }
    }

    private static void BatchWrite(Reader reader, MelsecMemory memory, bool bitUnit, bool extended)
    {
        var (device, start) = reader.ReadDevice(extended);
        var points = reader.ReadUInt16();
        if (points is 0 or > MaxBatchPoints)
        {
            throw new McProtocolException(McEndCode.PointsOutOfRange, $"{points} points.");
        }

        if (bitUnit)
        {
            if (!MelsecMemory.IsBitDevice(device))
            {
                throw new McProtocolException(McEndCode.UnsupportedCommand, $"{device} cannot be written in bit units.");
            }

            CheckRange(device, start, points, memory);
            var values = reader.ReadBits(points);
            reader.EnsureEnd();
            values.CopyTo(memory.Bits(device), start);
            return;
        }

        if (MelsecMemory.IsBitDevice(device))
        {
            CheckRange(device, start, points * 16, memory);
            var packed = new ushort[points];
            for (var i = 0; i < points; i++)
            {
                packed[i] = reader.ReadUInt16();
            }

            reader.EnsureEnd();
            var bits = memory.Bits(device);
            for (var w = 0; w < points; w++)
            {
                UnpackWord(bits, start + (w * 16), packed[w]);
            }

            return;
        }

        CheckRange(device, start, points, memory);
        var incoming = new ushort[points];
        for (var i = 0; i < points; i++)
        {
            incoming[i] = reader.ReadUInt16();
        }

        reader.EnsureEnd();
        incoming.CopyTo(memory.Words(device), start);
    }

    private static void RandomRead(Reader reader, Writer writer, MelsecMemory memory, bool extended)
    {
        int wordCount = reader.ReadByteCount();
        int dwordCount = reader.ReadByteCount();
        var targets = new List<(string Device, int Start, bool IsDouble)>();
        for (var i = 0; i < wordCount + dwordCount; i++)
        {
            var (device, start) = reader.ReadDevice(extended);
            targets.Add((device, start, i >= wordCount));
        }

        foreach (var (device, start, isDouble) in targets)
        {
            var width = isDouble ? 2 : 1;
            for (var part = 0; part < width; part++)
            {
                writer.WriteUInt16(ReadWordAt(device, start, part, memory));
            }
        }
    }

    private static ushort ReadWordAt(string device, int start, int part, MelsecMemory memory)
    {
        if (MelsecMemory.IsBitDevice(device))
        {
            CheckRange(device, start + (part * 16), 16, memory);
            return PackWord(memory.Bits(device), start + (part * 16));
        }

        CheckRange(device, start + part, 1, memory);
        return memory.Words(device)[start + part];
    }

    private static void RandomWrite(Reader reader, MelsecMemory memory, bool bitUnit, bool extended)
    {
        // Every point is read and checked before any is written, so a refused request changes nothing, as on a PLC.
        if (bitUnit)
        {
            int count = reader.ReadByteCount();
            var points = new List<(string Device, int Start, bool Value)>(count);
            for (var i = 0; i < count; i++)
            {
                var (device, start) = reader.ReadDevice(extended);
                if (!MelsecMemory.IsBitDevice(device))
                {
                    throw new McProtocolException(McEndCode.UnsupportedCommand, $"{device} cannot be written in bit units.");
                }

                CheckRange(device, start, 1, memory);
                points.Add((device, start, reader.ReadBitFlag(wide: extended)));
            }

            reader.EnsureEnd();
            foreach (var (device, start, value) in points)
            {
                memory.Bits(device)[start] = value;
            }

            return;
        }

        int wordCount = reader.ReadByteCount();
        int dwordCount = reader.ReadByteCount();
        var words = new List<(string Device, int Start, ushort Value)>(wordCount + (2 * dwordCount));
        for (var i = 0; i < wordCount + dwordCount; i++)
        {
            var (device, start) = reader.ReadDevice(extended);
            var width = i < wordCount ? 1 : 2;
            for (var part = 0; part < width; part++)
            {
                var value = reader.ReadUInt16();
                if (MelsecMemory.IsBitDevice(device))
                {
                    CheckRange(device, start + (part * 16), 16, memory);
                    words.Add((device, start + (part * 16), value));
                }
                else
                {
                    CheckRange(device, start + part, 1, memory);
                    words.Add((device, start + part, value));
                }
            }
        }

        reader.EnsureEnd();
        foreach (var (device, start, value) in words)
        {
            if (MelsecMemory.IsBitDevice(device))
            {
                UnpackWord(memory.Bits(device), start, value);
            }
            else
            {
                memory.Words(device)[start] = value;
            }
        }
    }

    private static ushort PackWord(bool[] bits, int start)
    {
        var value = 0;
        for (var bit = 0; bit < 16; bit++)
        {
            if (bits[start + bit])
            {
                value |= 1 << bit;
            }
        }

        return (ushort)value;
    }

    private static void UnpackWord(bool[] bits, int start, ushort value)
    {
        for (var bit = 0; bit < 16; bit++)
        {
            bits[start + bit] = (value & (1 << bit)) != 0;
        }
    }

    private sealed class Reader(byte[] data, bool isBinary)
    {
        private int _position;

        public ushort ReadUInt16()
        {
            if (isBinary)
            {
                Require(2);
                _position += 2;
                return (ushort)(data[_position - 2] | (data[_position - 1] << 8));
            }

            return (ushort)ReadHex(4);
        }

        public byte ReadByteCount()
        {
            if (isBinary)
            {
                Require(1);
                return data[_position++];
            }

            return (byte)ReadHex(2);
        }

        /// <summary>Reads the ON/OFF value of one point of a random write in bit units.</summary>
        /// <param name="wide">
        /// True for the iQ-R form (subcommand 0003), where the value takes two bytes (four characters in ASCII); the Q/L
        /// form (0001) takes one byte (two characters).
        /// </param>
        public bool ReadBitFlag(bool wide)
        {
            if (isBinary)
            {
                var size = wide ? 2 : 1;
                Require(size);
                var on = data[_position] != 0 || (wide && data[_position + 1] != 0);
                _position += size;
                return on;
            }

            return ReadHex(wide ? 4 : 2) != 0;
        }

        public bool[] ReadBits(int points)
        {
            var bits = new bool[points];
            if (isBinary)
            {
                // Two points per byte, high nibble first. An odd count leaves the last low nibble unused.
                Require((points + 1) / 2);
                for (var i = 0; i < points; i++)
                {
                    var value = data[_position + (i / 2)];
                    bits[i] = (i % 2 == 0 ? value >> 4 : value & 0x0F) != 0;
                }

                _position += (points + 1) / 2;
                return bits;
            }

            Require(points);
            for (var i = 0; i < points; i++)
            {
                bits[i] = data[_position + i] != (byte)'0';
            }

            _position += points;
            return bits;
        }

        public (string Device, int Start) ReadDevice(bool extended)
        {
            if (isBinary)
            {
                Require(extended ? 6 : 4);
                var start = data[_position] | (data[_position + 1] << 8) | (data[_position + 2] << 16);
                if (extended)
                {
                    start |= data[_position + 3] << 24;
                }

                _position += extended ? 4 : 3;
                var code = data[_position];
                _position += extended ? 2 : 1;
                return DeviceByCode.TryGetValue(code, out var device)
                    ? (device, start)
                    : throw new McProtocolException(McEndCode.UnsupportedDevice, $"Device code {code:X2}.");
            }

            var nameLength = extended ? 4 : 2;
            var digitLength = extended ? 8 : 6;
            Require(nameLength + digitLength);
            var name = Encoding.ASCII.GetString(data, _position, nameLength).TrimEnd('*');
            var digits = Encoding.ASCII.GetString(data, _position + nameLength, digitLength);
            _position += nameLength + digitLength;
            if (!MelsecMemory.IsBitDevice(name) && !MelsecMemory.IsWordDevice(name))
            {
                throw new McProtocolException(McEndCode.UnsupportedDevice, $"Device {name}.");
            }

            var style = MelsecMemory.IsHexAddressed(name) ? NumberStyles.HexNumber : NumberStyles.None;
            return int.TryParse(digits, style, CultureInfo.InvariantCulture, out var address)
                ? (name, address)
                : throw new McProtocolException(McEndCode.UnsupportedDevice, $"Address {digits}.");
        }

        public void EnsureEnd()
        {
            if (_position != data.Length)
            {
                throw new McProtocolException(McEndCode.LengthMismatch, "The request has extra data.");
            }
        }

        private int ReadHex(int digits)
        {
            Require(digits);
            var text = Encoding.ASCII.GetString(data, _position, digits);
            _position += digits;
            return int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)
                ? value
                : throw new McProtocolException(McEndCode.LengthMismatch, $"'{text}' is not hexadecimal.");
        }

        private void Require(int count)
        {
            if (_position + count > data.Length)
            {
                throw new McProtocolException(McEndCode.LengthMismatch, "The request ended early.");
            }
        }
    }

    private sealed class Writer(bool isBinary)
    {
        private readonly List<byte> _output = [];

        public void WriteUInt16(ushort value)
        {
            if (isBinary)
            {
                _output.Add((byte)value);
                _output.Add((byte)(value >> 8));
            }
            else
            {
                _output.AddRange(Encoding.ASCII.GetBytes(value.ToString("X4", CultureInfo.InvariantCulture)));
            }
        }

        public void WriteText(string text) => _output.AddRange(Encoding.ASCII.GetBytes(text));

        public void WriteBits(ReadOnlySpan<bool> bits)
        {
            if (isBinary)
            {
                for (var i = 0; i < bits.Length; i += 2)
                {
                    var high = bits[i] ? 0x10 : 0;
                    var low = i + 1 < bits.Length && bits[i + 1] ? 0x01 : 0;
                    _output.Add((byte)(high | low));
                }

                return;
            }

            foreach (var bit in bits)
            {
                _output.Add(bit ? (byte)'1' : (byte)'0');
            }
        }

        public byte[] ToArray() => [.. _output];
    }
}
