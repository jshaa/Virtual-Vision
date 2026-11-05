using VirtualVision.Abstractions;

namespace VirtualVision.Drivers;

/// <summary>
/// Equipment that takes part in the layout but has no behavior yet, such as a press or a work table. Its shape and size
/// normally come from a CAD model, and it counts for overlap checks like any other device.
/// </summary>
public sealed class StaticEquipment : VirtualDeviceBase, IManualControl
{
    /// <summary>Creates the equipment.</summary>
    /// <param name="id">Unique device id.</param>
    public StaticEquipment(string id)
        : base(id)
    {
    }

    /// <inheritdoc />
    public IReadOnlyList<ManualCommand> ManualCommands { get; } = [new ManualCommand("reset", "리셋", [])];

    /// <inheritdoc />
    public string Execute(string commandId, IReadOnlyDictionary<string, string> arguments)
    {
        if (commandId != "reset")
        {
            throw new ArgumentException($"Unknown command '{commandId}'.", nameof(commandId));
        }

        Reset();
        return "리셋됨";
    }

    /// <inheritdoc />
    public override DeviceSnapshot CaptureSnapshot() => new(Id, Health, []);
}

/// <summary>Plugin entry point for static equipment.</summary>
public sealed class StaticEquipmentDriver : IDriver
{
    /// <summary>The device type id.</summary>
    public const string TypeId = "equipment.static";

    /// <inheritdoc />
    public DriverManifest Manifest { get; } = new("equipment.static", "일반 장비", "0.1.0");

    /// <inheritdoc />
    public IReadOnlyList<DeviceTypeDescriptor> DeviceTypes { get; } =
    [
        new DeviceTypeDescriptor(TypeId, "일반 장비", DeviceCategory.Other, new Dimensions3D(1000, 1000, 1000), []),
    ];

    /// <inheritdoc />
    public IVirtualDevice CreateDevice(string typeId, DeviceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new StaticEquipment(config.DeviceId);
    }

    /// <inheritdoc />
    public IReadOnlyList<IProtocolFace> CreateFaces(IVirtualDevice device, DeviceConfig config) => [];
}
