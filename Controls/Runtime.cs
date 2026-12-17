using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using static PanelForge.Ui;
namespace PanelForge;

public sealed class Runtime : Window
{
    Session session;
    bool connected;
    readonly ComboBox speedSelect = new() { ItemsSource = new[] { 1, 2, 5, 10 }, SelectedIndex = 0, Width = 65 };
    readonly Project p;
    readonly List<Card> cards = [];
    readonly Canvas canvas = new() { Background = B(Paper) };
    readonly TextBlock status = Text("", 13, Muted);
    readonly StackPanel menu = Col();
    readonly DispatcherTimer timer;
    int ticks;
    readonly ScrollViewer content;
    public Runtime(Project project, bool preview = false, string? data = null)
    {
        p = project; session = new(p, preview, data);
        Init(this, p.Name + " · PanelForge", 1460, 900);
        if (p.Icon != "") Icon = Bitmap(p.Icon);
        canvas.Width = p.Width; canvas.Height = p.Height;
        content = Scroll(canvas, true); content.Background = B(Paper);
        canvas.HorizontalAlignment = HorizontalAlignment.Center; canvas.VerticalAlignment = VerticalAlignment.Center;
        content.SizeChanged += (_, _) => Fit();
        var header = Box(Docked(Text(p.Name + "    v" + p.Version, 17, White, true), right: Row(
            Text((p.Simulation ? "模拟数据" : preview ? "真机预览 · 只读" : "真实设备") + "     " + (session.Maintainer ? "维护员" : "操作员"), 14, "#92E6DA", true),
            Btn("历史", History), Btn("报警", Alerts), Btn("诊断", Diagnostics))), Ink, 9);
        var bar = new WrapPanel();
        if (p.Simulation)
        {
            var pause = Btn("暂停模拟", () => { }); pause.Click += (_, _) => { session.Paused = !session.Paused; pause.Content = session.Paused ? "继续模拟" : "暂停模拟"; };
            bar.Add(pause, Btn("单步", () => { session.Paused = true; pause.Content = "继续模拟"; session.Step(500); }));
            var speed = speedSelect;
            speed.SelectionChanged += (_, _) => session.Speed = (int)speed.SelectedItem;
            var loop = new CheckBox { Content = "循环", VerticalAlignment = VerticalAlignment.Center, Margin = new(6) };
            loop.Click += (_, _) => session.Loop = loop.IsChecked == true;
            bar.Add(Text("倍速"), speed, Btn("打开回放", () =>
            {
                var f = new OpenFileDialog { Filter = "回放 CSV|*.csv" };
                if (f.ShowDialog(this) == true) session.Play(Replay.Parse(File.ReadAllText(f.FileName), p));
            }), loop, Btn("恢复信号", () => session.Play([])));
            foreach (var d in p.Devices)
            {
                var check = new CheckBox { Content = d.Id + " 断线", VerticalAlignment = VerticalAlignment.Center, Margin = new(10) };
                check.Click += (_, _) => session.Offline[d.Id] = check.IsChecked == true; bar.Add(check);
            }
        }
        else
        {
            bar.Add(MainBtn("连接设备", () =>
            {
                if (!preview && !SiteSettings.Installed(p)) throw new InvalidOperationException("请维护员先在现场设置中测试并保存端点");
                if (!connected && Ask("确认连接已配置的真实设备并读取数据？")) { session.Start(); connected = true; }
            }), Btn("断开", () => Restart(preview)), Btn("通道信息", () => MessageBox.Show(string.Join("\n", p.Devices.Select(d => $"{d.Id}   {d.Endpoint}    {session.Status[d.Id]}")))));
        }
        if (!preview && !p.Simulation) bar.Add(Btn("现场设置", () =>
        {
            if (connected) throw new InvalidOperationException("请先断开采集");
            SiteSettings.Configure(this, p, model => { p.Devices = model.Devices; Restart(false); });
        }));
        Content = Docked(content, header, Box(Col(bar, status), White, 6), Box(Scroll(menu), White, 6));
        Page(p.Home == "" ? p.Sheets[0].Id : p.Home);
        timer = Timer(100, Refresh);
        Loaded += (_, _) => { Fit(); if (p.Simulation) session.Start(); };
        Closing += (_, e) => { if (session.Writing) { e.Cancel = true; MessageBox.Show("写入尚未结束，请等待回读"); } };
        Closed += (_, _) => { timer.Stop(); session.Dispose(); };
    }
    public void FastPreview() { if (session.Project.Simulation) speedSelect.SelectedItem = 5; }
    void Restart(bool preview)
    {
        if (session.Writing) throw new InvalidOperationException("请等待回读完成");
        session.Dispose(); connected = false; session = new Session(p, preview); Page(p.Home == "" ? p.Sheets[0].Id : p.Home);
    }
    void Fit()
    {
        var scale = Math.Clamp(Math.Min((content.ActualWidth - 8) / p.Width, (content.ActualHeight - 8) / p.Height), .8, 2);
        canvas.LayoutTransform = new ScaleTransform(scale, scale);
    }
    void Page(string id)
    {
        if (id == "@alerts") { Alerts(); return; }
        menu.Children.Clear(); menu.Add(Text("页面", 12, Muted));
        foreach (var sheet in p.Sheets) menu.Add(Btn(sheet.Name, () => Page(sheet.Id), id == sheet.Id ? Teal : White, id == sheet.Id ? White : Ink));
        canvas.Children.Clear(); cards.Clear();
        foreach (var w in p.Sheets.First(s => s.Id == id).Items)
        {
            var card = Widgets.Get(w.Kind).Create(p, w, session, Page); cards.Add(card); canvas.Children.Add(card); Canvas.SetLeft(card, w.X); Canvas.SetTop(card, w.Y);
        }
    }
    void Refresh()
    {
        bool slow = ticks++ % 6 == 0;
        foreach (var card in cards) card.Update(slow);
        if (!slow) return;
        var db = session.History;
        var message = db.Error + session.Fault;
        status.Foreground = B(message == "" ? Muted : Red);
        status.Text = $"{session.At.ToLocalTime():HH:mm:ss}    {(message == "" ? "历史库就绪" : message)}   缺失 {db.Missing}    跳过轮询 {session.SkippedPolls}    待确认 {session.Alerts.Count(a => a.Ack == "")}    " + string.Join("      ", session.Status.Select(kv => kv.Key + " " + kv.Value));
        status.ToolTip = status.Text;
    }
    void Alerts()
    {
        var w = Dialog(this, "报警中心", 900, 530);
        var grid = new DataGrid { IsReadOnly = true };
        void Load() => grid.ItemsSource = session.Alerts.Select(a => new { 时间 = a.Start.LocalDateTime, 报警 = a.Text, 恢复 = a.End?.LocalDateTime, 确认人 = a.Ack, 确认时间 = a.Confirmed?.LocalDateTime, Id = a.Key }).ToList();
        w.Content = Docked(grid, Row(Btn("刷新", Load), MainBtn("确认选中报警", () =>
        {
            if (grid.SelectedItem == null) return;
            var id = (string)grid.SelectedItem.GetType().GetProperty("Id")!.GetValue(grid.SelectedItem)!;
            session.Confirm(id); Load();
        }))); Load(); w.ShowDialog();
    }
    void History()
    {
        var w = Dialog(this, "历史记录 · 本地时间", 1070, 580);
        var grid = new DataGrid { IsReadOnly = true };
        var from = new TextBox { Text = DateTime.Today.ToString("yyyy-MM-dd HH:mm:ss") };
        var to = new TextBox { Text = DateTime.Today.AddDays(1).ToString("yyyy-MM-dd HH:mm:ss") };
        var dev = new ComboBox { ItemsSource = p.Devices.Select(x => x.Id).Prepend("").ToList(), SelectedIndex = 0, MinWidth = 70 };
        var tag = new ComboBox { ItemsSource = p.Tags.Select(x => x.Id).Prepend("").ToList(), SelectedIndex = 0, MinWidth = 70 };
        IEnumerable<Entry> Filter() => session.History.Query(DateTimeOffset.Parse(from.Text), DateTimeOffset.Parse(to.Text), (string)dev.SelectedItem, (string)tag.SelectedItem);
        grid.AutoGeneratingColumn += (_, e) => e.Column.Header = e.PropertyName switch { "Time" => "本地时间", "Device" => "设备", "Point" => "点位", "Value" => "数值", "Unit" => "单位", "Quality" => "质量", "Version" => "版本", _ => e.PropertyName };
        void Loss()
        {
            var viewer = Dialog(w, "记录缺口 · UTC 时间", 950, 460);
            var gaps = session.History.Gaps().ToList();
            if (session.History.CurrentGap is Journal.Gap open)
            {
                gaps.RemoveAll(g => g.Id == open.Id); gaps.Insert(0, open);
            }
            viewer.Content = new DataGrid { IsReadOnly = true, ItemsSource = gaps.Select(g => new { 开始 = g.Start, 最后缺失 = g.Last, 数量 = g.Count, 原因 = g.Reason }).ToList() };
            viewer.ShowDialog();
        }
        void Query() => grid.ItemsSource = Filter().Take(3000).ToArray();
        CancellationTokenSource? ct = null;
        async void Export()
        {
            var dialog = new SaveFileDialog { Filter = "CSV|*.csv", FileName = "history.csv" };
            if (ct != null || dialog.ShowDialog(w) != true) return;
            try { var data = Filter(); ct = new(); var token = ct.Token; await Task.Run(() => Journal.Export(dialog.FileName, data, token)); MessageBox.Show("导出完成"); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Error(e); }
            finally { ct?.Dispose(); ct = null; }
        }
        w.Closed += (_, _) => ct?.Cancel();
        w.Content = Docked(grid, new WrapPanel().Add(Text("起"), from, Text("止"), to, Text("设备"), dev, Text("点位"), tag, MainBtn("查询", Query), Btn("缺口", Loss), Btn("导出全部", Export), Btn("取消导出", () => ct?.Cancel())), Text("预览最新 3000 条，导出包含筛选范围的全部记录。   " + session.History.Folder));
        Query(); w.ShowDialog();
    }
    void Diagnostics()
    {
        var w = Dialog(this, "通信诊断 · 最近 2000 帧", 1000, 600);
        var grid = new DataGrid { IsReadOnly = true };
        var key = new TextBox { MinWidth = 170 }; var pause = new CheckBox { Content = "暂停刷新", VerticalAlignment = VerticalAlignment.Center };
        Packet[] filtered = [];
        void Load()
        {
            filtered = session.Packets.Reverse().Where(x => x.ToString().Contains(key.Text, StringComparison.OrdinalIgnoreCase)).ToArray();
            grid.ItemsSource = filtered;
        }
        void Export()
        {
            pause.IsChecked = true;
            var preview = Dialog(w, "报文导出预览", 830, 480);
            var mask = new CheckBox { Content = "隐藏原始字节和解析值", IsChecked = true, Margin = new(8) };
            var body = new TextBox { IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
            var snapshot = filtered.ToArray();
            void RefreshText() => body.Text = string.Join("\r\n", snapshot.Select(r => $"{r.Time:O}\t{r.Device}\t{r.Direction}\t" + (mask.IsChecked == true ? "[已隐藏]" : r.Data + "\t" + r.Result)));
            mask.Click += (_, _) => RefreshText(); RefreshText();
            preview.Content = Box(Docked(body, mask, Row(MainBtn("保存预览内容", () =>
            {
                var f = new SaveFileDialog { Filter = "日志|*.txt", FileName = "packets.txt" };
                if (f.ShowDialog(preview) == true) { File.WriteAllText(f.FileName, body.Text); preview.Close(); }
            }), Btn("取消", preview.Close))), White, 12);
            preview.ShowDialog();
        }
        grid.AutoGeneratingColumn += (_, e) => { e.Column.Header = e.PropertyName switch { "Time" => "时间", "Device" => "设备", "Direction" => "方向", "Data" => "原文", "Result" => "解析结果", _ => e.PropertyName }; e.Column.MaxWidth = 350; };
        var t = Timer(700, () => { if (pause.IsChecked != true) Load(); });
        w.Closed += (_, _) => t.Stop();
        w.Content = Docked(grid, new WrapPanel().Add(Text("过滤通道 / 方向 / 时间 / 结果"), key, pause, Btn("刷新", Load), Btn("导出预览", Export), Btn("复制选中帧", () => { if (grid.SelectedItem is Packet r) Clipboard.SetText(r.Data); })), Text(string.Join("     ", session.Status.Select(v => v.Key + " " + v.Value))));
        Load(); w.ShowDialog();
    }
}
