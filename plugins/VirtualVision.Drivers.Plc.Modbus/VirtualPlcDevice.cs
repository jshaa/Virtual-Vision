using System.Globalization;
using VirtualVision.Abstractions;

namespace VirtualVision.Drivers;

/// <summary>Maps one logical tag to a vendor address.</summary>
public sealed class PlcTagOptions
{
    /// <summary>Logical name used by scenarios and clients, such as "Conveyor.Run".</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Address as "area:offset", where area is coil, discrete, holding or input.</summary>
    public string Address { get; set; } = string.Empty;

    /// <summary>Value type: bool, int16, uint16, int32, float32 or string (holding or input registers, two characters each).</summary>
    public string Type { get; set; } = "int16";

    /// <summary>Value at power-on.</summary>
    public double Initial { get; set; }

    /// <summary>For a string: its length in characters.</summary>
    public int Length { get; set; }

    /// <summary>
    /// For a string: "high-first" (the default, the usual Modbus convention) puts the first character of each register in
    /// its high byte; "low-first" in its low byte.
    /// </summary>
    public string ByteOrder { get; set; } = "high-first";
}

/// <summary>Settings of a virtual PLC.</summary>
public sealed class PlcOptions
{
    /// <summary>The tag map. This is the vendor profile: everything vendor-specific lives here and in the face.</summary>
    public List<PlcTagOptions> Tags { get; set; } = [];

    /// <summary>Simulated request handling time.</summary>
    public double ResponseDelayMs { get; set; } = 1;

    /// <summary>Order of the two registers of a 32-bit value: "high-first" or "low-first".</summary>
    public string WordOrder { get; set; } = "high-first";
}

/// <summary>The result of handling one protocol request.</summary>
/// <param name="Pdu">The response to send, or null to send nothing.</param>
/// <param name="Disconnect">True to close the connection after any response.</param>
public readonly record struct ModbusReply(byte[]? Pdu, bool Disconnect);

/// <summary>
/// A PLC memory model addressed by logical tags, with the Modbus data model underneath. Supported faults:
/// modbus-exception (Magnitude = code), modbus-delay (Magnitude = ms), modbus-no-response, modbus-disconnect and
/// stuck-tag (Text = tag name; writes to it are ignored).
/// </summary>
public sealed class VirtualPlcDevice : VirtualDeviceBase, IPlcMemory, IPlcText, IManualControl
{
    private const int AddressSpace = 65536;

    private readonly PlcOptions _options;
    private readonly Dictionary<string, Tag> _tags = new(StringComparer.Ordinal);
    private readonly List<Tag> _tagOrder = [];
    private bool _refreshing;
    private bool _refreshAgain;
    private readonly bool[] _coils = new bool[AddressSpace];
    private readonly bool[] _discretes = new bool[AddressSpace];
    private readonly ushort[] _holding = new ushort[AddressSpace];
    private readonly ushort[] _input = new ushort[AddressSpace];
    private readonly bool _highWordFirst;

    /// <summary>Creates the device.</summary>
    /// <param name="id">Unique device id.</param>
    /// <param name="options">Settings, including the tag map.</param>
    public VirtualPlcDevice(string id, PlcOptions options)
        : base(id)
    {
        _options = options;
        _highWordFirst = !string.Equals(options.WordOrder, "low-first", StringComparison.OrdinalIgnoreCase);
        foreach (var option in options.Tags)
        {
            var tag = Tag.Parse(option);
            if (!_tags.TryAdd(tag.Name, tag))
            {
                throw new ArgumentException($"Duplicate tag '{tag.Name}' on device '{id}'.", nameof(options));
            }

            _tagOrder.Add(tag);
        }

        ManualCommands =
        [
            new ManualCommand("write-tag", "태그 쓰기",
            [
                new ManualParameter("tag", "태그", ManualParameterKind.Text, _tagOrder.Count > 0 ? _tagOrder[0].Name : string.Empty),
                new ManualParameter("value", "값", ManualParameterKind.Number, "1"),
            ]),
            new ManualCommand("reset", "리셋", []),
        ];

        ApplyInitialValues(remember: true);
    }

    /// <inheritdoc />
    public event Action<string, double>? TagChanged;

    /// <inheritdoc />
    public event Action<string, string>? TextChanged;

    /// <inheritdoc />
    public IReadOnlyList<string> TagNames => _tagOrder.ConvertAll(t => t.Name);

    /// <inheritdoc />
    public IReadOnlyList<ManualCommand> ManualCommands { get; }

    /// <inheritdoc />
    public double ReadTag(string tag) => ReadRaw(GetTag(tag));

    /// <inheritdoc />
    public void WriteTag(string tag, double value)
    {
        var entry = GetTag(tag);
        if (entry.IsText)
        {
            throw new ArgumentException($"Tag '{tag}' of device '{Id}' is a string tag; write it as text.", nameof(tag));
        }

        if (IsStuck(entry))
        {
            return;
        }

        WriteRaw(entry, value);
        RefreshTags();
    }

    /// <inheritdoc />
    public bool IsText(string tag) => GetTag(tag).IsText;

    /// <inheritdoc />
    public string ReadText(string tag) => ReadString(TextTag(tag));

    /// <inheritdoc />
    public void WriteText(string tag, string value)
    {
        var entry = TextTag(tag);
        if (IsStuck(entry))
        {
            return;
        }

        WriteString(entry, value);
        RefreshTags();
    }

    /// <inheritdoc />
    public override void Reset()
    {
        // The last published values are kept, so the refresh below reports every tag the reset changed. Rules and
        // waits that track edges would otherwise miss them and stay out of step with memory.
        ApplyInitialValues(remember: false);
        Context.Faults.Clear();
        base.Reset();
        RefreshTags();
    }

    /// <inheritdoc />
    public string Execute(string commandId, IReadOnlyDictionary<string, string> arguments)
    {
        switch (commandId)
        {
            case "write-tag":
                if (!_tags.ContainsKey(arguments["tag"]))
                {
                    return $"태그 '{arguments["tag"]}'가 없습니다";
                }

                var value = double.Parse(arguments["value"], CultureInfo.InvariantCulture);
                WriteTag(arguments["tag"], value);
                return $"{arguments["tag"]} = {ReadTag(arguments["tag"]).ToString(CultureInfo.InvariantCulture)}";
            case "reset":
                Reset();
                return "리셋됨";
            default:
                throw new ArgumentException($"Unknown command '{commandId}'.", nameof(commandId));
        }
    }

    /// <inheritdoc />
    public override DeviceSnapshot CaptureSnapshot()
    {
        var values = new List<KeyValuePair<string, string>>(_tagOrder.Count);
        foreach (var tag in _tagOrder)
        {
            values.Add(new KeyValuePair<string, string>(tag.Name, tag.IsText ? ReadString(tag) : ReadRaw(tag).ToString("0.###", CultureInfo.InvariantCulture)));
        }

        return new DeviceSnapshot(Id, Health, values);
    }

    /// <summary>Handles one Modbus request on the engine thread, applying the response delay and any armed faults.</summary>
    /// <param name="pdu">Function code followed by its data.</param>
    /// <param name="reply">Receives the outcome, later in simulation time.</param>
    public void HandleRequest(byte[] pdu, Action<ModbusReply> reply)
    {
        var faults = Context.Faults;
        if (faults.TryFire("modbus-no-response", out _))
        {
            // Drops this one reply and keeps the connection. The client's own timeout is what is being tested; never
            // calling reply would leave the connection waiting forever.
            reply(new ModbusReply(null, Disconnect: false));
            return;
        }

        if (faults.TryFire("modbus-disconnect", out _))
        {
            reply(new ModbusReply(null, Disconnect: true));
            return;
        }

        var delay = _options.ResponseDelayMs;
        if (faults.TryFire("modbus-delay", out var delayFault))
        {
            delay += delayFault!.Magnitude;
        }

        Context.Scheduler.After(SimDuration.FromMilliseconds(delay), () =>
        {
            if (faults.TryFire("modbus-exception", out var exceptionFault))
            {
                var code = exceptionFault!.Magnitude > 0 ? (byte)exceptionFault.Magnitude : ModbusProtocol.ServerDeviceFailure;
                reply(new ModbusReply(ModbusProtocol.Exception(pdu[0], code), false));
                return;
            }

            var memory = new MemoryView(this);
            var response = ModbusProtocol.Process(pdu, memory);
            if (memory.Written)
            {
                RefreshTags();
            }

            reply(new ModbusReply(response, false));
        });
    }

    private Tag GetTag(string name) =>
        _tags.TryGetValue(name, out var tag) ? tag : throw new KeyNotFoundException($"Device '{Id}' has no tag '{name}'.");

    private Tag TextTag(string name) =>
        GetTag(name) is { IsText: true } tag ? tag : throw new ArgumentException($"Tag '{name}' of device '{Id}' is not a string tag.", nameof(name));

    private Span<ushort> Words(Tag tag) => (tag.Area == "holding" ? _holding : _input).AsSpan(tag.Offset, PlcText.WordsFor(tag.Length));

    private string ReadString(Tag tag) => PlcText.Decode(Words(tag), tag.Length, tag.LowByteFirst);

    private void WriteString(Tag tag, string value) => PlcText.Encode(Words(tag), tag.Length, value, tag.LowByteFirst);

    private bool IsStuck(Tag tag)
    {
        foreach (var fault in Context.Faults.Armed)
        {
            if (fault.Kind == "stuck-tag" && fault.Text == tag.Name)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Clears memory and writes the tags' initial values.</summary>
    /// <param name="remember">True to take the new values as already published; false to leave that to the next refresh.</param>
    private void ApplyInitialValues(bool remember)
    {
        Array.Clear(_coils);
        Array.Clear(_discretes);
        Array.Clear(_holding);
        Array.Clear(_input);
        foreach (var tag in _tagOrder)
        {
            if (tag.IsText)
            {
                if (remember)
                {
                    tag.LastText = ReadString(tag);
                }

                continue;
            }

            WriteRaw(tag, tag.Initial);
            if (remember)
            {
                tag.LastValue = ReadRaw(tag);
            }
        }
    }

    /// <summary>
    /// Publishes every change since the last refresh. A handler that writes memory while being told of a change does not
    /// refresh inside the notification: that would tell later handlers of the newer value first and then the older one.
    /// The outer refresh goes round again instead, so every handler sees the changes in the order they happened.
    /// </summary>
    private void RefreshTags()
    {
        if (_refreshing)
        {
            _refreshAgain = true;
            return;
        }

        _refreshing = true;
        try
        {
            do
            {
                _refreshAgain = false;
                RefreshOnce();
            }
            while (_refreshAgain);
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void RefreshOnce()
    {
        foreach (var tag in _tagOrder)
        {
            if (tag.IsText)
            {
                RefreshText(tag);
                continue;
            }

            var value = ReadRaw(tag);
            if (value.Equals(tag.LastValue))
            {
                continue;
            }

            if (IsStuck(tag))
            {
                WriteRaw(tag, tag.LastValue);
                continue;
            }

            tag.LastValue = value;
            Context.Events.Publish("plc.tag", $"{tag.Name}={value.ToString("0.###", CultureInfo.InvariantCulture)}");
            TagChanged?.Invoke(tag.Name, value);
        }
    }

    private void RefreshText(Tag tag)
    {
        var text = ReadString(tag);
        if (text == tag.LastText)
        {
            return;
        }

        if (IsStuck(tag))
        {
            WriteString(tag, tag.LastText);
            return;
        }

        tag.LastText = text;
        Context.Events.Publish("plc.tag", $"{tag.Name}=\"{text}\"");
        TextChanged?.Invoke(tag.Name, text);
    }

    private double ReadRaw(Tag tag)
    {
        if (tag.IsText)
        {
            return double.NaN;
        }

        switch (tag.Area)
        {
            case "coil":
                return _coils[tag.Offset] ? 1 : 0;
            case "discrete":
                return _discretes[tag.Offset] ? 1 : 0;
        }

        var words = tag.Area == "holding" ? _holding : _input;
        switch (tag.Type)
        {
            case "bool":
                return words[tag.Offset] != 0 ? 1 : 0;
            case "int16":
                return (short)words[tag.Offset];
            case "uint16":
                return words[tag.Offset];
            case "int32":
                return (int)Combine(words, tag.Offset);
            case "float32":
                return PlcNumber.FromSingle(BitConverter.UInt32BitsToSingle(Combine(words, tag.Offset)));
            default:
                throw new InvalidOperationException($"Unknown tag type '{tag.Type}'.");
        }
    }

    private void WriteRaw(Tag tag, double value)
    {
        switch (tag.Area)
        {
            case "coil":
                _coils[tag.Offset] = value != 0;
                return;
            case "discrete":
                _discretes[tag.Offset] = value != 0;
                return;
        }

        var words = tag.Area == "holding" ? _holding : _input;
        switch (tag.Type)
        {
            case "bool":
                words[tag.Offset] = (ushort)(value != 0 ? 1 : 0);
                break;
            case "int16":
                words[tag.Offset] = unchecked((ushort)(short)value);
                break;
            case "uint16":
                words[tag.Offset] = (ushort)value;
                break;
            case "int32":
                Split(words, tag.Offset, unchecked((uint)(int)value));
                break;
            case "float32":
                Split(words, tag.Offset, BitConverter.SingleToUInt32Bits((float)value));
                break;
            default:
                throw new InvalidOperationException($"Unknown tag type '{tag.Type}'.");
        }
    }

    private uint Combine(ushort[] words, int offset)
    {
        var first = words[offset];
        var second = words[offset + 1];
        return _highWordFirst ? ((uint)first << 16) | second : ((uint)second << 16) | first;
    }

    private void Split(ushort[] words, int offset, uint value)
    {
        var high = (ushort)(value >> 16);
        var low = (ushort)(value & 0xFFFF);
        words[offset] = _highWordFirst ? high : low;
        words[offset + 1] = _highWordFirst ? low : high;
    }

    private sealed class Tag(string name, string area, int offset, string type, double initial, int length = 0, bool lowByteFirst = false)
    {
        public string Name { get; } = name;

        public string Area { get; } = area;

        public int Offset { get; } = offset;

        public string Type { get; } = type;

        public double Initial { get; } = initial;

        public double LastValue { get; set; }

        public int Length { get; } = length;

        public bool LowByteFirst { get; } = lowByteFirst;

        public bool IsText => Type == "string";

        public string LastText { get; set; } = string.Empty;

        public static Tag Parse(PlcTagOptions option)
        {
            var parts = option.Address.Split(':');
            if (parts.Length != 2
                || parts[0] is not ("coil" or "discrete" or "holding" or "input")
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var offset)
                || offset >= AddressSpace)
            {
                throw new ArgumentException($"Tag '{option.Name}' has an invalid address '{option.Address}'. Use area:offset, such as holding:100.");
            }

            if (option.Type is not ("bool" or "int16" or "uint16" or "int32" or "float32" or "string"))
            {
                throw new ArgumentException($"Tag '{option.Name}' has an invalid type '{option.Type}'.");
            }

            if (option.Type != "string")
            {
                return new Tag(option.Name, parts[0], offset, option.Type, option.Initial);
            }

            if (parts[0] is not ("holding" or "input"))
            {
                throw new ArgumentException($"String tag '{option.Name}' must use holding or input registers, not '{parts[0]}'.");
            }

            if (option.Length is < 1 or > 1024 || offset + PlcText.WordsFor(option.Length) > AddressSpace)
            {
                throw new ArgumentException($"String tag '{option.Name}' needs a length from 1 to 1024 characters that fits in the register range.");
            }

            var order = option.ByteOrder?.Trim().ToLowerInvariant();
            if (order is not ("low-first" or "high-first"))
            {
                throw new ArgumentException($"String tag '{option.Name}' has an invalid byteOrder '{option.ByteOrder}'. Use high-first or low-first.");
            }

            return new Tag(option.Name, parts[0], offset, option.Type, 0, option.Length, order == "low-first");
        }
    }

    private sealed class MemoryView(VirtualPlcDevice owner) : IModbusMemory
    {
        public bool Written { get; private set; }

        public bool[] Coils => owner._coils;

        public bool[] Discretes => owner._discretes;

        public ushort[] Holding => owner._holding;

        public ushort[] Input => owner._input;

        public void MarkWritten() => Written = true;
    }
}
