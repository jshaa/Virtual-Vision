namespace VirtualVision.Drivers;

/// <summary>The memory areas a Modbus request operates on.</summary>
public interface IModbusMemory
{
    /// <summary>Read/write bits.</summary>
    bool[] Coils { get; }

    /// <summary>Read-only bits.</summary>
    bool[] Discretes { get; }

    /// <summary>Read/write registers.</summary>
    ushort[] Holding { get; }

    /// <summary>Read-only registers.</summary>
    ushort[] Input { get; }

    /// <summary>Records that a request changed memory.</summary>
    void MarkWritten();
}

/// <summary>Modbus application protocol, independent of transport and time: PDU in, PDU out.</summary>
public static class ModbusProtocol
{
    /// <summary>Exception code: the function is not supported.</summary>
    public const byte IllegalFunction = 1;

    /// <summary>Exception code: the address range is invalid.</summary>
    public const byte IllegalDataAddress = 2;

    /// <summary>Exception code: a value in the request is invalid.</summary>
    public const byte IllegalDataValue = 3;

    /// <summary>Exception code: the server failed while handling the request.</summary>
    public const byte ServerDeviceFailure = 4;

    private const int AddressSpace = 65536;

    /// <summary>Builds an exception response.</summary>
    /// <param name="function">The request's function code.</param>
    /// <param name="code">The exception code.</param>
    /// <returns>The response PDU.</returns>
    public static byte[] Exception(byte function, byte code) => [(byte)(function | 0x80), code];

    /// <summary>Handles a request. Never throws on malformed input: those cases return an exception response.</summary>
    /// <param name="pdu">Function code followed by its data.</param>
    /// <param name="memory">The memory to operate on.</param>
    /// <returns>The response PDU.</returns>
    public static byte[] Process(ReadOnlySpan<byte> pdu, IModbusMemory memory)
    {
        ArgumentNullException.ThrowIfNull(memory);
        if (pdu.Length == 0)
        {
            return Exception(0, IllegalFunction);
        }

        var function = pdu[0];
        switch (function)
        {
            case 1:
                return ReadBits(pdu, memory.Coils);
            case 2:
                return ReadBits(pdu, memory.Discretes);
            case 3:
                return ReadRegisters(pdu, memory.Holding);
            case 4:
                return ReadRegisters(pdu, memory.Input);
            case 5:
                return WriteSingleCoil(pdu, memory);
            case 6:
                return WriteSingleRegister(pdu, memory);
            case 15:
                return WriteMultipleCoils(pdu, memory);
            case 16:
                return WriteMultipleRegisters(pdu, memory);
            default:
                return Exception(function, IllegalFunction);
        }
    }

    private static int ReadUInt16(ReadOnlySpan<byte> data, int offset) => (data[offset] << 8) | data[offset + 1];

    private static byte[] ReadBits(ReadOnlySpan<byte> pdu, bool[] area)
    {
        if (pdu.Length != 5)
        {
            return Exception(pdu[0], IllegalDataValue);
        }

        var start = ReadUInt16(pdu, 1);
        var count = ReadUInt16(pdu, 3);
        if (count is < 1 or > 2000)
        {
            return Exception(pdu[0], IllegalDataValue);
        }

        if (start + count > AddressSpace)
        {
            return Exception(pdu[0], IllegalDataAddress);
        }

        var byteCount = (count + 7) / 8;
        var response = new byte[2 + byteCount];
        response[0] = pdu[0];
        response[1] = (byte)byteCount;
        for (var i = 0; i < count; i++)
        {
            if (area[start + i])
            {
                response[2 + (i / 8)] |= (byte)(1 << (i % 8));
            }
        }

        return response;
    }

    private static byte[] ReadRegisters(ReadOnlySpan<byte> pdu, ushort[] area)
    {
        if (pdu.Length != 5)
        {
            return Exception(pdu[0], IllegalDataValue);
        }

        var start = ReadUInt16(pdu, 1);
        var count = ReadUInt16(pdu, 3);
        if (count is < 1 or > 125)
        {
            return Exception(pdu[0], IllegalDataValue);
        }

        if (start + count > AddressSpace)
        {
            return Exception(pdu[0], IllegalDataAddress);
        }

        var response = new byte[2 + (count * 2)];
        response[0] = pdu[0];
        response[1] = (byte)(count * 2);
        for (var i = 0; i < count; i++)
        {
            response[2 + (i * 2)] = (byte)(area[start + i] >> 8);
            response[3 + (i * 2)] = (byte)area[start + i];
        }

        return response;
    }

    private static byte[] WriteSingleCoil(ReadOnlySpan<byte> pdu, IModbusMemory memory)
    {
        if (pdu.Length != 5)
        {
            return Exception(pdu[0], IllegalDataValue);
        }

        var value = ReadUInt16(pdu, 3);
        if (value is not (0x0000 or 0xFF00))
        {
            return Exception(pdu[0], IllegalDataValue);
        }

        memory.Coils[ReadUInt16(pdu, 1)] = value == 0xFF00;
        memory.MarkWritten();
        return pdu.ToArray();
    }

    private static byte[] WriteSingleRegister(ReadOnlySpan<byte> pdu, IModbusMemory memory)
    {
        if (pdu.Length != 5)
        {
            return Exception(pdu[0], IllegalDataValue);
        }

        memory.Holding[ReadUInt16(pdu, 1)] = (ushort)ReadUInt16(pdu, 3);
        memory.MarkWritten();
        return pdu.ToArray();
    }

    private static byte[] WriteMultipleCoils(ReadOnlySpan<byte> pdu, IModbusMemory memory)
    {
        if (pdu.Length < 6)
        {
            return Exception(pdu[0], IllegalDataValue);
        }

        var start = ReadUInt16(pdu, 1);
        var count = ReadUInt16(pdu, 3);
        var byteCount = pdu[5];
        if (count is < 1 or > 1968 || byteCount != (count + 7) / 8 || pdu.Length != 6 + byteCount)
        {
            return Exception(pdu[0], IllegalDataValue);
        }

        if (start + count > AddressSpace)
        {
            return Exception(pdu[0], IllegalDataAddress);
        }

        for (var i = 0; i < count; i++)
        {
            memory.Coils[start + i] = (pdu[6 + (i / 8)] & (1 << (i % 8))) != 0;
        }

        memory.MarkWritten();
        return pdu[..5].ToArray();
    }

    private static byte[] WriteMultipleRegisters(ReadOnlySpan<byte> pdu, IModbusMemory memory)
    {
        if (pdu.Length < 6)
        {
            return Exception(pdu[0], IllegalDataValue);
        }

        var start = ReadUInt16(pdu, 1);
        var count = ReadUInt16(pdu, 3);
        var byteCount = pdu[5];
        if (count is < 1 or > 123 || byteCount != count * 2 || pdu.Length != 6 + byteCount)
        {
            return Exception(pdu[0], IllegalDataValue);
        }

        if (start + count > AddressSpace)
        {
            return Exception(pdu[0], IllegalDataAddress);
        }

        for (var i = 0; i < count; i++)
        {
            memory.Holding[start + i] = (ushort)ReadUInt16(pdu, 6 + (i * 2));
        }

        memory.MarkWritten();
        return pdu[..5].ToArray();
    }
}
