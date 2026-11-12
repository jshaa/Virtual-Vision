using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;
using VirtualVision.Abstractions;

namespace VirtualVision.Drivers;

/// <summary>Settings of the text TCP face.</summary>
public sealed class TextTcpFaceOptions
{
    /// <summary>"server" to accept connections, "client" to connect out.</summary>
    public string Mode { get; set; } = "server";

    /// <summary>Address to listen on, or to connect to. Servers default to loopback so nothing is exposed by accident.</summary>
    public string Host { get; set; } = "127.0.0.1";

    /// <summary>TCP port. Zero picks a free port in server mode.</summary>
    public int Port { get; set; } = 30000;

    /// <summary>Whether sent text gets a CRLF terminator.</summary>
    public bool AppendCrLf { get; set; } = true;

    /// <summary>Client mode: consecutive failed attempts before raising an alarm.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>Client mode: wall-clock time between attempts.</summary>
    public int RetryDelayMs { get; set; } = 3000;

    /// <summary>
    /// "line" for text lines (the default); "chunk" for programs without terminators, where each socket read is one
    /// message and text is sent bare; or "struct" for fixed-size binary records described by <see cref="Fields"/>, shown
    /// and written as <c>name=value;name=value</c>.
    /// </summary>
    public string Framing { get; set; } = "line";

    /// <summary>The record's fields in wire order, for struct framing.</summary>
    public List<StructField> Fields { get; set; } = [];

    /// <summary>Struct framing: true for big-endian numbers. Windows programs that send a struct as is use little-endian.</summary>
    public bool BigEndian { get; set; }

    /// <summary>Struct and chunk framing: the text encoding, such as utf-8 or ks_c_5601-1987. Defaults to UTF-8.</summary>
    public string TextEncoding { get; set; } = "utf-8";

    /// <summary>Creates the framer these settings describe, checking struct fields.</summary>
    /// <returns>A new framer for one connection.</returns>
    /// <exception cref="ArgumentException">The framing name, encoding or struct fields are invalid.</exception>
    public IMessageFramer<string> CreateFramer()
    {
        if (string.IsNullOrEmpty(Framing) || string.Equals(Framing, "line", StringComparison.OrdinalIgnoreCase))
        {
            return new LineMessageFramer(AppendCrLf);
        }

        // Korean equipment often sends text in code page 949; .NET offers it only once the code page provider is registered.
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        if (string.Equals(Framing, "chunk", StringComparison.OrdinalIgnoreCase))
        {
            return new ChunkMessageFramer(System.Text.Encoding.GetEncoding(TextEncoding));
        }

        if (string.Equals(Framing, "struct", StringComparison.OrdinalIgnoreCase))
        {
            return new StructMessageFramer(Fields, BigEndian, System.Text.Encoding.GetEncoding(TextEncoding));
        }

        throw new ArgumentException($"Unknown framing '{Framing}'. Use line, chunk or struct.", nameof(Framing));
    }
}

/// <summary>
/// Connects a <see cref="TextTcpDevice"/> to real sockets, in server or client mode. All protocol decisions stay in the
/// device model. This class only moves bytes and runs on I/O threads. Each session sends through its own queue, so a
/// slow peer never blocks the engine thread.
/// </summary>
public sealed class TextTcpFace : IProtocolFace
{
    private readonly TextTcpDevice _device;
    private readonly TextTcpFaceOptions _options;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly List<Task> _tasks = [];
    private IEngineGateway? _engine;
    private TcpListener? _listener;
    private CancellationTokenSource? _clientLoop;
    private long _nextPeerId;

    /// <summary>Creates the face.</summary>
    /// <param name="device">The model to connect.</param>
    /// <param name="options">Connection settings.</param>
    public TextTcpFace(TextTcpDevice device, TextTcpFaceOptions options)
    {
        _device = device;
        _options = options;
    }

    /// <inheritdoc />
    public string Protocol => "text-tcp";

    /// <inheritdoc />
    public string Endpoint { get; private set; } = string.Empty;

    /// <summary>The port in use. Valid after <see cref="StartAsync"/>.</summary>
    public int BoundPort { get; private set; }

    /// <inheritdoc />
    public Task StartAsync(IEngineGateway engine, CancellationToken cancellationToken)
    {
        _engine = engine;

        // A wrong struct description fails here, where the host reports it as a face that could not start.
        _ = _options.CreateFramer();
        if (string.Equals(_options.Mode, "client", StringComparison.OrdinalIgnoreCase))
        {
            BoundPort = _options.Port;
            Endpoint = $"{_options.Host}:{_options.Port} (client)";
            _device.ReconnectRequested += StartClientLoop;
            StartClientLoop();
            return Task.CompletedTask;
        }

        var listener = new TcpListener(IPAddress.Parse(_options.Host), _options.Port);
        listener.Start();
        _listener = listener;
        BoundPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        Endpoint = $"{_options.Host}:{BoundPort}";
        Track(AcceptLoopAsync());
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        _device.ReconnectRequested -= StartClientLoop;
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener?.Stop();
        Task[] tasks;
        lock (_gate)
        {
            tasks = [.. _tasks];
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        _stop.Dispose();
    }

    private void Track(Task task)
    {
        lock (_gate)
        {
            _tasks.RemoveAll(static t => t.IsCompleted);
            _tasks.Add(task);
        }
    }

    private void StartClientLoop()
    {
        lock (_gate)
        {
            if (_stop.IsCancellationRequested)
            {
                return;
            }

            _clientLoop?.Cancel();
            _clientLoop = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            Track(ClientLoopAsync(_clientLoop.Token));
        }
    }

    private async Task AcceptLoopAsync()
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

            Track(RunSessionAsync(new TcpByteTransport(client), _stop.Token));
        }
    }

    private async Task ClientLoopAsync(CancellationToken cancellationToken)
    {
#pragma warning disable RS0030 // Reconnect pacing is wall-clock by nature: it waits on a real remote machine, outside the simulation.
        var attempts = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            var client = new TcpClient();
            try
            {
                await client.ConnectAsync(_options.Host, _options.Port, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or ObjectDisposedException)
            {
                client.Dispose();
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                attempts++;
                if (attempts >= _options.MaxAttempts)
                {
                    var reason = $"연결 재시도 {attempts}회 소진: {ex.Message}";
                    _engine!.Post(() => _device.OnConnectionFailed(reason));
                    return; // Locked until an operator resets the device.
                }

                try
                {
                    await Task.Delay(_options.RetryDelayMs, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                continue;
            }

            attempts = 0;
            await RunSessionAsync(new TcpByteTransport(client), cancellationToken).ConfigureAwait(false);
        }
#pragma warning restore RS0030
    }

    private async Task RunSessionAsync(IByteTransport transport, CancellationToken cancellationToken)
    {
        var peerId = Interlocked.Increment(ref _nextPeerId);
        var framer = _options.CreateFramer();
        var outbound = Channel.CreateUnbounded<OutboundMessage>(new UnboundedChannelOptions { SingleReader = true });
        using var session = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var engine = _engine!;
        var closeReason = "연결 종료";

        void Close(string reason)
        {
            closeReason = reason;
            session.Cancel();
        }

        using (transport)
        {
            engine.Post(() => _device.OnShapedPeerConnected(peerId, transport.RemoteDescription, m => outbound.Writer.TryWrite(m), Close));
            var writer = WriteLoopAsync(transport, framer, outbound, session, (message, reason) => engine.Post(() => _device.OnSendRejected(message, reason)));
            try
            {
                var buffer = new byte[4096];
                while (!session.IsCancellationRequested)
                {
                    var read = await transport.ReadAsync(buffer, session.Token).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    foreach (var line in framer.Feed(buffer.AsSpan(0, read)))
                    {
                        engine.Post(() => _device.OnPeerMessage(peerId, line));
                    }
                }
            }
            catch (InvalidDataException ex)
            {
                closeReason = ex.Message;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException)
            {
                // The peer left or the session is closing.
            }

            outbound.Writer.TryComplete();
            await session.CancelAsync().ConfigureAwait(false);
            await writer.ConfigureAwait(false);
        }

        engine.Post(() => _device.OnPeerDisconnected(peerId, closeReason));
    }

    /// <summary>
    /// Writes queued messages in order. A split message goes out in pieces with a pause between them; a merged message is
    /// held and written in one write together with the next message, or alone once its wait runs out.
    /// </summary>
    /// <param name="transport">The connection.</param>
    /// <param name="framer">Encodes each message.</param>
    /// <param name="outbound">The queue of messages; completing it ends the loop.</param>
    /// <param name="session">Cancelled when the connection fails, and cancels the loop.</param>
    /// <param name="rejected">Told about a message the framing cannot encode.</param>
    /// <returns>A task that completes when the queue is done or the connection fails.</returns>
    public static async Task WriteLoopAsync(IByteTransport transport, IMessageFramer<string> framer, Channel<OutboundMessage> outbound, CancellationTokenSource session, Action<string, string> rejected)
    {
#pragma warning disable RS0030 // Piece pacing and the merge wait are wall-clock by nature: they shape bytes on a real socket.
        var token = session.Token;
        var reader = outbound.Reader;
        byte[]? held = null;
        var heldWaitMs = 0;
        try
        {
            while (true)
            {
                OutboundMessage? message;
                if (held is null)
                {
                    if (!await reader.WaitToReadAsync(token).ConfigureAwait(false))
                    {
                        break;
                    }
                }
                else
                {
                    using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
                    wait.CancelAfter(heldWaitMs);
                    bool more;
                    try
                    {
                        more = await reader.WaitToReadAsync(wait.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        // Nothing followed in time: the held bytes go out alone.
                        await transport.WriteAsync(held, token).ConfigureAwait(false);
                        held = null;
                        continue;
                    }

                    if (!more)
                    {
                        await transport.WriteAsync(held, token).ConfigureAwait(false);
                        break;
                    }
                }

                if (!reader.TryRead(out message))
                {
                    continue;
                }

                byte[] bytes;
                try
                {
                    bytes = framer.Encode(message.Text);
                }
                catch (FormatException ex)
                {
                    // A message the framing cannot carry, such as an unknown struct field: reported, not sent.
                    rejected(message.Text, ex.Message);
                    continue;
                }

                if (held is not null)
                {
                    bytes = [.. held, .. bytes];
                    held = null;
                }

                if (message.Merge)
                {
                    held = bytes;
                    heldWaitMs = Math.Max(1, message.MergeWaitMs);
                    continue;
                }

                if (!message.Split)
                {
                    await transport.WriteAsync(bytes, token).ConfigureAwait(false);
                    continue;
                }

                var pieces = OutboundMessage.Pieces(bytes, message.PieceBytes);
                for (var i = 0; i < pieces.Count; i++)
                {
                    if (i > 0)
                    {
                        await Task.Delay(Math.Max(1, message.SplitGapMs), token).ConfigureAwait(false);
                    }

                    await transport.WriteAsync(pieces[i], token).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException)
        {
            session.Cancel(); // Wakes the read loop, so a dead peer is noticed.
        }
#pragma warning restore RS0030
    }
}

/// <summary>Plugin entry point for text TCP devices.</summary>
public sealed class GenericTcpDriver : IDriver
{
    /// <summary>The device type id.</summary>
    public const string TypeId = "tcp.text";

    /// <inheritdoc />
    public DriverManifest Manifest { get; } = new("tcp.text", "텍스트 TCP 장비", "0.1.0");

    /// <inheritdoc />
    public IReadOnlyList<DeviceTypeDescriptor> DeviceTypes { get; } =
    [
        new DeviceTypeDescriptor(TypeId, "텍스트 TCP 장비", DeviceCategory.Other, new Dimensions3D(400, 300, 300), ["text-tcp"]),
    ];

    /// <inheritdoc />
    public IVirtualDevice CreateDevice(string typeId, DeviceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        return new TextTcpDevice(config.DeviceId, config.Bind<TextTcpOptions>());
    }

    /// <inheritdoc />
    public IReadOnlyList<IProtocolFace> CreateFaces(IVirtualDevice device, DeviceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var faces = new List<IProtocolFace>();
        foreach (var face in config.Faces)
        {
            if (face.Protocol == "text-tcp")
            {
                faces.Add(new TextTcpFace((TextTcpDevice)device, face.Bind<TextTcpFaceOptions>()));
            }
        }

        return faces;
    }
}
