using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using System.Text.Json;
using System.Text;
using static PanelForge.Ui;
namespace PanelForge;

public partial class Studio
{
    record DeviceTemplate(Device Device, List<Tag> Points);
    void Devices()
    {
        var model = Project.Clone(p);
        var win = Dialog(this, "设备与点表", 1190, 755);
        var top = new DataGrid { IsReadOnly = true, Height = 175, AutoGenerateColumns = true };
        var bottom = new DataGrid { IsReadOnly = true };
        var filter = new TextBox { Width = 155 };
        var output = Text("双击行编辑。串口或 TCP 设备共用逻辑点表。寄存器地址从 0 起。", 13, Muted);
        Device? SelectedDevice() => top.SelectedItem as Device;
        Tag? SelectedTag() => bottom.SelectedItem as Tag;
        void Refresh()
        {
            int index = top.SelectedIndex, ti = bottom.SelectedIndex;
            top.ItemsSource = model.Devices.ToArray(); bottom.ItemsSource = model.Tags.Where(t => (t.Id + " " + t.Device + " " + t.Name).Contains(filter.Text, StringComparison.OrdinalIgnoreCase)).ToArray();
            top.SelectedIndex = Math.Max(0, index); bottom.SelectedIndex = Math.Max(0, ti);
        }
        foreach (var table in new[] { top, bottom }) table.AutoGeneratingColumn += (_, e) =>
        {
            if (!Fields.Labels.TryGetValue(e.PropertyName, out var text)) e.Cancel = true;
            else { e.Column.Header = text; e.Column.MinWidth = 85; e.Column.MaxWidth = 200; }
        };
        void DeviceEdit(bool add)
        {
            var selected = SelectedDevice(); if (!add && selected == null) return;
            var d = add ? new Device { Id = "D" + (model.Devices.Count + 1) } : Project.Clone(selected!);
            if (!Fields.Edit(win, model, d, "通道与协议 · 自定义帧需填写完整样本")) return;
            if (add) model.Devices.Add(d);
            else
            {
                model.Devices[model.Devices.IndexOf(selected!)] = d;
                model.Tags.Where(t => t.Device == selected!.Id).ToList().ForEach(t => t.Device = d.Id);
            }
            Refresh();
        }
        void TagEdit(bool add)
        {
            var old = SelectedTag(); if (!add && old == null) return;
            if (model.Devices.Count == 0) throw new InvalidOperationException("请先创建通道");
            var dev = SelectedDevice() ?? model.Devices.First();
            var t = add ? new Tag { Id = "P" + (model.Tags.Count + 1), Device = dev.Id, Order = dev.Bus ? Order.ABCD : Order.DCBA } : Project.Clone(old!);
            if (!Fields.Edit(win, model, t, "数据点 · 地址从 0 起，字节、列或寄存器偏移")) return;
            if (add) model.Tags.Add(t);
            else
            {
                model.Tags[model.Tags.IndexOf(old!)] = t;
                if (old!.Id != t.Id) foreach (var w in model.Sheets.SelectMany(x => x.Items)) w.Bind = string.Join(",", w.Points.Select(id => id == old.Id ? t.Id : id));
            }
            Refresh();
        }
        void ExportDevice()
        {
            var d = SelectedDevice() ?? throw new InvalidDataException("未选择设备");
            var f = new SaveFileDialog { Filter = "设备模板|*.pfdevice" };
            if (f.ShowDialog() == true) File.WriteAllText(f.FileName, JsonSerializer.Serialize(new DeviceTemplate(d, model.Tags.Where(t => t.Device == d.Id).ToList()), Project.Json));
        }
        void ImportDevice(bool replace)
        {
            var f = new OpenFileDialog { Filter = "设备模板|*.pfdevice" }; if (f.ShowDialog() != true) return;
            var data = JsonSerializer.Deserialize<DeviceTemplate>(File.ReadAllText(f.FileName), Project.Json)!;
            var d = data.Device; d.Source = Path.GetFileName(f.FileName);
            if (replace)
            {
                var old = SelectedDevice() ?? throw new InvalidDataException("请先选择被替换的设备");
                var tags = model.Tags.Where(x => x.Device == old.Id).ToList();
                var updated = new List<Tag>();
                foreach (var t in tags)
                {
                    var options = data.Points.Where(q => q.Unit == t.Unit && (!t.Writable || q.Writable)).ToArray();
                    var id = Prompt(win, $"{t.Id} 映射到 " + string.Join(", ", options.Select(q => q.Id)), options.FirstOrDefault(q => q.Id == t.Id || q.Name == t.Name)?.Id ?? "");
                    if (id == null) return;
                    var src = options.Single(q => q.Id == id);
                    var dst = Project.Clone(t); dst.Type = src.Type; dst.Function = src.Function; dst.Address = src.Address; dst.Scale = src.Scale; dst.Offset = src.Offset; dst.Order = src.Order; dst.Bit = src.Bit; dst.Expected = src.Expected;
                    updated.Add(dst);
                }
                if (!Ask("替换设备 " + old.Id + "？\n保留报警和页面绑定，影响 " + string.Join(", ", tags.Select(t => t.Id)))) return;
                d.Id = old.Id; model.Devices[model.Devices.IndexOf(old)] = d;
                for (int i = 0; i < tags.Count; i++) model.Tags[model.Tags.IndexOf(tags[i])] = updated[i];
            }
            else
            {
                if (Prompt(win, "设备别名", d.Id) is not string id) return;
                d.Id = id; model.Devices.Add(d);
                foreach (var t in data.Points) { t.Id = id + "." + t.Id; t.Device = id; model.Tags.Add(t); }
            }
            Refresh();
        }
        void Export()
        {
            var f = new SaveFileDialog { Filter = "点表 CSV|*.csv", FileName = "points.csv" };
            if (f.ShowDialog() == true) File.WriteAllText(f.FileName, Workspace.Csv(model), new UTF8Encoding(true));
        }
        void Import()
        {
            var f = new OpenFileDialog { Filter = "CSV|*.csv" }; if (f.ShowDialog() != true) return;
            var rows = Workspace.Import(model, File.ReadAllText(f.FileName));
            var added = rows.Count - model.Tags.Count;
            if (Ask($"按 ID 合并，新增 {added} 行，保留未列出的点位。导入后共 {rows.Count} 行。")) { model.Tags = rows; Refresh(); }
        }
        top.MouseDoubleClick += (_, _) => DeviceEdit(false); bottom.MouseDoubleClick += (_, _) => TagEdit(false);
        filter.TextChanged += (_, _) => Refresh();
        var tools = new WrapPanel().Add(Text("设备", 16, Ink, true), MainBtn("＋ 通道", () => DeviceEdit(true)), Btn("编辑", () => DeviceEdit(false)), Btn("移除", () =>
        {
            if (SelectedDevice() is Device d && Ask("移除 " + d.Id + " 及其点位？")) { model.Tags.RemoveAll(t => t.Device == d.Id); model.Devices.Remove(d); Refresh(); }
        }), Btn("解析样本", () =>
        {
            if (SelectedDevice() is Device d) MessageBox.Show(d.Bus ? "Modbus 按寄存器地址读取" : Rules.Test(d, model.Tags.Where(t => t.Device == d.Id)), "字段结果");
        }), Btn("存模板", ExportDevice), Btn("从模板添加", () => ImportDevice(false)), Btn("替换映射", () => ImportDevice(true)));
        var pts = new WrapPanel().Add(Text("点表", 16, Ink, true), MainBtn("＋ 数据点", () => TagEdit(true)), Btn("编辑", () => TagEdit(false)), Btn("移除", () => { if (SelectedTag() is Tag t && Ask("移除 " + t.Id + "？")) { model.Tags.Remove(t); Refresh(); } }), Btn("导入 CSV", Import), Btn("导出 CSV", Export), Text("筛选"), filter);
        win.Content = Box(Docked(bottom, Col(tools, top, pts), Docked(output, right: Row(Btn("取消", win.Close), MainBtn("应用配置", () =>
        {
            if (model.Errors() is { Count: > 0 } list && !Ask(string.Join("\n", list) + "\n保存为待修复配置？发布前需要修复。")) return;
            win.DialogResult = true;
        })))), White, 14);
        Refresh(); if (win.ShowDialog() == true) { Remember(); p = model; Rebuild(); }
    }
}
