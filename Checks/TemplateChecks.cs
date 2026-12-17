using PanelForge;

static class TemplateChecks
{
    public static void Run(string root, Action<bool, string> check, Action<Action, string> reject)
    {
        var p = Project.Demo();
        p.Tags = Workspace.Import(p, File.ReadAllText("samples/bench-points.csv"));
        check(p.Tags.Count == 2 && p.Tags[0].Alarm && p.Tags[1].Encode(26.5m) == 265, "试用点表保留报警与换算");
        var original = p.Encode();
        var data = DeviceTemplate.Read("samples/tcp-temperature.pfdevice");
        var a = data.Instance("Copy1"); var b = data.Instance("Copy2"); b.Port++;
        var first = data.Add(p, a);
        var second = data.Add(first, b);
        second.Devices[2].Port = 15023; second.Tags[2].Scale = 0.2m;
        check(first.Devices[2].Port == 15020 && second.Devices[3].Port == 15021 &&
            second.Tags[3].Scale == 0.1m && second.Tags[3].Id == "Copy2.T1" && data.Points[0].Device == "A", "模板实例地址与点表独立");
        reject(() => data.Add(first, a), "设备别名冲突不改动原工程");
        var backup = Project.Clone(p);
        var changed = data.Replace(p, "A", new Dictionary<string, string> { ["T1"] = "T1" });
        check(changed.Devices[0].Source == "demo.tcp.temperature@1.0.0" && changed.Tags[0].Address == 3 &&
            changed.Tags[0].Order == Order.ABCD && changed.Tags[0].Alarm && changed.Tags[0].Id == "T1", "替换数据源保留逻辑点、报警和模板版本");
        backup.Tags = changed.Tags; backup.Devices = changed.Devices;
        check(backup.Encode() == changed.Encode() && p.Encode() == original, "新协议替换前后页面及绑定逐字一致");
        using var s = new Session(changed, true, Path.Combine(root, "alternative"));
        s.Play(Replay.Parse(File.ReadAllText("samples/tcp-replay.csv"), changed));
        s.Step(0); check(s.Get("T1") == null, "替换源首段不发布");
        s.Step(50); check(s.Get("T1") == 25.3m, "大端六字节样本仍显示 25.3 °C");
        s.Step(450); for (int i = 0; i < 6; i++) s.Step(500);
        check(s.Get("T1") == 31 && s.Alerts.Length == 1, "替换后相同高温报警");
        s.Step(500); s.Step(500); check(s.Get("S1") == 25 && s.Alerts[^1].End != null && s.Get("T1") == null, "换源后恢复和断线隔离");
        s.Step(1600); check(s.Values["T1"].Quality == Quality.无效, "替换源坏校验无效");
        s.Step(500); check(s.Get("T1") == 25.3m, "替换源坏帧后恢复");
        reject(() => data.Map(p.Tags[1], "T1"), "只读源不可替换写入点");
        var old = Project.Clone(p.Tags[0]); old.Unit = "°F";
        reject(() => data.Map(old, "T1"), "不同单位不可自动映射");
        var q = Project.Clone(p.Tags[1]); q.Id = "other"; q.Step = .05m;
        var src = Project.Clone(q); src.Id = "S1";
        var write = new DeviceTemplate(p.Devices[1], [q, src]);
        check(write.Candidates(p.Tags[1])[0].Id == "S1" && write.Map(p.Tags[1], "S1").Step == .1m, "稳定标识优先且不放宽旧步长");
        q.Step = .15m;
        reject(() => write.Map(p.Tags[1], q.Id), "步长网格不兼容时拒绝替换");
    }
}
