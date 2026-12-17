using Microsoft.Data.Sqlite;
using PanelForge;
using System.Text.Json.Nodes;

internal static class DeploymentChecks
{
    public static void Run(string root, Action<bool, string> check, Action<Action, string> reject)
    {
        var p = Project.Demo(); p.Simulation = false;
        string burst = Path.Combine(root, "quality-burst");
        using (var log = new Journal(burst, p))
        {
            for (int i = 0; i < 200; i++) log.Event("P" + i + " 有效");
            for (int i = 0; i < 200; i++) log.Event("P" + i + " 过期");
        }
        using (var verify = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(burst, "records-v1.db"), Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString()))
        {
            verify.Open();
            using var changes = verify.CreateCommand(); changes.CommandText = "SELECT body FROM changes ORDER BY rowid";
            using var cursor = changes.ExecuteReader();
            int index = 0;
            while (cursor.Read())
            {
                string expected = "P" + index % 200 + (index < 200 ? " 有效" : " 过期");
                if (cursor.GetString(0) != expected) throw new InvalidDataException("点质量事件顺序错误");
                index++;
            }
            check(index == 400, "200 点同时上线、断线，退出前全部状态变化按序落盘");
        }
        string dir = Path.Combine(root, "upgrade");
        string site = Path.Combine(root, "site");
        var profile = new SiteProfile(p, site);
        var candidate = Project.Clone(p);
        candidate.Devices[0].Endpoint = "COM9";
        candidate.Devices[1].Port = 1502;
        reject(() => profile.SaveTested(candidate), "未准备配置目录不可保存");
        Directory.CreateDirectory(site);
        File.WriteAllText(Path.Combine(site, "endpoints-v1.json"), """
            [{"Id":"A","Host":"COM9","Port":502,"Unit":1},{"Id":"B","Host":"127.0.0.1","Port":1502,"Unit":1}]
            """);
        check(!profile.Load(p) && profile.Suggested(p).Encode() == candidate.Encode() && p.Devices[0].Endpoint == "COM3", "旧端点只作重新测试建议");
        profile.SaveTested(candidate);
        var ui = Project.Clone(p); ui.Version = "2.0.0"; ui.Sheets[0].Name = "第二版";
        var upgrade = new SiteProfile(ui, site);
        check(upgrade.Load(ui) && ui.Devices[0].Endpoint == "COM9" && ui.Devices[1].Port == 1502, "仅改界面沿用验证通过的全部端点");
        upgrade.Verify(ui);
        var changed = Project.Clone(p); changed.Tags[1].Address++;
        var different = new SiteProfile(changed, site);
        check(!different.Load(changed) && changed.Devices[0].Endpoint == "COM3", "地址变动须复测");
        different.SaveTested(changed);
        check(different.FileName != profile.FileName && profile.Load(Project.Clone(p)), "不同版本保留各自的现场覆盖");
        var broken = Project.Clone(p);
        var json = JsonNode.Parse(File.ReadAllText(profile.FileName))!;
        json["Endpoints"]![1]!["Port"] = 2502;
        File.WriteAllText(profile.FileName, json.ToJsonString());
        reject(() => upgrade.Verify(ui), "连接前复查端点文件");
        check(!profile.Load(broken) && p.Encode() == broken.Encode(), "损坏端点不部分生效");
        File.WriteAllText(profile.FileName, "{");
        check(!profile.Load(broken) && profile.Notice.Contains("离线"), "截断的参数文件允许离线启动");
        profile.SaveTested(candidate);
        check(Directory.GetFiles(site, "*.bak").Length == 1, "保存端点保留旧文件");
        var locked = Project.Clone(p); locked.Devices[0].AllowOverride = false;
        var fixedDevice = new SiteProfile(locked, site);
        locked.Devices[0].Endpoint = "COM4";
        reject(() => fixedDevice.SaveTested(locked), "禁止改动未开放的参数");
        check(Activation.Prepare(p, "one", dir, site) == null, "首次运行不创建空备份");
        var start = DateTimeOffset.UtcNow;
        void Record(Project q, int n)
        {
            using var db = new Journal(dir, q);
            db.Log([new Sample("T1", n, Quality.有效, start, n)], start.AddSeconds(n));
        }
        int Count(string src, Project model)
        {
            using var db = new Journal(src, model);
            return db.Query(start.AddDays(-1), start.AddDays(1)).Count();
        }
        Record(p, 1);
        check(Activation.Prepare(p, "one", dir, site) == null, "重开同一运行包不重复备份");
        var backup = Activation.Prepare(ui, "two", dir, site)!;
        check(File.Exists(Path.Combine(backup, Path.GetFileName(profile.FileName))) &&
            File.ReadAllText(Path.Combine(backup, "last-project.json")) == p.Encode() &&
            Count(backup, p) == 1 && File.Exists(Path.Combine(backup, "complete.json")), "升级前备份历史库、端点与旧工程");
        Record(ui, 2);
        var second = Activation.Prepare(p, "one", dir, site)!;
        check(second != backup && Count(second, ui) == 2 && Count(backup, p) == 1 && Count(dir, p) == 2, "回退保留新旧记录及两次独立备份");
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(dir, "records-v1.db"), Pooling = false }.ToString()))
        {
            db.Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "PRAGMA user_version=99"; cmd.ExecuteNonQuery();
        }
        var marker = File.ReadAllText(Path.Combine(dir, "active-v1.json"));
        reject(() => Activation.Prepare(ui, "future", dir, site), "未知数据结构阻断升级");
        check(marker == File.ReadAllText(Path.Combine(dir, "active-v1.json")), "备份失败不改变启用版本");
        reject(() => new Journal(dir, p).Dispose(), "拒绝修改不兼容库");
    }
}
