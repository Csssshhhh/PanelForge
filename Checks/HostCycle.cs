using Microsoft.Data.Sqlite;
using PanelForge;
using System.Diagnostics;
using System.IO.Compression;
using System.Windows.Automation;

static class HostCycle
{
    static Process Start(string dir) => Process.Start(new ProcessStartInfo(Path.Combine(dir, "Host.exe"))
    {
        UseShellExecute = false,
        WorkingDirectory = dir,
        WindowStyle = ProcessWindowStyle.Hidden
    }) ?? throw new InvalidOperationException("Host 启动失败");

    static AutomationElement WaitForWindow(Process app, string title)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(20))
        {
            app.Refresh();
            if (app.HasExited) throw new InvalidOperationException($"Host 窗口未出现，退出码 {app.ExitCode}");
            if (app.MainWindowHandle != 0 && app.MainWindowTitle == title && app.Responding)
            {
                var window = AutomationElement.FromHandle(app.MainWindowHandle);
                if (window.Current.ProcessId == app.Id) return window;
            }
            Thread.Sleep(80);
        }
        throw new TimeoutException("未找到预期的测试窗口 " + title + "，当前标题 " + app.MainWindowTitle);
    }

    static void Prompt(Process app, string name, string fragment)
    {
        var window = WaitForWindow(app, name);
        var controls = window.FindAll(TreeScope.Descendants, Condition.TrueCondition)
            .Cast<AutomationElement>().ToList();
        if (!controls.Any(e => e.Current.Name.Contains(fragment))) throw new InvalidOperationException("提示内容不符 " + fragment);
        app.Refresh();
        if (app.MainWindowHandle != window.Current.NativeWindowHandle || app.MainWindowTitle != name ||
            window.Current.ProcessId != app.Id || !app.CloseMainWindow())
            throw new InvalidOperationException("无法关闭测试提示 " + name);
    }
    static long Count(string folder, string version)
    {
        string path = Path.Combine(folder, "records-v1.db");
        if (!File.Exists(path)) return 0;
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM history WHERE version = $version AND quality = '有效' AND value != ''";
        cmd.Parameters.AddWithValue("$version", version);
        return (long)cmd.ExecuteScalar()!;
    }

    public static async Task Run(string studioFolder, string work, Action<bool, string> check)
    {
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
        var original = Project.Demo(); original.LogMs = 200; original.Name = "离线升级测试 A";
        var upgrade = Project.Clone(original); upgrade.Version = "1.1.0"; upgrade.Name = "离线升级测试 B";
        string profile = Session.Local(original);
        if (Directory.Exists(profile)) throw new InvalidOperationException("测试工程编号已存在");
        async Task<string> Build(Project p)
        {
            string dir = Path.Combine(work, p.Version);
            await Pack.Build(p, Path.Combine(studioFolder, "runtime"), dir + ".zip", default);
            ZipFile.ExtractToDirectory(dir + ".zip", dir);
            var actual = Bundle.Load(dir);
            if (actual.Id != original.Id || !actual.Simulation || actual.AuthorizedDevices.Count != 0 ||
                actual.Encode() != p.Encode()) throw new InvalidDataException("仅允许运行新生成的模拟工程");
            return dir;
        }
        string a = await Build(original), b = await Build(upgrade);
        check(!Directory.Exists(profile), "两个独立模拟包的离线自检均未创建账户运行数据");
        void Launch(string dir, Project p, bool switching, bool duplicate)
        {
            long prior = Count(profile, p.Version);
            using var app = Start(dir);
            try
            {
                if (switching) Prompt(app, "PanelForge · 版本切换", "回退不会自动还原或删除新版记录");
                WaitForWindow(app, p.Name + " · PanelForge");
                if (!SpinWait.SpinUntil(() => Count(profile, p.Version) >= prior + 4, 10000))
                    throw new TimeoutException("未记录两批有效值");
                if (duplicate)
                {
                    using var other = Start(b);
                    try { Prompt(other, "PanelForge", "此工程已有运行实例"); }
                    catch { if (!other.HasExited) other.CloseMainWindow(); throw; }
                    check(other.WaitForExit(10000) && other.ExitCode == 1 && !app.HasExited &&
                        !Directory.Exists(Path.Combine(profile, "backups")), "同工程第二个版本被拒绝且未切换活动包");
                }
                if (!app.CloseMainWindow() || !app.WaitForExit(10000) || app.ExitCode != 0)
                    throw new InvalidOperationException("测试窗口未正常退出");
            }
            finally
            {
                if (!app.HasExited) app.CloseMainWindow();
            }
            check(Bundle.Load(dir).Encode() == p.Encode(), p.Version + " 运行后交付目录通过清单复核");
        }

        Launch(a, original, false, true);
        var v1Rows = Count(profile, original.Version);
        Launch(b, upgrade, true, false);
        var v2Rows = Count(profile, upgrade.Version);
        string backups = Path.Combine(profile, "backups");
        string first = Directory.GetDirectories(backups).Single();
        check(v1Rows > 0 && v2Rows > 0 && Count(first, original.Version) == v1Rows && Count(first, upgrade.Version) == 0
            && File.Exists(Path.Combine(first, "complete.json")), "升级前副本仅包含旧版历史，两版均产生有效样本");
        Launch(a, original, true, false);
        string second = Directory.GetDirectories(backups).Single(x => x != first);
        check(Count(second, original.Version) == v1Rows && Count(second, upgrade.Version) == v2Rows &&
            File.Exists(Path.Combine(second, "complete.json")), "回退前独立副本保留两个版本的历史");
        check(Count(profile, original.Version) > v1Rows && Count(profile, upgrade.Version) == v2Rows &&
            Project.Decode(File.ReadAllText(Path.Combine(profile, "last-project.json"))).Version == original.Version,
            "回退后旧版继续记录，新版全部有效读数仍可查询");
    }
}
