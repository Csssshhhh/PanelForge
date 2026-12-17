using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.IO.Compression;
using Microsoft.Win32;
using static PanelForge.Ui;

namespace PanelForge;

public partial class Studio
{
    static bool Review(Window owner, string title, IEnumerable<string> changes)
    {
        var lines = changes.ToArray();
        var w = Dialog(owner, title, 720, 480);
        var list = new ListBox { ItemsSource = lines, Padding = new(8) };
        w.Content = Box(Docked(list, Text($"请检查以下 {lines.Length} 项变化或依赖", 15, Ink, true),
            Row(MainBtn("确认应用", () => w.DialogResult = true), Btn("取消", w.Close))), White, 16);
        return w.ShowDialog() == true;
    }
    void LocateIssue(string message)
    {
        foreach (var sheet in p.Sheets)
        {
            var widget = sheet.Items.FirstOrDefault(x => message.StartsWith(sheet.Name + "/" + x.Title + " [" + x.Id + "] "));
            if (widget == null) continue;
            Switch(p.Sheets.IndexOf(sheet)); selection.Add(widget.Id); right.Visibility = Visibility.Visible; Paint();
            view.ScrollToHorizontalOffset(Math.Max(0, widget.X * zoom - 80)); view.ScrollToVerticalOffset(Math.Max(0, widget.Y * zoom - 80)); return;
        }
        var key = message.Split(' ')[0];
        if (p.Tags.Any(t => t.Id == key) || p.Devices.Any(d => d.Id == key)) Devices(key);
        else Settings();
    }
    void Report()
    {
        var w = Dialog(this, "工程校验", 790, 490);
        var errors = p.Errors(); var warnings = p.Warnings();
        var messages = errors.Concat(warnings).ToList();
        var list = new ListBox { Padding = new(8), ItemsSource = messages.Select((s, i) => (i < errors.Count ? "错误     " : "提示     ") + s).ToList() };
        void Locate()
        {
            if (list.SelectedIndex < 0) return;
            string message = messages[list.SelectedIndex]; w.Close();
            LocateIssue(message);
        }
        list.MouseDoubleClick += (_, _) => Locate();
        w.Content = Box(Docked(list, Text($"{errors.Count} 个错误  /  {warnings.Count} 条提示", 16, errors.Count == 0 ? Teal : Red, true),
            Row(MainBtn("定位所选问题", Locate), Btn("关闭", w.Close))), White, 16);
        w.ShowDialog();
    }
    Project? ReleaseOptions()
    {
        var w = Dialog(this, "生成独立上位机", 620, 545);
        var model = Project.Clone(p);
        var sim = new RadioButton { Content = "模拟包     离线演示与报文回放", IsChecked = true, Margin = new(6) };
        var field = new RadioButton { Content = "现场包     读取真实设备，首次连接需要现场设置", Margin = new(6) };
        var properties = Fields.Form(model, model, (k, v) => typeof(Project).GetProperty(k)!.SetValue(model, v), ["Name", "Version", "Icon"]);
        var review = Col(Text("01   应用信息", 16, Ink, true), properties, Text("02   运行模式", 16, Ink, true), sim, field,
            Text("03   发布前检查", 16, Ink, true), Text($"{model.Sheets.Count} 页   {model.Devices.Count} 设备   {model.Tags.Count} 点   /   快照 {model.Id}", 13, Muted));
        model.AuthorizedDevices.Clear();
        var grants = model.Tags.Where(t => t.Writable).GroupBy(t => t.Device).ToDictionary(g => g.Key,
            g => new CheckBox { Content = g.Key + "   允许写入 " + string.Join("、", g.Select(t => t.Id)), Margin = new(6), IsEnabled = false });
        if (grants.Count > 0) review.Add(Text("现场包默认只读。仅勾选已获写入许可的设备。", 13, Red, true));
        foreach (var box in grants.Values) review.Add(box);
        field.Checked += (_, _) => { foreach (var box in grants.Values) box.IsEnabled = true; };
        field.Unchecked += (_, _) => { foreach (var box in grants.Values) { box.IsChecked = false; box.IsEnabled = false; } };
        foreach (string msg in model.Warnings()) review.Add(Text(msg, 13, Red));
        w.Content = Box(Docked(Scroll(review), bottom: Row(MainBtn("确认并选择 ZIP 路径", () =>
        {
            if (model.Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) throw new InvalidDataException("应用名称含文件名禁用字符");
            model.Simulation = sim.IsChecked == true;
            model.AuthorizedDevices = model.Simulation ? [] : grants.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key).ToList();
            if (model.Errors() is { Count: > 0 } issues) throw new InvalidDataException(string.Join("\n", issues));
            w.DialogResult = true;
        }), Btn("取消", w.Close))), White, 18);
        return w.ShowDialog() == true ? model : null;
    }
    void ShowPackage(string file, bool simulation)
    {
        var dialog = Dialog(this, "生成成功", 610, 245);
        void Explore() => Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true, Arguments = "/select,\"" + file + "\"" });
        void Try()
        {
            string target = Path.Combine(Path.GetTempPath(), "PanelForge-preview-" + Project.Key());
            ZipFile.ExtractToDirectory(file, target);
            Process.Start(new ProcessStartInfo(Path.Combine(target, "Host.exe")) { WorkingDirectory = target, UseShellExecute = true });
            dialog.Close();
        }
        var run = Btn("试运行模拟包", Try); run.IsEnabled = simulation;
        var path = Text(file, 13, Muted); path.ToolTip = file;
        dialog.Content = Box(Col(Text("运行包已通过离线自检", 18, Teal, true), path,
            Text("请在新目录解压，保留全部运行文件后启动 Host.exe。"),
            Row(MainBtn("打开所在目录", Explore), run, Btn("完成", dialog.Close))), White, 20);
        dialog.ShowDialog();
    }
}
