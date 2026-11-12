using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using VirtualVision.Abstractions;
using VirtualVision.Drivers;
using VirtualVision.Engine;
using Xunit;

namespace VirtualVision.Drivers.Tests;

/// <summary>Carries the regression coverage of the legacy Core tests (B2, B4-B9, R10) over to the replacement driver.</summary>
public sealed class GenericTcpTests
{
    private sealed class Harness : IAsyncDisposable
    {
        public SimulationEngine Engine { get; } = new();

        public DeviceHost Host { get; }

        public TextTcpDevice Device { get; }

        public TextTcpFace Face { get; }

        public List<string> Received { get; } = [];

        public Harness(TextTcpOptions? options = null, TextTcpFaceOptions? faceOptions = null)
        {
            Host = new DeviceHost(Engine);
            Device = new TextTcpDevice("cmd", options ?? new TextTcpOptions());
            Face = new TextTcpFace(Device, faceOptions ?? new TextTcpFaceOptions { Port = 0 });
            Device.MessageReceived += m =>
            {
                lock (Received)
                {
                    Received.Add(m);
                }
            };
            Host.Add(Device, [Face]);
            Host.StartDevices();
        }

        public async Task<Harness> Started()
        {
            Assert.Empty(await Host.StartFacesAsync());
            Engine.Start(ClockMode.RealTime);
            return this;
        }

        public async Task<TcpClient> Dial()
        {
            var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, Face.BoundPort);
            var before = client;
            await Eventually(() => On(() => Device.PeerCount > 0));
            return before;
        }

        public Task<T> OnAsync<T>(Func<T> work) => Engine.InvokeAsync(work);

        public T On<T>(Func<T> work) => Engine.InvokeAsync(work).GetAwaiter().GetResult();

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await Engine.StopAsync();
            Engine.Dispose();
        }
    }

    private static async Task Eventually(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The condition did not become true in time.");
            }

            await Task.Delay(10);
        }
    }

    private static async Task Tx(TcpClient client, string text) => await client.GetStream().WriteAsync(Encoding.UTF8.GetBytes(text + "\r\n"));

    private static async Task<string> ReadSome(TcpClient client, int waitMs = 300)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(waitMs);
        var text = new StringBuilder();
        var buffer = new byte[1024];
        while (DateTime.UtcNow < deadline)
        {
            if (client.Available > 0)
            {
                var read = await client.GetStream().ReadAsync(buffer);
                text.Append(Encoding.UTF8.GetString(buffer, 0, read));
            }

            await Task.Delay(5);
        }

        return text.ToString();
    }

    /// <summary>A record like a C# [StructLayout(Sequential)] class sent as is: three ints, a 16-byte name, an int.</summary>
    private static List<StructField> Record() =>
    [
        new() { Name = "messageIndex" },
        new() { Name = "status", Default = "0" },
        new() { Name = "index1", Default = "-1" },
        new() { Name = "recipeName", Type = "text", Length = 16 },
        new() { Name = "defect", Default = "0" },
    ];

    [Fact]
    public void StructFramer_WritesTheExactBytes_AndShowsOnlyFieldsAwayFromTheirDefault()
    {
        var framer = new StructMessageFramer(Record());

        var bytes = framer.Encode("messageIndex=2;index1=7;recipeName=AB");

        Assert.Equal(32, framer.FrameLength);
        Assert.Equal(32, bytes.Length);
        Assert.Equal(2, BitConverter.ToInt32(bytes, 0));
        Assert.Equal(0, BitConverter.ToInt32(bytes, 4));
        Assert.Equal(7, BitConverter.ToInt32(bytes, 8));
        Assert.Equal("AB", Encoding.UTF8.GetString(bytes, 12, 16).TrimEnd('\0'));
        Assert.Equal(["messageIndex=2;index1=7;recipeName=AB"], framer.Feed(bytes));
        Assert.Equal(["messageIndex=0;index1=0"], framer.Feed(new byte[32]));
        Assert.Equal(["messageIndex=0"], framer.Feed(framer.Encode(string.Empty)));
    }

    [Fact]
    public void StructFramer_JoinsSplitRecords_AndSplitsJoinedOnes()
    {
        var framer = new StructMessageFramer(Record());
        var two = framer.Encode("messageIndex=1").Concat(framer.Encode("messageIndex=3;defect=5")).ToArray();

        Assert.Empty(framer.Feed(two.AsSpan(0, 20)));
        Assert.Equal(["messageIndex=1"], framer.Feed(two.AsSpan(20, 30)));
        Assert.Equal(["messageIndex=3;defect=5"], framer.Feed(two.AsSpan(50)));
    }

    [Fact]
    public void StructFramer_ReadsA536ByteRecord_LikeTheOneAWindowsProgramSends()
    {
        var fields = new List<StructField>
        {
            new() { Name = "messageIndex" },
            new() { Name = "status" },
            new() { Name = "index1", Default = "-1" },
            new() { Name = "recipeName", Type = "text", Length = 512 },
            new() { Name = "defectResult", Default = "0" },
            new() { Name = "reviewX", Default = "-1" },
            new() { Name = "reviewY", Default = "-1" },
        };
        var framer = new StructMessageFramer(fields);
        var record = new byte[536];
        BitConverter.GetBytes(3).CopyTo(record, 0);
        BitConverter.GetBytes(1).CopyTo(record, 4);
        BitConverter.GetBytes(-1).CopyTo(record, 8);
        BitConverter.GetBytes(-1).CopyTo(record, 528);
        BitConverter.GetBytes(-1).CopyTo(record, 532);

        Assert.Equal(536, framer.FrameLength);
        Assert.Equal(["messageIndex=3;status=1"], framer.Feed(record));
        Assert.Equal(record, framer.Encode("messageIndex=3;status=1"));

        // A message number of 0 is a real message, so a number without a stated default always shows.
        BitConverter.GetBytes(0).CopyTo(record, 0);
        Assert.Equal(["messageIndex=0;status=1"], framer.Feed(record));
    }

    [Theory]
    [InlineData("unknown=1")]
    [InlineData("messageIndex=abc")]
    [InlineData("messageIndex")]
    [InlineData("recipeName=ABCDEFGHIJKLMNOPQ")]
    public void StructFramer_RefusesTextThatDoesNotFit(string message) =>
        Assert.Throws<FormatException>(() => new StructMessageFramer(Record()).Encode(message));

    [Fact]
    public void StructFramer_SupportsBigEndianAndKoreanCodePage()
    {
        var face = new TextTcpFaceOptions { Framing = "struct", BigEndian = true, TextEncoding = "ks_c_5601-1987", Fields = [new() { Name = "n", Type = "uint16" }, new() { Name = "t", Type = "text", Length = 4 }] };
        var framer = face.CreateFramer();

        var bytes = framer.Encode("n=258;t=가나");

        Assert.Equal(new byte[] { 1, 2 }, bytes[..2]);
        Assert.Equal(["n=258;t=가나"], framer.Feed(bytes));
    }

    [Fact]
    public void StructFramer_WithoutLengthOrWithUnknownType_FailsWhenTheFaceStarts()
    {
        Assert.Throws<ArgumentException>(() => new TextTcpFaceOptions { Framing = "struct", Fields = [new() { Name = "t", Type = "text" }] }.CreateFramer());
        Assert.Throws<ArgumentException>(() => new TextTcpFaceOptions { Framing = "struct", Fields = [new() { Name = "x", Type = "decimal" }] }.CreateFramer());
        Assert.Throws<ArgumentException>(() => new TextTcpFaceOptions { Framing = "struct" }.CreateFramer());
    }

    [Fact]
    public async Task StructFraming_CarriesBinaryRecords_BothWays_OverARealSocket()
    {
        var faceOptions = new TextTcpFaceOptions { Port = 0, Framing = "struct", Fields = Record() };
        await using var h = await new Harness(faceOptions: faceOptions).Started();
        using var client = await h.Dial();
        var framer = new StructMessageFramer(Record());

        await client.GetStream().WriteAsync(framer.Encode("messageIndex=2;index1=3;recipeName=PKG01"));
        await Eventually(() => { lock (h.Received) { return h.Received.Contains("messageIndex=2;index1=3;recipeName=PKG01"); } });

        Assert.True(await h.OnAsync(() => h.Device.Send("messageIndex=2;status=1;index1=3")));
        var reply = new byte[32];
        var read = 0;
        while (read < 32)
        {
            read += await client.GetStream().ReadAsync(reply.AsMemory(read));
        }

        Assert.Equal(["messageIndex=2;status=1;index1=3"], framer.Feed(reply));
    }

    [Fact]
    public async Task StructFraming_ReportsAMessageItCannotEncode_InsteadOfSendingIt()
    {
        var faceOptions = new TextTcpFaceOptions { Port = 0, Framing = "struct", Fields = Record() };
        await using var h = await new Harness(faceOptions: faceOptions).Started();
        var rejected = new List<string>();
        h.Engine.EventPublished += e =>
        {
            if (e.Kind == "tcp.send-rejected")
            {
                lock (rejected)
                {
                    rejected.Add(e.Detail);
                }
            }
        };
        using var client = await h.Dial();

        await h.OnAsync(() => h.Device.Send("nope=1"));

        await Eventually(() => { lock (rejected) { return rejected.Count == 1; } });
        Assert.Equal(string.Empty, await ReadSome(client, 200));
    }

    [Fact]
    public async Task DisconnectAfterSend_DropsTheConnection_OnceTheMessageIsOut()
    {
        await using var h = await new Harness().Started();
        using var client = await h.Dial();
        await h.OnAsync(() =>
        {
            h.Host.Faults("cmd").Arm(new FaultSpec("disconnect-after-send", 1, 1, 50, null));
            return h.Device.Send("LAST");
        });

        Assert.Equal("LAST\r\n", await ReadSome(client, 300));
        await Eventually(() => h.On(() => h.Device.PeerCount) == 0);
        Assert.Equal(0, await client.GetStream().ReadAsync(new byte[16]));
    }

    [Fact]
    public async Task Inbound_FromPrimary_ReachesDevice_AndSendReachesPrimary()
    {
        await using var h = await new Harness().Started();
        using var client = await h.Dial();

        await Tx(client, "HELLO");
        await Eventually(() => { lock (h.Received) { return h.Received.Contains("HELLO"); } });

        Assert.True(await h.OnAsync(() => h.Device.Send("WORLD")));
        Assert.Equal("WORLD\r\n", await ReadSome(client));
    }

    [Fact]
    public async Task B2_OneClientLeaving_KeepsListening_AndPromotesTheNextPeer()
    {
        await using var h = await new Harness().Started();
        var a = await h.Dial();
        using var b = new TcpClient();
        await b.ConnectAsync(IPAddress.Loopback, h.Face.BoundPort);
        await Eventually(() => h.On(() => h.Device.PeerCount) == 2);

        a.Close();
        await Eventually(() => h.On(() => h.Device.PeerCount) == 1);

        await h.OnAsync(() => h.Device.Send("TO-B"));
        Assert.Equal("TO-B\r\n", await ReadSome(b));
        Assert.Equal(DeviceHealth.Running, h.On(() => h.Device.Health));
        using var c = new TcpClient();
        await c.ConnectAsync(IPAddress.Loopback, h.Face.BoundPort);
        Assert.True(c.Connected);
    }

    [Fact]
    public async Task B7_NonPrimaryClient_CannotDriveTheDevice()
    {
        await using var h = await new Harness().Started();
        using var a = await h.Dial();
        using var b = new TcpClient();
        await b.ConnectAsync(IPAddress.Loopback, h.Face.BoundPort);
        await Eventually(() => h.On(() => h.Device.PeerCount) == 2);

        await Tx(b, "FROM-B");
        await Task.Delay(100);
        await Tx(a, "FROM-A");
        await Eventually(() => { lock (h.Received) { return h.Received.Count > 0; } });

        lock (h.Received)
        {
            Assert.Equal(["FROM-A"], h.Received);
        }
    }

    [Fact]
    public async Task B6_PongFromAnotherClient_DoesNotMaskHungPrimary()
    {
        var options = new TextTcpOptions { Heartbeat = new HeartbeatSettings { IntervalMs = 40, MissThreshold = 3 } };
        await using var h = await new Harness(options).Started();
        using var primary = await h.Dial();
        using var other = new TcpClient();
        await other.ConnectAsync(IPAddress.Loopback, h.Face.BoundPort);
        await Eventually(() => h.On(() => h.Device.PeerCount) == 2);

        using var stop = new CancellationTokenSource();
        var ponger = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                await Tx(other, "PONG");
                await Task.Delay(10);
            }
        });

        await Eventually(() => h.On(() => h.Device.Health) == DeviceHealth.Alarm);
        await Eventually(() => h.On(() => h.Device.PeerCount) == 1);
        stop.Cancel();
        await ponger;
    }

    [Fact]
    public async Task Heartbeat_Answered_StaysHealthy()
    {
        var options = new TextTcpOptions { Heartbeat = new HeartbeatSettings { IntervalMs = 30, MissThreshold = 3 } };
        await using var h = await new Harness(options).Started();
        using var client = await h.Dial();
        using var stop = new CancellationTokenSource();
        var responder = Task.Run(async () =>
        {
            var buffer = new byte[256];
            var stream = client.GetStream();
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    if (await stream.ReadAsync(buffer, stop.Token) == 0)
                    {
                        return;
                    }

                    await Tx(client, "PONG");
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        });

        await Task.Delay(300);

        Assert.Equal(DeviceHealth.Running, h.On(() => h.Device.Health));
        Assert.Equal(1, h.On(() => h.Device.PeerCount));
        stop.Cancel();
        await responder;
    }

    [Fact]
    public void Heartbeat_RunsInSimulationTime_WithoutSockets()
    {
        using var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var device = new TextTcpDevice("d", new TextTcpOptions { Heartbeat = new HeartbeatSettings { IntervalMs = 100, MissThreshold = 3 } });
        host.Add(device);
        host.StartDevices();
        var sent = new List<string>();
        string? closedReason = null;
        device.OnPeerConnected(1, "fake", sent.Add, r => closedReason = r);

        engine.RunUntil(limit: SimTime.Zero + SimDuration.FromSeconds(10));

        Assert.Equal(["PING", "PING", "PING"], sent);
        Assert.Equal(DeviceHealth.Alarm, device.Health);
        Assert.Contains("하트비트", closedReason);
    }

    [Fact]
    public async Task B8_CrLfSetting_ControlsTheTerminator()
    {
        await using var h = await new Harness(faceOptions: new TextTcpFaceOptions { Port = 0, AppendCrLf = false }).Started();
        using var client = await h.Dial();

        await h.OnAsync(() => h.Device.Send("X"));

        Assert.Equal("X", await ReadSome(client));
    }

    [Fact]
    public async Task B9_Server_BindsConfiguredHost()
    {
        await using var h = await new Harness().Started();

        var bound = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Where(e => e.Port == h.Face.BoundPort).ToArray();

        Assert.Equal(IPAddress.Loopback, Assert.Single(bound).Address);
    }

    [Fact]
    public async Task B5_ClientMode_Reconnects_WithoutLeakingPeers()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var stop = new CancellationTokenSource();
        var accepted = 0;
        var server = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    var client = await listener.AcceptTcpClientAsync(stop.Token);
                    Interlocked.Increment(ref accepted);
                    await Task.Delay(10, stop.Token);
                    client.Dispose();
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        });

        await using var h = await new Harness(faceOptions: new TextTcpFaceOptions { Mode = "client", Port = port, MaxAttempts = 3, RetryDelayMs = 10 }).Started();
        await Eventually(() => Volatile.Read(ref accepted) >= 10);

        var peers = h.On(() => h.Device.PeerCount);
        stop.Cancel();
        listener.Stop();
        await server;

        Assert.InRange(peers, 0, 1);
    }

    [Fact]
    public async Task ClientMode_RetryExhausted_RaisesAlarm_AndResetRetries()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        await using var h = await new Harness(faceOptions: new TextTcpFaceOptions { Mode = "client", Port = port, MaxAttempts = 2, RetryDelayMs = 10 }).Started();

        await Eventually(() => h.On(() => h.Device.Health) == DeviceHealth.Alarm, 8000);

        var revived = new TcpListener(IPAddress.Loopback, port);
        revived.Start();
        try
        {
            await h.OnAsync(() =>
            {
                h.Device.Reset();
                return true;
            });
            using var accepted = await revived.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(8));

            Assert.Equal(DeviceHealth.Running, h.On(() => h.Device.Health));
        }
        finally
        {
            revived.Stop();
        }
    }

    [Fact]
    public async Task Disconnect_OfAllFaces_EndsConnections()
    {
        var h = await new Harness().Started();
        using var client = await h.Dial();

        await h.DisposeAsync();

        Assert.Equal(0, await client.GetStream().ReadAsync(new byte[8]).AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Faults_DropAndDelayInbound_ApplyToPrimaryMessages()
    {
        using var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var device = new TextTcpDevice("d", new TextTcpOptions());
        host.Add(device);
        host.StartDevices();
        var received = new List<(string, double)>();
        device.MessageReceived += m => received.Add((m, new SimDuration(engine.Now.Nanoseconds).TotalMilliseconds));
        device.OnPeerConnected(1, "fake", _ => { }, _ => { });

        host.Faults("d").Arm(new FaultSpec("drop-inbound", Count: 1));
        device.OnPeerMessage(1, "dropped");
        host.Faults("d").Arm(new FaultSpec("inbound-delay", Count: 1, Magnitude: 25));
        device.OnPeerMessage(1, "late");
        engine.RunUntil();

        Assert.Equal([("late", 25.0)], received);
    }

    [Fact]
    public void AutoReplies_AnswerByThemselves_AndDoNotReachTheScenario()
    {
        using var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var device = new TextTcpDevice("d", new TextTcpOptions { Replies = [new AutoReplyOptions { When = "PING", Send = "PONG" }] });
        host.Add(device);
        host.StartDevices();
        var received = new List<string>();
        device.MessageReceived += received.Add;
        var sent = new List<(string, double)>();
        device.OnPeerConnected(1, "fake", m => sent.Add((m, new SimDuration(engine.Now.Nanoseconds).TotalMilliseconds)), _ => { });

        // A drop-inbound fault meant for the work messages is not used up by the heartbeat, and the reverse.
        host.Faults("d").Arm(new FaultSpec("drop-inbound", Count: 1));
        device.OnPeerMessage(1, "PING");
        host.Faults("d").Arm(new FaultSpec("no-auto-reply", Count: 1));
        device.OnPeerMessage(1, "PING");
        device.OnPeerMessage(1, "WORK");
        device.OnPeerMessage(1, "WORK");
        host.Faults("d").Arm(new FaultSpec("auto-reply-delay", Count: 1, Magnitude: 40));
        device.OnPeerMessage(1, "PING");
        device.OnPeerMessage(1, "ping");
        engine.RunUntil();

        Assert.Equal([("PONG", 0.0), ("PONG", 40.0)], sent);
        Assert.Equal(["WORK", "ping"], received);
    }

    [Fact]
    public void AutoReplyFaults_WithText_AffectOnlyThatMessage()
    {
        using var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var device = new TextTcpDevice("d", new TextTcpOptions
        {
            Replies = [new AutoReplyOptions { When = "PING", Send = "PONG" }, new AutoReplyOptions { When = "HELLO", Send = "HI" }],
        });
        host.Add(device);
        host.StartDevices();
        var sent = new List<string>();
        device.OnPeerConnected(1, "fake", sent.Add, _ => { });

        host.Faults("d").Arm(new FaultSpec("no-auto-reply", Count: 1, Text: "HELLO"));
        device.OnPeerMessage(1, "PING");
        device.OnPeerMessage(1, "HELLO");
        device.OnPeerMessage(1, "HELLO");
        engine.RunUntil();

        Assert.Equal(["PONG", "HI"], sent);
    }

    [Fact]
    public async Task AutoReply_AnswersOverARealSocket()
    {
        await using var h = await new Harness(new TextTcpOptions { Replies = [new AutoReplyOptions { When = "PING", Send = "PONG" }] }).Started();
        using var client = await h.Dial();

        await Tx(client, "PING");

        Assert.Equal("PONG\r\n", await ReadSome(client));
        lock (h.Received)
        {
            Assert.Empty(h.Received);
        }
    }

    [Fact]
    public void SplitAndMergeFaults_ShapeOnlyTheTargetedMessages()
    {
        using var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var device = new TextTcpDevice("d", new TextTcpOptions());
        host.Add(device);
        host.StartDevices();
        var events = new List<string>();
        engine.EventPublished += e => events.Add(e.Kind);
        var sent = new List<OutboundMessage>();
        device.OnShapedPeerConnected(1, "fake", sent.Add, _ => { });

        host.Faults("d").Arm(new FaultSpec("split-outbound", Count: 1, Magnitude: 2, Text: "INSP"));
        host.Faults("d").Arm(new FaultSpec("merge-outbound", Count: 1));
        device.Send("C_OK");
        device.Send("INSP");
        device.Send("READY");
        engine.RunUntil();

        Assert.Equal(
        [
            new OutboundMessage("C_OK", Merge: true, MergeWaitMs: 1000),
            new OutboundMessage("INSP", Split: true, PieceBytes: 2),
            new OutboundMessage("READY"),
        ], sent);
        Assert.Contains("tcp.fault-split", events);
        Assert.Contains("tcp.fault-merge", events);
    }

    [Fact]
    public void Pieces_CutAtTheGivenSize_OrInHalf()
    {
        static string[] Cut(string text, int size) =>
            OutboundMessage.Pieces(Encoding.ASCII.GetBytes(text), size).Select(p => Encoding.ASCII.GetString(p.Span)).ToArray();

        Assert.Equal(["INS", "P"], Cut("INSP", 3));
        Assert.Equal(["C_O", "K\r\n"], Cut("C_OK\r\n", 0));
        Assert.Equal(["A"], Cut("A", 0));
    }

    private sealed class RecordingTransport : IByteTransport
    {
        public List<string> Writes { get; } = [];

        public string RemoteDescription => "recording";

        public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) => ValueTask.FromResult(0);

        public ValueTask WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            lock (Writes)
            {
                Writes.Add(Encoding.ASCII.GetString(data.Span));
            }

            return ValueTask.CompletedTask;
        }

        public void Dispose()
        {
        }
    }

    [Fact]
    public async Task WriteLoop_SplitsIntoSeparateWrites_AndMergesTwoMessagesIntoOne()
    {
        var transport = new RecordingTransport();
        var queue = System.Threading.Channels.Channel.CreateUnbounded<OutboundMessage>();
        using var session = new CancellationTokenSource();
        var loop = TextTcpFace.WriteLoopAsync(transport, new ChunkMessageFramer(), queue, session, (_, _) => { });

        queue.Writer.TryWrite(new OutboundMessage("INSP", Split: true, PieceBytes: 2, SplitGapMs: 5));
        queue.Writer.TryWrite(new OutboundMessage("C_OK", Merge: true));
        queue.Writer.TryWrite(new OutboundMessage("INSP"));
        queue.Writer.TryWrite(new OutboundMessage("LAST", Merge: true, MergeWaitMs: 30));
        await Eventually(() => { lock (transport.Writes) { return transport.Writes.Count == 4; } });
        queue.Writer.TryComplete();
        await loop.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["IN", "SP", "C_OKINSP", "LAST"], transport.Writes);
    }

    [Fact]
    public void ChunkFramer_EachReadIsOneMessage_AndSendsBareText()
    {
        var framer = new ChunkMessageFramer();

        Assert.Equal(["C_OK"], framer.Feed("C_OK"u8));
        Assert.Equal(["INSPC_OK"], framer.Feed("INSPC_OK"u8));
        Assert.Empty(framer.Feed([]));
        Assert.Equal("READY"u8.ToArray(), framer.Encode("READY"));
    }

    [Theory]
    [InlineData("chunk", typeof(ChunkMessageFramer))]
    [InlineData("Line", typeof(LineMessageFramer))]
    [InlineData("", typeof(LineMessageFramer))]
    public void FramingName_PicksTheFramer(string framing, Type expected) =>
        Assert.IsType(expected, new TextTcpFaceOptions { Framing = framing }.CreateFramer());

    [Fact]
    public void UnknownFramingName_FailsWhenTheFaceStarts() =>
        Assert.Throws<ArgumentException>(() => new TextTcpFaceOptions { Framing = "lines" }.CreateFramer());

    [Fact]
    public async Task ChunkFraming_SendsWithoutTerminator_AndReceivesBareWords()
    {
        await using var h = await new Harness(faceOptions: new TextTcpFaceOptions { Port = 0, Framing = "chunk" }).Started();
        using var client = await h.Dial();

        await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes("READY"));
        await Eventually(() => { lock (h.Received) { return h.Received.Contains("READY"); } });
        await h.OnAsync(() => h.Device.Send("C_OK"));

        Assert.Equal("C_OK", await ReadSome(client));
    }

    [Fact]
    public void Macros_AreOfferedAsManualCommands()
    {
        using var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var device = new TextTcpDevice("d", new TextTcpOptions { Macros = [new MacroOptions { Name = "피킹", Payload = "PICK" }] });
        host.Add(device);
        var sent = new List<string>();
        device.OnPeerConnected(1, "fake", sent.Add, _ => { });

        Assert.Contains(device.ManualCommands, c => c.DisplayName == "피킹");
        device.Execute("macro:피킹", new Dictionary<string, string>());

        Assert.Equal(["PICK"], sent);
    }

    [Theory]
    [InlineData("A\n", "A")]
    [InlineData("A\r\n", "A")]
    [InlineData("\r\n", "")]
    public void Framer_AcceptsBothTerminators(string input, string expected)
    {
        var line = Assert.Single(new LineMessageFramer().Feed(Encoding.UTF8.GetBytes(input)));

        Assert.Equal(expected, line);
    }

    [Fact]
    public void Framer_KeepsPartialLine_AcrossReads()
    {
        var framer = new LineMessageFramer();

        Assert.Empty(framer.Feed(Encoding.UTF8.GetBytes("AB")));
        Assert.Equal(["ABC", "D"], framer.Feed(Encoding.UTF8.GetBytes("C\nD\n")));
    }

    [Fact]
    public void Framer_DecodesMultibyteText_SplitAcrossReads()
    {
        var framer = new LineMessageFramer();
        var bytes = Encoding.UTF8.GetBytes("한글\n");

        Assert.Empty(framer.Feed(bytes.AsSpan(0, 2)));
        Assert.Equal(["한글"], framer.Feed(bytes.AsSpan(2)));
    }

    [Fact]
    public void R10_Framer_RejectsOversizedLine()
    {
        var framer = new LineMessageFramer(maxLineBytes: 16);

        Assert.Throws<InvalidDataException>(() => framer.Feed(new byte[64]));
    }
}
