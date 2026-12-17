using System.Windows;
using System.Windows.Controls;
using System.Reflection;
using Microsoft.Win32;
using static PanelForge.Ui;
namespace PanelForge;

public static class Fields
{
    public static readonly Dictionary<string, string> Labels = """
    Id 标识 Name 名称 Version 版本号 Width 宽度 Height 高度 Home 首页 LogMs 记录间隔ms Days 保留天数 Icon 窗口图标
    Driver 协议 Endpoint 主机或串口 Port TCP端口 Baud 波特率 Serial 串口格式 TimeoutMs 超时ms Station 站号
    Frame 分帧 Header 帧头HEX Size 固定长度 End 结束符HEX LengthOffset 长度偏移 LengthWidth 长度字节 LittleLength 长度小端 Adjust 长度修正 MaxBytes 最大帧长
    Check 校验 CheckStart 校验起始 CheckEnd 校验终点(排除) CrcLittle CRC小端 Separator 分隔符 Sample 样本HEX或text: AllowOverride 开放现场修改
    Device 来源设备 Address 地址或偏移(0起) Function 功能码 Type 数据类型 Order 字节序 Bit 位号 Scale 倍率 Offset 偏移量 Unit 单位 Period 周期ms Expiry 过期ms(0自动)
    Record 历史记录 Writable 允许写入 Min 最小值 Max 最大值 Step 步长 Alarm 高限报警 High 上限 Hysteresis 回差 HoldMs 持续ms Level 等级 Wave 模拟信号 Base 基准值 Amplitude 振幅 Expected 样本期望值
    FilterDevice 筛选设备ID FilterLevel 筛选等级 Title 标题 Bind 绑定数据点 X 横坐标 Y 纵坐标 Color 颜色 FontSize 字号 Digits 小数位 Threshold 点亮阈值 Locked 锁定 Condition 使能条件 VisibleIf 显示条件 Target 目标页面 Image 图片 Action 点击动作 Seconds 时间窗(秒) AutoScale 纵轴自动量程
    """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Chunk(2).ToDictionary(x => x[0], x => x[1]);

    public static StackPanel Form(Project p, object target, Action<string, object> set, string[]? selected = null)
    {
        var panel = Col();
        foreach (var prop in target.GetType().GetProperties().Where(q => q.CanWrite && Labels.ContainsKey(q.Name)))
        {
            var k = prop.Name;
            if (selected != null && !selected.Contains(k)) continue;
            if (target is Project && k == "Id") continue;
            var val = prop.GetValue(target)!;
            var label = Text(Labels[k], 12, Muted); label.Width = 101;
            FrameworkElement editor;
            if (prop.PropertyType == typeof(bool))
            {
                var cb = new CheckBox { IsChecked = (bool)val, Margin = new(6), VerticalAlignment = VerticalAlignment.Center };
                cb.Click += (_, _) => set(k, cb.IsChecked == true); editor = cb;
            }
            else if (prop.PropertyType.IsEnum || k is "Device" or "Home" or "Target" or "Bind")
            {
                var combo = new ComboBox { MinWidth = 85, IsEditable = k == "Bind", IsTextSearchEnabled = false };
                if (prop.PropertyType.IsEnum) combo.ItemsSource = Enum.GetValues(prop.PropertyType);
                else if (k is "Home" or "Target")
                {
                    combo.DisplayMemberPath = "Name"; combo.SelectedValuePath = "Id"; combo.ItemsSource = p.Sheets;
                }
                else combo.ItemsSource = k == "Device" ? p.Devices.Select(d => d.Id).ToList() : p.Tags.Select(t => t.Id).ToList();
                combo.SelectedValue = val;
                if (k == "Bind")
                {
                    combo.Text = val.ToString();
                    combo.ToolTip = "多点使用英文逗号分隔，如 T1,S1";
                    combo.LostKeyboardFocus += (_, _) => { if (!combo.IsKeyboardFocusWithin && combo.Text != prop.GetValue(target)?.ToString()) set(k, combo.Text ?? ""); };
                }
                combo.SelectionChanged += (_, _) => { if (combo.SelectedValue != null) set(k, combo.SelectedValue); };
                editor = combo;
            }
            else if (k is "Image" or "Icon")
            {
                editor = Btn(val.ToString() == "" ? "选择本机图片" : "替换图片", () =>
                {
                    var file = new OpenFileDialog { Filter = "图片|*.png;*.jpg;*.ico" };
                    if (file.ShowDialog() == true) { var data = Convert.ToBase64String(File.ReadAllBytes(file.FileName)); Bitmap(data); set(k, data); }
                });
            }
            else
            {
                var tb = new TextBox { Text = val.ToString(), ToolTip = k switch { "Condition" or "VisibleIf" => "T1 > 25 && S1 <= 30", "Sample" => "AA 01 FD 00 56 或 text:12,34", "Order" => "ABCD 大端，DCBA 小端，CDAB 换字，BADC 换字节", _ => k } };
                void Apply()
                {
                    if (tb.Text == prop.GetValue(target)?.ToString()) return;
                    try
                    {
                        var v = Convert.ChangeType(tb.Text, prop.PropertyType);
                        if (v is double n && (!double.IsFinite(n) || Math.Abs(n) > 50000)) throw new InvalidDataException("数值无效");
                        if (k == "Color") B(tb.Text!);
                        set(k, v!);
                    }
                    catch (Exception e) { tb.Text = prop.GetValue(target)?.ToString(); Error(e); }
                }
                tb.LostKeyboardFocus += (_, _) => Apply();
                tb.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Apply(); if (e.Key == System.Windows.Input.Key.Escape) tb.Text = prop.GetValue(target)?.ToString(); };
                editor = tb;
            }
            var row = Docked(editor, left: label); row.MinHeight = 34; panel.Add(row);
        }
        return panel;
    }
    public static bool Edit(Window owner, Project p, object item, string title, string[]? subset = null)
    {
        var w = Dialog(owner, title, 510, 690);
        var inspector = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10), LineHeight = 23 };
        string original = item is Device device ? device.Id : item is Tag point ? point.Id : "";
        void Inspect()
        {
            try
            {
                var d = item as Device ?? (item is Tag t ? p.Devices.Find(x => x.Id == t.Device) : null);
                if (d == null) return;
                var tags = item is Tag tag ? new[] { tag } : p.Tags.Where(x => x.Device == original);
                inspector.Foreground = B(Teal);
                inspector.Text = d.Bus ? "Modbus 寄存器地址从 0 起。\n03 读取保持寄存器\n04 读取输入寄存器\n06 写单个保持寄存器\n\n真机预览仅读取。请核对设备手册后启用写入。" :
                    $"原始样本\n{d.Sample}\n\n字段  /  偏移  /  原始值 → 工程值\n{Rules.Test(d, tags)}\n\n样本验证通过";
            }
            catch (Exception error) { inspector.Foreground = B(Red); inspector.Text = error.Message; }
        }
        var box = Form(p, item, (k, v) => { item.GetType().GetProperty(k)!.SetValue(item, v); Inspect(); }, subset);
        Inspect();
        var bar = Row(MainBtn("应用", () => { if (item is Project model && (model.Width is < 320 or > 8192 || model.Height is < 240 or > 8192)) throw new InvalidDataException("画布尺寸无效"); w.DialogResult = true; }), Btn("取消", w.Close));
        if (item is Device d) bar.Add(Btn("解析样本", () => MessageBox.Show(Rules.Test(d, p.Tags.Where(t => t.Device == d.Id)), "解析结果")));
        Border? side = null;
        if (item is Device or Tag)
        {
            w.Width = Math.Min(845, SystemParameters.WorkArea.Width);
            side = Box(Scroll(Col(Text("协议与样本", 16, Ink, true), inspector)), Paper, 10, 8); side.Width = Math.Min(w.Width * .4, 320);
        }
        w.Content = Box(Docked(Scroll(box), bottom: bar, right: side), White, 16); return w.ShowDialog() == true;
    }
}
