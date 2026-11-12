using System.Globalization;
using VirtualVision.Abstractions;

namespace VirtualVision.Drivers;

/// <summary>Settings of a virtual IO bank.</summary>
public sealed class IoOptions
{
    /// <summary>Number of input channels.</summary>
    public int Inputs { get; set; } = 16;

    /// <summary>Number of output channels.</summary>
    public int Outputs { get; set; } = 16;
}

/// <summary>A bank of digital inputs and outputs. Supported fault: stuck-input (Magnitude = channel; writes are ignored).</summary>
public sealed class VirtualIoDevice : VirtualDeviceBase, IDigitalIo, IManualControl
{
    private readonly bool[] _inputs;
    private readonly bool[] _outputs;

    /// <summary>Creates the device.</summary>
    /// <param name="id">Unique device id.</param>
    /// <param name="options">Settings.</param>
    public VirtualIoDevice(string id, IoOptions options)
        : base(id)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(options.Inputs);
        ArgumentOutOfRangeException.ThrowIfNegative(options.Outputs);
        _inputs = new bool[options.Inputs];
        _outputs = new bool[options.Outputs];
        ManualCommands =
        [
            new ManualCommand("set-input", "입력 설정",
            [
                new ManualParameter("channel", "채널", ManualParameterKind.Number, "0"),
                new ManualParameter("level", "레벨", ManualParameterKind.Boolean, "true"),
            ]),
            new ManualCommand("set-output", "출력 설정",
            [
                new ManualParameter("channel", "채널", ManualParameterKind.Number, "0"),
                new ManualParameter("level", "레벨", ManualParameterKind.Boolean, "true"),
            ]),
        ];
    }

    /// <inheritdoc />
    public event Action<bool, int, bool>? LevelChanged;

    /// <inheritdoc />
    public int InputCount => _inputs.Length;

    /// <inheritdoc />
    public int OutputCount => _outputs.Length;

    /// <inheritdoc />
    public IReadOnlyList<ManualCommand> ManualCommands { get; }

    /// <inheritdoc />
    public bool ReadInput(int channel) => _inputs[channel];

    /// <inheritdoc />
    public bool ReadOutput(int channel) => _outputs[channel];

    /// <inheritdoc />
    public void SetInput(int channel, bool level)
    {
        foreach (var fault in Context.Faults.Armed)
        {
            if (fault.Kind == "stuck-input" && (int)fault.Magnitude == channel)
            {
                return;
            }
        }

        Apply(_inputs, isOutput: false, channel, level);
    }

    /// <inheritdoc />
    public void SetOutput(int channel, bool level) => Apply(_outputs, isOutput: true, channel, level);

    /// <inheritdoc />
    public override void Reset()
    {
        Array.Clear(_inputs);
        Array.Clear(_outputs);
        Context.Faults.Clear();
        base.Reset();
    }

    /// <inheritdoc />
    public string Execute(string commandId, IReadOnlyDictionary<string, string> arguments)
    {
        var channel = int.Parse(arguments["channel"], CultureInfo.InvariantCulture);
        var level = bool.Parse(arguments["level"]);
        switch (commandId)
        {
            case "set-input":
                SetInput(channel, level);
                return $"입력 {channel} = {level}";
            case "set-output":
                SetOutput(channel, level);
                return $"출력 {channel} = {level}";
            default:
                throw new ArgumentException($"Unknown command '{commandId}'.", nameof(commandId));
        }
    }

    /// <summary>Records a program opening or closing the board through cdio.dll. Called by the face on the engine thread.</summary>
    /// <param name="client">The program's address.</param>
    /// <param name="connected">True when it opened the board.</param>
    public void OnCdioClient(string client, bool connected) =>
        Context.Events.Publish(connected ? "cdio.open" : "cdio.close", client);

    /// <inheritdoc />
    public override DeviceSnapshot CaptureSnapshot()
    {
        return new DeviceSnapshot(Id, Health,
        [
            new("입력", string.Concat(_inputs.Select(v => v ? '1' : '0'))),
            new("출력", string.Concat(_outputs.Select(v => v ? '1' : '0'))),
        ]);
    }

    private void Apply(bool[] bank, bool isOutput, int channel, bool level)
    {
        if (bank[channel] == level)
        {
            return;
        }

        bank[channel] = level;
        Context.Events.Publish("io.level", $"{(isOutput ? "Y" : "X")}{channel}={(level ? 1 : 0)}");
        LevelChanged?.Invoke(isOutput, channel, level);
    }
}

/// <summary>Plugin entry point for the virtual IO bank.</summary>
public sealed class VirtualIoDriver : IDriver
{
    /// <summary>The device type id.</summary>
    public const string TypeId = "io.virtual";

    /// <inheritdoc />
    public DriverManifest Manifest { get; } = new("io.virtual", "가상 디지털 IO", "0.1.0");

    /// <inheritdoc />
    public IReadOnlyList<DeviceTypeDescriptor> DeviceTypes { get; } =
    [
        new DeviceTypeDescriptor(TypeId, "디지털 IO", DeviceCategory.DigitalIo, new Dimensions3D(200, 100, 120), []),
    ];

    /// <inheritdoc />
    public IVirtualDevice CreateDevice(string typeId, DeviceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new VirtualIoDevice(config.DeviceId, config.Bind<IoOptions>());
    }

    /// <inheritdoc />
    public IReadOnlyList<IProtocolFace> CreateFaces(IVirtualDevice device, DeviceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var faces = new List<IProtocolFace>();
        foreach (var face in config.Faces)
        {
            if (face.Protocol == "cdio")
            {
                faces.Add(new CdioFace((VirtualIoDevice)device, face.Bind<CdioFaceOptions>()));
            }
            else
            {
                throw new ArgumentException($"Unknown protocol '{face.Protocol}' for an IO bank. Use cdio.");
            }
        }

        return faces;
    }
}
