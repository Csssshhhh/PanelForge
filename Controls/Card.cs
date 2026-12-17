using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using static PanelForge.Ui;
namespace PanelForge;

public class Card : Border
{
    readonly Widget w;
    readonly IPanelSession? live;
    readonly Project project;
    readonly TextBlock value = Text(""), detail = Text("", 12, Muted);
    readonly Plot? plot;
    readonly Gauge? gauge;
    readonly Button? submit;
    readonly TextBox input = new() { MinWidth = 88, FontSize = 15 };
    readonly StackPanel rows = Col();
    readonly DataGrid? grid;
    readonly Tag? tag;
    readonly Action<string>? navigate;
    public Card(Project p, Widget widget, IPanelSession? session = null, Action<string>? go = null)
    {
        project = p; w = widget; live = session; navigate = go;
        tag = p.Tags.Find(t => t.Id == w.Points.FirstOrDefault());
        Width = w.Width; Height = w.Height; BorderBrush = B(Line); BorderThickness = new(1); Background = B(White);
        Padding = new(16, 12, 16, 12); CornerRadius = new(9); ClipToBounds = true;
        var head = Text(w.Title, 16, Ink, true);
        string color = System.Text.RegularExpressions.Regex.IsMatch(w.Color, "^#[a-fA-F0-9]{6}$") ? w.Color : Teal;
        value.FontSize = Math.Clamp(w.FontSize, 8, 160); value.Foreground = B(color); value.FontWeight = FontWeights.SemiBold;
        switch (w.Kind)
        {
            case Kind.文本: Background = Brushes.Transparent; BorderThickness = new(0); Padding = new(0); value.Text = w.Title; Child = value; break;
            case Kind.图片: Child = w.Image == "" ? Text("选择图片") : new Image { Source = Bitmap(w.Image), Stretch = Stretch.Uniform }; break;
            case Kind.容器: Background = B(color); head.Foreground = B(White); head.VerticalAlignment = VerticalAlignment.Top; Child = head; break;
            case Kind.数值:
            case Kind.指示灯:
                Child = Docked(value, head, detail); break;
            case Kind.仪表盘:
                gauge = new Gauge(w, tag?.Unit ?? "");
                Child = Docked(gauge, head, detail); break;
            case Kind.趋势:
                plot = new(w); var freeze = Btn("暂停", () => { });
                freeze.Click += (_, _) => { plot.Frozen = !plot.Frozen; freeze.Content = plot.Frozen ? "恢复" : "暂停"; };
                Child = Docked(plot, Docked(head, right: Row(freeze, Btn("＋", () => plot.Span = Math.Max(2, plot.Span / 2)), Btn("－", () => plot.Span = Math.Min(3600, plot.Span * 2)))));
                if (live == null)
                {
                    var now = DateTimeOffset.Now;
                    plot.Push(w.Points.SelectMany((id, k) => Enumerable.Range(0, 121).Select(i => new Sample(id, k == 0 ? (decimal)(25 + 5 * Math.Sin(i * .1) + Math.Sin(i * .34)) : 25, Quality.有效, now.AddSeconds((i - 120) * w.Seconds / 120d), i))), now);
                }
                break;
            case Kind.输入框:
                input.Text = tag?.Base.ToString() ?? "";
                submit = MainBtn("提交修改", Send);
                Child = Docked(Docked(input, right: submit), head, detail); break;
            case Kind.按钮:
                Padding = new(2); Child = submit = MainBtn(w.Title, () =>
                {
                    if (w.Action == ActionKind.跳转) navigate?.Invoke(w.Target);
                    else if (w.Action == ActionKind.确认报警) navigate?.Invoke("@alerts");
                    else if (tag != null && live?.Pending(tag) == true) Send();
                    else if (Prompt(Window.GetWindow(this), "输入新值") is string text) { input.Text = text; Send(); }
                }); break;
            case Kind.数据表: grid = new DataGrid { IsReadOnly = true, CanUserAddRows = false }; Child = Docked(grid, head); break;
            case Kind.报警列表:
                Child = Docked(Scroll(rows), Docked(head, right: Btn("查看全部", () => go?.Invoke("@alerts")))); break;
            default: Child = Docked(Scroll(rows), head); break;
        }
        Update(true);
    }
    async void Send()
    {
        if (tag == null || live == null) return;
        try
        {
            if (live.Pending(tag))
            {
                if (live.Get(tag.Id) is not decimal actual || live.Connection(tag) is not Guid connection)
                    throw new InvalidOperationException("请连接原设备并等待有效读数");
                if (Ask($"已核对 {tag.Device} / 地址 {tag.Address}   {tag.Id} 设备实际值 {actual} {tag.Unit}？"))
                    live.Resolve(tag, actual, connection);
                return;
            }
            if (live.Get(tag.Id) is not decimal old || !decimal.TryParse(input.Text, out var v)) throw new InvalidDataException("输入错误或值已过期");
            tag.Encode(v);
            var confirmed = live.Connection(tag) ?? throw new InvalidOperationException("会话已断开");
            if (!Ask($"{(project.Simulation ? "模拟" : "真实设备")}    {tag.Device} / 地址 {tag.Address}\n{tag.Name}    {old} → {v} {tag.Unit}")) return;
            MessageBox.Show(await live.Write(tag.Id, v, old, w.Condition, confirmed), "写入结果");
        }
        catch (Exception ex) { Error(ex); }
    }
    public void Update(bool slow)
    {
        var item = live?.Values.GetValueOrDefault(tag?.Id ?? "");
        if (live != null)
        {
            Visibility = Rules.Evaluate(w.VisibleIf, live.Get) ? Visibility.Visible : Visibility.Collapsed;
            if (submit != null)
            {
                bool write = w.Kind == Kind.输入框 || w.Action == ActionKind.提交;
                bool pending = tag != null && live.Pending(tag);
                submit.IsEnabled = ((write && pending) || Rules.Evaluate(w.Condition, live.Get)) && (!write || (live.Maintainer && item?.Quality == Quality.有效 && (project.Simulation || pending || project.AuthorizedDevices.Contains(tag!.Device))));
                if (write) submit.Content = pending ? "核对结果" : w.Kind == Kind.输入框 ? "提交修改" : w.Title;
                submit.ToolTip = submit.IsEnabled ? null : "无写入权限、数据无效或条件不满足";
            }
        }
        var num = live == null ? tag?.Base : item?.Value;
        if (w.Kind is Kind.数值 or Kind.指示灯)
        {
            value.Text = num == null ? "—" : w.Kind == Kind.指示灯 ? (num >= w.Threshold ? "●  开" : "○  关") : num.Value.ToString("F" + Math.Clamp(w.Digits, 0, 8)) + " " + tag?.Unit;
            detail.Text = item == null ? (tag?.Id ?? "待绑定") : $"{item.Id}   {item.Quality}   {item.At.ToLocalTime():HH:mm:ss}";
        }
        if (gauge != null)
        {
            gauge.Update(num);
            detail.Text = item == null ? tag?.Id ?? "待绑定" : $"{item.Id}   {item.Quality}   {item.At.ToLocalTime():HH:mm:ss}";
        }
        if (plot != null && live != null) plot.Push(w.Points.Select(id => live.Values[id]), live.At);
        if (!slow) return;
        if (w.Kind == Kind.输入框) detail.Text = submit!.IsEnabled ? $"允许 {tag?.Min} 至 {tag?.Max} {tag?.Unit}   ·   步长 {tag?.Step}" : "只读或数据无效";
        if (grid != null) grid.ItemsSource = project.Tags.Where(t => w.Bind == "" || w.Points.Contains(t.Id)).Select(t => new { 点位 = t.Id, 名称 = t.Name, 值 = live == null ? t.Base : live.Get(t.Id), 单位 = t.Unit, 状态 = live?.Values[t.Id].Quality.ToString() ?? "设计" }).ToArray();
        if (w.Kind == Kind.连接状态)
        {
            rows.Children.Clear();
            foreach (var d in project.Devices.Where(d => w.FilterDevice == "" || d.Id == w.FilterDevice)) rows.Add(Text($"●    {d.Id}     {d.Driver}      {live?.Status[d.Id] ?? "待连接"}", 14, live == null || live.Status[d.Id].Contains("在线") ? Teal : Muted));
        }
        if (w.Kind == Kind.报警列表)
        {
            rows.Children.Clear();
            foreach (var a in live?.Alerts.Where(x => (x.End == null || x.Ack == "") && (w.FilterDevice == "" || x.Point == "@" + w.FilterDevice || project.Tags.Any(t => t.Id == x.Point && t.Device == w.FilterDevice)) && (w.FilterLevel == "" || x.Text.StartsWith(w.FilterLevel))).Take(30) ?? []) rows.Add(Text($"{a.Start.ToLocalTime():HH:mm:ss}    {a.Text}   {a.State(live!)}", 13, Red));
            if (rows.Children.Count == 0) rows.Add(Text("暂无待处理报警", 14, Muted));
        }
    }
}
