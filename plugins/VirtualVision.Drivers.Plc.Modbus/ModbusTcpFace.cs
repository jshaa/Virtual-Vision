using System.Net;
using System.Net.Sockets;
using VirtualVision.Abstractions;

namespace VirtualVision.Drivers;

/// <summary>Settings of the Modbus TCP face.</summary>
public sealed class ModbusFaceOptions
{
    /// <summary>Address to listen on. Defaults to loopback so nothing is exposed to the plant network by accident.</summary>
    public string Host { get; set; } = "127.0.0.1";

    /// <summary>Port to listen on. Zero picks a free port.</summary>
    public int Port { get; set; } = 1502;
}

/// <summary>Serves a virtual PLC over Modbus TCP, so that unmodified client programs can connect to it.</summary>
public sealed class ModbusTcpFace : IProtocolFace
{
    private const int MbapLength = 7;
    private const int MaxPduLength = 253;

    private readonly VirtualPlcDevice _device;
    private readonly ModbusFaceOptions _options;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _connections = [];
    private TcpListener? _listener;
    private Task? _acceptLoop;

    /// <summary>Creates the face.</summary>
    /// <param name="device">The PLC model to serve.</param>
    /// <param name="options">Where to listen.</param>
    public ModbusTcpFace(VirtualPlcDevice device, ModbusFaceOptions options)
    {
        _device = device;
        _options = options;
    }

    /// <inheritdoc />
    public string Protocol => "modbus-tcp";

    /// <inheritdoc />
    public string Endpoint { get; private set; } = string.Empty;

    /// <summary>The port actually in use. Valid after <see cref="StartAsync"/>.</summary>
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
                var header = new byte[MbapLength];
                while (!_stop.IsCancellationRequested)
                {
                    await stream.ReadExactlyAsync(header, _stop.Token).ConfigureAwait(false);
                    var length = (header[4] << 8) | header[5];
                    var pduLength = length - 1;
                    if (header[2] != 0 || header[3] != 0 || pduLength is < 1 or > MaxPduLength)
                    {
                        return; // Not Modbus. Closing is the only safe response to a desynchronized stream.
                    }

                    var pdu = new byte[pduLength];
                    await stream.ReadExactlyAsync(pdu, _stop.Token).ConfigureAwait(false);

                    var reply = await engine.InvokeDeferredAsync<ModbusReply>(
                        tcs => _device.HandleRequest(pdu, r => tcs.TrySetResult(r)),
                        _stop.Token).ConfigureAwait(false);

                    if (reply.Pdu is { } response)
                    {
                        var frame = new byte[MbapLength + response.Length];
                        frame[0] = header[0];
                        frame[1] = header[1];
                        frame[4] = (byte)((response.Length + 1) >> 8);
                        frame[5] = (byte)(response.Length + 1);
                        frame[6] = header[6];
                        response.CopyTo(frame, MbapLength);
                        await stream.WriteAsync(frame, _stop.Token).ConfigureAwait(false);
                    }

                    if (reply.Disconnect)
                    {
                        return;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException or InvalidOperationException)
            {
                // The client left, or the host is stopping. Other connections are unaffected.
            }
        }
    }
}

/// <summary>Plugin entry point for the virtual PLC.</summary>
public sealed class ModbusPlcDriver : IDriver
{
    /// <summary>The device type id.</summary>
    public const string TypeId = "plc.modbus";

    /// <inheritdoc />
    public DriverManifest Manifest { get; } = new("plc.modbus", "Modbus TCP PLC", "0.1.0");

    /// <inheritdoc />
    public IReadOnlyList<DeviceTypeDescriptor> DeviceTypes { get; } =
    [
        new DeviceTypeDescriptor(TypeId, "PLC (Modbus TCP)", DeviceCategory.Plc, new Dimensions3D(300, 150, 400), ["modbus-tcp"]),
    ];

    /// <inheritdoc />
    public IVirtualDevice CreateDevice(string typeId, DeviceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new VirtualPlcDevice(config.DeviceId, config.Bind<PlcOptions>());
    }

    /// <inheritdoc />
    public IReadOnlyList<IProtocolFace> CreateFaces(IVirtualDevice device, DeviceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var faces = new List<IProtocolFace>();
        foreach (var face in config.Faces)
        {
            if (face.Protocol == "modbus-tcp")
            {
                faces.Add(new ModbusTcpFace((VirtualPlcDevice)device, face.Bind<ModbusFaceOptions>()));
            }
        }

        return faces;
    }
}
