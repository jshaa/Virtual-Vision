using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using CommunityToolkit.Mvvm.Messaging;
using VirtualVision.Core.Configuration;
using VirtualVision.Core.Framing;
using VirtualVision.Core.Heartbeat;
using VirtualVision.Core.Messaging;
using VirtualVision.Core.Networking;
using VirtualVision.Core.Sequence;
using VirtualVision.Core.Sequence.States;
using VirtualVision.Core.Sessions;
using Xunit;

namespace VirtualVision.Core.Tests;

/// <summary>
/// One test per defect reproduced in docs/01-code-analysis.md (B2..B9, R10, R11). Uses real loopback sockets
/// because the legacy session type owns a TcpClient directly and cannot be faked.
/// </summary>
public sealed class KnownDefectRegressionTests
{
    private static readonly TimeProvider Clock = TimeProvider.System;

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private static TcpServerEndpoint Server(int port, SessionManager sm, IMessenger m, string id = "CMD") =>
        new(id, true, "127.0.0.1", port, sm, m, Clock);

    private static async Task<TcpClient> Dial(int port)
    {
        var c = new TcpClient();
        await c.ConnectAsync("127.0.0.1", port);
        await Task.Delay(80);
        return c;
    }

    private static async Task Tx(TcpClient c, string s)
    {
        var b = Encoding.UTF8.GetBytes(s + "\r\n");
        await c.GetStream().WriteAsync(b);
    }

    private static string Drain(TcpClient c)
    {
        var sb = new StringBuilder();
        var buf = new byte[4096];
        while (c.Available > 0)
        {
            var n = c.GetStream().Read(buf, 0, buf.Length);
            sb.Append(Encoding.UTF8.GetString(buf, 0, n));
        }

        return sb.ToString();
    }

    [Fact]
    public async Task B2_OneClientLeaving_KeepsEndpointConnected_AndSecondConnectDoesNotThrow()
    {
        var m = new WeakReferenceMessenger();
        var sm = new SessionManager();
        var endpointStates = new List<SessionState>();
        var recipient = new object();
        m.Register<SessionStateChangedMessage>(recipient, (_, msg) =>
        {
            if (msg.SessionId == Guid.Empty)
            {
                lock (endpointStates) { endpointStates.Add(msg.NewState); }
            }
        });

        var port = FreePort();
        var ep = Server(port, sm, m);
        await ep.ConnectAsync(CancellationToken.None);
        using var a = await Dial(port);
        using var b = await Dial(port);
        a.Close();
        await Task.Delay(150);

        Assert.Equal(SessionState.Connected, ep.State);
        lock (endpointStates) { Assert.Equal(new[] { SessionState.Connected }, endpointStates); }

        // The tab re-enabled Connect in the defective version; calling it must no longer throw.
        await ep.ConnectAsync(CancellationToken.None);
        using var c = await Dial(port);
        Assert.True(c.Connected);

        await ep.DisconnectAsync();
        GC.KeepAlive(recipient);
    }

    [Fact]
    public async Task B3_AbortDuringCalcDataDelay_DoesNotResurrectCycle()
    {
        var m = new WeakReferenceMessenger();
        var sm = new SessionManager();
        var seq = new SequenceStateMachine(m, sm, new SequenceOptions(), new SimulationOptions { CalcDataDelayMs = 400 }, Clock);
        await seq.StartAsync();
        var port = FreePort();
        var ep = Server(port, sm, m);
        await ep.ConnectAsync(CancellationToken.None);
        using var c = await Dial(port);

        await Tx(c, "PICKING_READY");
        await Task.Delay(80);
        await Tx(c, "ABORT");
        await Task.Delay(700);

        Assert.IsType<PickingReadyState>(seq.CurrentState);
        Assert.Equal(string.Empty, Drain(c));
        await ep.DisconnectAsync();
        GC.KeepAlive(seq);
    }

    [Fact]
    public async Task B4_SendFailure_DoesNotKillHeartbeatLoop()
    {
        var m = new WeakReferenceMessenger();
        var sm = new SessionManager();
        using var cts = new CancellationTokenSource();
        var hb = new HeartbeatService(new HeartbeatOptions { IntervalMs = 40, MissThreshold = 100 }, sm, m, Clock);
        hb.Start(new[] { "HB" }, cts.Token);

        // Force the race window "State == Connected but the socket is gone" deterministically.
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var brokenClient = new TcpClient();
        await brokenClient.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)l.LocalEndpoint).Port);
        using var peer = await l.AcceptTcpClientAsync();
        var broken = new ClientSession(brokenClient, "HB", m, true, Clock);
        sm.Register(broken);
        brokenClient.Close();
        await Task.Delay(200);
        sm.Unregister(broken.Id);

        var port = FreePort();
        var ep = Server(port, sm, m, "HB");
        await ep.ConnectAsync(CancellationToken.None);
        using var healthy = await Dial(port);
        await Task.Delay(400);

        Assert.Contains("PING", Drain(healthy));
        cts.Cancel();
        await ep.DisconnectAsync();
        l.Stop();
        GC.KeepAlive(hb);
    }

    [Fact]
    public async Task B5_ClientModeReconnects_DoNotLeakSessions()
    {
        var m = new WeakReferenceMessenger();
        var sm = new SessionManager();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var cts = new CancellationTokenSource();
        var accepted = 0;
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                TcpClient a;
                try { a = await listener.AcceptTcpClientAsync(); } catch { return; }
                Interlocked.Increment(ref accepted);
                await Task.Delay(20);
                a.Close();
            }
        });

        var ep = new TcpClientEndpoint("PLC", true, "127.0.0.1", port, sm, m, Clock, new RetryOptions { MaxAttempts = 3, DelayBetweenAttemptsMs = 10 });
        await ep.ConnectAsync(CancellationToken.None);
        await Task.Delay(1000);
        var held = sm.AllSessions.Count;
        var reconnects = Volatile.Read(ref accepted);
        await ep.DisconnectAsync();
        cts.Cancel();
        listener.Stop();

        Assert.True(reconnects >= 5, $"expected at least 5 reconnects, got {reconnects}");
        Assert.True(held <= 2, $"expected at most the live session plus one closing, held {held}");
    }

    private static async Task<bool> HungPrimaryClosed(bool otherClientPongs)
    {
        var m = new WeakReferenceMessenger();
        var sm = new SessionManager();
        using var cts = new CancellationTokenSource();
        var hb = new HeartbeatService(new HeartbeatOptions { IntervalMs = 50, MissThreshold = 3 }, sm, m, Clock);
        hb.Start(new[] { "HB" }, cts.Token);
        var port = FreePort();
        var ep = Server(port, sm, m, "HB");
        await ep.ConnectAsync(CancellationToken.None);
        using var primary = await Dial(port);
        var primarySession = sm.GetPrimarySession("HB");
        using var other = otherClientPongs ? await Dial(port) : null;
        var until = DateTime.UtcNow.AddMilliseconds(800);
        while (DateTime.UtcNow < until)
        {
            if (other != null)
            {
                await Tx(other, "PONG");
            }

            await Task.Delay(20);
        }

        var closed = primarySession.State != SessionState.Connected;
        cts.Cancel();
        await ep.DisconnectAsync();
        GC.KeepAlive(hb);
        return closed;
    }

    [Fact]
    public async Task B6_PongFromAnotherClient_DoesNotMaskHungPrimary()
    {
        Assert.True(await HungPrimaryClosed(otherClientPongs: false));
        Assert.True(await HungPrimaryClosed(otherClientPongs: true));
    }

    [Fact]
    public async Task B7_NonPrimaryClient_CannotDriveSequence()
    {
        var m = new WeakReferenceMessenger();
        var sm = new SessionManager();
        var seq = new SequenceStateMachine(m, sm, new SequenceOptions(), new SimulationOptions { CalcDataDelayMs = 0 }, Clock);
        await seq.StartAsync();
        var port = FreePort();
        var ep = Server(port, sm, m);
        await ep.ConnectAsync(CancellationToken.None);
        using var a = await Dial(port);
        using var b = await Dial(port);

        await Tx(b, "PICKING_READY");
        await Task.Delay(200);

        Assert.IsType<PickingReadyState>(seq.CurrentState);
        Assert.Equal(string.Empty, Drain(a));
        await ep.DisconnectAsync();
        GC.KeepAlive(seq);
    }

    [Fact]
    public async Task B8_CrLfToggle_AppliesToLiveSessions()
    {
        var m = new WeakReferenceMessenger();
        var sm = new SessionManager();
        var port = FreePort();
        var ep = Server(port, sm, m);
        await ep.ConnectAsync(CancellationToken.None);
        using var c = await Dial(port);

        ep.AutoAppendCrLf = false;
        await ep.SendToAllAsync("X");
        await Task.Delay(100);

        Assert.Equal("X", Drain(c));
        await ep.DisconnectAsync();
    }

    [Fact]
    public async Task B9_ServerBindsConfiguredHost()
    {
        var m = new WeakReferenceMessenger();
        var sm = new SessionManager();
        var factory = new EquipmentEndpointFactory(sm, m, Clock, new RetryOptions());
        var port = FreePort();
        var config = new EquipmentConfig { Id = "CMD", DisplayName = "CMD", Port = port, Host = "127.0.0.1", AutoAppendCrLf = true };
        var ep = factory.Create(config, EquipmentEndpointMode.Server);
        await ep.ConnectAsync(CancellationToken.None);

        var bound = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(e => e.Port == port).ToArray();

        await ep.DisconnectAsync();
        var only = Assert.Single(bound);
        Assert.Equal(IPAddress.Loopback, only.Address);
    }

    [Fact]
    public void R10_LineFramer_DropsOversizedLine_InsteadOfGrowingWithoutBound()
    {
        var framer = new LineFramer(maxLineBytes: 16);
        var noNewline = new byte[64];
        Array.Fill(noNewline, (byte)'x');

        Assert.Throws<InvalidDataException>(() => framer.Feed(noNewline, noNewline.Length).ToList());
    }
}
