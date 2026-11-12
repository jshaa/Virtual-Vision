using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using VirtualVision.Abstractions;

namespace VirtualVision.Drivers;

/// <summary>Settings of the face that VirtualVision's cdio.dll connects to.</summary>
public sealed class CdioFaceOptions
{
    /// <summary>Address to listen on.</summary>
    public string Host { get; set; } = "127.0.0.1";

    /// <summary>Port to listen on. 0 picks a free one (tests).</summary>
    public int Port { get; set; } = 50300;

    /// <summary>The device name programs pass to DioInit, such as "DIO000". "*" accepts any name.</summary>
    public string DeviceName { get; set; } = "DIO000";
}

/// <summary>
/// Lets a program that drives a CONTEC digital IO board through cdio.dll use this virtual IO bank instead: VirtualVision's
/// own cdio.dll, placed next to the program, connects here and turns each API call into one line of text. The program's
/// inputs are this device's inputs (set by the scenario with setIo output=false); what the program writes goes to this
/// device's outputs (awaited with waitIo output=true). Bit and port numbers count from 0, eight bits to a port.
/// Requests: HELLO name, INB bit, INP port, OUTB bit value, OUTP port value, ECHOB bit, ECHOP port, RESET. Replies:
/// "OK [value]" or "NG code", where code is the API-DIO error code the DLL returns.
/// </summary>
public sealed class CdioFace : IProtocolFace
{
    /// <summary>Error: the device name is not this device's.</summary>
    public const int ErrorDeviceName = 10000;

    /// <summary>Error: a port number beyond the board's ports.</summary>
    public const int ErrorPortNumber = 20100;

    /// <summary>Error: a bit number beyond the board's bits.</summary>
    public const int ErrorBitNumber = 20102;

    /// <summary>Error: a bit value other than 0 or 1.</summary>
    public const int ErrorBitData = 20104;

    /// <summary>Error: a request this face does not know.</summary>
    public const int ErrorNotSupported = 20001;

    private readonly VirtualIoDevice _device;
    private readonly CdioFaceOptions _options;
    private readonly CancellationTokenSource _stop = new();
    private readonly List<Task> _sessions = [];
    private TcpListener? _listener;
    private IEngineGateway? _engine;
    private Task? _accept;

    /// <summary>Creates the face.</summary>
    /// <param name="device">The IO bank.</param>
    /// <param name="options">Settings.</param>
    public CdioFace(VirtualIoDevice device, CdioFaceOptions options)
    {
        _device = device;
        _options = options;
    }

    /// <inheritdoc />
    public string Protocol => "cdio";

    /// <inheritdoc />
    public string Endpoint => $"{_options.Host}:{BoundPort}";

    /// <summary>The port actually listened on.</summary>
    public int BoundPort => (_listener?.LocalEndpoint as IPEndPoint)?.Port ?? _options.Port;

    /// <inheritdoc />
    public Task StartAsync(IEngineGateway engine, CancellationToken cancellationToken)
    {
        _engine = engine;
        _listener = new TcpListener(IPAddress.Parse(_options.Host), _options.Port);
        _listener.Start();
        _accept = AcceptLoopAsync();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        _listener?.Stop();
        if (_accept is not null)
        {
            await _accept.ConfigureAwait(false);
        }

        Task[] sessions;
        lock (_sessions)
        {
            sessions = [.. _sessions];
        }

        await Task.WhenAll(sessions).ConfigureAwait(false);
        _stop.Dispose();
    }

    /// <summary>Answers one request. Runs on the engine thread.</summary>
    /// <param name="device">The IO bank.</param>
    /// <param name="deviceName">The accepted device name.</param>
    /// <param name="request">The request line.</param>
    /// <returns>The reply line.</returns>
    public static string Answer(VirtualIoDevice device, string deviceName, string request)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(request);
        var parts = request.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return Ng(ErrorNotSupported);
        }

        var inPorts = (device.InputCount + 7) / 8;
        var outPorts = (device.OutputCount + 7) / 8;
        switch (parts[0])
        {
            case "HELLO":
                var name = parts.Length > 1 ? request[(request.IndexOf(' ', StringComparison.Ordinal) + 1)..] : string.Empty;
                return deviceName == "*" || string.Equals(name, deviceName, StringComparison.OrdinalIgnoreCase)
                    ? $"OK {inPorts} {outPorts}"
                    : Ng(ErrorDeviceName);
            case "INB" when Number(parts, 1) is { } bit:
                return bit < device.InputCount ? Ok(device.ReadInput(bit) ? 1 : 0) : Ng(ErrorBitNumber);
            case "ECHOB" when Number(parts, 1) is { } bit:
                return bit < device.OutputCount ? Ok(device.ReadOutput(bit) ? 1 : 0) : Ng(ErrorBitNumber);
            case "INP" when Number(parts, 1) is { } port:
                return port < inPorts ? Ok(Byte(device.InputCount, port, device.ReadInput)) : Ng(ErrorPortNumber);
            case "ECHOP" when Number(parts, 1) is { } port:
                return port < outPorts ? Ok(Byte(device.OutputCount, port, device.ReadOutput)) : Ng(ErrorPortNumber);
            case "OUTB" when Number(parts, 1) is { } bit && Number(parts, 2) is { } value:
                if (bit >= device.OutputCount)
                {
                    return Ng(ErrorBitNumber);
                }

                if (value > 1)
                {
                    return Ng(ErrorBitData);
                }

                device.SetOutput(bit, value == 1);
                return "OK";
            case "OUTP" when Number(parts, 1) is { } port && Number(parts, 2) is { } value && value <= 255:
                if (port >= outPorts)
                {
                    return Ng(ErrorPortNumber);
                }

                for (var i = 0; i < 8 && (port * 8) + i < device.OutputCount; i++)
                {
                    device.SetOutput((port * 8) + i, (value & (1 << i)) != 0);
                }

                return "OK";
            case "RESET":
                for (var i = 0; i < device.OutputCount; i++)
                {
                    device.SetOutput(i, false);
                }

                return "OK";
            default:
                return Ng(ErrorNotSupported);
        }
    }

    private static string Ok(int value) => "OK " + value.ToString(CultureInfo.InvariantCulture);

    private static string Ng(int code) => "NG " + code.ToString(CultureInfo.InvariantCulture);

    private static int? Number(string[] parts, int index) =>
        parts.Length > index && int.TryParse(parts[index].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    private static int Byte(int count, int port, Func<int, bool> read)
    {
        var value = 0;
        for (var i = 0; i < 8 && (port * 8) + i < count; i++)
        {
            value |= read((port * 8) + i) ? 1 << i : 0;
        }

        return value;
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

            var session = RunSessionAsync(client);
            lock (_sessions)
            {
                _sessions.RemoveAll(t => t.IsCompleted);
                _sessions.Add(session);
            }
        }
    }

    private async Task RunSessionAsync(TcpClient client)
    {
        var engine = _engine!;
        var description = client.Client.RemoteEndPoint?.ToString() ?? "?";
        engine.Post(() => _device.OnCdioClient(description, connected: true));
        try
        {
            using (client)
            {
                client.NoDelay = true;
                var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                while (!_stop.IsCancellationRequested)
                {
                    var line = await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false);
                    if (line is null)
                    {
                        break;
                    }

                    var reply = await engine.InvokeAsync(() => Answer(_device, _options.DeviceName, line.Trim()), _stop.Token).ConfigureAwait(false);
                    var bytes = Encoding.ASCII.GetBytes(reply + "\n");
                    await stream.WriteAsync(bytes, _stop.Token).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException)
        {
            // The program closed the board or exited.
        }

        engine.Post(() => _device.OnCdioClient(description, connected: false));
    }
}
