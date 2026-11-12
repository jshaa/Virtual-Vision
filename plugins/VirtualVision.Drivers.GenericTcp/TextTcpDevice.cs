using System.Globalization;
using VirtualVision.Abstractions;

namespace VirtualVision.Drivers;

/// <summary>A manual-send shortcut.</summary>
public sealed class MacroOptions
{
    /// <summary>Button label.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Text to send.</summary>
    public string Payload { get; set; } = string.Empty;
}

/// <summary>Liveness check of the primary peer.</summary>
public sealed class HeartbeatSettings
{
    /// <summary>Time between pings.</summary>
    public double IntervalMs { get; set; } = 500;

    /// <summary>Consecutive unanswered pings that raise an alarm and close the session.</summary>
    public int MissThreshold { get; set; } = 3;

    /// <summary>Ping text.</summary>
    public string Ping { get; set; } = "PING";

    /// <summary>Expected reply text.</summary>
    public string Pong { get; set; } = "PONG";
}

/// <summary>A message the device answers by itself, such as a peer's PING.</summary>
public sealed class AutoReplyOptions
{
    /// <summary>The received text that triggers the reply, matched exactly.</summary>
    public string When { get; set; } = string.Empty;

    /// <summary>The text sent back.</summary>
    public string Send { get; set; } = string.Empty;
}

/// <summary>Settings of a text TCP device.</summary>
public sealed class TextTcpOptions
{
    /// <summary>Manual-send shortcuts.</summary>
    public List<MacroOptions> Macros { get; set; } = [];

    /// <summary>Heartbeat settings. Null disables the check.</summary>
    public HeartbeatSettings? Heartbeat { get; set; }

    /// <summary>
    /// Messages answered by the device itself, such as a heartbeat the peer sends every half second. Answered messages
    /// do not reach the scenario.
    /// </summary>
    public List<AutoReplyOptions> Replies { get; set; } = [];
}

/// <summary>
/// A device speaking a line-based text protocol, such as a vision-to-robot socket link. Only the oldest connected peer,
/// the primary, drives the device and receives its output: replies always reach the same peer that sent the request.
/// Supported faults: drop-inbound (the next messages are ignored), inbound-delay (Magnitude = ms),
/// disconnect-after-send (Magnitude = ms before closing), no-auto-reply (an automatic reply is not sent; Text limits it
/// to one received message), auto-reply-delay (Magnitude = ms; Text likewise), split-outbound (the next message sent is
/// written in pieces of Magnitude bytes, in half when 0, 50 ms apart; Text limits it to one message) and merge-outbound (the
/// next message sent is held and written in one write with the message after it, or alone after Magnitude ms, 1000 when
/// 0; Text likewise).
/// </summary>
public sealed class TextTcpDevice : VirtualDeviceBase, IMessageChannel, IManualControl
{
    private readonly TextTcpOptions _options;
    private readonly List<Peer> _peers = [];
    private ScheduleHandle _heartbeatTimer;
    private int _heartbeatMisses;
    private bool _awaitingPong;
    private long _txCount;
    private long _rxCount;

    /// <summary>Creates the device.</summary>
    /// <param name="id">Unique device id.</param>
    /// <param name="options">Settings.</param>
    public TextTcpDevice(string id, TextTcpOptions options)
        : base(id)
    {
        _options = options;
        var commands = new List<ManualCommand>
        {
            new("send", "송신", [new ManualParameter("payload", "내용")]),
            new("inject", "수신 시뮬레이션", [new ManualParameter("payload", "내용")]),
            new("reset", "알람 해제 및 재연결", []),
        };
        foreach (var macro in options.Macros)
        {
            commands.Add(new ManualCommand("macro:" + macro.Name, macro.Name, []));
        }

        ManualCommands = commands;
    }

    /// <inheritdoc />
    public event Action<string>? MessageReceived;

    /// <summary>Raised on the engine thread when an operator asks to reconnect. The face listens to this.</summary>
    public event Action? ReconnectRequested;

    /// <inheritdoc />
    public IReadOnlyList<ManualCommand> ManualCommands { get; }

    /// <summary>Number of connected peers.</summary>
    public int PeerCount => _peers.Count;

    /// <summary>The peer that drives the device, if any.</summary>
    public long? PrimaryPeerId => _peers.Count > 0 ? _peers[0].Id : null;

    /// <inheritdoc />
    public bool Send(string message)
    {
        if (_peers.Count == 0)
        {
            Context.Events.Publish("tcp.send-failed", message, SimEventSeverity.Warning);
            return false;
        }

        SendTo(_peers[0], message);
        return true;
    }

    /// <inheritdoc />
    public void InjectInbound(string message) => Accept(message);

    /// <summary>Records a new peer. Called by the face on the engine thread.</summary>
    /// <param name="peerId">Unique peer id.</param>
    /// <param name="description">Remote address, for display.</param>
    /// <param name="send">Queues text for this peer. Must not block.</param>
    /// <param name="close">Closes this peer's connection. Must not block.</param>
    public void OnPeerConnected(long peerId, string description, Action<string> send, Action<string> close) =>
        OnShapedPeerConnected(peerId, description, m => send(m.Text), close);

    /// <summary>
    /// Records a new peer whose connection can split and merge writes. Called by the face on the engine thread.
    /// </summary>
    /// <param name="peerId">Unique peer id.</param>
    /// <param name="description">Remote address, for display.</param>
    /// <param name="send">Queues a message for this peer, with how to write it. Must not block.</param>
    /// <param name="close">Closes this peer's connection. Must not block.</param>
    public void OnShapedPeerConnected(long peerId, string description, Action<OutboundMessage> send, Action<string> close)
    {
        _peers.Add(new Peer(peerId, description, send, close));
        Context.Events.Publish("tcp.connected", $"#{peerId}");
        if (_peers.Count == 1)
        {
            RestartHeartbeat();
        }
    }

    /// <summary>Records that a peer left. Called by the face on the engine thread.</summary>
    /// <param name="peerId">The peer's id.</param>
    /// <param name="reason">Why it left.</param>
    public void OnPeerDisconnected(long peerId, string reason)
    {
        var index = _peers.FindIndex(p => p.Id == peerId);
        if (index < 0)
        {
            return;
        }

        _peers.RemoveAt(index);
        Context.Events.Publish("tcp.disconnected", $"#{peerId} {reason}");
        if (index == 0)
        {
            RestartHeartbeat();
        }
    }

    /// <summary>Handles a line received from a peer. Called by the face on the engine thread.</summary>
    /// <param name="peerId">The peer's id.</param>
    /// <param name="message">The received text.</param>
    public void OnPeerMessage(long peerId, string message)
    {
        _rxCount++;
        var isPrimary = _peers.Count > 0 && _peers[0].Id == peerId;
        Context.Events.Publish(isPrimary ? "tcp.rx" : "tcp.rx-ignored", $"#{peerId} {message}");
        if (!isPrimary)
        {
            return;
        }

        if (_options.Heartbeat is { } heartbeat && message == heartbeat.Pong)
        {
            _awaitingPong = false;
            _heartbeatMisses = 0;
            return;
        }

        if (_options.Replies.Find(r => r.When == message) is { } reply)
        {
            AutoReply(_peers[0], message, reply.Send);
            return;
        }

        if (Context.Faults.TryFire("drop-inbound", out _))
        {
            return;
        }

        if (Context.Faults.TryFire("inbound-delay", out var delay))
        {
            Context.Scheduler.After(SimDuration.FromMilliseconds(delay!.Magnitude), () => Accept(message));
            return;
        }

        Accept(message);
    }

    /// <summary>Reports that an outbound connection could not be established. Called by the face on the engine thread.</summary>
    /// <param name="reason">Why the attempts failed.</param>
    public void OnConnectionFailed(string reason) => SetHealth(DeviceHealth.Alarm, reason);

    /// <inheritdoc />
    public override void Start()
    {
        base.Start();
        RestartHeartbeat();
    }

    /// <inheritdoc />
    public override void Stop()
    {
        Context.Scheduler.Cancel(_heartbeatTimer);
        base.Stop();
    }

    /// <inheritdoc />
    public override void Reset()
    {
        Context.Faults.Clear();
        _heartbeatMisses = 0;
        _awaitingPong = false;
        base.Reset();
        RestartHeartbeat();
        ReconnectRequested?.Invoke();
    }

    /// <inheritdoc />
    public string Execute(string commandId, IReadOnlyDictionary<string, string> arguments)
    {
        switch (commandId)
        {
            case "send":
                return Send(arguments["payload"]) ? "송신됨" : "연결된 상대가 없습니다";
            case "inject":
                InjectInbound(arguments["payload"]);
                return "주입됨";
            case "reset":
                Reset();
                return "리셋됨";
        }

        if (commandId.StartsWith("macro:", StringComparison.Ordinal))
        {
            var name = commandId["macro:".Length..];
            var macro = _options.Macros.Find(m => m.Name == name) ?? throw new ArgumentException($"Unknown macro '{name}'.", nameof(commandId));
            return Send(macro.Payload) ? "송신됨" : "연결된 상대가 없습니다";
        }

        throw new ArgumentException($"Unknown command '{commandId}'.", nameof(commandId));
    }

    /// <inheritdoc />
    public override DeviceSnapshot CaptureSnapshot()
    {
        return new DeviceSnapshot(Id, Health,
        [
            new("접속 수", _peers.Count.ToString(CultureInfo.InvariantCulture)),
            new("주 상대", _peers.Count > 0 ? _peers[0].Description : "-"),
            new("송신", _txCount.ToString(CultureInfo.InvariantCulture)),
            new("수신", _rxCount.ToString(CultureInfo.InvariantCulture)),
        ]);
    }

    private void Accept(string message)
    {
        MessageReceived?.Invoke(message);
    }

    // Faults on automatic replies are separate from drop-inbound and inbound-delay, so a peer's steady heartbeat does
    // not use up a fault meant for the scenario's messages, and the reverse.
    private void AutoReply(Peer peer, string received, string reply)
    {
        if (Targets("no-auto-reply", received) && Context.Faults.TryFire("no-auto-reply", out _))
        {
            return;
        }

        if (Targets("auto-reply-delay", received) && Context.Faults.TryFire("auto-reply-delay", out var delay))
        {
            Context.Scheduler.After(SimDuration.FromMilliseconds(delay!.Magnitude), () =>
            {
                if (_peers.Contains(peer))
                {
                    SendTo(peer, reply);
                }
            });
            return;
        }

        SendTo(peer, reply);
    }

    private bool Targets(string kind, string received)
    {
        foreach (var fault in Context.Faults.Armed)
        {
            if (fault.Kind == kind)
            {
                return string.IsNullOrEmpty(fault.Text) || fault.Text == received;
            }
        }

        return false;
    }

    private void SendTo(Peer peer, string message)
    {
        _txCount++;
        Context.Events.Publish("tcp.tx", $"#{peer.Id} {message}");
        peer.Send(Shape(peer, message));

        // The connection drops right after a message, as when the real host crashes or a cable is pulled mid-sequence.
        // A short pause first (magnitude in ms, 100 by default) lets the message itself reach the peer.
        if (Context.Faults.TryFire("disconnect-after-send", out var drop))
        {
            var afterMs = drop!.Magnitude > 0 ? drop.Magnitude : 100;
            Context.Scheduler.After(SimDuration.FromMilliseconds(afterMs), () =>
            {
                Context.Events.Publish("tcp.fault-disconnect", $"#{peer.Id}", SimEventSeverity.Warning);
                peer.Close("주입한 연결 끊김" /* NoLoc: recorded in the trace, identical in every language */);
            });
        }
    }

    // Decided here, on the engine thread, so whether a message is split or merged follows the seed like every other fault.
    private OutboundMessage Shape(Peer peer, string message)
    {
        if (Targets("split-outbound", message) && Context.Faults.TryFire("split-outbound", out var split))
        {
            Context.Events.Publish("tcp.fault-split", $"#{peer.Id} {message}", SimEventSeverity.Warning);
            return new OutboundMessage(message, Split: true, PieceBytes: (int)split!.Magnitude);
        }

        if (Targets("merge-outbound", message) && Context.Faults.TryFire("merge-outbound", out var merge))
        {
            Context.Events.Publish("tcp.fault-merge", $"#{peer.Id} {message}", SimEventSeverity.Warning);
            return new OutboundMessage(message, Merge: true, MergeWaitMs: merge!.Magnitude > 0 ? (int)merge.Magnitude : 1000);
        }

        return new OutboundMessage(message);
    }

    /// <summary>Reports a message the connection's framing could not encode, so it was not sent. Called on the engine thread.</summary>
    /// <param name="message">The message.</param>
    /// <param name="reason">Why it could not be encoded.</param>
    public void OnSendRejected(string message, string reason) =>
        Context.Events.Publish("tcp.send-rejected", $"{message} ({reason})", SimEventSeverity.Warning);

    private void RestartHeartbeat()
    {
        Context.Scheduler.Cancel(_heartbeatTimer);
        _heartbeatMisses = 0;
        _awaitingPong = false;
        if (_options.Heartbeat is { } heartbeat && Health == DeviceHealth.Running && _peers.Count > 0)
        {
            _heartbeatTimer = Context.Scheduler.After(SimDuration.FromMilliseconds(heartbeat.IntervalMs), HeartbeatTick);
        }
    }

    private void HeartbeatTick()
    {
        var heartbeat = _options.Heartbeat!;
        if (_peers.Count == 0 || Health != DeviceHealth.Running)
        {
            return;
        }

        var primary = _peers[0];
        if (_awaitingPong)
        {
            _heartbeatMisses++;
            if (_heartbeatMisses >= heartbeat.MissThreshold)
            {
                var reason = $"하트비트 {heartbeat.MissThreshold}회 연속 미수신";
                SetHealth(DeviceHealth.Alarm, reason);
                primary.Close(reason);
                return;
            }
        }

        _awaitingPong = true;
        SendTo(primary, heartbeat.Ping);
        _heartbeatTimer = Context.Scheduler.After(SimDuration.FromMilliseconds(heartbeat.IntervalMs), HeartbeatTick);
    }

    private sealed record Peer(long Id, string Description, Action<OutboundMessage> Send, Action<string> Close);
}
