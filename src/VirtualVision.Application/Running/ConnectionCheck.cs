using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using VirtualVision.Application.Projects;
using VirtualVision.Infrastructure.Localization;

namespace VirtualVision.Application.Running;

/// <summary>How a connection point looks.</summary>
public enum ConnectionLevel
{
    /// <summary>Working, or ready to work.</summary>
    Ok,

    /// <summary>Nothing wrong; something to know.</summary>
    Info,

    /// <summary>Likely to stop a program from connecting.</summary>
    Warning,

    /// <summary>Will stop a program from connecting.</summary>
    Problem,
}

/// <summary>One place a program connects to, or that a device connects out to.</summary>
/// <param name="Device">The device id, or "gRPC" for the external program API.</param>
/// <param name="Protocol">The protocol, such as modbus-tcp.</param>
/// <param name="Host">The address it listens on, or connects to.</param>
/// <param name="Port">The TCP port.</param>
/// <param name="Listens">True when programs connect to it; false when the device connects out (text-tcp client mode).</param>
public sealed record ConnectionTarget(string Device, string Protocol, string Host, int Port, bool Listens)
{
    /// <summary>host:port, for display.</summary>
    public string Address => $"{Host}:{Port.ToString(CultureInfo.InvariantCulture)}";
}

/// <summary>What the check found for one connection point.</summary>
/// <param name="Target">The connection point.</param>
/// <param name="Level">How it looks.</param>
/// <param name="State">What is going on, in a few words.</param>
/// <param name="Advice">What to do about it, or empty.</param>
public sealed record ConnectionFinding(ConnectionTarget Target, ConnectionLevel Level, string State, string Advice);

/// <summary>Where the MX Component replacement sends programs, read from its mxshim.ini.</summary>
/// <param name="Installed">True when programs asking for MX Component get the replacement.</param>
/// <param name="Endpoints">host:port of the default route and each station route.</param>
public sealed record MxRoutes(bool Installed, IReadOnlyList<string> Endpoints)
{
    /// <summary>Reads the routes from mxshim.ini text: the default endpoint and the [station] lines.</summary>
    /// <param name="installed">Whether the replacement is registered.</param>
    /// <param name="iniText">The file's text, or null when there is none.</param>
    /// <returns>The routes.</returns>
    public static MxRoutes Parse(bool installed, string? iniText)
    {
        var endpoints = new List<string>();
        foreach (var raw in (iniText ?? string.Empty).Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line[0] is ';' or '[')
            {
                continue;
            }

            var equals = line.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0)
            {
                endpoints.Add(line[(equals + 1)..].Trim());
            }
        }

        return new MxRoutes(installed, endpoints);
    }
}

/// <summary>The network state the check reads. Abstract so the check is tested without opening ports.</summary>
public interface INetworkProbe
{
    /// <summary>True when a listener could be opened on the address and port now, so nothing else holds it.</summary>
    /// <param name="address">The address.</param>
    /// <param name="port">The port.</param>
    /// <returns>True when free.</returns>
    bool IsFree(IPAddress address, int port);

    /// <summary>Ports something on this PC listens on.</summary>
    /// <returns>The listening endpoints.</returns>
    IReadOnlyList<IPEndPoint> Listeners();

    /// <summary>Open TCP connections on this PC.</summary>
    /// <returns>Local and remote endpoint of each.</returns>
    IReadOnlyList<(IPEndPoint Local, IPEndPoint Remote)> Connections();

    /// <summary>The addresses of this PC.</summary>
    /// <returns>The addresses.</returns>
    IReadOnlyList<IPAddress> LocalAddresses();
}

/// <summary>Reads the real network state of this PC. Read-only: nothing is changed, firewall rules included.</summary>
public sealed class SystemNetworkProbe : INetworkProbe
{
    /// <inheritdoc />
    public bool IsFree(IPAddress address, int port)
    {
        try
        {
            var listener = new TcpListener(address, port);
            listener.Server.ExclusiveAddressUse = true;
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<IPEndPoint> Listeners() => IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners();

    /// <inheritdoc />
    public IReadOnlyList<(IPEndPoint Local, IPEndPoint Remote)> Connections() =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections()
            .Where(c => c.State == TcpState.Established)
            .Select(c => (c.LocalEndPoint, c.RemoteEndPoint))
            .ToList();

    /// <inheritdoc />
    public IReadOnlyList<IPAddress> LocalAddresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(a => a.Address))
                .ToList();
        }
        catch (NetworkInformationException)
        {
            return [IPAddress.Loopback];
        }
    }
}

/// <summary>
/// Explains why a program cannot reach a virtual device, before or during a run: the port is taken by another program,
/// the address is not this PC's, nothing listens, a remote program needs a firewall rule, MX Component programs are
/// routed elsewhere. It reads only; it never changes the network, the firewall or the registry.
/// </summary>
public static class ConnectionCheck
{
    /// <summary>The connection points of a project: each device face, and the gRPC API.</summary>
    /// <param name="project">The project.</param>
    /// <param name="bridgePort">The gRPC port from the settings.</param>
    /// <returns>The connection points.</returns>
    public static IReadOnlyList<ConnectionTarget> Targets(ProjectDefinition project, int bridgePort)
    {
        ArgumentNullException.ThrowIfNull(project);
        var targets = new List<ConnectionTarget> { new("gRPC", "grpc", "127.0.0.1", bridgePort, true) };
        foreach (var device in project.Devices)
        {
            foreach (var face in device.Faces)
            {
                var settings = face.Settings;
                string? Text(string name) => settings?[name]?.ToString();
                var host = Text("host") ?? "127.0.0.1";
                var port = int.TryParse(Text("port"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var p) ? p : DefaultPort(face.Protocol);
                var listens = !string.Equals(Text("mode"), "client", StringComparison.OrdinalIgnoreCase);
                if (port > 0)
                {
                    targets.Add(new ConnectionTarget(device.Id, face.Protocol, host, port, listens));
                }
            }
        }

        return targets;
    }

    /// <summary>Checks each connection point.</summary>
    /// <param name="targets">The connection points.</param>
    /// <param name="running">True while a run serves them; false to check before starting.</param>
    /// <param name="probe">Reads the network.</param>
    /// <param name="mx">The MX Component routes, or null when the project has no MC protocol device or MX is not checked.</param>
    /// <returns>One finding per connection point, then any MX finding.</returns>
    public static IReadOnlyList<ConnectionFinding> Run(IReadOnlyList<ConnectionTarget> targets, bool running, INetworkProbe probe, MxRoutes? mx = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(probe);
        var listeners = probe.Listeners();
        var connections = probe.Connections();
        var local = probe.LocalAddresses();
        var findings = new List<ConnectionFinding>();
        foreach (var target in targets)
        {
            findings.Add(target.Listens ? CheckListening(target, running, probe, listeners, connections, local) : CheckOutgoing(target, running, listeners, connections, local));
        }

        var duplicates = targets.Where(t => t.Listens).GroupBy(t => t.Port).Where(g => g.Count() > 1);
        foreach (var group in duplicates)
        {
            var first = group.First();
            findings.Add(new ConnectionFinding(first, ConnectionLevel.Problem,
                Loc.F("포트 {0}를 여러 장비가 씁니다: {1}", group.Key, string.Join(", ", group.Select(t => t.Device))),
                Loc.T("장비마다 다른 포트를 지정하세요.")));
        }

        if (mx is not null && targets.FirstOrDefault(t => t.Protocol == "mc-protocol") is { } plc)
        {
            findings.Add(CheckMx(plc, targets, mx));
        }

        return findings;
    }

    /// <summary>The findings as text, for copying into a problem report.</summary>
    /// <param name="findings">The findings.</param>
    /// <returns>One line per finding.</returns>
    public static string Describe(IEnumerable<ConnectionFinding> findings)
    {
        ArgumentNullException.ThrowIfNull(findings);
        return string.Join(Environment.NewLine, findings.Select(f =>
            $"[{f.Level}] {f.Target.Device} {f.Target.Protocol} {f.Target.Address}: {f.State}" + (f.Advice.Length > 0 ? " -> " + f.Advice : string.Empty)));
    }

    private static ConnectionFinding CheckListening(ConnectionTarget target, bool running, INetworkProbe probe, IReadOnlyList<IPEndPoint> listeners, IReadOnlyList<(IPEndPoint Local, IPEndPoint Remote)> connections, IReadOnlyList<IPAddress> local)
    {
        if (!TryAddress(target.Host, out var address))
        {
            return new ConnectionFinding(target, ConnectionLevel.Problem, Loc.T("주소를 읽을 수 없습니다"), Loc.T("127.0.0.1 같은 IP 주소를 지정하세요."));
        }

        if (!IsLocal(address, local))
        {
            return new ConnectionFinding(target, ConnectionLevel.Problem, Loc.T("이 PC의 주소가 아닙니다"),
                Loc.F("이 PC의 주소({0}) 중 하나나 127.0.0.1, 0.0.0.0을 지정하세요.", string.Join(", ", local.Where(a => a.AddressFamily == AddressFamily.InterNetwork))));
        }

        var listening = listeners.Any(l => l.Port == target.Port && (l.Address.Equals(address) || l.Address.Equals(IPAddress.Any) || address.Equals(IPAddress.Any)));
        var remote = !IPAddress.IsLoopback(address);
        var firewall = remote
            ? Loc.F("다른 PC의 프로그램이 접속하려면 Windows 방화벽에서 TCP {0} 포트를 허용해야 합니다 (관리자: netsh advfirewall firewall add rule name=\"VirtualVision {0}\" dir=in action=allow protocol=TCP localport={0}).", target.Port)
            : string.Empty;
        if (!running)
        {
            return probe.IsFree(address, target.Port)
                ? new ConnectionFinding(target, remote ? ConnectionLevel.Info : ConnectionLevel.Ok, Loc.T("포트 사용 가능"), firewall)
                : new ConnectionFinding(target, ConnectionLevel.Problem, Loc.T("다른 프로그램이 이 포트를 쓰고 있습니다"),
                    Loc.T("그 프로그램(실제 장비용 프로그램, 다른 VirtualVision 등)을 끄거나 다른 포트를 지정하세요."));
        }

        if (!listening)
        {
            return new ConnectionFinding(target, ConnectionLevel.Problem, Loc.T("대기하고 있지 않습니다"), Loc.T("알람 탭에서 시작 실패 원인을 확인하세요."));
        }

        var clients = connections.Where(c => c.Local.Port == target.Port).Select(c => c.Remote.ToString()).Distinct().ToList();
        return clients.Count > 0
            ? new ConnectionFinding(target, ConnectionLevel.Ok, Loc.F("접속 {0}개: {1}", clients.Count, string.Join(", ", clients)), string.Empty)
            : new ConnectionFinding(target, ConnectionLevel.Info, Loc.T("대기 중, 접속한 프로그램 없음"),
                (Loc.F("프로그램의 접속 주소를 {0}로 맞추세요.", target.Address) + " " + firewall).Trim());
    }

    private static ConnectionFinding CheckOutgoing(ConnectionTarget target, bool running, IReadOnlyList<IPEndPoint> listeners, IReadOnlyList<(IPEndPoint Local, IPEndPoint Remote)> connections, IReadOnlyList<IPAddress> local)
    {
        var onThisPc = TryAddress(target.Host, out var address) && IsLocal(address, local);
        if (running && connections.Any(c => c.Remote.Port == target.Port && (!onThisPc || IPAddress.IsLoopback(c.Remote.Address) || c.Remote.Address.Equals(address))))
        {
            return new ConnectionFinding(target, ConnectionLevel.Ok, Loc.T("상대 프로그램에 연결됨"), string.Empty);
        }

        if (onThisPc && !listeners.Any(l => l.Port == target.Port))
        {
            return new ConnectionFinding(target, ConnectionLevel.Warning, Loc.T("상대 프로그램이 대기하고 있지 않습니다"),
                Loc.F("이 장비는 {0}에 접속합니다. 상대 프로그램을 먼저 실행하세요.", target.Address));
        }

        return new ConnectionFinding(target, ConnectionLevel.Info, running ? Loc.T("연결 시도 중") : Loc.T("실행하면 접속합니다"),
            onThisPc ? string.Empty : Loc.F("{0}에 네트워크로 닿는지 확인하세요.", target.Address));
    }

    private static ConnectionFinding CheckMx(ConnectionTarget plc, IReadOnlyList<ConnectionTarget> targets, MxRoutes mx)
    {
        var target = plc with { Protocol = "mx-component" };
        if (!mx.Installed)
        {
            return new ConnectionFinding(target, ConnectionLevel.Info, Loc.T("MX Component: 실행하면 연결"),
                Loc.T("실행하는 동안 MX Component를 쓰는 프로그램을 이 가상 PLC에 자동으로 연결하고, 실행이 끝나면 해제합니다."));
        }

        var served = targets.Where(t => t.Protocol == "mc-protocol").Select(t => t.Port).ToHashSet();
        var wrong = mx.Endpoints.Where(e => !int.TryParse(e[(e.LastIndexOf(':') + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) || !served.Contains(port)).ToList();
        return wrong.Count == 0
            ? new ConnectionFinding(target, ConnectionLevel.Ok, Loc.F("MX Component 호출이 가상 PLC로 갑니다 ({0})", string.Join(", ", mx.Endpoints)), string.Empty)
            : new ConnectionFinding(target, ConnectionLevel.Warning, Loc.F("MX Component 연결 설정의 {0}에는 이 프로젝트의 PLC가 없습니다", string.Join(", ", wrong)),
                Loc.F("vv mx install --endpoint {0}으로 연결 설정을 맞추세요.", plc.Address));
    }

    private static int DefaultPort(string protocol) => protocol switch
    {
        "modbus-tcp" => 1502,
        "mc-protocol" => 5000,
        "text-tcp" => 30000,
        _ => 0,
    };

    private static bool TryAddress(string host, out IPAddress address)
    {
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            address = IPAddress.Loopback;
            return true;
        }

        return IPAddress.TryParse(host, out address!);
    }

    private static bool IsLocal(IPAddress address, IReadOnlyList<IPAddress> local) =>
        IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) || local.Any(a => a.Equals(address));
}
