using System.Net;
using System.Text.Json;
using FluentModbus;
using VirtualVision.Abstractions;
using VirtualVision.Drivers;
using VirtualVision.Engine;
using Xunit;

namespace VirtualVision.Drivers.Tests;

public sealed class PlcTests
{
    private static PlcOptions TagMap() => new()
    {
        Tags =
        [
            new PlcTagOptions { Name = "Run", Address = "coil:0", Type = "bool" },
            new PlcTagOptions { Name = "Sensor", Address = "discrete:1", Type = "bool" },
            new PlcTagOptions { Name = "Speed", Address = "holding:100", Type = "int16", Initial = -5 },
            new PlcTagOptions { Name = "Count", Address = "holding:110", Type = "int32", Initial = 70000 },
            new PlcTagOptions { Name = "Temp", Address = "holding:120", Type = "float32", Initial = 1.5 },
            new PlcTagOptions { Name = "Status", Address = "input:5", Type = "uint16", Initial = 65000 },
        ],
    };

    private static (SimulationEngine Engine, DeviceHost Host, VirtualPlcDevice Plc) Create(PlcOptions? options = null, ulong seed = 1)
    {
        var engine = new SimulationEngine(seed);
        var host = new DeviceHost(engine);
        var plc = new VirtualPlcDevice("plc", options ?? TagMap());
        host.Add(plc);
        host.StartDevices();
        return (engine, host, plc);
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
        }
    }

    [Fact]
    public void Reset_ReportsTheTagsItChanged()
    {
        var (engine, _, plc) = Create();
        using (engine)
        {
            plc.WriteTag("Speed", 7);
            plc.WriteTag("Run", 1);
            var changes = new List<(string, double)>();
            plc.TagChanged += (t, v) => changes.Add((t, v));

            plc.Reset();

            Assert.Equal([("Run", 0.0), ("Speed", -5.0)], changes);
        }
    }

    [Fact]
    public void Fault_NoResponse_StillCompletesTheRequest_WithoutAReplyOrDisconnect()
    {
        var (engine, host, plc) = Create();
        using (engine)
        {
            host.Faults("plc").Arm(new FaultSpec("modbus-no-response", Count: 1));
            var replies = new List<ModbusReply>();

            plc.HandleRequest([3, 0, 100, 0, 1], replies.Add);
            plc.HandleRequest([3, 0, 100, 0, 1], replies.Add);
            engine.RunUntil();

            Assert.Equal(2, replies.Count);
            Assert.Equal(new ModbusReply(null, Disconnect: false), replies[0]);
            Assert.NotNull(replies[1].Pdu);
        }
    }

    [Theory]
    [InlineData("Run", 0)]
    [InlineData("Speed", -5)]
    [InlineData("Count", 70000)]
    [InlineData("Temp", 1.5)]
    [InlineData("Status", 65000)]
    public void Tags_ReadInitialValues_WithTheirType(string tag, double expected)
    {
        var (engine, _, plc) = Create();
        using (engine)
        {
            Assert.Equal(expected, plc.ReadTag(tag));
        }
    }

    [Fact]
    public void WriteTag_RaisesChange_OnlyWhenValueChanges()
    {
        var (engine, _, plc) = Create();
        using (engine)
        {
            var changes = new List<(string, double)>();
            plc.TagChanged += (t, v) => changes.Add((t, v));

            plc.WriteTag("Speed", 7);
            plc.WriteTag("Speed", 7);

            Assert.Equal([("Speed", 7.0)], changes);
        }
    }

    [Fact]
    public void WordOrder_LowFirst_SwapsRegistersOf32BitTags()
    {
        var options = TagMap();
        options.WordOrder = "low-first";
        var (engine, _, plc) = Create(options);
        using (engine)
        {
            byte[]? reply = null;
            plc.WriteTag("Count", 0x00010002);
            plc.HandleRequest([3, 0, 110, 0, 2], r => reply = r.Pdu);
            engine.RunUntil();

            Assert.Equal(new byte[] { 3, 4, 0, 2, 0, 1 }, reply);
        }
    }

    [Fact]
    public void Tag_WithBadAddress_IsRejectedAtConstruction()
    {
        var options = new PlcOptions { Tags = [new PlcTagOptions { Name = "X", Address = "D100" }] };

        var ex = Assert.Throws<ArgumentException>(() => new VirtualPlcDevice("p", options));

        Assert.Contains("D100", ex.Message);
    }

    [Fact]
    public void Protocol_MalformedInput_ReturnsExceptionResponses_NeverThrows()
    {
        var (engine, _, plc) = Create();
        using (engine)
        {
            byte[]? Send(byte[] pdu)
            {
                byte[]? reply = null;
                plc.HandleRequest(pdu, r => reply = r.Pdu);
                engine.RunUntil();
                return reply;
            }

            Assert.Equal(new byte[] { 0xD9, ModbusProtocol.IllegalFunction }, Send([0x59]));
            Assert.Equal(new byte[] { 0x83, ModbusProtocol.IllegalDataValue }, Send([3, 0, 0, 0, 0]));
            Assert.Equal(new byte[] { 0x83, ModbusProtocol.IllegalDataValue }, Send([3, 0, 0, 0, 200]));
            Assert.Equal(new byte[] { 0x83, ModbusProtocol.IllegalDataAddress }, Send([3, 0xFF, 0xFF, 0, 2]));
            Assert.Equal(new byte[] { 0x85, ModbusProtocol.IllegalDataValue }, Send([5, 0, 0, 0x12, 0x34]));
            Assert.Equal(new byte[] { 0x90, ModbusProtocol.IllegalDataValue }, Send([16, 0, 0, 0, 2, 3, 0, 0, 0]));
            Assert.Equal(new byte[] { 0x83, ModbusProtocol.IllegalDataValue }, Send([3, 0]));
        }
    }

    [Fact]
    public void Faults_DelayAndException_FollowSimulationTime()
    {
        var (engine, host, plc) = Create(new PlcOptions { Tags = TagMap().Tags, ResponseDelayMs = 2 });
        using (engine)
        {
            host.Faults("plc").Arm(new FaultSpec("modbus-delay", Count: 1, Magnitude: 50));
            host.Faults("plc").Arm(new FaultSpec("modbus-exception", Count: 1, Magnitude: 6));
            byte[]? reply = null;
            plc.HandleRequest([3, 0, 100, 0, 1], r => reply = r.Pdu);
            engine.RunUntil();

            Assert.Equal(52.0, new SimDuration(engine.Now.Nanoseconds).TotalMilliseconds);
            Assert.Equal(new byte[] { 0x83, 6 }, reply);
        }
    }

    [Fact]
    public void Fault_StuckTag_IgnoresWrites_FromBothSides()
    {
        var (engine, host, plc) = Create();
        using (engine)
        {
            host.Faults("plc").Arm(new FaultSpec("stuck-tag", Text: "Speed"));

            plc.WriteTag("Speed", 99);
            plc.HandleRequest([6, 0, 100, 0, 42], _ => { });
            engine.RunUntil();

            Assert.Equal(-5, plc.ReadTag("Speed"));
        }
    }

    private static async Task<(SimulationEngine, DeviceHost, VirtualPlcDevice, ModbusTcpClient)> StartOverTcp(PlcOptions? options = null)
    {
        var engine = new SimulationEngine();
        var host = new DeviceHost(engine);
        var plc = new VirtualPlcDevice("plc", options ?? TagMap());
        var face = new ModbusTcpFace(plc, new ModbusFaceOptions { Port = 0 });
        host.Add(plc, [face]);
        host.StartDevices();
        Assert.Empty(await host.StartFacesAsync());
        engine.Start(ClockMode.RealTime);
        var client = new ModbusTcpClient { ReadTimeout = 5000, WriteTimeout = 5000 };
        client.Connect(new IPEndPoint(IPAddress.Loopback, face.BoundPort), ModbusEndianness.BigEndian);
        return (engine, host, plc, client);
    }

    private static async Task Shutdown(SimulationEngine engine, DeviceHost host, ModbusTcpClient client)
    {
        client.Dispose();
        await host.DisposeAsync();
        await engine.StopAsync();
        engine.Dispose();
    }

    [Fact]
    public async Task ExternalClient_ReadsAndWrites_OverRealTcp()
    {
        var (engine, host, plc, client) = await StartOverTcp();
        try
        {
            // A third-party client library proves wire compatibility, not just agreement with our own code.
            Assert.Equal(-5, client.ReadHoldingRegisters<short>(0, 100, 1)[0]);

            client.WriteSingleRegister(0, 100, (short)321);
            client.WriteSingleCoil(0, 0, true);
            client.WriteMultipleRegisters(0, 200, new short[] { 1, 2, 3 });

            Assert.Equal(321, await engine.InvokeAsync(() => plc.ReadTag("Speed")));
            Assert.Equal(1, await engine.InvokeAsync(() => plc.ReadTag("Run")));
            Assert.Equal(new short[] { 1, 2, 3 }, client.ReadHoldingRegisters<short>(0, 200, 3).ToArray());
            Assert.Equal(1, client.ReadCoils(0, 0, 1)[0] & 1);
            Assert.Equal(65000, client.ReadInputRegisters<ushort>(0, 5, 1)[0]);

            await engine.InvokeAsync(() =>
            {
                plc.WriteTag("Sensor", 1);
                return true;
            });
            Assert.Equal(1, client.ReadDiscreteInputs(0, 1, 1)[0] & 1);

            client.WriteMultipleCoils(0, 8, [true, false, true]);
            Assert.Equal(0b101, client.ReadCoils(0, 8, 3)[0] & 0b111);
        }
        finally
        {
            await Shutdown(engine, host, client);
        }
    }

    [Fact]
    public async Task StringTag_IsTwoCharactersPerRegister_HighByteFirst_OverRealTcp()
    {
        var options = TagMap();
        options.Tags.Add(new PlcTagOptions { Name = "Code", Address = "holding:300", Type = "string", Length = 5 });
        var (engine, host, plc, client) = await StartOverTcp(options);
        try
        {
            var seen = new List<string>();
            await engine.InvokeAsync(() =>
            {
                plc.TextChanged += (_, text) => seen.Add(text);
                plc.WriteText("Code", "AB1");
                return true;
            });

            Assert.Equal(new ushort[] { 0x4142, 0x3100, 0 }, client.ReadHoldingRegisters<ushort>(0, 300, 3).ToArray());

            client.WriteMultipleRegisters(0, 300, new ushort[] { 0x4F4B, 0, 0 });

            Assert.Equal("OK", await engine.InvokeAsync(() => plc.ReadText("Code")));
            Assert.Equal(["AB1", "OK"], await engine.InvokeAsync(() => seen.ToList()));
            Assert.True(double.IsNaN(await engine.InvokeAsync(() => plc.ReadTag("Code"))));
        }
        finally
        {
            await Shutdown(engine, host, client);
        }
    }

    [Theory]
    [InlineData("coil:1", 4, "high-first")]
    [InlineData("holding:1", 0, "high-first")]
    [InlineData("holding:65535", 4, "high-first")]
    [InlineData("holding:1", 4, "middle")]
    public void StringTag_WithBadSettings_IsRejected(string address, int length, string byteOrder)
    {
        var options = new PlcOptions { Tags = [new PlcTagOptions { Name = "T", Address = address, Type = "string", Length = length, ByteOrder = byteOrder }] };

        Assert.Throws<ArgumentException>(() => new VirtualPlcDevice("p", options));
    }

    [Fact]
    public async Task ExternalClient_SeesTagWrittenBySimulation()
    {
        var (engine, host, plc, client) = await StartOverTcp();
        try
        {
            await engine.InvokeAsync(() =>
            {
                plc.WriteTag("Speed", 1234);
                return true;
            });

            Assert.Equal(1234, client.ReadHoldingRegisters<short>(0, 100, 1)[0]);
        }
        finally
        {
            await Shutdown(engine, host, client);
        }
    }

    [Fact]
    public async Task ExternalClient_ReceivesInjectedModbusException()
    {
        var (engine, host, plc, client) = await StartOverTcp();
        try
        {
            await engine.InvokeAsync(() =>
            {
                host.Faults("plc").Arm(new FaultSpec("modbus-exception", Count: 1, Magnitude: 4));
                return true;
            });

            Assert.Throws<ModbusException>(() => client.ReadHoldingRegisters<short>(0, 100, 1));
            Assert.Equal(-5, client.ReadHoldingRegisters<short>(0, 100, 1)[0]);
        }
        finally
        {
            await Shutdown(engine, host, client);
        }
    }

    [Fact]
    public async Task PortConflict_IsReportedByTheHost_NotThrown()
    {
        using var first = new SimulationEngine();
        var firstHost = new DeviceHost(first);
        var firstFace = new ModbusTcpFace(new VirtualPlcDevice("a", TagMap()), new ModbusFaceOptions { Port = 0 });
        firstHost.Add(new VirtualPlcDevice("unused", TagMap()), [firstFace]);
        await firstHost.StartFacesAsync();

        using var second = new SimulationEngine();
        var secondHost = new DeviceHost(second);
        secondHost.Add(new VirtualPlcDevice("b", TagMap()), [new ModbusTcpFace(new VirtualPlcDevice("c", TagMap()), new ModbusFaceOptions { Port = firstFace.BoundPort })]);

        var failures = await secondHost.StartFacesAsync();

        var failure = Assert.Single(failures);
        Assert.Equal("b", failure.DeviceId);
        Assert.Equal("modbus-tcp", failure.Protocol);
        await secondHost.DisposeAsync();
        await firstHost.DisposeAsync();
    }

    [Fact]
    public void Driver_BindsSettingsFromProjectJson()
    {
        var settings = JsonDocument.Parse("""{ "tags": [ { "name": "A", "address": "holding:1", "type": "uint16", "initial": 9 } ], "responseDelayMs": 3 }""").RootElement;
        var face = JsonDocument.Parse("""{ "port": 0 }""").RootElement;
        var driver = new ModbusPlcDriver();
        var config = new DeviceConfig("p", "P", settings, [new FaceConfig("modbus-tcp", face)]);

        var device = driver.CreateDevice(ModbusPlcDriver.TypeId, config);
        using var engine = new SimulationEngine();
        new DeviceHost(engine).Add(device);

        Assert.Equal(9, device.GetCapability<IPlcMemory>()!.ReadTag("A"));
        Assert.IsType<ModbusTcpFace>(Assert.Single(driver.CreateFaces(device, config)));
    }
}
