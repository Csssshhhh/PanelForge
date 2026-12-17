using System.Buffers.Binary;
using System.Text;
namespace PanelForge;

public record Packet(DateTimeOffset Time, string Device, string Direction, string Data, string Result, string Request = "")
{
    public string Describe(Project p)
    {
        var text = new StringBuilder().AppendLine($"{Time.LocalDateTime:yyyy-MM-dd HH:mm:ss.fff}   {Device}   {Direction}   {Result}")
            .AppendLine(Data);
        if (Data == "") return text.ToString();
        try
        {
            var d = p.Devices.Single(d => d.Id == Device);
            var driver = Drivers.Open(d);
            var payload = Convert.FromHexString(Data);
            var tags = p.Tags.Where(t => t.Device == Device);
            int origin = 0, first = 0;
            if (driver is IPollDriver poll)
            {
                var query = Direction == "TX" ? payload : Convert.FromHexString(Request);
                int offset = d.Tcp ? 6 : 0;
                int function = query[offset + 1];
                origin = BinaryPrimitives.ReadUInt16BigEndian(query.AsSpan(offset + 2));
                int count = BinaryPrimitives.ReadUInt16BigEndian(query.AsSpan(offset + 4));
                text.AppendLine($"站号 {query[offset]}   功能 {function:00}   起始寄存器 {origin}");
                if (Direction != "TX") payload = poll.Response(query, payload);
                if (function == 6) return text.AppendLine($"写入原始值 {count}，以独立回读为准").ToString();
                if (Direction == "TX") return text.AppendLine($"读取 {count} 个寄存器").ToString();
                first = offset + 3;
                tags = tags.Where(t => t.Function == function && t.Address >= origin && t.Address + t.Words <= origin + count);
            }
            else ((IStreamDriver)driver).Verify(payload);
            foreach (var t in tags)
            {
                int start = first + (t.Address - origin) * (d.Bus ? 2 : 1);
                string range = t.Type == FieldType.Text ? $"字段 {t.Address}" : $"字节 {start}–{start + t.Words * 2 - 1}";
                var unscaled = Project.Clone(t); unscaled.Scale = 1; unscaled.Offset = 0;
                var raw = driver.Decode(unscaled, payload, origin);
                text.AppendLine($"{t.Id}   {range}   {t.Type} {t.Order}   {raw} × {t.Scale} + {t.Offset} = {driver.Decode(t, payload, origin)} {t.Unit}");
            }
        }
        catch (Exception e) { text.AppendLine("报文无法解析 · " + e.Message); }
        return text.ToString();
    }
}
