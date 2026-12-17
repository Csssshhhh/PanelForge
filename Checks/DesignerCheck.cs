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
        Click(w, caption);
        if (error != null) throw error;
        if (!found) throw new InvalidOperationException("未打开对话框 " + caption);
    }
    public static void Test(Action<bool, string> check)
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var studio = new Studio { ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        studio.Show(); studio.UpdateLayout();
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
        studio.Close();
    }
}
