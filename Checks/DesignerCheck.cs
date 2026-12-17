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
        check(Count() == 7, "设计器加载示例");
        Click(studio, "复制"); check(Count() == 8, "设计器复制控件");
        Click(studio, "撤销"); check(Count() == 7, "撤销恢复画布");
        Click(studio, "重做"); check(Count() == 8, "重做恢复画布");
        Click(studio, "撤销");
        Click(studio, "123  数值"); check(Count() == 8, "控件库添加数值卡"); Click(studio, "撤销");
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
            Click(w, "暂停模拟"); Click(w, "单步");
            Modal(w, "历史", h => check(Children<DataGrid>(h).Any(), "历史窗口"));
            Modal(w, "报警", h => check(Children<DataGrid>(h).Any(), "报警窗口"));
            Modal(w, "诊断", h => check(Children<DataGrid>(h).Any(), "报文诊断窗口"));
        });
        studio.Close();
    }
}
