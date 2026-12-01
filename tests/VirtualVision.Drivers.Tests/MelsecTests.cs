using System.Net;
using System.Net.Sockets;
using System.Text;
using IoTClient.Clients.PLC;
using IoTClient.Enums;
using VirtualVision.Abstractions;
using VirtualVision.Drivers;
using VirtualVision.Engine;
using Xunit;

namespace VirtualVision.Drivers.Tests;

public sealed class MelsecTests
{
    private static MelsecOptions Tags() => new()
    {
        ResponseDelayMs = 0,
        Tags =
        [
            new MelsecTagOptions { Name = "Run", Address = "M100", Type = "bool" },
            new MelsecTagOptions { Name = "Speed", Address = "D100", Type = "int16", Initial = -5 },
            new MelsecTagOptions { Name = "Count", Address = "D200", Type = "int32", Initial = 70000 },
            new MelsecTagOptions { Name = "Temp", Address = "D300", Type = "float32", Initial = 1.5 },
            new MelsecTagOptions { Name = "Sensor", Address = "X1A", Type = "bool" },
        ],
    };

    private static (SimulationEngine Engine, DeviceHost Host, VirtualMelsecPlc Plc) Create()
    {
        var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var plc = new VirtualMelsecPlc("plc", Tags());
        host.Add(plc);
        host.StartDevices();
        return (engine, host, plc);
    }

    private static byte[] Hex(string text) => Convert.FromHexString(text.Replace(" ", string.Empty, StringComparison.Ordinal));

    /// <summary>Sends a full request frame and returns the response, the way the face does.</summary>
    private static byte[] Send(MelsecMemory memory, byte[] frame)
    {
        var kind = McProtocol.Identify(frame[0], frame[1])!.Value;
        var headerLength = McProtocol.HeaderLength(kind);
        return McProtocol.Process(kind, frame.AsSpan(0, headerLength), frame.AsSpan(headerLength), memory, "R08CPU", out _);
    }

    /// <summary>The batch read example from the MC protocol reference: three words from D100, binary 3E.</summary>
    [Fact]
    public void Binary3E_BatchReadWords_MatchesTheManualFrame()
    {
        var memory = new MelsecMemory();
        memory.Words("D")[100] = 0x1234;
        memory.Words("D")[101] = 0x0002;
        memory.Words("D")[102] = 0x1DEF;

        var response = Send(memory, Hex("50 00 00 FF FF 03 00 0C 00 10 00 01 04 00 00 64 00 00 A8 03 00"));

        Assert.Equal(Hex("D0 00 00 FF FF 03 00 08 00 00 00 34 12 02 00 EF 1D"), response);
    }

    /// <summary>The same read in ASCII framing.</summary>
    [Fact]
    public void Ascii3E_BatchReadWords_MatchesTheManualFrame()
    {
        var memory = new MelsecMemory();
        memory.Words("D")[100] = 0x1234;
        memory.Words("D")[101] = 0x0002;
        memory.Words("D")[102] = 0x1DEF;
        var body = "0010" + "0401" + "0000" + "D*000100" + "0003";
        var frame = Encoding.ASCII.GetBytes("5000" + "00FF03FF00" + body.Length.ToString("X4", null) + body);

        var response = Encoding.ASCII.GetString(Send(memory, frame));

        Assert.Equal("D000" + "00FF03FF00" + "0010" + "0000" + "1234" + "0002" + "1DEF", response);
    }

    /// <summary>Binary bit data takes two points per byte, high nibble first.</summary>
    [Fact]
    public void Binary3E_BatchReadBits_PacksTwoPointsPerByte()
    {
        var memory = new MelsecMemory();
        memory.Bits("M")[100] = true;
        memory.Bits("M")[103] = true;
        memory.Bits("M")[104] = true;

        var response = Send(memory, Hex("50 00 00 FF FF 03 00 0C 00 10 00 01 04 01 00 64 00 00 90 05 00"));

        Assert.Equal(Hex("D0 00 00 FF FF 03 00 05 00 00 00 10 01 10"), response);
    }

    [Fact]
    public void Binary3E_BatchWriteBits_UnpacksNibbles()
    {
        var memory = new MelsecMemory();

        Send(memory, Hex("50 00 00 FF FF 03 00 0E 00 10 00 01 14 01 00 64 00 00 90 03 00 10 10"));

        Assert.True(memory.Bits("M")[100]);
        Assert.False(memory.Bits("M")[101]);
        Assert.True(memory.Bits("M")[102]);
    }

    [Fact]
    public void Binary3E_WordAccessToBitDevice_Packs16Bits_LowestAddressFirst()
    {
        var memory = new MelsecMemory();

        Send(memory, Hex("50 00 00 FF FF 03 00 0E 00 10 00 01 14 00 00 00 00 00 9D 01 00 01 80"));

        Assert.True(memory.Bits("Y")[0]);
        Assert.True(memory.Bits("Y")[15]);
        Assert.False(memory.Bits("Y")[1]);

        var read = Send(memory, Hex("50 00 00 FF FF 03 00 0C 00 10 00 01 04 00 00 00 00 00 9D 01 00"));
        Assert.Equal(Hex("D0 00 00 FF FF 03 00 04 00 00 00 01 80"), read);
    }

    [Fact]
    public void Binary3E_RandomRead_ReturnsWordsThenDoubleWords()
    {
        var memory = new MelsecMemory();
        memory.Words("D")[0] = 0x0006;
        memory.Words("D")[1500] = 0xBEEF;
        memory.Words("D")[1501] = 0x1234;

        var response = Send(memory, Hex("50 00 00 FF FF 03 00 10 00 10 00 03 04 00 00 01 01 00 00 00 A8 DC 05 00 A8"));

        Assert.Equal(Hex("D0 00 00 FF FF 03 00 08 00 00 00 06 00 EF BE 34 12"), response);
    }

    [Fact]
    public void Binary3E_RandomWrite_WordAndBit()
    {
        var memory = new MelsecMemory();

        Send(memory, Hex("50 00 00 FF FF 03 00 12 00 10 00 02 14 00 00 01 01 0A 00 00 A8 11 22 14 00 00 A8 44 33 66 55"));
        Assert.Equal(0x2211, memory.Words("D")[10]);
        Assert.Equal(0x3344, memory.Words("D")[20]);
        Assert.Equal(0x5566, memory.Words("D")[21]);

        Send(memory, Hex("50 00 00 FF FF 03 00 0D 00 10 00 02 14 01 00 02 05 00 00 90 01 06 00 00 90 00"));
        Assert.True(memory.Bits("M")[5]);
        Assert.False(memory.Bits("M")[6]);
    }

    private static ushort EndCode(byte[] response) => (ushort)(response[9] | (response[10] << 8));

    [Fact]
    public void BatchWrite_WithAnUnsupportedSubcommand_IsRefusedBeforeWriting()
    {
        var memory = new MelsecMemory();

        var response = Send(memory, Hex("50 00 00 FF FF 03 00 0E 00 10 00 01 14 80 00 64 00 00 A8 01 00 34 12"));

        Assert.Equal(McEndCode.UnsupportedCommand, EndCode(response));
        Assert.Equal(0, memory.Words("D")[100]);
    }

    [Fact]
    public void RandomWrite_WithOnePointOutOfRange_WritesNoPoint()
    {
        var memory = new MelsecMemory();

        // D100 = 1 and D65536 = 2 (one past the end): refused as a whole, as a PLC does.
        var response = Send(memory, Hex("50 00 00 FF FF 03 00 14 00 10 00 02 14 00 00 02 00 64 00 00 A8 01 00 00 00 01 A8 02 00"));

        Assert.Equal(McEndCode.DeviceOutOfRange, EndCode(response));
        Assert.Equal(0, memory.Words("D")[100]);
    }

    [Fact]
    public void RandomWriteBits_WithAnInvalidLaterPoint_WritesNoPoint()
    {
        var memory = new MelsecMemory();

        // M5 on, then D6 in bit units, which is refused.
        var response = Send(memory, Hex("50 00 00 FF FF 03 00 0D 00 10 00 02 14 01 00 02 05 00 00 90 01 06 00 00 A8 01"));

        Assert.Equal(McEndCode.UnsupportedCommand, EndCode(response));
        Assert.False(memory.Bits("M")[5]);
    }

    /// <summary>The iQ-R form of a random bit write (subcommand 0003) gives each ON/OFF value two bytes.</summary>
    [Theory]
    [InlineData("01 00", true)]
    [InlineData("00 00", false)]
    public void RandomWriteBits_IqRForm_TakesTwoBytesPerValue(string value, bool expected)
    {
        var memory = new MelsecMemory();
        memory.Bits("M")[10] = !expected;

        var response = Send(memory, Hex("50 00 00 FF FF 03 00 0F 00 10 00 02 14 03 00 01 0A 00 00 00 90 00 " + value));

        Assert.Equal(McEndCode.Ok, EndCode(response));
        Assert.Equal(expected, memory.Bits("M")[10]);
    }

    [Fact]
    public void Float32Tag_ReadsBackTheDecimalItWasWrittenAs()
    {
        var (engine, _, plc) = Create();
        using (engine)
        {
            plc.WriteTag("Temp", 0.1);

            Assert.Equal(0.1, plc.ReadTag("Temp"));
        }
    }

    [Fact]
    public void AHandlerThatWritesBack_DoesNotReorderWhatLaterHandlersSee()
    {
        var (engine, _, plc) = Create();
        using (engine)
        {
            // The first handler clears Run as soon as it is set, as a self-resetting pulse does.
            plc.TagChanged += (tag, value) =>
            {
                if (tag == "Run" && value == 1)
                {
                    plc.WriteTag("Run", 0);
                }
            };
            var seen = new List<double>();
            plc.TagChanged += (tag, value) =>
            {
                if (tag == "Run")
                {
                    seen.Add(value);
                }
            };

            plc.WriteTag("Run", 1);

            Assert.Equal([1.0, 0.0], seen);
            Assert.Equal(0, plc.ReadTag("Run"));
        }
    }

    [Fact]
    public void Binary4E_EchoesTheSerialNumber()
    {
        var memory = new MelsecMemory();
        memory.Words("D")[0] = 0xABCD;

        var response = Send(memory, Hex("54 00 34 12 00 00 00 FF FF 03 00 0C 00 10 00 01 04 00 00 00 00 00 A8 01 00"));

        Assert.Equal(Hex("D4 00 34 12 00 00 00 FF FF 03 00 04 00 00 00 CD AB"), response);
    }

    [Fact]
    public void ExtendedSubcommand_UsesFourByteAddressAndTwoByteCode()
    {
        var memory = new MelsecMemory();
        memory.Words("D")[100] = 0x1111;

        var response = Send(memory, Hex("50 00 00 FF FF 03 00 0E 00 10 00 01 04 02 00 64 00 00 00 A8 00 01 00"));

        Assert.Equal(Hex("D0 00 00 FF FF 03 00 04 00 00 00 11 11"), response);
    }

    [Fact]
    public void ReadModelName_ReportsTheConfiguredCpu()
    {
        var response = Send(new MelsecMemory(), Hex("50 00 00 FF FF 03 00 06 00 10 00 01 01 00 00"));

        Assert.Contains("R08CPU", Encoding.ASCII.GetString(response));
    }

    [Theory]
    [InlineData("50 00 00 FF FF 03 00 06 00 10 00 99 99 00 00", 0xC059)] // Unknown command.
    [InlineData("50 00 00 FF FF 03 00 0C 00 10 00 01 04 00 00 00 00 00 EE 01 00", 0xC05C)] // Unknown device code.
    [InlineData("50 00 00 FF FF 03 00 0C 00 10 00 01 04 00 00 00 00 00 A8 00 00", 0xC051)] // Zero points.
    [InlineData("50 00 00 FF FF 03 00 0C 00 10 00 01 04 00 00 FF FF FF A8 02 00", 0xC056)] // Past the end of D.
    [InlineData("50 00 00 FF FF 03 00 08 00 10 00 01 04 00 00 00 00", 0xC058)] // Truncated.
    [InlineData("50 00 00 FF FF 03 00 0C 00 10 00 01 04 01 00 00 00 00 A8 01 00", 0xC059)] // Bit read of a word device.
    public void BadRequests_GetTheRightEndCode_AndNeverThrow(string frame, int endCode)
    {
        var response = Send(new MelsecMemory(), Hex(frame));

        Assert.Equal((byte)0xD0, response[0]);
        Assert.Equal(endCode, response[9] | (response[10] << 8));
    }

    [Fact]
    public void Identify_RejectsOtherProtocols_IncludingMelsoft()
    {
        Assert.Null(McProtocol.Identify(0x5A, 0x00));
        Assert.Null(McProtocol.Identify((byte)'G', (byte)'E'));
        Assert.Equal(McProtocol.FrameKind.Binary3E, McProtocol.Identify(0x50, 0x00));
        Assert.Equal(McProtocol.FrameKind.Ascii4E, McProtocol.Identify((byte)'5', (byte)'4'));
    }

    [Fact]
    public void Tags_ReadLikeTheRealPlc_LowWordFirstAndHexForX()
    {
        var (engine, _, plc) = Create();
        using (engine)
        {
            Assert.Equal(-5, plc.ReadTag("Speed"));
            Assert.Equal(70000, plc.ReadTag("Count"));
            Assert.Equal(70000 & 0xFFFF, plc.Memory.Words("D")[200]);
            Assert.Equal(1, plc.Memory.Words("D")[201]);
            Assert.Equal(1.5, plc.ReadTag("Temp"));

            plc.SetInput(0x1A, true);

            Assert.Equal(1, plc.ReadTag("Sensor"));
        }
    }

    [Fact]
    public void StringTag_KeepsTwoCharactersPerWord_LowByteFirst_AndReportsChanges()
    {
        var options = Tags();
        options.Tags.Add(new MelsecTagOptions { Name = "Model", Address = "D500", Type = "string", Length = 5 });
        using var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var plc = new VirtualMelsecPlc("plc", options);
        host.Add(plc);
        host.StartDevices();
        var seen = new List<string>();
        plc.TextChanged += (_, text) => seen.Add(text);

        plc.WriteText("Model", "AB12");
        plc.WriteText("Model", "AB12");

        Assert.Equal(new ushort[] { 0x4241, 0x3231, 0 }, plc.Memory.Words("D").AsSpan(500, 3).ToArray());
        Assert.Equal("AB12", plc.ReadText("Model"));
        Assert.Equal(["AB12"], seen);
        Assert.True(plc.IsText("Model"));
        Assert.False(plc.IsText("Speed"));
        Assert.True(double.IsNaN(plc.ReadTag("Model")));
        Assert.Contains("Model", plc.TagNames);

        // What a PC program writes over MC protocol is read back as text, up to the first NUL.
        plc.Memory.Words("D")[500] = 0x4B4F;
        plc.Memory.Words("D")[501] = 0;
        Assert.Equal("OK", plc.ReadText("Model"));

        Assert.Throws<ArgumentException>(() => plc.WriteTag("Model", 1));
        Assert.Throws<ArgumentException>(() => plc.WriteText("Model", "TOOLONG"));
        Assert.Throws<ArgumentException>(() => plc.WriteText("Model", "모델"));
        Assert.Throws<ArgumentException>(() => plc.WriteText("Speed", "x"));
    }

    [Theory]
    [InlineData("M10", 4, "low-first")]
    [InlineData("D10", 0, "low-first")]
    [InlineData("D10", 4, "middle")]
    public void StringTag_WithBadSettings_IsRejected(string address, int length, string byteOrder)
    {
        var options = new MelsecOptions { Tags = [new MelsecTagOptions { Name = "T", Address = address, Type = "string", Length = length, ByteOrder = byteOrder }] };

        Assert.Throws<ArgumentException>(() => new VirtualMelsecPlc("p", options));
    }

    [Theory]
    [InlineData("Q100")]
    [InlineData("D")]
    [InlineData("Dabc")]
    [InlineData("XZZ")]
    public void Tag_WithBadAddress_IsRejected(string address)
    {
        var options = new MelsecOptions { Tags = [new MelsecTagOptions { Name = "T", Address = address }] };

        Assert.Throws<ArgumentException>(() => new VirtualMelsecPlc("p", options));
    }

    [Fact]
    public void DigitalIo_RaisesEdges_ForBothRoles()
    {
        var (engine, _, plc) = Create();
        using (engine)
        {
            var levels = new List<(bool, int, bool)>();
            plc.LevelChanged += (o, c, l) => levels.Add((o, c, l));

            plc.SetInput(3, true);
            plc.SetOutput(4, true);
            plc.SetOutput(4, true);

            Assert.Equal([(false, 3, true), (true, 4, true)], levels);
            Assert.True(plc.ReadOutput(4));
        }
    }

    [Fact]
    public void Faults_DelayAndEndCode_FollowSimulationTime()
    {
        var (engine, host, plc) = Create();
        using (engine)
        {
            host.Faults("plc").Arm(new FaultSpec("mc-delay", Count: 1, Magnitude: 50));
            host.Faults("plc").Arm(new FaultSpec("mc-error", Count: 1, Magnitude: 0xC050));
            var frame = Hex("50 00 00 FF FF 03 00 0C 00 10 00 01 04 00 00 64 00 00 A8 01 00");
            byte[]? reply = null;

            plc.HandleRequest(McProtocol.FrameKind.Binary3E, frame[..9], frame[9..], (r, _) => reply = r);
            engine.RunUntil();

            Assert.Equal(50.0, new SimDuration(engine.Now.Nanoseconds).TotalMilliseconds);
            Assert.Equal(0xC050, reply![9] | (reply[10] << 8));
        }
    }

    [Fact]
    public void Fault_StuckTag_IgnoresWritesFromTheWire()
    {
        var (engine, host, plc) = Create();
        using (engine)
        {
            host.Faults("plc").Arm(new FaultSpec("stuck-tag", Text: "Speed"));
            var write = Hex("50 00 00 FF FF 03 00 0E 00 10 00 01 14 00 00 64 00 00 A8 01 00 2A 00");

            plc.HandleRequest(McProtocol.FrameKind.Binary3E, write[..9], write[9..], (_, _) => { });
            engine.RunUntil();

            Assert.Equal(-5, plc.ReadTag("Speed"));
        }
    }

    [Fact]
    public void Reset_ReportsEveryTagAndChannelItChanged()
    {
        var (engine, _, plc) = Create();
        using (engine)
        {
            plc.WriteTag("Speed", 7);
            plc.WriteTag("Run", 1);
            plc.SetInput(3, true);
            var changes = new List<(string, double)>();
            var levels = new List<(bool, int, bool)>();
            plc.TagChanged += (t, v) => changes.Add((t, v));
            plc.LevelChanged += (o, c, l) => levels.Add((o, c, l));

            plc.Reset();

            // Edge-tracking rules and waits must see the return to the initial values, or they stay out of step.
            Assert.Contains(("Speed", -5.0), changes);
            Assert.Contains(("Run", 0.0), changes);
            Assert.Equal([(false, 3, false)], levels);
            Assert.DoesNotContain(changes, c => c.Item1 is "Count" or "Temp");
        }
    }

    [Fact]
    public void Reset_WithNothingChanged_ReportsNothing()
    {
        var (engine, _, plc) = Create();
        using (engine)
        {
            var changes = 0;
            plc.TagChanged += (_, _) => changes++;

            plc.Reset();

            Assert.Equal(0, changes);
        }
    }

    private static async Task<(SimulationEngine, DeviceHost, VirtualMelsecPlc, McProtocolFace)> StartOverTcp()
    {
        var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var plc = new VirtualMelsecPlc("plc", Tags());
        var face = new McProtocolFace(plc, new McFaceOptions { Port = 0 });
        host.Add(plc, [face]);
        host.StartDevices();
        Assert.Empty(await host.StartFacesAsync());
        engine.Start(ClockMode.RealTime);
        return (engine, host, plc, face);
    }

    private static async Task Shutdown(SimulationEngine engine, DeviceHost host)
    {
        await host.DisposeAsync();
        await engine.StopAsync();
        engine.Dispose();
    }

    /// <summary>A third-party MC protocol client, so wire compatibility is not just agreement with our own code.</summary>
    [Fact]
    public async Task ThirdPartyClient_ReadsAndWrites_OverRealTcp()
    {
        var (engine, host, plc, face) = await StartOverTcp();
        try
        {
            var client = new MitsubishiClient(MitsubishiVersion.Qna_3E, "127.0.0.1", face.BoundPort);
            Assert.True(client.Open().IsSucceed);

            Assert.Equal(-5, client.ReadInt16("D100").Value);
            Assert.True(client.Write("D100", (short)321).IsSucceed);
            Assert.Equal(321, await engine.InvokeAsync(() => plc.ReadTag("Speed")));

            Assert.True(client.Write("M100", true).IsSucceed);
            Assert.True(client.ReadBoolean("M100").Value);
            Assert.Equal(1, await engine.InvokeAsync(() => plc.ReadTag("Run")));

            Assert.True(client.Write("D400", 123456).IsSucceed);
            Assert.Equal(123456, client.ReadInt32("D400").Value);

            await engine.InvokeAsync(() =>
            {
                plc.SetInput(0x1A, true);
                return true;
            });
            Assert.True(client.ReadBoolean("X1A").Value);

            client.Close();
        }
        finally
        {
            await Shutdown(engine, host);
        }
    }

    [Fact]
    public async Task RawClient_SplitsFramesAcrossPackets_AndKeepsConnectionOpen()
    {
        var (engine, host, _, face) = await StartOverTcp();
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, face.BoundPort);
            var stream = client.GetStream();
            var frame = Hex("50 00 00 FF FF 03 00 0C 00 10 00 01 04 00 00 64 00 00 A8 01 00");

            for (var i = 0; i < 2; i++)
            {
                await stream.WriteAsync(frame.AsMemory(0, 5));
                await stream.FlushAsync();
                await Task.Delay(30);
                await stream.WriteAsync(frame.AsMemory(5));
                var response = new byte[13];
                await stream.ReadExactlyAsync(response);
                Assert.Equal(Hex("D0 00 00 FF FF 03 00 04 00 00 00 FB FF"), response);
            }
        }
        finally
        {
            await Shutdown(engine, host);
        }
    }

    /// <summary>A PLC that misses one frame still answers the next on the same connection, so a client that retries recovers.</summary>
    [Fact]
    public async Task Fault_NoResponse_DropsOneReply_AndKeepsTheConnectionAnswering()
    {
        var (engine, host, _, face) = await StartOverTcp();
        try
        {
            await engine.InvokeAsync(() =>
            {
                host.Faults("plc").Arm(new FaultSpec("mc-no-response", Count: 1));
                return true;
            });
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, face.BoundPort);
            var stream = client.GetStream();
            var frame = Hex("50 00 00 FF FF 03 00 0C 00 10 00 01 04 00 00 64 00 00 A8 01 00");

            await stream.WriteAsync(frame);
            await stream.WriteAsync(frame);
            var response = new byte[13];
            await stream.ReadExactlyAsync(response).AsTask().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(Hex("D0 00 00 FF FF 03 00 04 00 00 00 FB FF"), response);
            Assert.Equal(0, client.Available);
        }
        finally
        {
            await Shutdown(engine, host);
        }
    }

    /// <summary>MX Component opens with these exact bytes, seen from the installed product. The user must learn why it fails.</summary>
    [Fact]
    public async Task MelsoftClient_IsExplained_NotSilentlyDropped()
    {
        var (engine, host, _, face) = await StartOverTcp();
        var seen = new TaskCompletionSource<SimEvent>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.EventPublished += e =>
        {
            if (e.Kind == "mc.protocol-problem")
            {
                seen.TrySetResult(e);
            }
        };
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, face.BoundPort);
            await client.GetStream().WriteAsync(new byte[] { 0x5A, 0x00, 0x00, 0xFF });

            var report = await seen.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Contains("MX Component", report.Detail);
            Assert.Equal(SimEventSeverity.Error, report.Severity);
        }
        finally
        {
            await Shutdown(engine, host);
        }
    }

    [Fact]
    public async Task PortConflict_IsReportedByTheHost()
    {
        var blocker = new TcpListener(IPAddress.Loopback, 0);
        blocker.Start();
        try
        {
            using var engine = new SimulationEngine();
            var host = new DeviceHost(engine);
            var plc = new VirtualMelsecPlc("plc", Tags());
            host.Add(plc, [new McProtocolFace(plc, new McFaceOptions { Port = ((IPEndPoint)blocker.LocalEndpoint).Port })]);

            var failure = Assert.Single(await host.StartFacesAsync());

            Assert.Equal("mc-protocol", failure.Protocol);
            await host.DisposeAsync();
        }
        finally
        {
            blocker.Stop();
        }
    }
}
