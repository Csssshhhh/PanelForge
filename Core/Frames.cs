using System.Buffers.Binary;
using System.Globalization;
using System.Text;
namespace PanelForge;

public static class Wire
{
    public static byte[] Bytes(string text) => text.StartsWith("text:", StringComparison.Ordinal)
        ? Encoding.UTF8.GetBytes(text[5..]) : Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c))));
    public static ushort Crc(ReadOnlySpan<byte> data)
    {
        ushort crc = 0xffff;
        foreach (var b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++) crc = (ushort)((crc >> 1) ^ ((crc & 1) == 0 ? 0 : 0xA001));
        }
        return crc;
    }
    public static void Verify(Device d, ReadOnlySpan<byte> frame)
    {
        if (d.Check == Checksum.None) return;
        int tail = d.Frame == Framing.Delimiter ? Bytes(d.End).Length : 0;
        int size = d.Check == Checksum.XOR ? 1 : 2;
        int pos = frame.Length - tail - size;
        var span = frame[d.CheckStart..(d.CheckEnd < 0 ? pos : d.CheckEnd)];
        if (span.IsEmpty || d.CheckEnd > pos) throw new InvalidDataException("校验区间越界");
        if (d.Check == Checksum.XOR)
        {
            byte sum = 0; foreach (byte b in span) sum ^= b;
            if (frame[pos] != sum) throw new InvalidDataException("XOR 校验错误");
        }
        else if (Crc(span) != (d.CrcLittle ? BinaryPrimitives.ReadUInt16LittleEndian(frame[pos..]) : BinaryPrimitives.ReadUInt16BigEndian(frame[pos..])))
            throw new InvalidDataException("CRC 校验错误");
    }
    public static decimal Decode(Tag t, ReadOnlySpan<byte> data, int address, string separator = ",")
    {
        decimal raw;
        if (t.Type == FieldType.Text)
        {
            string value = new UTF8Encoding(false, true).GetString(data).Trim().Split(separator)[address];
            raw = decimal.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
        }
        else
        {
            Span<byte> buf = stackalloc byte[t.Words * 2];
            data.Slice(address, buf.Length).CopyTo(buf);
            if (t.Order is Order.DCBA or Order.BADC)
                for (int i = 0; i < buf.Length; i += 2) (buf[i], buf[i + 1]) = (buf[i + 1], buf[i]);
            if (buf.Length == 4 && t.Order is Order.CDAB or Order.DCBA)
            {
                (buf[0], buf[2]) = (buf[2], buf[0]); (buf[1], buf[3]) = (buf[3], buf[1]);
            }
            raw = t.Type switch
            {
                FieldType.Bit => (BinaryPrimitives.ReadUInt16BigEndian(buf) >> t.Bit) & 1,
                FieldType.Int16 => BinaryPrimitives.ReadInt16BigEndian(buf),
                FieldType.UInt16 => BinaryPrimitives.ReadUInt16BigEndian(buf),
                FieldType.Int32 => BinaryPrimitives.ReadInt32BigEndian(buf),
                FieldType.UInt32 => BinaryPrimitives.ReadUInt32BigEndian(buf),
                FieldType.Float32 => (decimal)BinaryPrimitives.ReadSingleBigEndian(buf),
                _ => throw new InvalidDataException()
            };
        }
        return raw * t.Scale + t.Offset;
    }
}

public sealed class Framer(Device d)
{
    readonly List<byte> pending = [];
    readonly byte[] header = Wire.Bytes(d.Header);
    readonly byte[] end = d.Frame == Framing.Delimiter ? Wire.Bytes(d.End) : [];
    long? start;
    public int Lost { get; private set; }
    public int Remaining => pending.Count;
    public void Expire(long now)
    {
        if (start != null && now - start >= d.TimeoutMs) { Lost++; pending.Clear(); start = null; }
    }
    public List<byte[]> Push(ReadOnlySpan<byte> bytes, long now)
    {
        Expire(now);
        List<byte[]> frames = [];
        foreach (byte b in bytes)
        {
            start ??= now;
            pending.Add(b);
            while (pending.Count > 0 && !pending.Take(header.Length).SequenceEqual(header.Take(pending.Count)))
            {
                pending.RemoveAt(0); Lost++;
            }
            int n = pending.Count;
            if (n == 0) { start = null; continue; }
            if (n < header.Length) continue;
            int size = d.Size;
            if (d.Frame == Framing.Length)
            {
                if (n < d.LengthOffset + d.LengthWidth) continue;
                long l = 0;
                for (int i = 0; i < d.LengthWidth; i++) l = l * 256 + pending[d.LengthOffset + (d.LittleLength ? d.LengthWidth - i - 1 : i)];
                size = (int)Math.Clamp(l + d.Adjust, 0, int.MaxValue);
            }
            if (d.Frame == Framing.Delimiter)
                size = n >= end.Length && pending.TakeLast(end.Length).SequenceEqual(end) ? n : d.MaxBytes;
            if (n == size && n <= d.MaxBytes && (d.Frame != Framing.Delimiter || pending.TakeLast(end.Length).SequenceEqual(end)))
            {
                frames.Add(pending.ToArray());
            }
            else if (n < d.MaxBytes && n < size) continue;
            else Lost++;
            pending.Clear(); start = null;
        }
        return frames;
    }
}

public static class Modbus
{
    public static byte[] Request(bool tcp, ushort transaction, byte unit, byte function, ushort address, ushort value)
    {
        byte[] pdu = [unit, function, (byte)(address >> 8), (byte)address, (byte)(value >> 8), (byte)value];
        if (tcp) return [(byte)(transaction >> 8), (byte)transaction, 0, 0, 0, 6, .. pdu];
        ushort crc = Wire.Crc(pdu); return [.. pdu, (byte)crc, (byte)(crc >> 8)];
    }
    public static byte[] Response(bool tcp, byte[] request, byte[] frame)
    {
        var q = request.AsSpan(tcp ? 6 : 0, 6);
        if (tcp)
        {
            if (frame.Length < 9 || !frame.AsSpan(0, 4).SequenceEqual(request.AsSpan(0, 4)) || BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(4)) != frame.Length - 6)
                throw new InvalidDataException("事务号或长度错误");
        }
        else if (frame.Length < 5 || Wire.Crc(frame) != 0) throw new InvalidDataException("RTU 校验失败");
        var r = tcp ? frame.AsSpan(6) : frame.AsSpan(0, frame.Length - 2);
        if (r[0] != q[0]) throw new InvalidDataException("站号不符");
        if (r[1] == (q[1] | 128)) throw new InvalidDataException($"Modbus 异常 {r[2]:X2}");
        if (q[1] == 6 && r.SequenceEqual(q)) return [];
        if (q[1] == 6 || r[1] != q[1] || r[2] != r.Length - 3 || r[2] != 2 * BinaryPrimitives.ReadUInt16BigEndian(q[4..]))
            throw new InvalidDataException("响应不匹配");
        return r[3..].ToArray();
    }
}
