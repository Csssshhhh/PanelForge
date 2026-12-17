using System.Globalization;
using System.Text.RegularExpressions;
namespace PanelForge;

public static class Rules
{
    public static bool Evaluate(string expression, Func<string, decimal?> resolve)
    {
        if (string.IsNullOrWhiteSpace(expression)) return true;
        bool result = false, valid = true;
        foreach (var term in expression.Split("||"))
        {
            bool group = true;
            foreach (var test in term.Split("&&"))
            {
                var m = Regex.Match(test, @"^\s*([\w.-]+)\s*(==|!=|<=|>=|<|>)\s*(-?\d+(?:\.\d+)?)\s*$");
                if (!m.Success) throw new InvalidDataException("条件格式应为 T1 > 25 && S1 <= 30");
                var val = resolve(m.Groups[1].Value);
                if (val == null) valid = false;
                var n = decimal.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                group &= m.Groups[2].Value switch
                {
                    "==" => val == n,
                    "!=" => val != n,
                    ">" => val > n,
                    ">=" => val >= n,
                    "<" => val < n,
                    "<=" => val <= n,
                    _ => false
                };
            }
            result |= group;
        }
        return result && valid;
    }
    public static string Test(Device d, IEnumerable<Tag> tags)
    {
        var parser = (IStreamDriver)Drivers.Open(d);
        var frames = parser.Push(Wire.Bytes(d.Sample), 0);
        if (frames.Count != 1 || parser.Remaining != 0 || parser.Lost != 0) throw new InvalidDataException("样本未解析为单个完整帧");
        parser.Verify(frames[0]);
        List<string> result = [];
        foreach (var t in tags)
        {
            var raw = parser.Decode(new Tag { Type = t.Type, Order = t.Order, Scale = 1, Bit = t.Bit, Address = t.Address }, frames[0]);
            var v = raw * t.Scale + t.Offset;
            if (t.Expected != "" && decimal.Parse(t.Expected, CultureInfo.InvariantCulture) != v) throw new InvalidDataException($"{t.Id} 样本结果 {v} ≠ {t.Expected}");
            result.Add($"{t.Id} [{t.Address}] {raw} → {v} {t.Unit}");
        }
        return string.Join("\n", result);
    }
    public static List<string> Errors(this Project p)
    {
        List<string> errors = [];
        void Check(bool valid, string reason) { if (!valid) errors.Add(reason); }
        void Ids(IEnumerable<string> keys, string name)
        {
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
            foreach (var k in keys) Check(Regex.IsMatch(k, @"^\w[\w.-]{0,63}$") && seen.Add(k), $"{name} ID 无效或重复 {k}");
        }
        Check(Regex.IsMatch(p.Id, "^[a-f0-9]{16}$") && p.Name.Trim() != "" && Version.TryParse(p.Version, out _), "工程名称、编号或版本无效");
        Check(p.Width is >= 320 and <= 8192 && p.Height is >= 240 and <= 8192 && p.LogMs >= 100 && p.Days is > 0 and <= 3650, "画布或存储参数越界");
        Check(p.Sheets.Count > 0 && (p.Home == "" || p.Sheets.Any(x => x.Id == p.Home)), "缺少首页");
        Ids(p.Sheets.Select(x => x.Id), "页面"); Ids(p.Devices.Select(x => x.Id), "设备"); Ids(p.Tags.Select(x => x.Id), "点位");
        Ids(p.Sheets.SelectMany(x => x.Items).Select(x => x.Id), "控件");
        foreach (string id in p.AuthorizedDevices)
            Check(p.Tags.Any(t => t.Device == id && t.Writable), id + " 未配置可写点，不能授予现场写入权限");
        if (p.Devices.Any(d => !Enum.IsDefined(d.Driver))) return ["未知设备驱动"];
        foreach (var d in p.Devices) Check(Drivers.Describe(d.Driver).Contract == d.Contract, d.Id + " 驱动契约版本不兼容");
        foreach (var g in p.Devices.GroupBy(d => d.Channel, StringComparer.OrdinalIgnoreCase))
        {
            if (g.Count() > 1) Check(g.All(x => x.Driver == Driver.ModbusRTU && x.Serial == g.First().Serial && x.Baud == g.First().Baud) && g.Select(x => x.Station).Distinct().Count() == g.Count(), g.Key + " 通道重复或站号冲突");
        }
        foreach (var d in p.Devices)
        {
            Check(Enum.IsDefined(d.Check) && Enum.IsDefined(d.Frame), d.Id + " 分帧或校验模式无效");
            Check(d.TimeoutMs is >= 50 and <= 60000 && (d.Tcp ? Uri.CheckHostName(d.Endpoint) != UriHostNameType.Unknown && d.Port is >= 1 and <= 65535 :
                Regex.IsMatch(d.Endpoint, @"^COM[1-9]\d*$", RegexOptions.IgnoreCase) && d.Baud > 0 && Regex.IsMatch(d.Serial, "^[78][NEO][12]$")), d.Id + " 连接参数错误");
            if (d.Bus) Check(d.Station >= 1 && d.Station <= (d.Tcp ? 255 : 247), d.Id + " 站号越界");
            else try
                {
                    Check(d.MaxBytes is >= 1 and <= 65536 && d.Size > 0 && d.LengthOffset >= 0 && d.LengthOffset <= d.MaxBytes && d.LengthWidth is 1 or 2 or 4 && (d.Frame != Framing.Delimiter || Wire.Bytes(d.End).Length > 0) && Wire.Bytes(d.Header).Length <= d.MaxBytes, d.Id + " 帧长规则无效");
                    Test(d, p.Tags.Where(t => t.Device == d.Id));
                }
                catch (Exception e) { errors.Add(d.Id + " 样本 " + e.Message); }
        }
        foreach (var t in p.Tags)
        {
            var d = p.Devices.Find(x => x.Id == t.Device);
            if (d == null) { errors.Add(t.Id + " 缺少设备 " + t.Device); continue; }
            Check(Enum.IsDefined(t.Type) && Enum.IsDefined(t.Order) && Enum.IsDefined(t.Wave), t.Id + " 数据类型、字节序或模拟模式无效");
            Check(t.Address >= 0 && t.Period is >= 20 and <= 3600000 && t.Expiry >= 0 && t.Bit is >= 0 and < 16 && t.HoldMs >= 0 && t.Hysteresis >= 0, t.Id + " 周期、位号、地址或报警参数无效");
            if (d.Bus) Check(t.Type != FieldType.Text && t.Function is 3 or 4 && t.Address <= 65536 - t.Words, t.Id + " 寄存器范围或类型错误");
            if (t.Writable) Check(Drivers.Describe(d.Driver).Write && t.Function == 3 && t.Type is FieldType.UInt16 or FieldType.Int16 && t.Min < t.Max && t.Step > 0 && t.Scale != 0, t.Id + " 只允许写 03 区的单寄存器整数，需配置限幅与步长");
        }
        foreach (var sheet in p.Sheets) foreach (var w in sheet.Items)
        {
            var key = sheet.Name + "/" + w.Title + " [" + w.Id + "] ";
            Check(Enum.IsDefined(w.Action), key + "按钮动作无效");
            Check(w.X >= 0 && w.Y >= 0 && w.Width >= 32 && w.Height >= 24 && w.X + w.Width <= p.Width && w.Y + w.Height <= p.Height, key + "控件越界");
            Check(w.Digits is >= 0 and <= 8 && w.FontSize is >= 8 and <= 160 && Regex.IsMatch(w.Color, "^#[a-fA-F0-9]{6}$") && w.Seconds is > 0 and <= 3600, key + "样式参数无效");
            if (!WidgetCatalog.Definitions.TryGetValue(w.Kind, out var spec)) { errors.Add(key + "未知控件"); continue; }
            Check(w.Contract == WidgetSpec.Contract, key + "控件契约版本不兼容");
            Check(spec.ValidBindings(w), key + "数据点绑定数量错误");
            if (w.Kind == Kind.仪表盘 || (w.Kind == Kind.趋势 && !w.AutoScale)) Check((double)w.Min < (double)w.Max, key + "量程上限必须大于下限");
            if (w.FilterDevice != "") Check(p.Devices.Any(d => d.Id == w.FilterDevice), key + "设备筛选引用失效");
            if (w.Kind == Kind.图片) Check(w.Image.Length > 0, key + "缺少图片");
            foreach (var id in w.Points)
            {
                var t = p.Tags.Find(x => x.Id == id);
                Check(t != null, key + "缺少点 " + id);
                if (t != null) Check(spec.Allows(w, t), key + "绑定了只读点或不支持绑定");
            }
            if (w.Kind == Kind.按钮 && w.Action == ActionKind.跳转) Check(p.Sheets.Any(s => s.Id == w.Target), key + "跳转页面缺失");
            try
            {
                foreach (var exp in new[] { w.Condition, w.VisibleIf }) Evaluate(exp, id => p.Tags.Any(t => t.Id == id) ? 0 : throw new InvalidDataException("缺少条件点 " + id));
            }
            catch (Exception e) { errors.Add(key + e.Message); }
        }
        return errors;
    }
}
