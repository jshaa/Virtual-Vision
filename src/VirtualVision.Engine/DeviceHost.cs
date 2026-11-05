using VirtualVision.Abstractions;

namespace VirtualVision.Engine;

/// <summary>A protocol face that could not start, with the reason to show the user.</summary>
/// <param name="DeviceId">The device the face belongs to.</param>
/// <param name="Protocol">The face's protocol.</param>
/// <param name="Reason">Why it failed, such as a port conflict.</param>
public sealed record FaceStartFailure(string DeviceId, string Protocol, string Reason);

/// <summary>Owns the devices of one simulation run: wires each to the engine and manages device and face lifetimes.</summary>
public sealed class DeviceHost : IAsyncDisposable
{
    private readonly SimulationEngine _engine;
    private readonly List<Entry> _entries = [];
    private readonly Dictionary<string, Entry> _byId = new(StringComparer.Ordinal);

    /// <summary>Creates a host.</summary>
    /// <param name="engine">The engine the devices run on.</param>
    public DeviceHost(SimulationEngine engine) => _engine = engine;

    /// <summary>The devices in the order they were added.</summary>
    public IReadOnlyList<IVirtualDevice> Devices => _entries.ConvertAll(e => e.Device);

    /// <summary>Adds and initializes a device. Call before the engine starts running.</summary>
    /// <param name="device">The model.</param>
    /// <param name="faces">Its protocol faces, not yet started.</param>
    public void Add(IVirtualDevice device, IReadOnlyList<IProtocolFace>? faces = null)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (_byId.ContainsKey(device.Id))
        {
            throw new ArgumentException($"Duplicate device id '{device.Id}'.", nameof(device));
        }

        var context = new DeviceContext(_engine, device);
        var entry = new Entry(device, context, faces ?? []);
        _entries.Add(entry);
        _byId.Add(device.Id, entry);
        device.Initialize(context);
    }

    /// <summary>Finds a device.</summary>
    /// <param name="deviceId">The device id.</param>
    /// <returns>The device.</returns>
    /// <exception cref="KeyNotFoundException">No device has this id.</exception>
    public IVirtualDevice Get(string deviceId) =>
        _byId.TryGetValue(deviceId, out var entry) ? entry.Device : throw new KeyNotFoundException($"No device '{deviceId}'.");

    /// <summary>Finds a capability of a device.</summary>
    /// <typeparam name="TCapability">The capability interface.</typeparam>
    /// <param name="deviceId">The device id.</param>
    /// <returns>The capability.</returns>
    /// <exception cref="InvalidOperationException">The device lacks this capability.</exception>
    public TCapability GetCapability<TCapability>(string deviceId) where TCapability : class =>
        Get(deviceId).GetCapability<TCapability>()
        ?? throw new InvalidOperationException($"Device '{deviceId}' does not support {typeof(TCapability).Name}.");

    /// <summary>The fault plan of a device.</summary>
    /// <param name="deviceId">The device id.</param>
    /// <returns>The plan.</returns>
    public IFaultPlan Faults(string deviceId) =>
        _byId.TryGetValue(deviceId, out var entry) ? entry.Context.Faults : throw new KeyNotFoundException($"No device '{deviceId}'.");

    /// <summary>The faces of a device.</summary>
    /// <param name="deviceId">The device id.</param>
    /// <returns>The faces.</returns>
    public IReadOnlyList<IProtocolFace> FacesOf(string deviceId) =>
        _byId.TryGetValue(deviceId, out var entry) ? entry.Faces : [];

    /// <summary>Starts every device. Call on the engine thread, or before the engine starts running.</summary>
    public void StartDevices()
    {
        foreach (var entry in _entries)
        {
            entry.Device.Start();
        }
    }

    /// <summary>Stops every device. Call on the engine thread, or after the engine has stopped.</summary>
    public void StopDevices()
    {
        foreach (var entry in _entries)
        {
            entry.Device.Stop();
        }
    }

    /// <summary>Starts every protocol face. A face that cannot start is reported, not fatal, so one port conflict cannot stop the run.</summary>
    /// <param name="cancellationToken">Cancels startup.</param>
    /// <returns>The faces that failed to start.</returns>
    public async Task<IReadOnlyList<FaceStartFailure>> StartFacesAsync(CancellationToken cancellationToken = default)
    {
        var failures = new List<FaceStartFailure>();
        foreach (var entry in _entries)
        {
            foreach (var face in entry.Faces)
            {
                try
                {
                    await face.StartAsync(_engine, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failures.Add(new FaceStartFailure(entry.Device.Id, face.Protocol, ex.Message));
                }
            }
        }

        return failures;
    }

    /// <summary>Stops every protocol face.</summary>
    /// <returns>A task that completes when all faces are stopped.</returns>
    public async ValueTask DisposeAsync()
    {
        foreach (var entry in _entries)
        {
            foreach (var face in entry.Faces)
            {
                await face.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private sealed record Entry(IVirtualDevice Device, DeviceContext Context, IReadOnlyList<IProtocolFace> Faces);

    private sealed class DeviceContext : IDeviceContext, ISimScheduler, IEventPublisher
    {
        private readonly SimulationEngine _engine;
        private readonly IVirtualDevice _device;

        public DeviceContext(SimulationEngine engine, IVirtualDevice device)
        {
            _engine = engine;
            _device = device;
            Random = new DeterministicRandom(DeterministicRandom.DeriveSeed(engine.Seed, device.Id));
            Faults = new FaultPlan(Random, this);
        }

        public ISimScheduler Scheduler => this;

        public IDeterministicRandom Random { get; }

        public IEventPublisher Events => this;

        public IFaultPlan Faults { get; }

        public SimTime Now => _engine.Now;

        public ScheduleHandle After(SimDuration delay, Action callback, string? traceTag = null) =>
            _engine.Schedule(delay, callback, _device);

        public void Cancel(ScheduleHandle handle) => _engine.Cancel(handle);

        public void Publish(string kind, string detail = "", SimEventSeverity severity = SimEventSeverity.Info) =>
            _engine.Publish(_device.Id, kind, detail, severity);
    }
}
