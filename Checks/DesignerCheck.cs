using System.Reflection;
using System.Windows.Input;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using PanelForge;

static class DesignerCheck
{
    static IEnumerable<T> Children<T>(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var element = VisualTreeHelper.GetChild(root, i);
            if (element is T typed) yield return typed;
            foreach (var nested in Children<T>(element)) yield return nested;
        }
    }
    static void Click(Window w, string caption)
    {
        w.UpdateLayout();
        var b = Children<Button>(w).FirstOrDefault(x => x.Content?.ToString() == caption) ?? throw new InvalidDataException("按钮不存在 " + caption);
        if (!b.IsEnabled) throw new InvalidOperationException("按钮不可用 " + caption);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, b)); w.UpdateLayout();
    }
    static void Modal(Window w, string caption, Action<Window> examine)
        => Modal(w, caption, () => Click(w, caption), examine);
    static void Modal(Window w, string caption, Action show, Action<Window> examine)
    {
        Exception? error = null; bool found = false;
        w.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            var child = w.OwnedWindows.OfType<Window>().LastOrDefault();
            if (child == null) return;
            try { child.UpdateLayout(); examine(child); found = true; }
            catch (Exception e) { error = e; }
            finally { if (child.IsVisible) child.Close(); }
        });
        show();
        if (error != null) throw error;
        if (!found) throw new InvalidOperationException("未打开对话框 " + caption);
    }
    static void Drop(Canvas canvas, string type, string value, Point at)
    {
        // WPF provides no public constructor for a routed drag event. Keep this adapter in Checks.
        var create = typeof(DragEventArgs).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, null,
            [typeof(IDataObject), typeof(DragDropKeyStates), typeof(DragDropEffects), typeof(DependencyObject), typeof(Point)], null)
            ?? throw new MissingMethodException("WPF DragEventArgs");
        var args = (DragEventArgs)create.Invoke([new DataObject("PanelForge." + type, value), DragDropKeyStates.None, DragDropEffects.Copy, canvas, at]);
        args.RoutedEvent = DragDrop.DropEvent;
        canvas.RaiseEvent(args);
        canvas.UpdateLayout();
    }
    static Studio WindowForTest()
    {
        var w = new Studio { ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        w.Show(); w.UpdateLayout();
        return w;
    }
    static void Editing(Studio studio, string folder, Action<bool, string> check)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        // Attach only the isolated test folder. Avoid file pickers and recent-project entries.
        void Attach(Studio w) => ((Workspace)typeof(Studio).GetField("workspace", flags)!.GetValue(w)!).Open(folder, false);
        static Canvas Surface(Studio w) => Children<Canvas>(w).Single(c => c.AllowDrop && c.Children.OfType<Grid>().Any(g => g.Tag is Widget));
        static Widget[] Items(Canvas c) => c.Children.OfType<Grid>().Select(g => (Widget)g.Tag).ToArray();
        Attach(studio);
        var canvas = Surface(studio);
        var initial = Items(canvas).Select(w => w.Id).ToArray();
        Drop(canvas, "kind", "仪表盘", new(1279, 719));
        var dial = Items(canvas).Last();
        check(Items(canvas).Length == initial.Length + 1 && dial.Kind == Kind.仪表盘 &&
            dial.X + dial.Width == canvas.Width && dial.Y + dial.Height == canvas.Height, "控件拖到右下角后限制在画布内");
        Click(studio, "撤销");
        check(Items(canvas).Select(w => w.Id).SequenceEqual(initial), "撤销拖入后图层顺序不变");
        Modal(studio, "可写点位", () => Drop(canvas, "tag", "S1", new(819, 45)), menu => Click(menu, "输入框"));
        check(Items(canvas).Last() is { Kind: Kind.输入框, Bind: "S1" }, "可写点拖入空白位置可创建输入框");
        Click(studio, "撤销");
        Modal(studio, "只读点位", () => Drop(canvas, "tag", "T1", new(819, 45)), menu =>
        {
            check(!Children<Button>(menu).Any(b => b.Content?.ToString() == "输入框"), "只读点拖入空白位置不提供写入框");
            Click(menu, "数值");
        });
        var added = Items(canvas).Last();
        check(Items(canvas).Length == initial.Length + 1 && added is { Kind: Kind.数值, Bind: "T1", X: 816, Y: 48 }, "点位拖放绑定并按 8 像素吸附");
        var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(studio)!, Environment.TickCount, Key.Right)
        { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        studio.RaiseEvent(key);
        check(key.Handled && Items(canvas).Last().X == 817 && Canvas.GetLeft(canvas.Children[^1]) == 817, "方向键移动同步模型和画布");
        Click(studio, "撤销");
        var beforeSave = Items(canvas);
        check(beforeSave.Last().X == 816 && beforeSave.Last().Id == added.Id && Canvas.GetLeft(canvas.Children[^1]) == 816, "撤销移动保留原绑定控件");
        Click(studio, "保存");
        var file = Path.Combine(folder, "project.json");
        check(Project.Decode(File.ReadAllText(file)).Sheets[0].Items.Last() is { Bind: "T1", X: 816, Y: 48 }, "保存按钮写入撤销后的布局");
        studio.Close();
        var next = WindowForTest();
        Attach(next);
        typeof(Studio).GetMethod("Open", flags)!.Invoke(next, [file, false]);
        next.UpdateLayout();
        var reopened = Surface(next);
        check(System.Text.Json.JsonSerializer.Serialize(Items(reopened), Project.Json) == System.Text.Json.JsonSerializer.Serialize(beforeSave, Project.Json)
            && Canvas.GetLeft(reopened.Children[^1]) == 816 && Canvas.GetTop(reopened.Children[^1]) == 48, "新设计器重开工程后所有控件、绑定和位置一致");
        next.Close();
    }
    public static void Test(string work, Action<bool, string> check)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var studio = WindowForTest();
        int Count() => Children<Card>(studio).Count();
        static bool Fits(Window w, params string[] labels)
        {
            w.UpdateLayout();
            var root = (FrameworkElement)w.Content;
            foreach (string label in labels)
            {
                var b = Children<Button>(w).FirstOrDefault(x => x.Content?.ToString() == label);
                if (b == null || !b.IsVisible || b.ActualWidth <= 0 || b.ActualHeight <= 0) return false;
                var pos = b.TranslatePoint(new Point(), root);
                if (pos.X < 0 || pos.Y < 0 || pos.X + b.ActualWidth > root.ActualWidth + 1 || pos.Y + b.ActualHeight > root.ActualHeight + 1) return false;
            }
            return true;
        }
        check(Studio.BoundMovement([new Rect(4, 5, 75, 65), new Rect(90, 25, 40, 80)], 140, 110, 500, -20) == (10, -5), "组合控件移动至边界保持间距");
        double width = studio.Width, height = studio.Height;
        foreach (var (x, y, scale) in new[] { (1366, 768, 1d), (1366, 768, 1.5), (1920, 1080, 1d), (1920, 1080, 1.5) })
        {
            studio.Width = x / scale; studio.Height = y / scale;
            check(Fits(studio, "保存", "设备与点表", "▷  模拟预览", "发布 ZIP", "属性", "校验", "问题"), $"设计器有效区域 {x}×{y} / {scale:P0}");
        }
        studio.Width = width; studio.Height = height; studio.UpdateLayout();
        check(Count() == 7, "设计器加载示例");
        Click(studio, "复制"); check(Count() == 8, "设计器复制控件");
        Click(studio, "撤销"); check(Count() == 7, "撤销恢复画布");
        Click(studio, "重做"); check(Count() == 8, "重做恢复画布");
        Click(studio, "撤销");
        Click(studio, "123  数值"); check(Count() == 8, "控件库添加数值卡"); Click(studio, "撤销");
        Click(studio, "◔  仪表盘"); check(Count() == 8, "控件目录添加仪表盘");
        Modal(studio, "▷  模拟预览", w => check(Children<Card>(w).Count() == 8, "运行端加载仪表盘"));
        Click(studio, "撤销");
        Modal(studio, "设备与点表", w =>
        {
            check(Children<DataGrid>(w).Count(x => x.Items.Count == 2) == 2, "设备与点位双表");
            Modal(w, "＋ 通道", form => check(Children<TextBlock>(form).Any(v => v.Text.Contains("样本验证通过")), "通道样本即时检查"));
            Modal(w, "＋ 数据点", form => check(Children<TextBox>(form).Count() > 10, "数据点编辑"));
        });
        Modal(studio, "校验", w => check(Children<ListBox>(w).Any(x => x.Items.Count > 0), "校验窗口展示写入提示"));
        Modal(studio, "▷  模拟预览", w =>
        {
            check(Children<Card>(w).Count() == 7, "预览打开实际运行窗口");
            w.Width = 1366 / 1.5; w.Height = 768 / 1.5;
            check(Fits(w, "历史", "报警", "诊断", "暂停模拟", "单步"), "紧凑窗口保留导航与模拟控制");
            Click(w, "暂停模拟"); Click(w, "单步");
            Modal(w, "历史", h => { check(Children<DataGrid>(h).Any(), "历史窗口"); Modal(h, "缺口", v => check(Children<DataGrid>(v).Any(), "历史缺口窗口")); });
            Modal(w, "报警", h => check(Children<DataGrid>(h).Any() && Fits(h, "导出当前列表", "确认选中报警"), "报警窗口导出和确认可达"));
            Modal(w, "诊断", h =>
            {
                check(Children<DataGrid>(h).Any(), "报文诊断窗口");
                h.Width = 1366 / 1.5; h.Height = 768 / 1.5;
                check(Fits(h, "刷新", "导出预览", "复制选中帧") && Children<ComboBox>(h).Count() >= 2, "诊断筛选和导出在紧凑窗口可达");
            });
        });
        Editing(studio, Path.Combine(work, "设计器测试"), check);
    }
}
