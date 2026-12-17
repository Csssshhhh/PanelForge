using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using static PanelForge.Ui;
namespace PanelForge;

public partial class Studio : Window
{
    Project p = Project.Demo();
    Workspace workspace = new();
    int page;
    Sheet Current => p.Sheets[page];
    readonly Canvas canvas = new() { Background = B(Paper), AllowDrop = true };
    readonly StackPanel tree = Col(), inspector = Col();
    readonly TextBlock name = Text("", 13, White, true), status = Text("", 12, Muted), zoomText = Text("", 12, Muted), info = Text("", 13, Muted);
    readonly List<string> undo = [], redo = [];
    readonly HashSet<string> selection = [];
    List<Widget> Picked => Current.Items.Where(x => selection.Contains(x.Id)).ToList();
    readonly ScrollViewer view;
    readonly Border right;
    readonly Dictionary<string, (double zoom, double x, double y)> views = [];
    readonly DispatcherTimer drafts;
    string saved = "";
    bool snap = true;
    double zoom = .66;
    readonly CheckBox grid = new() { Content = "吸附", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new(8) };
    public Studio()
    {
        Init(this, "PanelForge Studio   /   上位机设计器", 1580, 960);
        MinWidth = 800; MinHeight = 510;
        view = Scroll(canvas, true); view.Background = B("#DDE5EF"); view.Padding = new(16);
        canvas.VerticalAlignment = VerticalAlignment.Center; canvas.HorizontalAlignment = HorizontalAlignment.Center;
        var brand = Text("◈   PanelForge", 20, White, true); brand.Margin = new(14, 4, 24, 4);
        var top = Box(Docked(name, left: brand, right: Row(Btn("工程", ProjectMenu, "#2A425E", White), Btn("保存", () => Save(), "#2A425E", White), Btn("设备与点表", () => Devices(), "#2A425E", White), Btn("▷  模拟预览", () => Preview(true)), MainBtn("发布 ZIP", Publish))), Ink, 8);
        var tools = new WrapPanel().Add(Btn("撤销", () => Travel(undo, redo)), Btn("重做", () => Travel(redo, undo)), Btn("复制", Duplicate), Btn("删除", Remove), Btn("排列", Arrange), Btn("−", () => Zoom(zoom - .1)), zoomText, Btn("＋", () => Zoom(zoom + .1)), Btn("适配", Fit), grid, Btn("属性", () => right!.Visibility = right.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible));
        grid.Click += (_, _) => snap = grid.IsChecked == true;
        var bar = Box(Docked(status, right: Row(Btn("校验", ValidateProject), Btn("真机只读", () => Preview(false))), left: info), White, 4);
        var left = Box(Scroll(tree), White, 10); left.Width = 208;
        right = Box(Scroll(inspector), White, 12); right.Width = 288;
        Content = Docked(Docked(view, Box(tools, White, 4), left: left, right: right), top, bar);
        SizeChanged += (_, _) => { right.Visibility = ActualWidth < 1280 ? Visibility.Collapsed : Visibility.Visible; };
        view.SizeChanged += (_, _) => { if (!views.ContainsKey(Current.Id)) Fit(); };
        canvas.Drop += DropWidget;
        canvas.MouseLeftButtonDown += StartBox;
        canvas.MouseMove += Move;
        canvas.MouseLeftButtonUp += Finish;
        PreviewKeyDown += Keys;
        Loaded += (_, _) => { Rebuild(); Fit(); };
        drafts = Timer(60000, () =>
        {
            if (saved == p.Encode()) return;
            try
            {
                if (workspace.Folder == null) { Directory.CreateDirectory(Workspace.Settings); Workspace.Atomic(Path.Combine(Workspace.Settings, "unsaved.json"), p.Encode()); }
                else if (!workspace.ReadOnly) workspace.Save(p, true);
            }
            catch (Exception e) { status.Text = e.Message; }
        });
        Closing += (_, e) => { if (!Discard()) e.Cancel = true; };
        Closed += (_, _) => { drafts.Stop(); workspace.Dispose(); };
        saved = p.Encode(); selection.Add(Current.Items[1].Id); Rebuild();
    }
    void State()
    {
        name.Text = p.Name + "    /    " + Current.Name + (workspace.ReadOnly ? "   [只读]" : saved == p.Encode() ? (workspace.Folder == null ? "   示例" : "   已保存") : "   •");
        info.Text = $"{p.Devices.Count} 设备    {p.Tags.Count} 点位    {Current.Items.Count} 控件     ";
        var errors = p.Errors(); status.Text = errors.Count == 0 ? "校验通过   ·   拖入控件或数据点，F5 预览" : $"{errors.Count} 个问题   {errors[0]}";
        status.Foreground = B(errors.Count == 0 ? Teal : Red);
    }
    void Rebuild()
    {
        page = Math.Clamp(page, 0, p.Sheets.Count - 1); selection.RemoveWhere(k => !Current.Items.Any(x => x.Id == k));
        tree.Children.Clear();
        tree.Add(Docked(Text("页面", 14, Ink, true), right: Btn("＋", () => NewSheet(false))));
        foreach (var sheet in p.Sheets) tree.Add(Btn((p.Home == sheet.Id || p.Home == "" && p.Sheets[0] == sheet ? "⌂   " : "     ") + sheet.Name, () => Switch(p.Sheets.IndexOf(sheet)), sheet == Current ? "#DCF1EE" : White, sheet == Current ? Teal : Ink));
        tree.Add(Btn("管理页面", Pages), Text("控件库", 14, Ink, true));
        var tiles = new UniformGrid { Columns = 2 };
        string[] symbols = ["123", "●", "↗", "▦", "✎", "▣", "△", "⇄", "T", "▧", "□"];
        foreach (var k in Enum.GetValues<Kind>())
        {
            var b = Btn(symbols[(int)k] + "  " + k, () => Insert(k, 32 + Current.Items.Count * 8 % 200, 32 + Current.Items.Count * 8 % 200));
            b.Padding = new(2, 10, 2, 10); b.FontSize = 12;
            Drag(b, "kind", k.ToString()); tiles.Add(b);
        }
        tree.Add(tiles, Docked(Text("数据点", 14, Ink, true), right: Btn("配置", () => Devices())));
        foreach (var t in p.Tags)
        {
            var b = Btn(t.Id + "   " + t.Name, () => Insert(Kind.数值, 40, 40, t.Id), Paper);
            b.HorizontalContentAlignment = HorizontalAlignment.Left; Drag(b, "tag", t.Id); tree.Add(b);
        }
        tree.Add(Text("图层", 14, Ink, true));
        foreach (var w in Current.Items.AsEnumerable().Reverse()) tree.Add(Btn((w.Locked ? "◆ " : "") + w.Title, () => { selection.Clear(); selection.Add(w.Id); Paint(); }));
        Paint();
    }
    void Paint(bool props = true)
    {
        canvas.Children.Clear(); canvas.Width = p.Width; canvas.Height = p.Height;
        foreach (var w in Current.Items)
        {
            var card = new Card(p, w) { IsHitTestVisible = false };
            var holder = new Grid { Width = w.Width, Height = w.Height, Background = Brushes.Transparent, Cursor = w.Locked ? Cursors.Arrow : Cursors.SizeAll, Tag = w };
            holder.Add(card); Canvas.SetLeft(holder, w.X); Canvas.SetTop(holder, w.Y); canvas.Children.Add(holder);
            if (selection.Contains(w.Id))
            {
                holder.Add(new Border { BorderBrush = B(Teal), BorderThickness = new(2), CornerRadius = new(8), IsHitTestVisible = false });
                if (!w.Locked)
                {
                    var handle = new Border { Background = B(Teal), Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Cursor = Cursors.SizeNWSE };
                    holder.Add(handle); handle.MouseLeftButtonDown += (_, e) => StartWidget(w, e, true);
                }
            }
            holder.MouseLeftButtonDown += (_, e) => StartWidget(w, e, false);
        }
        if (props) Properties(); State();
    }
    void Properties()
    {
        inspector.Children.Clear();
        var list = Picked;
        if (list.Count == 0)
        {
            inspector.Add(Text("画布设置", 16, Ink, true), Text(p.Width + " × " + p.Height, 22, Teal, true), Btn("工程设置", Settings), Text("选中控件后编辑属性", 13, Muted), Btn("载入组件", ImportGroup)); return;
        }
        var w = list[0];
        inspector.Add(Text(list.Count > 1 ? $"已选 {list.Count} 个控件" : w.Kind + "   /   属性", 16, Ink, true), Text(w.Id, 11, Muted));
        var keys = new List<string> { "Title", "X", "Y", "Width", "Height", "Color", "Locked", "VisibleIf" };
        if (w.Kind is Kind.指示灯 or Kind.数值 or Kind.输入框 or Kind.趋势 or Kind.数据表 or Kind.按钮) keys.Add("Bind");
        if (w.Kind is Kind.数值 or Kind.文本 or Kind.指示灯) keys.Add("FontSize");
        if (w.Kind == Kind.数值) keys.Add("Digits");
        if (w.Kind == Kind.指示灯) keys.Add("Threshold");
        if (w.Kind == Kind.图片) keys.Add("Image");
        if (w.Kind == Kind.趋势) keys.Add("Seconds");
        if (w.Kind == Kind.按钮) keys.AddRange(["Target", "Action", "Condition"]);
        if (w.Kind == Kind.输入框) keys.Add("Condition");
        if (list.Count > 1) keys = ["Color", "Width", "Height", "Locked", "VisibleIf"];
        inspector.Add(Fields.Form(p, w, (k, v) =>
        {
            if (k is "Width" or "Height" && (double)v < 24) throw new InvalidDataException("尺寸过小");
            Remember(); foreach (var q in list) typeof(Widget).GetProperty(k)!.SetValue(q, v);
            Paint(false);
        }, keys.ToArray()), Btn("保存为组件", ExportGroup), Text("条件示例   T1 > 20 && S1 < 40", 12, Muted));
    }
    void Remember(string? json = null) { undo.Add(json ?? p.Encode()); if (undo.Count > 100) undo.RemoveAt(0); redo.Clear(); }
    void Travel(List<string> from, List<string> to)
    {
        if (from.Count == 0) return; to.Add(p.Encode()); p = Project.Decode(from[^1]); from.RemoveAt(from.Count - 1); Rebuild();
    }
    void Switch(int i)
    {
        views[Current.Id] = (zoom, view.HorizontalOffset, view.VerticalOffset);
        page = i; selection.Clear(); Rebuild();
        if (views.TryGetValue(Current.Id, out var v)) { Zoom(v.zoom); view.ScrollToHorizontalOffset(v.x); view.ScrollToVerticalOffset(v.y); } else Fit();
    }
    void Zoom(double scale) { zoom = Math.Clamp(scale, .15, 3); zoomText.Text = zoom.ToString("P0"); canvas.LayoutTransform = new ScaleTransform(zoom, zoom); }
    void Fit() => Zoom(Math.Min((view.ActualWidth - 48) / p.Width, (view.ActualHeight - 48) / p.Height));
    void Insert(Kind kind, double x, double y, string? bind = null)
    {
        Remember();
        var w = new Widget { Kind = kind, Title = kind.ToString() };
        if (kind == Kind.趋势) { w.Width = 550; w.Height = 330; w.Bind = string.Join(",", p.Tags.Take(4).Select(t => t.Id)); }
        if (kind is Kind.数值 or Kind.指示灯) w.Bind = bind ?? p.Tags.FirstOrDefault()?.Id ?? "";
        if (kind == Kind.输入框) { w.Bind = p.Tags.FirstOrDefault(t => t.Writable)?.Id ?? ""; w.Width = 350; }
        if (kind == Kind.按钮) { w.Target = Current.Id; w.Height = 64; }
        if (kind == Kind.文本) w.Height = 60;
        if (bind != null) w.Title = p.Tags.First(t => t.Id == bind).Name;
        w.X = Math.Clamp(Snap(x), 0, Math.Max(0, p.Width - w.Width)); w.Y = Math.Clamp(Snap(y), 0, Math.Max(0, p.Height - w.Height));
        Current.Items.Add(w); selection.Clear(); selection.Add(w.Id); Rebuild();
    }
    static void Drag(Button b, string type, string value)
    {
        Point start = default;
        b.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(b);
        b.PreviewMouseMove += (_, e) => { if (e.LeftButton == MouseButtonState.Pressed && (start - e.GetPosition(b)).Length > 6) DragDrop.DoDragDrop(b, new DataObject("PanelForge." + type, value), DragDropEffects.Copy); };
    }
    void DropWidget(object sender, DragEventArgs e)
    {
        var pt = e.GetPosition(canvas);
        if (e.Data.GetData("PanelForge.kind") is string k) Insert(Enum.Parse<Kind>(k), pt.X, pt.Y);
        if (e.Data.GetData("PanelForge.tag") is string id)
        {
            var hit = Current.Items.LastOrDefault(w => !w.Locked && new Rect(w.X, w.Y, w.Width, w.Height).Contains(pt));
            if (hit == null) Insert(Kind.数值, pt.X, pt.Y, id);
            else if (hit.Kind is Kind.数值 or Kind.趋势 or Kind.数据表 or Kind.指示灯 or Kind.输入框)
            {
                if (hit.Kind == Kind.输入框 && !p.Tags.Any(t => t.Id == id && t.Writable)) { MessageBox.Show("该点只读"); return; }
                if (Ask($"将 {hit.Title} 的绑定从 {hit.Bind} 替换为 {id}？")) { Remember(); hit.Bind = id; Paint(); }
            }
            else status.Text = "此控件不支持数据绑定";
        }
    }
    Point start;
    bool sizing, boxing;
    string? before;
    readonly Border marquee = new() { Background = B("#22087C72"), BorderBrush = B(Teal), BorderThickness = new(1) };
    Dictionary<Widget, Rect> originals = [];
    double Snap(double v) => snap ? Math.Round(v / 8) * 8 : Math.Round(v);
    void StartWidget(Widget w, MouseButtonEventArgs e, bool resize)
    {
        e.Handled = true;
        if (!selection.Contains(w.Id) && Keyboard.Modifiers != ModifierKeys.Control) selection.Clear();
        foreach (var q in Current.Items.Where(q => q == w || w.Group != "" && q.Group == w.Group)) selection.Add(q.Id);
        sizing = resize; start = e.GetPosition(canvas); before = p.Encode();
        originals = Picked.Where(q => !q.Locked).ToDictionary(q => q, q => new Rect(q.X, q.Y, q.Width, q.Height));
        canvas.CaptureMouse(); Paint();
    }
    void StartBox(object sender, MouseButtonEventArgs e)
    {
        start = e.GetPosition(canvas); selection.Clear(); Paint(); boxing = true; marquee.Width = marquee.Height = 0; canvas.Children.Add(marquee); canvas.CaptureMouse();
    }
    void Move(object sender, MouseEventArgs e)
    {
        if (!canvas.IsMouseCaptured || e.LeftButton != MouseButtonState.Pressed) return;
        var pt = e.GetPosition(canvas);
        if (boxing) { var r = new Rect(start, pt); marquee.Width = r.Width; marquee.Height = r.Height; Canvas.SetLeft(marquee, r.X); Canvas.SetTop(marquee, r.Y); return; }
        var dx = Snap(pt.X - start.X); var dy = Snap(pt.Y - start.Y);
        foreach (var (w, r) in originals)
        {
            if (sizing) { w.Width = Math.Max(40, Math.Min(p.Width - w.X, r.Width + dx)); w.Height = Math.Max(28, Math.Min(p.Height - w.Y, r.Height + dy)); }
            else { w.X = Math.Max(0, Math.Min(p.Width - w.Width, r.X + dx)); w.Y = Math.Max(0, Math.Min(p.Height - w.Height, r.Y + dy)); }
        }
        foreach (Grid h in canvas.Children)
        {
            var w = (Widget)h.Tag; Canvas.SetLeft(h, w.X); Canvas.SetTop(h, w.Y); h.Width = w.Width; h.Height = w.Height;
        }
    }
    void Finish(object sender, MouseButtonEventArgs e)
    {
        if (!canvas.IsMouseCaptured) return;
        if (boxing) { var r = new Rect(start, e.GetPosition(canvas)); foreach (var w in Current.Items.Where(w => r.IntersectsWith(new Rect(w.X, w.Y, w.Width, w.Height)))) selection.Add(w.Id); }
        else if (before != null && before != p.Encode()) Remember(before);
        before = null; boxing = false; canvas.ReleaseMouseCapture(); Paint();
    }
    void Keys(object sender, KeyEventArgs e)
    {
        bool ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        if (ctrl && e.Key == Key.S) { Save(); e.Handled = true; return; }
        if (e.Key == Key.F5) { Preview(true); return; }
        if (Keyboard.FocusedElement is TextBoxBase) return;
        if (e.Key == Key.Escape) { if (before != null) p = Project.Decode(before); before = null; boxing = false; canvas.ReleaseMouseCapture(); selection.Clear(); Rebuild(); }
        if (ctrl && e.Key == Key.Z) Travel(undo, redo);
        if (ctrl && e.Key == Key.Y) Travel(redo, undo);
        if (ctrl && e.Key == Key.D) Duplicate();
        if (e.Key == Key.Delete) Remove();
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down && Picked.Count > 0)
        {
            Remember(); foreach (var w in Picked.Where(w => !w.Locked))
            {
                w.X += e.Key == Key.Left ? -1 : e.Key == Key.Right ? 1 : 0; w.Y += e.Key == Key.Up ? -1 : e.Key == Key.Down ? 1 : 0;
            }
            e.Handled = true; Paint();
        }
    }
}
