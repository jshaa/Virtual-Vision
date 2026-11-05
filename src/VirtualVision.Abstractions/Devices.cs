using System.Text.Json;

namespace VirtualVision.Abstractions;

/// <summary>Operating condition of a device.</summary>
public enum DeviceHealth
{
    /// <summary>Not started.</summary>
    Stopped,

    /// <summary>Started and working normally.</summary>
    Running,

    /// <summary>A simulated hardware alarm, such as a servo alarm. Cleared by <see cref="IVirtualDevice.Reset"/>.</summary>
    Alarm,

    /// <summary>The model itself threw an exception. Other devices keep running.</summary>
    Faulted,
}

/// <summary>A display-oriented copy of a device's state, safe to hand to other threads.</summary>
/// <param name="DeviceId">The device this snapshot describes.</param>
/// <param name="Health">The device's condition.</param>
/// <param name="Values">Named values in display order.</param>
public sealed record DeviceSnapshot(string DeviceId, DeviceHealth Health, IReadOnlyList<KeyValuePair<string, string>> Values);

/// <summary>
/// A hardware behavior model. Every member is called on the engine thread only, so implementations need no locks.
/// Implementations must take time, randomness and faults from <see cref="IDeviceContext"/>.
/// </summary>
public interface IVirtualDevice
{
    /// <summary>Unique id within a project.</summary>
    string Id { get; }

    /// <summary>Current condition.</summary>
    DeviceHealth Health { get; }

    /// <summary>Connects the device to the engine. Called once, before <see cref="Start"/>.</summary>
    /// <param name="context">Services for this device.</param>
    void Initialize(IDeviceContext context);

    /// <summary>Begins operation.</summary>
    void Start();

    /// <summary>Ends operation and cancels pending work.</summary>
    void Stop();

    /// <summary>Clears alarms and restores the power-on state.</summary>
    void Reset();

    /// <summary>Gets a vendor-neutral capability if the device supports it.</summary>
    /// <typeparam name="TCapability">The capability interface, such as <see cref="ICamera"/>.</typeparam>
    /// <returns>The capability, or null if unsupported.</returns>
    TCapability? GetCapability<TCapability>() where TCapability : class;

    /// <summary>Copies the current state for display.</summary>
    /// <returns>The snapshot.</returns>
    DeviceSnapshot CaptureSnapshot();

    /// <summary>Tells the device that one of its callbacks threw. The engine continues with other devices.</summary>
    /// <param name="exception">The exception thrown by the callback.</param>
    void OnModelFault(Exception exception);
}

/// <summary>Convenience base class handling lifecycle, health and capability lookup.</summary>
public abstract class VirtualDeviceBase : IVirtualDevice
{
    private IDeviceContext? _context;

    /// <summary>Creates the device.</summary>
    /// <param name="id">Unique id within the project.</param>
    protected VirtualDeviceBase(string id) => Id = id;

    /// <inheritdoc />
    public string Id { get; }

    /// <inheritdoc />
    public DeviceHealth Health { get; private set; } = DeviceHealth.Stopped;

    /// <summary>Services for this device. Available after <see cref="Initialize"/>.</summary>
    protected IDeviceContext Context => _context ?? throw new InvalidOperationException($"Device '{Id}' is not initialized.");

    /// <inheritdoc />
    public virtual void Initialize(IDeviceContext context) => _context = context;

    /// <inheritdoc />
    public virtual void Start() => SetHealth(DeviceHealth.Running);

    /// <inheritdoc />
    public virtual void Stop() => SetHealth(DeviceHealth.Stopped);

    /// <inheritdoc />
    public virtual void Reset() => SetHealth(_context is null ? DeviceHealth.Stopped : DeviceHealth.Running);

    /// <inheritdoc />
    public virtual TCapability? GetCapability<TCapability>() where TCapability : class => this as TCapability;

    /// <inheritdoc />
    public abstract DeviceSnapshot CaptureSnapshot();

    /// <inheritdoc />
    public virtual void OnModelFault(Exception exception) => SetHealth(DeviceHealth.Faulted);

    /// <summary>Changes the health and records the change in the trace.</summary>
    /// <param name="health">The new condition.</param>
    /// <param name="reason">Optional explanation.</param>
    protected void SetHealth(DeviceHealth health, string reason = "")
    {
        if (Health == health)
        {
            return;
        }

        Health = health;
        var severity = health is DeviceHealth.Alarm or DeviceHealth.Faulted ? SimEventSeverity.Error : SimEventSeverity.Info;
        _context?.Events.Publish("device.health", string.IsNullOrEmpty(reason) ? health.ToString() : $"{health}: {reason}", severity);
    }
}

/// <summary>A device's project settings.</summary>
/// <param name="DeviceId">Unique id within the project.</param>
/// <param name="DisplayName">Name shown to the user.</param>
/// <param name="Settings">Driver-defined settings.</param>
/// <param name="Faces">Protocol faces to expose.</param>
/// <param name="BaseDirectory">Directory that relative paths in the settings refer to.</param>
public sealed record DeviceConfig(string DeviceId, string DisplayName, JsonElement Settings, IReadOnlyList<FaceConfig> Faces, string? BaseDirectory = null)
{
    private static readonly JsonSerializerOptions BindOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Reads the settings into a typed options object.</summary>
    /// <typeparam name="T">Options type.</typeparam>
    /// <returns>The bound options, or defaults when no settings are present.</returns>
    public T Bind<T>() where T : new() =>
        Settings.ValueKind == JsonValueKind.Object ? Settings.Deserialize<T>(BindOptions) ?? new T() : new T();
}

/// <summary>Settings for one protocol face.</summary>
/// <param name="Protocol">Protocol name, such as "modbus-tcp".</param>
/// <param name="Settings">Face-defined settings.</param>
public sealed record FaceConfig(string Protocol, JsonElement Settings)
{
    private static readonly JsonSerializerOptions BindOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Reads the settings into a typed options object.</summary>
    /// <typeparam name="T">Options type.</typeparam>
    /// <returns>The bound options, or defaults when no settings are present.</returns>
    public T Bind<T>() where T : new() =>
        Settings.ValueKind == JsonValueKind.Object ? Settings.Deserialize<T>(BindOptions) ?? new T() : new T();
}

/// <summary>
/// Makes a device reachable the way the real hardware would be, such as a Modbus TCP server. Faces run on I/O threads
/// and reach the model only through <see cref="IEngineGateway"/>.
/// </summary>
public interface IProtocolFace : IAsyncDisposable
{
    /// <summary>Protocol name, such as "modbus-tcp".</summary>
    string Protocol { get; }

    /// <summary>Where the face can be reached, for display. Valid after <see cref="StartAsync"/>.</summary>
    string Endpoint { get; }

    /// <summary>Begins serving. Throws if the port cannot be bound, for the host to report.</summary>
    /// <param name="engine">Entry into the engine thread.</param>
    /// <param name="cancellationToken">Cancels startup.</param>
    /// <returns>A task that completes once the face is serving.</returns>
    Task StartAsync(IEngineGateway engine, CancellationToken cancellationToken);
}

/// <summary>Device category, used to group the palette.</summary>
public enum DeviceCategory
{
    /// <summary>Programmable logic controller.</summary>
    Plc,

    /// <summary>Camera or vision system.</summary>
    Camera,

    /// <summary>Motion controller.</summary>
    Motion,

    /// <summary>Digital input and output.</summary>
    DigitalIo,

    /// <summary>Robot.</summary>
    Robot,

    /// <summary>Conveyor.</summary>
    Conveyor,

    /// <summary>Anything else, such as a generic socket device.</summary>
    Other,
}

/// <summary>Physical size of a device, in millimeters.</summary>
/// <param name="WidthMm">Size along X.</param>
/// <param name="DepthMm">Size along Y.</param>
/// <param name="HeightMm">Size along Z.</param>
public readonly record struct Dimensions3D(double WidthMm, double DepthMm, double HeightMm);

/// <summary>Input type of a manual command parameter.</summary>
public enum ManualParameterKind
{
    /// <summary>Free text.</summary>
    Text,

    /// <summary>A number.</summary>
    Number,

    /// <summary>True or false.</summary>
    Boolean,
}

/// <summary>One input of a manual command.</summary>
/// <param name="Name">Key passed to <see cref="IManualControl.Execute"/>.</param>
/// <param name="DisplayName">Label shown to the user.</param>
/// <param name="Kind">Input type.</param>
/// <param name="DefaultValue">Initial value.</param>
public sealed record ManualParameter(string Name, string DisplayName, ManualParameterKind Kind = ManualParameterKind.Text, string DefaultValue = "");

/// <summary>A command the UI can offer for manual operation. The UI builds its panel from this description.</summary>
/// <param name="Id">Key passed to <see cref="IManualControl.Execute"/>.</param>
/// <param name="DisplayName">Label shown to the user.</param>
/// <param name="Parameters">Inputs of the command.</param>
public sealed record ManualCommand(string Id, string DisplayName, IReadOnlyList<ManualParameter> Parameters);

/// <summary>Describes a device type for the palette, the canvas and project validation.</summary>
/// <param name="Id">Unique type id, such as "camera.virtual".</param>
/// <param name="DisplayName">Name shown in the palette.</param>
/// <param name="Category">Palette group.</param>
/// <param name="Footprint">Real-world size used for layout scale.</param>
/// <param name="DefaultProtocols">Faces added to a new device of this type.</param>
public sealed record DeviceTypeDescriptor(
    string Id,
    string DisplayName,
    DeviceCategory Category,
    Dimensions3D Footprint,
    IReadOnlyList<string> DefaultProtocols);

/// <summary>Identifies a driver.</summary>
/// <param name="Id">Unique driver id.</param>
/// <param name="DisplayName">Name shown to the user.</param>
/// <param name="Version">Driver version.</param>
public sealed record DriverManifest(string Id, string DisplayName, string Version);

/// <summary>Plugin entry point: declares device types and creates their models and faces.</summary>
public interface IDriver
{
    /// <summary>Identity of this driver.</summary>
    DriverManifest Manifest { get; }

    /// <summary>The device types this driver provides.</summary>
    IReadOnlyList<DeviceTypeDescriptor> DeviceTypes { get; }

    /// <summary>Creates a device model.</summary>
    /// <param name="typeId">One of the ids in <see cref="DeviceTypes"/>.</param>
    /// <param name="config">The device's settings.</param>
    /// <returns>The new model, not yet initialized.</returns>
    IVirtualDevice CreateDevice(string typeId, DeviceConfig config);

    /// <summary>Creates the protocol faces requested by a device's settings.</summary>
    /// <param name="device">The model created by <see cref="CreateDevice"/>.</param>
    /// <param name="config">The device's settings.</param>
    /// <returns>The faces, not yet started.</returns>
    IReadOnlyList<IProtocolFace> CreateFaces(IVirtualDevice device, DeviceConfig config);
}
