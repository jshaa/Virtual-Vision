using System.Globalization;
using System.Net;
using System.Net.Sockets;
using VirtualVision.Abstractions;

namespace VirtualVision.Drivers;

/// <summary>Maps one logical tag to a MELSEC device.</summary>
public sealed class MelsecTagOptions
{
    /// <summary>Logical name used by scenarios and clients.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Device address such as "D100", "M10" or "X1A". X, Y, B and W addresses are hexadecimal.</summary>
    public string Address { get; set; } = string.Empty;

    /// <summary>
    /// Value type: bool, int16, uint16, int32, float32 or string. 32-bit values use two words, low word first. A string uses
    /// <see cref="Length"/> characters, two per word.
    /// </summary>
    public string Type { get; set; } = "int16";

    /// <summary>Value at power-on.</summary>
    public double Initial { get; set; }

    /// <summary>For a string: its length in characters.</summary>
    public int Length { get; set; }

    /// <summary>
    /// For a string: "low-first" (the default, as MELSEC string instructions store it) puts the first character of each
    /// word in its low byte; "high-first" in its high byte.
    /// </summary>
    public string ByteOrder { get; set; } = "low-first";
}

/// <summary>Settings of a virtual MELSEC PLC.</summary>
public sealed class MelsecOptions
{
    /// <summary>The tag map.</summary>
    public List<MelsecTagOptions> Tags { get; set; } = [];

    /// <summary>Simulated request handling time.</summary>
    public double ResponseDelayMs { get; set; } = 1;

    /// <summary>The model name reported to clients.</summary>
    public string ModelName { get; set; } = "R08CPU";

    /// <summary>Number of input points (X0 upward) offered through the digital IO capability.</summary>
    public int Inputs { get; set; } = 64;

    /// <summary>Number of output points (Y0 upward) offered through the digital IO capability.</summary>
    public int Outputs { get; set; } = 64;
}

/// <summary>
/// A MELSEC device memory addressed by logical tags and by X/Y points. Because remote IO on a MELSEC line appears as X and Y
/// devices, this one model serves both the PLC and the IO role. Supported faults: mc-error (Magnitude = end code),
/// mc-delay (Magnitude = ms), mc-no-response, mc-disconnect and stuck-tag (Text = tag name).
/// </summary>
public sealed class VirtualMelsecPlc : VirtualDeviceBase, IPlcMemory, IPlcText, IDigitalIo, IManualControl
{
    private readonly MelsecOptions _options;
    private readonly MelsecMemory _memory = new();
    private readonly List<Tag> _tags = [];
    private readonly Dictionary<string, Tag> _byName = new(StringComparer.Ordinal);
    private readonly bool[] _lastInputs;
    private bool _refreshing;
    private bool _refreshAgain;
    private readonly bool[] _lastOutputs;

    /// <summary>Creates the device.</summary>
    /// <param name="id">Unique device id.</param>
    /// <param name="options">Settings.</param>
    public VirtualMelsecPlc(string id, MelsecOptions options)
        : base(id)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _lastInputs = new bool[options.Inputs];
        _lastOutputs = new bool[options.Outputs];
        foreach (var option in options.Tags)
        {
            var tag = Tag.Parse(option);
            if (tag.IsText && tag.Number + PlcText.WordsFor(tag.Length) > _memory.Words(tag.Device).Length)
            {
                throw new ArgumentException($"Tag '{tag.Name}' does not fit: {tag.Address} + {PlcText.WordsFor(tag.Length)} words is out of range.", nameof(options));
            }

            if (!_byName.TryAdd(tag.Name, tag))
            {
                throw new ArgumentException($"Duplicate tag '{tag.Name}' on device '{id}'.", nameof(options));
            }

            _tags.Add(tag);
        }

        ManualCommands =
        [
            new ManualCommand("write-device", "디바이스 쓰기",
            [
                new ManualParameter("address", "주소", ManualParameterKind.Text, "D0"),
                new ManualParameter("value", "값", ManualParameterKind.Number, "1"),
            ]),
            new ManualCommand("read-device", "디바이스 읽기", [new ManualParameter("address", "주소", ManualParameterKind.Text, "D0")]),
            new ManualCommand("reset", "리셋", []),
        ];
        ApplyInitialValues(remember: true);
    }

    /// <inheritdoc />
    public event Action<string, double>? TagChanged;

    /// <inheritdoc />
    public event Action<string, string>? TextChanged;

    /// <inheritdoc />
    public event Action<bool, int, bool>? LevelChanged;

    /// <inheritdoc />
    public IReadOnlyList<string> TagNames => _tags.ConvertAll(t => t.Name);

    /// <inheritdoc />
    public int InputCount => _options.Inputs;

    /// <inheritdoc />
    public int OutputCount => _options.Outputs;

    /// <inheritdoc />
    public IReadOnlyList<ManualCommand> ManualCommands { get; }

    /// <summary>Raw device access, for tests and tools.</summary>
    public MelsecMemory Memory => _memory;

    /// <inheritdoc />
    public double ReadTag(string tag) => Read(GetTag(tag));

    /// <inheritdoc />
    public void WriteTag(string tag, double value)
    {
        var entry = GetTag(tag);
        if (entry.IsText)
        {
            throw new ArgumentException($"Tag '{tag}' of device '{Id}' is a string tag; write it as text.", nameof(tag));
        }

        if (!IsStuck(entry))
        {
            Write(entry, value);
            Refresh();
        }
    }

    /// <inheritdoc />
    public bool IsText(string tag) => GetTag(tag).IsText;

    /// <inheritdoc />
    public string ReadText(string tag) => ReadString(TextTag(tag));

    /// <inheritdoc />
    public void WriteText(string tag, string value)
    {
        var entry = TextTag(tag);
        if (!IsStuck(entry))
        {
            WriteString(entry, value);
            Refresh();
        }
    }

    /// <inheritdoc />
    public bool ReadInput(int channel) => _memory.Bits("X")[channel];

    /// <inheritdoc />
    public bool ReadOutput(int channel) => _memory.Bits("Y")[channel];

    /// <inheritdoc />
    public void SetInput(int channel, bool level)
    {
        _memory.Bits("X")[channel] = level;
        Refresh();
    }

    /// <inheritdoc />
    public void SetOutput(int channel, bool level)
    {
        _memory.Bits("Y")[channel] = level;
        Refresh();
    }

    /// <inheritdoc />
    public override void Reset()
    {
        // The last published values are kept, so the refresh below reports every tag and channel the reset changed.
        // Rules and waits that track edges would otherwise miss them and stay out of step with memory.
        ApplyInitialValues(remember: false);
        Context.Faults.Clear();
        base.Reset();
        Refresh();
    }

    /// <inheritdoc />
    public string Execute(string commandId, IReadOnlyDictionary<string, string> arguments)
    {
        switch (commandId)
        {
            case "write-device":
                var written = new Tag(string.Empty, arguments["address"], "int16", 0).Reparse();
                Write(written, double.Parse(arguments["value"], CultureInfo.InvariantCulture));
                Refresh();
                return $"{arguments["address"]} = {Read(written).ToString(CultureInfo.InvariantCulture)}";
            case "read-device":
                var read = new Tag(string.Empty, arguments["address"], "int16", 0).Reparse();
                return $"{arguments["address"]} = {Read(read).ToString(CultureInfo.InvariantCulture)}";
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
        var values = new List<KeyValuePair<string, string>>(_tags.Count + 2);
        foreach (var tag in _tags)
        {
            values.Add(new KeyValuePair<string, string>(tag.Name, tag.IsText ? ReadString(tag) : Read(tag).ToString("0.###", CultureInfo.InvariantCulture)));
        }

        values.Add(new KeyValuePair<string, string>("X0-", string.Concat(_memory.Bits("X").Take(Math.Min(16, _options.Inputs)).Select(b => b ? '1' : '0'))));
        values.Add(new KeyValuePair<string, string>("Y0-", string.Concat(_memory.Bits("Y").Take(Math.Min(16, _options.Outputs)).Select(b => b ? '1' : '0'))));
        return new DeviceSnapshot(Id, Health, values);
    }

    /// <summary>Records that a client spoke something other than MC protocol. Called by the face on the engine thread.</summary>
    /// <param name="message">What happened and why.</param>
    public void ReportProtocolProblem(string message) => Context.Events.Publish("mc.protocol-problem", message, SimEventSeverity.Error);

    /// <summary>Handles a complete MC request on the engine thread, applying the response delay and any armed faults.</summary>
    /// <param name="kind">The framing.</param>
    /// <param name="header">The header.</param>
    /// <param name="body">The bytes after the header.</param>
    /// <param name="reply">Receives the response, or null to send nothing, and whether to disconnect.</param>
    public void HandleRequest(McProtocol.FrameKind kind, byte[] header, byte[] body, Action<byte[]?, bool> reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var faults = Context.Faults;
        if (faults.TryFire("mc-no-response", out _))
        {
            // Drops this one reply and keeps the connection, as a PLC that missed a frame does. The client's own timeout
            // is what is being tested; never calling reply would leave the connection waiting forever.
            reply(null, false);
            return;
        }

        if (faults.TryFire("mc-disconnect", out _))
        {
            reply(null, true);
            return;
        }

        var delay = _options.ResponseDelayMs;
        if (faults.TryFire("mc-delay", out var delayFault))
        {
            delay += delayFault!.Magnitude;
        }

        Context.Scheduler.After(SimDuration.FromMilliseconds(delay), () =>
        {
            if (faults.TryFire("mc-error", out var errorFault))
            {
                // Runs the same parser on an empty request, so the error frame has the right shape for this framing.
                var code = errorFault!.Magnitude > 0 ? (ushort)errorFault.Magnitude : McEndCode.UnsupportedCommand;
                reply(McErrorFrame.Build(kind, header, code), false);
                return;
            }

            var response = McProtocol.Process(kind, header, body, _memory, _options.ModelName, out var wrote);
            if (wrote)
            {
                Refresh();
            }

            reply(response, false);
        });
    }

    private Tag GetTag(string name) =>
        _byName.TryGetValue(name, out var tag) ? tag : throw new KeyNotFoundException($"Device '{Id}' has no tag '{name}'.");

    private Tag TextTag(string name) =>
        GetTag(name) is { IsText: true } tag ? tag : throw new ArgumentException($"Tag '{name}' of device '{Id}' is not a string tag.", nameof(name));

    private string ReadString(Tag tag) =>
        PlcText.Decode(_memory.Words(tag.Device).AsSpan(tag.Number, PlcText.WordsFor(tag.Length)), tag.Length, tag.LowByteFirst);

    private void WriteString(Tag tag, string value) =>
        PlcText.Encode(_memory.Words(tag.Device).AsSpan(tag.Number, PlcText.WordsFor(tag.Length)), tag.Length, value, tag.LowByteFirst);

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
        _memory.Clear();
        foreach (var tag in _tags)
        {
            if (tag.IsText)
            {
                if (remember)
                {
                    tag.LastText = ReadString(tag);
                }

                continue;
            }

            Write(tag, tag.Initial);
            if (remember)
            {
                tag.LastValue = Read(tag);
            }
        }

        if (remember)
        {
            _memory.Bits("X").AsSpan(0, _lastInputs.Length).CopyTo(_lastInputs);
            _memory.Bits("Y").AsSpan(0, _lastOutputs.Length).CopyTo(_lastOutputs);
        }
    }

    /// <summary>
    /// Publishes every change since the last refresh. A handler that writes memory while being told of a change does not
    /// refresh inside the notification: that would tell later handlers of the newer value first and then the older one.
    /// The outer refresh goes round again instead, so every handler sees the changes in the order they happened.
    /// </summary>
    private void Refresh()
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
        foreach (var tag in _tags)
        {
            if (tag.IsText)
            {
                RefreshText(tag);
                continue;
            }

            var value = Read(tag);
            if (value.Equals(tag.LastValue))
            {
                continue;
            }

            if (IsStuck(tag))
            {
                Write(tag, tag.LastValue);
                continue;
            }

            tag.LastValue = value;
            Context.Events.Publish("plc.tag", $"{tag.Name}={value.ToString("0.###", CultureInfo.InvariantCulture)}");
            TagChanged?.Invoke(tag.Name, value);
        }

        Compare(_memory.Bits("X"), _lastInputs, isOutput: false);
        Compare(_memory.Bits("Y"), _lastOutputs, isOutput: true);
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

    private void Compare(bool[] current, bool[] last, bool isOutput)
    {
        for (var i = 0; i < last.Length; i++)
        {
            if (current[i] != last[i])
            {
                last[i] = current[i];
                Context.Events.Publish("io.level", $"{(isOutput ? "Y" : "X")}{i:X}={(current[i] ? 1 : 0)}");
                LevelChanged?.Invoke(isOutput, i, current[i]);
            }
        }
    }

    private double Read(Tag tag)
    {
        if (tag.IsText)
        {
            return double.NaN;
        }

        if (MelsecMemory.IsBitDevice(tag.Device))
        {
            return _memory.Bits(tag.Device)[tag.Number] ? 1 : 0;
        }

        var words = _memory.Words(tag.Device);
        if (tag.Bit >= 0)
        {
            return (words[tag.Number] >> tag.Bit) & 1;
        }

        switch (tag.Type)
        {
            case "bool":
                return words[tag.Number] != 0 ? 1 : 0;
            case "uint16":
                return words[tag.Number];
            case "int32":
                return (int)Combine(words, tag.Number);
            case "float32":
                return PlcNumber.FromSingle(BitConverter.UInt32BitsToSingle(Combine(words, tag.Number)));
            default:
                return (short)words[tag.Number];
        }
    }

    private void Write(Tag tag, double value)
    {
        if (MelsecMemory.IsBitDevice(tag.Device))
        {
            _memory.Bits(tag.Device)[tag.Number] = value != 0;
            return;
        }

        var words = _memory.Words(tag.Device);
        if (tag.Bit >= 0)
        {
            var mask = (ushort)(1 << tag.Bit);
            words[tag.Number] = value != 0 ? (ushort)(words[tag.Number] | mask) : (ushort)(words[tag.Number] & ~mask);
            return;
        }

        switch (tag.Type)
        {
            case "bool":
                words[tag.Number] = (ushort)(value != 0 ? 1 : 0);
                break;
            case "uint16":
                words[tag.Number] = (ushort)value;
                break;
            case "int32":
                Split(words, tag.Number, unchecked((uint)(int)value));
                break;
            case "float32":
                Split(words, tag.Number, BitConverter.SingleToUInt32Bits((float)value));
                break;
            default:
                words[tag.Number] = unchecked((ushort)(short)value);
                break;
        }
    }

    private static uint Combine(ushort[] words, int at) => words[at] | ((uint)words[at + 1] << 16);

    private static void Split(ushort[] words, int at, uint value)
    {
        words[at] = (ushort)value;
        words[at + 1] = (ushort)(value >> 16);
    }

    private sealed class Tag(string name, string address, string type, double initial, int length = 0, bool lowByteFirst = true)
    {
        public string Name { get; } = name;

        public string Address { get; } = address;

        public string Type { get; } = type;

        public double Initial { get; } = initial;

        public string Device { get; private set; } = string.Empty;

        public int Number { get; private set; }

        public double LastValue { get; set; }

        public int Length { get; } = length;

        public bool LowByteFirst { get; } = lowByteFirst;

        /// <summary>The bit of a word device ("D100.F"), or -1 for the whole word.</summary>
        public int Bit { get; private set; } = -1;

        public bool IsText => Type == "string";

        public string LastText { get; set; } = string.Empty;

        public static Tag Parse(MelsecTagOptions option)
        {
            if (option.Type is not ("bool" or "int16" or "uint16" or "int32" or "float32" or "string"))
            {
                throw new ArgumentException($"Tag '{option.Name}' has an invalid type '{option.Type}'.");
            }

            if (option.Type != "string")
            {
                return new Tag(option.Name, option.Address, option.Type, option.Initial).Reparse();
            }

            if (option.Length is < 1 or > 1024)
            {
                throw new ArgumentException($"String tag '{option.Name}' needs a length from 1 to 1024 characters.");
            }

            var order = option.ByteOrder?.Trim().ToLowerInvariant();
            if (order is not ("low-first" or "high-first"))
            {
                throw new ArgumentException($"String tag '{option.Name}' has an invalid byteOrder '{option.ByteOrder}'. Use low-first or high-first.");
            }

            var tag = new Tag(option.Name, option.Address, option.Type, 0, option.Length, order == "low-first").Reparse();
            if (!MelsecMemory.IsWordDevice(tag.Device))
            {
                throw new ArgumentException($"String tag '{option.Name}' must use a word device such as D or W, not '{tag.Device}'.");
            }

            return tag;
        }

        public Tag Reparse()
        {
            var text = Address.Trim().ToUpperInvariant();
            var length = text.Length > 2 && MelsecMemory.IsTwoLetterDevice(text[..2]) ? 2 : 1;
            if (text.Length <= length)
            {
                throw new ArgumentException($"'{Address}' is not a device address. Use a form like D100, M10 or X1A.");
            }

            var device = text[..length];
            if (!MelsecMemory.IsBitDevice(device) && !MelsecMemory.IsWordDevice(device))
            {
                throw new ArgumentException($"'{Address}' uses an unsupported device '{device}'.");
            }

            // A bit of a word device, as in "D100.F": the word, a dot and one hexadecimal bit number. It reads as 0 or 1.
            var numberText = text[length..];
            var bit = -1;
            var dot = numberText.IndexOf('.', StringComparison.Ordinal);
            if (dot >= 0)
            {
                var bitText = numberText[(dot + 1)..];
                numberText = numberText[..dot];
                if (!MelsecMemory.IsWordDevice(device) || bitText.Length != 1 || !int.TryParse(bitText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out bit))
                {
                    throw new ArgumentException($"'{Address}' is not a bit of a word device. Use a form like D100.F (bit 0 to F).");
                }
            }

            var style = MelsecMemory.IsHexAddressed(device) ? NumberStyles.HexNumber : NumberStyles.None;
            if (!int.TryParse(numberText, style, CultureInfo.InvariantCulture, out var number) || number >= 65535)
            {
                throw new ArgumentException($"'{Address}' has an invalid number. X, Y, B and W are hexadecimal.");
            }

            Device = device;
            Number = number;
            Bit = bit;
            return this;
        }
    }
}

/// <summary>Builds an error response for a fault injected ahead of parsing.</summary>
internal static class McErrorFrame
{
    public static byte[] Build(McProtocol.FrameKind kind, byte[] header, ushort endCode)
    {
        // A request whose command is unknown yields an error frame of the right shape, and the code is then replaced.
        var isBinary = kind is McProtocol.FrameKind.Binary3E or McProtocol.FrameKind.Binary4E;
        var body = isBinary ? new byte[] { 0, 0, 0xFF, 0xFF, 0, 0 } : "0000FFFF0000"u8.ToArray();
        var frame = McProtocol.Process(kind, header, body, new MelsecMemory(), string.Empty, out _);
        var at = McProtocol.HeaderLength(kind);
        if (isBinary)
        {
            frame[at] = (byte)endCode;
            frame[at + 1] = (byte)(endCode >> 8);
        }
        else
        {
            System.Text.Encoding.ASCII.GetBytes(endCode.ToString("X4", CultureInfo.InvariantCulture)).CopyTo(frame, at);
        }

        return frame;
    }
}

/// <summary>Settings of the MC protocol face.</summary>
public sealed class McFaceOptions
{
    /// <summary>Address to listen on. Defaults to loopback so nothing is exposed to the plant network by accident.</summary>
    public string Host { get; set; } = "127.0.0.1";

    /// <summary>Port to listen on. Zero picks a free port.</summary>
    public int Port { get; set; } = 5000;
}

/// <summary>Serves a virtual MELSEC PLC over MC protocol, so that programs built for a real PLC connect unchanged.</summary>
public sealed class McProtocolFace : IProtocolFace
{
    private const int MaxBodyLength = 8192;

    private readonly VirtualMelsecPlc _device;
    private readonly McFaceOptions _options;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _connections = [];
    private TcpListener? _listener;
    private Task? _acceptLoop;

    /// <summary>Creates the face.</summary>
    /// <param name="device">The model to serve.</param>
    /// <param name="options">Where to listen.</param>
    public McProtocolFace(VirtualMelsecPlc device, McFaceOptions options)
    {
        _device = device;
        _options = options;
    }

    /// <inheritdoc />
    public string Protocol => "mc-protocol";

    /// <inheritdoc />
    public string Endpoint { get; private set; } = string.Empty;

    /// <summary>The port in use. Valid after <see cref="StartAsync"/>.</summary>
    public int BoundPort { get; private set; }

    /// <inheritdoc />
    public Task StartAsync(IEngineGateway engine, CancellationToken cancellationToken)
    {
        var listener = new TcpListener(IPAddress.Parse(_options.Host), _options.Port);
        listener.Start();
        _listener = listener;
        BoundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        Endpoint = $"{_options.Host}:{BoundPort}";
        _acceptLoop = AcceptLoopAsync(engine);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener?.Stop();
        if (_acceptLoop is not null)
        {
            await _acceptLoop.ConfigureAwait(false);
        }

        Task[] connections;
        lock (_connections)
        {
            connections = [.. _connections];
        }

        await Task.WhenAll(connections).ConfigureAwait(false);
        _stop.Dispose();
    }

    private async Task AcceptLoopAsync(IEngineGateway engine)
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(_stop.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }

            var connection = ServeAsync(client, engine);
            lock (_connections)
            {
                _connections.RemoveAll(static t => t.IsCompleted);
                _connections.Add(connection);
            }
        }
    }

    private async Task ServeAsync(TcpClient client, IEngineGateway engine)
    {
        using (client)
        {
            try
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                var prefix = new byte[2];
                while (!_stop.IsCancellationRequested)
                {
                    await stream.ReadExactlyAsync(prefix, _stop.Token).ConfigureAwait(false);
                    if (McProtocol.Identify(prefix[0], prefix[1]) is not { } kind)
                    {
                        ReportUnknownClient(prefix, engine);
                        return;
                    }

                    var header = new byte[McProtocol.HeaderLength(kind)];
                    prefix.CopyTo(header, 0);
                    await stream.ReadExactlyAsync(header.AsMemory(2), _stop.Token).ConfigureAwait(false);
                    var length = McProtocol.BodyLength(kind, header);
                    if (length is < 0 or > MaxBodyLength)
                    {
                        return;
                    }

                    var body = new byte[length];
                    await stream.ReadExactlyAsync(body, _stop.Token).ConfigureAwait(false);

                    var (response, disconnect) = await engine.InvokeDeferredAsync<(byte[]? Response, bool Disconnect)>(
                        tcs => _device.HandleRequest(kind, header, body, (r, d) => tcs.TrySetResult((r, d))),
                        _stop.Token).ConfigureAwait(false);

                    if (response is not null)
                    {
                        await stream.WriteAsync(response, _stop.Token).ConfigureAwait(false);
                    }

                    if (disconnect)
                    {
                        return;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException or InvalidOperationException or McProtocolException)
            {
                // The client left, sent something unusable, or the host is stopping. Other connections are unaffected.
            }
        }
    }

    private void ReportUnknownClient(byte[] prefix, IEngineGateway engine)
    {
        // MX Component and GX Works use Mitsubishi's closed MELSOFT protocol. Saying so saves hours of diagnosing "connection failed".
        var message = prefix[0] == 0x5A
            ? "MELSOFT 접속 감지: MX Component, GX Works는 MC 프로토콜이 아닌 전용 프로토콜을 사용합니다. MX Component 프로그램은 `vv mx install`로 연결하세요."
            : $"MC 프로토콜이 아닌 접속을 닫았습니다 (첫 바이트 {prefix[0]:X2} {prefix[1]:X2}).";
        engine.Post(() => _device.ReportProtocolProblem(message));
    }
}

/// <summary>Plugin entry point for the virtual MELSEC PLC.</summary>
public sealed class MelsecDriver : IDriver
{
    /// <summary>The PLC device type id.</summary>
    public const string PlcTypeId = "plc.melsec";

    /// <summary>The remote IO device type id. The same model, because MELSEC remote IO appears as X and Y devices.</summary>
    public const string IoTypeId = "io.melsec";

    /// <inheritdoc />
    public DriverManifest Manifest { get; } = new("plc.melsec", "Mitsubishi MELSEC PLC", "0.1.0");

    /// <inheritdoc />
    public IReadOnlyList<DeviceTypeDescriptor> DeviceTypes { get; } =
    [
        new DeviceTypeDescriptor(PlcTypeId, "PLC (Mitsubishi MELSEC)", DeviceCategory.Plc, new Dimensions3D(300, 110, 100), ["mc-protocol"]),
        new DeviceTypeDescriptor(IoTypeId, "IO (Mitsubishi X/Y)", DeviceCategory.DigitalIo, new Dimensions3D(200, 100, 100), ["mc-protocol"]),
    ];

    /// <inheritdoc />
    public IVirtualDevice CreateDevice(string typeId, DeviceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new VirtualMelsecPlc(config.DeviceId, config.Bind<MelsecOptions>());
    }

    /// <inheritdoc />
    public IReadOnlyList<IProtocolFace> CreateFaces(IVirtualDevice device, DeviceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var faces = new List<IProtocolFace>();
        foreach (var face in config.Faces)
        {
            if (face.Protocol == "mc-protocol")
            {
                faces.Add(new McProtocolFace((VirtualMelsecPlc)device, face.Bind<McFaceOptions>()));
            }
        }

        return faces;
    }
}
