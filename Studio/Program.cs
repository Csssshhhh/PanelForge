using System.Windows;
using PanelForge;
static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        var app = Ui.App();
        if (args.Length == 2 && args[0] == "--screens")
        {
            var w = new Studio(); app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Directory.CreateDirectory(args[1]);
            w.Show(); w.UpdateLayout();
            Ui.Shot((FrameworkElement)w.Content, Path.Combine(args[1], "designer.png"));
            var demo = Project.Demo(); demo.Sheets[0].Items.First(x => x.Kind == Kind.趋势).Seconds = 20;
            var rt = new Runtime(demo, true, Path.Combine(args[1], "demo-" + Project.Key())); rt.FastPreview();
            rt.Show(); rt.UpdateLayout();
            var t = Ui.Timer(6400, () =>
            {
                Ui.Shot((FrameworkElement)rt.Content, Path.Combine(args[1], "runtime.png")); rt.Close(); Environment.Exit(0);
            });
            return app.Run();
        }
        return app.Run(new Studio());
    }
}
