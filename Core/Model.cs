using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Encodings.Web;

namespace PanelForge;

public enum Driver { SerialFrame, TcpFrame, ModbusRTU, ModbusTCP }
public enum Framing { Fixed, Delimiter, Length }
public enum Checksum { None, XOR, CRC16 }
public enum FieldType { Int16, UInt16, Int32, UInt32, Float32, Bit, Text }
public enum Order { ABCD, DCBA, CDAB, BADC }
public enum Kind { 数值, 指示灯, 趋势, 数据表, 输入框, 按钮, 报警列表, 连接状态, 文本, 图片, 容器, 仪表盘 }
public enum ActionKind { 跳转, 提交, 确认报警 }
public enum Quality { 未初始化, 有效, 过期, 无效 }
public enum Wave { 正弦, 阶跃, 固定, 报文 }
public class Device
{
    public string Id { get; set; } = "A";
    public int Contract { get; set; } = 1;
    public Driver Driver { get; set; }
    public string Endpoint { get; set; } = "COM3";
    public int Port { get; set; } = 502;
    public int Baud { get; set; } = 115200;
    public string Serial { get; set; } = "8N1";
    public int TimeoutMs { get; set; } = 1000;
    public int Station { get; set; } = 1;
    public Framing Frame { get; set; }
    public string Header { get; set; } = "AA";
    public int Size { get; set; } = 5;
    public string End { get; set; } = "0D0A";
    public int LengthOffset { get; set; } = 1;
    public int LengthWidth { get; set; } = 1;
    public bool LittleLength { get; set; }
    public int Adjust { get; set; } = 2;
    public int MaxBytes { get; set; } = 4096;
    public Checksum Check { get; set; } = Checksum.XOR;
    public int CheckStart { get; set; }
    public int CheckEnd { get; set; } = -1;
    public bool CrcLittle { get; set; } = true;
    public string Separator { get; set; } = ",";
    public string Sample { get; set; } = "AA 01 FD 00 56";
    public string Source { get; set; } = "";
    public bool AllowOverride { get; set; } = true;
    [JsonIgnore] public bool Bus => Drivers.Describe(Driver).Poll;
    [JsonIgnore] public bool Tcp => Drivers.Describe(Driver).Tcp;
    [JsonIgnore] public string Channel => Tcp ? "tcp/" + Id : "serial/" + Endpoint.ToUpperInvariant();
}
public class Tag
{
    public string Id { get; set; } = "T1";
    public string Name { get; set; } = "实测温度";
    public string Device { get; set; } = "A";
    public int Address { get; set; } = 2;
    public int Function { get; set; } = 3;
    public FieldType Type { get; set; } = FieldType.Int16;
    public Order Order { get; set; } = Order.DCBA;
    public int Bit { get; set; }
    public decimal Scale { get; set; } = 0.1m;
    public decimal Offset { get; set; }
    public string Unit { get; set; } = "°C";
    public int Period { get; set; } = 500;
    public int Expiry { get; set; }
    public bool Record { get; set; } = true;
    public bool Writable { get; set; }
    public decimal Min { get; set; }
    public decimal Max { get; set; } = 50;
    public decimal Step { get; set; } = 0.1m;
    public bool Alarm { get; set; }
    public decimal High { get; set; } = 30;
    public decimal Hysteresis { get; set; } = 1;
    public int HoldMs { get; set; } = 3000;
    public string Level { get; set; } = "警告";
    public Wave Wave { get; set; } = Wave.正弦;
    public decimal Base { get; set; } = 25;
    public decimal Amplitude { get; set; } = 6;
    public string Expected { get; set; } = "";
    [JsonIgnore] public int Words => Type is FieldType.Float32 or FieldType.Int32 or FieldType.UInt32 ? 2 : 1;
    public ushort Encode(decimal value)
    {
        if (!Writable || value < Min || value > Max || Step <= 0 || (value - Min) % Step != 0 || Scale == 0)
            throw new InvalidDataException($"禁止写入或超出范围 {Min}–{Max}，步长 {Step}");
        var n = (value - Offset) / Scale;
        if (n != decimal.Truncate(n)) throw new InvalidDataException("无法精确换算");
        var raw = Type == FieldType.Int16 ? unchecked((ushort)checked((short)n)) : checked((ushort)n);
        return Order is Order.BADC or Order.DCBA ? System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(raw) : raw;
    }
}
public class Widget
{
    public string Id { get; set; } = Project.Key();
    public int Contract { get; set; } = WidgetSpec.Contract;
    public decimal Min { get; set; }
    public decimal Max { get; set; } = 100;
    public string FilterDevice { get; set; } = "";
    public string FilterLevel { get; set; } = "";
    public Kind Kind { get; set; }
    public string Title { get; set; } = "";
    public string Bind { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 260;
    public double Height { get; set; } = 136;
    public string Color { get; set; } = "#007F76";
    public double FontSize { get; set; } = 26;
    public int Digits { get; set; } = 1;
    public decimal Threshold { get; set; } = 1;
    public bool Locked { get; set; }
    public string Group { get; set; } = "";
    public string Condition { get; set; } = "";
    public string VisibleIf { get; set; } = "";
    public string Target { get; set; } = "";
    public string Image { get; set; } = "";
    public ActionKind Action { get; set; }
    public bool AutoScale { get; set; } = true;
    public int Seconds { get; set; } = 300;
    [JsonIgnore] public string[] Points => Bind.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
}
public class Sheet
{
    public string Id { get; set; } = Project.Key();
    public string Name { get; set; } = "总览";
    public List<Widget> Items { get; set; } = [];
}
public class Project
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = Key();
    public string Name { get; set; } = "环境试验台";
    public string Version { get; set; } = "1.0.0";
    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public string Home { get; set; } = "";
    public int LogMs { get; set; } = 1000;
    public int Days { get; set; } = 7;
    public bool Simulation { get; set; } = true;
    public List<string> AuthorizedDevices { get; set; } = [];
    public string Icon { get; set; } = "";
    public List<Device> Devices { get; set; } = [];
    public List<Tag> Tags { get; set; } = [];
    public List<Sheet> Sheets { get; set; } = [new()];
    public static string Key() => Guid.NewGuid().ToString("N")[..16];
    public static readonly JsonSerializerOptions Json = new() { RespectNullableAnnotations = true, WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter(null, false) } };
    public static T Clone<T>(T value) => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value, Json), Json)!;
    public string Encode() => JsonSerializer.Serialize(this, Json);
    public static Project Decode(string json)
    {
        var p = JsonSerializer.Deserialize<Project>(json, Json) ?? throw new InvalidDataException();
        if (p.SchemaVersion != 1 || p.Sheets is not { Count: > 0 }) throw new InvalidDataException("工程版本不兼容或缺少页面");
        if (p.AuthorizedDevices == null || p.Devices == null || p.Tags == null || p.Devices.Any(d => d == null) || p.Tags.Any(t => t == null)
            || p.Sheets.Any(s => s?.Items == null || s.Items.Any(w => w == null)))
            throw new InvalidDataException("工程结构无效，请检查设备、点表、页面与控件");
        return p;
    }
    public static Project Demo()
    {
        var p = new Project
        {
            Devices = [new(), new() { Id = "B", Driver = Driver.ModbusTCP, Endpoint = "127.0.0.1", Sample = "" }],
            Tags = [new() { Alarm = true, Expected = "25.3" }, new() { Id = "S1", Name = "目标温度", Device = "B", Address = 10, Order = Order.ABCD, Type = FieldType.UInt16, Writable = true, Wave = Wave.固定 }]
        };
        p.Sheets[0].Items = [
            new(){Kind=Kind.文本,Title="温控试验台   /   THERMAL BENCH",X=32,Y=20,Width=740,Height=56,FontSize=26,Color="#173452"},
            new(){Kind=Kind.数值,Title="实测温度",Bind="T1",X=32,Y=96,Width=392,Height=144,FontSize=42},
            new(){Kind=Kind.数值,Title="目标温度",Bind="S1",X=448,Y=96,Width=392,Height=144,FontSize=42,Color="#3464DA"},
            new(){Kind=Kind.连接状态,Title="通信通道",X=864,Y=96,Width=384,Height=144},
            new(){Kind=Kind.趋势,Title="温度变化",Bind="T1,S1",X=32,Y=264,Width=808,Height=424,Seconds=60},
            new(){Kind=Kind.输入框,Title="调整目标温度",Bind="S1",X=864,Y=264,Width=384,Height=144},
            new(){Kind=Kind.报警列表,Title="报警记录",X=864,Y=432,Width=384,Height=256}
        ];
        return p;
    }
}
public record Sample(string Id, decimal? Value, Quality Quality, DateTimeOffset At, long Seq);
