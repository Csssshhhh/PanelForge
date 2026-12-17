using System.Windows;
using System.Windows.Controls;
using static PanelForge.Ui;
namespace PanelForge;

public static class SiteSettings
{
    public static void Configure(Window owner, Project project, SiteProfile profile, Action<Project> apply)
    {
        if (!Session.Member()) throw new InvalidOperationException("需由本机 PanelForgeMaintainers 组配置");
        var model = profile.Suggested(project); var window = Dialog(owner, "现场端点 · 先停止采集，再测试", 660, 500);
        var rows = Col();
        foreach (var d in model.Devices)
        {
            var host = new TextBox { Text = d.Endpoint, Width = 200 }; var port = new TextBox { Text = d.Port.ToString(), Width = 82, IsEnabled = d.Tcp };
            var unit = new TextBox { Text = d.Station.ToString(), Width = 60, IsEnabled = d.Bus };
            host.IsEnabled = d.AllowOverride; port.IsEnabled &= d.AllowOverride; unit.IsEnabled &= d.AllowOverride;
            host.TextChanged += (_, _) => d.Endpoint = host.Text.Trim();
            port.TextChanged += (_, _) => d.Port = int.TryParse(port.Text, out var n) ? n : -1;
            unit.TextChanged += (_, _) => d.Station = int.TryParse(unit.Text, out var n) ? n : -1;
            rows.Add(Text(d.Id + "   /   " + d.Driver, 14, Ink, true), Row(Text("主机或串口"), host, Text("端口"), port, Text("站号"), unit));
        }
        var status = Text("请核对全部地址和站号，旧版参数仅供参考。测试只读，失败保留旧配置。", 13, Muted);
        async void Test()
        {
            try
            {
                var errors = model.Errors();
                if (errors.Count != 0) throw new InvalidDataException(string.Join("\n", errors));
                if (!Ask("现在按新地址执行只读测试？")) return;
                window.IsEnabled = false;
                using (var test = new Session(model, true, Path.Combine(Session.Local(model), "probe")))
                {
                    test.Start();
                    for (int i = 0; i < 100; i++)
                    {
                        if (test.Status.Values.All(x => x == "在线") && test.Values.Values.All(x => x.Quality == Quality.有效)) break;
                        status.Text = string.Join("   ", test.Status.Select(x => x.Key + " " + x.Value)); await Task.Delay(100);
                    }
                    if (!test.Status.Values.All(x => x == "在线") || test.Values.Values.Any(x => x.Quality != Quality.有效)) throw new IOException("未全部取得有效读数");
                }
                if (!Ask("读数有效，保存新端点？")) return;
                profile.SaveTested(model);
                apply(model); window.DialogResult = true;
            }
            catch (Exception e) { Error(e); }
            finally { window.IsEnabled = true; }
        }
        window.Content = Box(Docked(Scroll(rows), bottom: Col(status, Row(MainBtn("测试并保存", Test), Btn("取消", window.Close)))), White, 17);
        window.ShowDialog();
    }
}
