using System.Windows;
using PanelForge;
static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            var app = Ui.App();
            Project p = Bundle.Load(AppContext.BaseDirectory);
            if (p.Errors() is { Count: > 0 } errors) throw new InvalidDataException(string.Join("\n", errors));
            if (args.Contains("--check"))
            {
                foreach (var w in p.Sheets.SelectMany(s => s.Items)) _ = Widgets.Get(w.Kind).Create(p, w);
                return 0;
            }
            using var mutex = new Mutex(true, @"Global\PanelForge-" + p.Id + (p.Simulation ? "-sim" : ""), out bool first);
            if (!first) throw new InvalidOperationException("此工程已有运行实例");
            var backup = Activation.Prepare(p, Bundle.Hash(Path.Combine(AppContext.BaseDirectory, "manifest.json")));
            if (backup != null)
                MessageBox.Show($"检测到运行包切换，已备份当前账户数据。相同格式继续共用历史库，回退不会自动还原或删除新版记录。请保留新旧包。\n{backup}", "PanelForge · 版本切换");
            return app.Run(new Runtime(p));
        }
        catch (Exception e) { if (!args.Contains("--check")) Ui.Error(e); return 1; }
    }
}
