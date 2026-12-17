using System.Buffers.Binary;

namespace PanelForge;

public record DriverInfo(Driver Kind, int Contract, bool Tcp, bool Poll, bool Write,
    Func<Device, DriverInfo, IProtocolDriver> Create);

/// <summary>Only compiled-in modules may be referenced by a project.</summary>
public static class Drivers
{
    static readonly Dictionary<Driver, DriverInfo> registry = new DriverInfo[]{
        new(Driver.SerialFrame,1,false,false,false,(d,info)=>new ConfiguredFrames(d,info)),
        new(Driver.TcpFrame,1,true,false,false,(d,info)=>new ConfiguredFrames(d,info)),
        new(Driver.ModbusRTU,1,false,true,true,(d,info)=>new ModbusDriver(d,info)),
        new(Driver.ModbusTCP,1,true,true,true,(d,info)=>new ModbusDriver(d,info))
    }.ToDictionary(m => m.Kind);

    public static DriverInfo Describe(Driver driver) => registry.TryGetValue(driver, out var info)
        ? info : throw new InvalidDataException($"未知驱动 {driver}");

    public static IProtocolDriver Open(Device d)
    {
        var info = Describe(d.Driver);
        if (info.Contract != d.Contract) throw new InvalidDataException($"{d.Id} 驱动契约版本不兼容");
        return info.Create(d, info);
    }

    sealed class ConfiguredFrames(Device d, DriverInfo info) : IStreamDriver
    {
        readonly Framer parser = new(d);
        public DriverInfo Info => info;
        public int Lost => parser.Lost;
        public int Remaining => parser.Remaining;
        public List<byte[]> Push(ReadOnlySpan<byte> bytes, long now) => parser.Push(bytes, now);
        public void Verify(ReadOnlySpan<byte> frame) => Wire.Verify(d, frame);
        public decimal Decode(Tag tag, ReadOnlySpan<byte> data, int origin = 0) => Wire.Decode(tag, data, tag.Address - origin, d.Separator);
    }

    sealed class ModbusDriver(Device d, DriverInfo info) : IPollDriver
    {
        public DriverInfo Info => info;
        public int HeaderSize => info.Tcp ? 6 : 3;
        public int PayloadSize(ReadOnlySpan<byte> header)
        {
            if (header.Length != HeaderSize) throw new InvalidDataException("响应头长度错误");
            if (!info.Tcp) return header[1] >= 128 ? 2 : header[1] == 6 ? 5 : header[2] + 2;
            int count = BinaryPrimitives.ReadUInt16BigEndian(header[4..]);
            if (count is < 3 or > 254) throw new InvalidDataException("MBAP 长度非法");
            return count;
        }
        public byte[] Request(ushort transaction, int function, int address, ushort value)
        {
            if (function is not (3 or 4 or 6) || address is < 0 or > 65535 ||
                (function != 6 && (value is < 1 or > 125 || address + value > 65536))) throw new InvalidDataException("请求越界");
            return Modbus.Request(info.Tcp, transaction, checked((byte)d.Station), (byte)function, (ushort)address, value);
        }
        public byte[] Response(byte[] request, byte[] reply) => Modbus.Response(info.Tcp, request, reply);
        public decimal Decode(Tag tag, ReadOnlySpan<byte> payload, int origin = 0) => Wire.Decode(tag, payload, checked((tag.Address - origin) * 2));
    }
}
