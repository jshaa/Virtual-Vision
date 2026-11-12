using System.Net;
using System.Text.Json.Nodes;
using VirtualVision.Application.Projects;
using VirtualVision.Application.Running;
using Xunit;

namespace VirtualVision.Application.Tests;

/// <summary>Why a program can or cannot reach a virtual device, without touching the real network.</summary>
public sealed class ConnectionCheckTests
{
    private sealed class FakeNetwork : INetworkProbe
    {
        public HashSet<int> Taken { get; } = [];

        public List<IPEndPoint> Listening { get; } = [];

        public List<(IPEndPoint Local, IPEndPoint Remote)> Open { get; } = [];

        public bool IsFree(IPAddress address, int port) => !Taken.Contains(port);

        public IReadOnlyList<IPEndPoint> Listeners() => Listening;

        public IReadOnlyList<(IPEndPoint Local, IPEndPoint Remote)> Connections() => Open;

        public IReadOnlyList<IPAddress> LocalAddresses() => [IPAddress.Loopback, IPAddress.Parse("192.168.0.10")];
    }

    private static ConnectionTarget Plc(string host = "127.0.0.1", int port = 1502) => new("plc1", "modbus-tcp", host, port, true);

    private static IPEndPoint Ep(string text) => IPEndPoint.Parse(text);

    [Fact]
    public void Targets_AreEachFace_AndTheGrpcApi_WithProtocolDefaults()
    {
        var project = new ProjectDefinition
        {
            Devices =
            [
                new DeviceDefinition { Id = "plc1", Type = "plc.modbus", Faces = [new FaceDefinition { Protocol = "modbus-tcp", Settings = JsonNode.Parse("""{ "host": "0.0.0.0", "port": 1503 }""")!.AsObject() }] },
                new DeviceDefinition { Id = "plc2", Type = "plc.melsec", Faces = [new FaceDefinition { Protocol = "mc-protocol" }] },
                new DeviceDefinition { Id = "robot", Type = "tcp.text", Faces = [new FaceDefinition { Protocol = "text-tcp", Settings = JsonNode.Parse("""{ "mode": "client", "port": 30001 }""")!.AsObject() }] },
                new DeviceDefinition { Id = "cam", Type = "camera.virtual" },
            ],
        };

        var targets = ConnectionCheck.Targets(project, 50051);

        Assert.Equal(
            ["gRPC grpc 127.0.0.1:50051 True", "plc1 modbus-tcp 0.0.0.0:1503 True", "plc2 mc-protocol 127.0.0.1:5000 True", "robot text-tcp 127.0.0.1:30001 False"],
            targets.Select(t => $"{t.Device} {t.Protocol} {t.Address} {t.Listens}"));
    }

    [Fact]
    public void BeforeARun_APortHeldByAnotherProgram_IsAProblem()
    {
        var network = new FakeNetwork();
        network.Taken.Add(1502);

        var findings = ConnectionCheck.Run([Plc(), Plc(port: 1503)], running: false, network);

        Assert.Equal(ConnectionLevel.Problem, findings[0].Level);
        Assert.Contains("다른 프로그램", findings[0].State, StringComparison.Ordinal);
        Assert.Equal(ConnectionLevel.Ok, findings[1].Level);
    }

    [Fact]
    public void AnAddressThatIsNotThisPcs_IsAProblem_AndListsThisPcsAddresses()
    {
        var finding = ConnectionCheck.Run([Plc("10.9.9.9")], running: false, new FakeNetwork())[0];

        Assert.Equal(ConnectionLevel.Problem, finding.Level);
        Assert.Contains("192.168.0.10", finding.Advice, StringComparison.Ordinal);
    }

    [Fact]
    public void ListeningOnTheNetwork_MentionsTheFirewall_WithoutChangingIt()
    {
        var finding = ConnectionCheck.Run([Plc("0.0.0.0")], running: false, new FakeNetwork())[0];

        Assert.Equal(ConnectionLevel.Info, finding.Level);
        Assert.Contains("netsh advfirewall", finding.Advice, StringComparison.Ordinal);
        Assert.Contains("localport=1502", finding.Advice, StringComparison.Ordinal);
    }

    [Fact]
    public void DuringARun_ShowsWhoIsConnected_OrThatNobodyIs_OrThatNothingListens()
    {
        var network = new FakeNetwork();
        network.Listening.Add(Ep("127.0.0.1:1502"));
        network.Listening.Add(Ep("127.0.0.1:1503"));
        network.Open.Add((Ep("127.0.0.1:1502"), Ep("127.0.0.1:61000")));

        var findings = ConnectionCheck.Run([Plc(), Plc(port: 1503), Plc(port: 1504)], running: true, network);

        Assert.Equal(ConnectionLevel.Ok, findings[0].Level);
        Assert.Contains("127.0.0.1:61000", findings[0].State, StringComparison.Ordinal);
        Assert.Equal(ConnectionLevel.Info, findings[1].Level);
        Assert.Contains("127.0.0.1:1503", findings[1].Advice, StringComparison.Ordinal);
        Assert.Equal(ConnectionLevel.Problem, findings[2].Level);
    }

    [Fact]
    public void TwoDevicesOnOnePort_IsAProblem()
    {
        var findings = ConnectionCheck.Run([Plc(), new ConnectionTarget("plc2", "mc-protocol", "127.0.0.1", 1502, true)], running: false, new FakeNetwork());

        Assert.Contains(findings, f => f.Level == ConnectionLevel.Problem && f.State.Contains("plc1, plc2", StringComparison.Ordinal));
    }

    [Fact]
    public void ADeviceThatConnectsOut_WarnsWhenItsPeerIsNotListening()
    {
        var robot = new ConnectionTarget("robot", "text-tcp", "127.0.0.1", 30001, false);
        var network = new FakeNetwork();

        Assert.Equal(ConnectionLevel.Warning, ConnectionCheck.Run([robot], running: false, network)[0].Level);
        network.Listening.Add(Ep("127.0.0.1:30001"));
        network.Open.Add((Ep("127.0.0.1:52000"), Ep("127.0.0.1:30001")));
        Assert.Equal(ConnectionLevel.Ok, ConnectionCheck.Run([robot], running: true, network)[0].Level);
    }

    [Fact]
    public void MxComponent_IsCheckedAgainstTheProjectsMitsubishiPlc()
    {
        var plc = new ConnectionTarget("plc1", "mc-protocol", "127.0.0.1", 5000, true);
        var network = new FakeNetwork();

        var notInstalled = ConnectionCheck.Run([plc], false, network, new MxRoutes(false, []))[^1];
        var elsewhere = ConnectionCheck.Run([plc], false, network, MxRoutes.Parse(true, "; comment\r\n[default]\r\nendpoint=127.0.0.1:5001\r\n"))[^1];
        var here = ConnectionCheck.Run([plc], false, network, MxRoutes.Parse(true, "[default]\nendpoint=127.0.0.1:5000\n[station]\n2=127.0.0.1:5000\n"))[^1];

        Assert.Equal(ConnectionLevel.Info, notInstalled.Level);
        // Nothing to install: a run connects MX Component programs by itself.
        Assert.Contains("자동", notInstalled.Advice, StringComparison.Ordinal);
        Assert.DoesNotContain("vv mx install", notInstalled.Advice, StringComparison.Ordinal);
        Assert.Equal(ConnectionLevel.Warning, elsewhere.Level);
        Assert.Contains("--endpoint 127.0.0.1:5000", elsewhere.Advice, StringComparison.Ordinal);
        Assert.Equal(ConnectionLevel.Ok, here.Level);
        Assert.Equal("mx-component", here.Target.Protocol);
    }

    [Fact]
    public void ProjectsWithoutAMitsubishiPlc_GetNoMxRow()
    {
        var findings = ConnectionCheck.Run([Plc()], false, new FakeNetwork(), new MxRoutes(false, []));

        Assert.Single(findings);
    }

    [Fact]
    public void Description_IsOneLinePerFinding_ForProblemReports()
    {
        var text = ConnectionCheck.Describe(ConnectionCheck.Run([Plc(), Plc("10.9.9.9", 1600)], false, new FakeNetwork()));

        Assert.Equal(2, text.Split(Environment.NewLine).Length);
        Assert.StartsWith("[Ok] plc1 modbus-tcp 127.0.0.1:1502", text, StringComparison.Ordinal);
    }
}
