using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using PanelForge;

static class Checks
{
    static int count;
    static readonly string work = Directory.CreateTempSubdirectory("PF-Test-").FullName;
    static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
        Console.WriteLine($"PASS {++count:00}   {name}");
    }
    static void Reject(Action fn, string name)
    {
        try { fn(); } catch { Check(true, name); return; }
        throw new InvalidOperationException(name + " 未拒绝");
    }
    static async Task Until(Func<bool> test, int ms = 7000)
    {
        var clock = Stopwatch.StartNew();
        while (!test()) { if (clock.ElapsedMilliseconds > ms) throw new TimeoutException(); await Task.Delay(20); }
    }
    [STAThread]
    static int Main(string[] args)
    {
        Ui.App();
        if (args.Length == 3 && args[0] == "--load") return LoadProbe.Run(int.Parse(args[1]), args[2]);
        try
        {
            if (args.Contains("--ui")) { DesignerCheck.Test(Check); return 0; }
            var p = Project.Demo();
            Check(p.Errors().Count == 0, "示例配置有效");
            Check(Project.Decode(p.Encode()).Encode() == p.Encode(), "工程可逆序列化");
            foreach (var k in Enum.GetValues<Kind>())
            {
                var c = new Card(p, new Widget { Kind = k, Bind = "T1" });
                c.Measure(new Size(340, 180)); c.Arrange(new Rect(0, 0, 340, 180));
            }
            Check(true, "11 种控件构造与布局");
            var folder = Path.Combine(work, "workspace");
            using (var ws = new Workspace())
            {
                ws.Open(folder, false); ws.Save(p); ws.Save(p, true); ws.Save(p);
                using var second = new Workspace(); second.Open(folder, false);
                Check(second.ReadOnly && File.Exists(Path.Combine(folder, "project.json.bak")) && File.Exists(Path.Combine(folder, "draft.json")), "独占锁、草稿与备份");
            }
            var example = new Widget { Bind = "A1,A11", Condition = "A1 > 1 && A11 < 3", VisibleIf = "T1 == 2" };
            Check(example.Sources().SequenceEqual(new[] { "A1", "A11", "T1" }), "组件端口收集条件依赖");
            example.Remap(new Dictionary<string, string> { { "A1", "P2" }, { "T1", "B.T1" } });
            Check(example.Bind == "P2,A11" && example.Condition == "P2 > 1 && A11 < 3" && example.VisibleIf == "B.T1 == 2", "重命名同步迁移引用");
            var changed = Project.Clone(p.Tags); changed[1].Address = 12;
            Check(References.Diff(p.Tags, changed).Single().Contains("10 → 12"), "导入前变更明细");
            Check(p.Impact(["S1"]).Count() == 4, "设备替换预览控件和写入影响");
            var csv = Workspace.Csv(p); var imported = Workspace.Import(p, csv);
            Check(imported.Count == 2 && imported[1].Writable, "点表往返");
            Reject(() => Workspace.Import(p, csv + "\r\n" + csv.Split("\r\n")[1]), "重复 ID 整批拒绝");
            p.Tags[1].Writable = false; Check(p.Errors().Any(s => s.Contains("只读")), "禁止写输入绑定只读点"); p.Tags[1].Writable = true;
            Reject(() => p.Tags[1].Encode(50.1m), "越界"); Reject(() => p.Tags[1].Encode(26.55m), "非法步长");
            Check(p.Tags[1].Encode(26.5m) == 265, "写入反向换算");
            Check(!Rules.Evaluate("T1 > 1 || S1 < 4", key => key == "S1" ? null : 3), "无效条件禁用");
            var d = p.Devices[0]; var f = new Framer(d);
            Check(f.Push([0xaa, 1, 0xfd], 0).Count == 0, "残帧等待");
            var frames = f.Push(Wire.Bytes("00 56 AA01FD0056 AA01FD0056"), 1);
            Check(frames.Count == 3 && frames.All(bytes => Wire.Decode(p.Tags[0], bytes, 2) == 25.3m), "粘包、端序、倍率");
            Wire.Verify(d, frames.First()); Reject(() => Wire.Verify(d, Wire.Bytes("AA01FD0057")), "坏校验");
            Check(Wire.Crc("123456789"u8) == 0x4b37, "Modbus CRC16 标准向量");
            var delim = new Device { Header = "", End = "0a", Frame = Framing.Delimiter, Check = Checksum.None };
            Check(new Framer(delim).Push("1,2\n3,4\n"u8, 0).Count == 2, "文本结束符");
            Check(new Framer(new() { Frame = Framing.Length }).Push([170, 2, 3, 4], 0).Count == 1, "长度字段");
            var req = Modbus.Request(false, 0, 1, 3, 0, 1);
            Check(Convert.ToHexString(req) == "010300000001840A", "RTU 请求");
            Check(Modbus.Response(false, req, Wire.Bytes("010302000A3843"))[1] == 10, "RTU 响应");
            Reject(() => Modbus.Response(true, Modbus.Request(true, 1, 1, 3, 0, 1), Wire.Bytes("00020000000501030200FA")), "过期事务拒绝");
            Check(Session.Groups([new() { Address = 0 }, new() { Address = 1 }, new() { Address = 4 }]).Count() == 2, "仅合并连续区间");
            ReplayChecks(); Simulation(p).GetAwaiter().GetResult();
            Tcp().GetAwaiter().GetResult();
            WriteChecks().GetAwaiter().GetResult();
            if (args.Length > 0) Package(args[0]).GetAwaiter().GetResult();
            Console.WriteLine($"完成 {count} 项检查"); return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); Console.Error.WriteLine(work); return 1; }
    }
    static void ReplayChecks()
    {
        var p = Project.Demo();
        using var s = new Session(p, true, Path.Combine(work, "replay"));
        s.Play(Replay.Parse(File.ReadAllText("samples/replay.csv"), p)); s.Step(0); Check(s.Get("T1") == null, "回放残帧");
        s.Step(50); Check(s.Get("T1") == 25.3m, "回放半帧转换");
        s.Step(450); for (int i = 0; i < 6; i++) s.Step(500);
        Check(s.Get("T1") == 31 && s.Alerts.Length == 1, "回放触发高温报警");
        s.Step(500); Check(s.Alerts[0].End != null, "回放恢复");
        s.Step(500); Check(s.Get("T1") == null && s.Get("S1") == 25, "回放独立断线");
        s.Step(1600); Check(s.Values["T1"].Quality == Quality.无效, "回放坏校验");
        s.Step(500); Check(s.Get("T1") == 25.3m, "回放重同步");
    }
    static async Task Simulation(Project p)
    {
        var dir = Path.Combine(work, "sim");
        using (var s = new Session(p, true, dir))
        {
            s.Step(0);
            Check(await s.Write("S1", 26.5m, 25m) == "成功 · 26.5 °C" && s.Get("S1") == 26.5m, "模拟写入回读");
            Reject(() => s.Write("S1", 25, 25).GetAwaiter().GetResult(), "旧值改变时阻止写入");
            var t = p.Tags[0]; t.Wave = Wave.固定; t.Base = 31;
            s.Step(500); s.Step(2000); Check(s.Alerts.Length == 0, "持续不足不触发");
            s.Step(1000); s.Step(1000); Check(s.Alerts.Length == 1, "持续超限不重复");
            s.Confirm(s.Alerts[0].Key); t.Base = 29; s.Step(500); Check(s.Alerts[0].End != null && s.Alerts[0].Ack != "", "先确认再恢复");
            t.Base = 31; s.Step(500); s.Step(3000); t.Base = 29; s.Step(500);
            Check(s.Alerts[0].End != null && s.Alerts[0].Ack == "", "先恢复后确认");
            s.Confirm(s.Alerts[0].Key);
            s.Offline["A"] = true; s.Step(500); Check(s.Get("T1") == null && s.Get("S1") == 26.5m, "断线隔离");
            s.Offline["A"] = false; s.Step(500); Check(s.Get("T1") == 29, "重新连接");
            File.WriteAllText(Path.Combine(dir, "pending-S1.json"), "{}");
        }
        using var reopened = new Session(p, true, dir); reopened.Step();
        Reject(() => reopened.Write("S1", 27, 25).GetAwaiter().GetResult(), "跨重启待核对锁");
        reopened.Resolve(p.Tags[1]); Check(!reopened.Pending(p.Tags[1]), "人工核对解锁");
        var samples = reopened.History.Query(DateTimeOffset.Now.AddHours(-1), DateTimeOffset.Now.AddHours(1)).ToList();
        Check(samples.Count > 5 && reopened.Alerts.Length == 3, "记录及报警持久化");
        Journal.Export(Path.Combine(dir, "results.csv"), samples, default); Check(File.ReadAllLines(Path.Combine(dir, "results.csv")).Length == samples.Count + 1, "历史 CSV");
    }
    static async Task Tcp()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0); server.Start();
        var p = Project.Demo(); p.Simulation = false; p.Devices.RemoveAt(0); p.Tags.RemoveAt(0); p.Sheets = [new()];
        p.Devices[0].Port = ((IPEndPoint)server.LocalEndpoint).Port;
        using var s = new Session(p, true, Path.Combine(work, "tcp")); s.Start();
        using var ct = new CancellationTokenSource(8000);
        using var client = await server.AcceptTcpClientAsync(ct.Token); var stream = client.GetStream();
        byte[] req = new byte[12]; await stream.ReadExactlyAsync(req, ct.Token);
        Check(req[7] == 3 && req[9] == 10, "真实 TCP 套接字读取地址 10");
        await stream.WriteAsync(new byte[] { req[0], req[1], 0, 0, 0, 5, 1, 3, 2, 0, 250 }, ct.Token);
        await Until(() => s.Get("S1") == 25); Check(true, "TCP 回包解析为 25.0");
        Reject(() => s.Write("S1", 26.5m, 25).GetAwaiter().GetResult(), "真机预览只读");
        client.Close(); await Until(() => s.Get("S1") == null); Check(true, "断线后旧值失效");
    }
    static async Task WriteChecks()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0); server.Start();
        var p = Project.Demo(); p.Simulation = false; p.Devices.RemoveAt(0); p.Tags.RemoveAt(0); p.Sheets = [new()];
        var t = p.Tags[0]; t.Period = 150; t.Expiry = 2500;
        var d = p.Devices[0]; d.Port = ((IPEndPoint)server.LocalEndpoint).Port;
        var folder = Path.Combine(work, "field");
        bool authorized = false;
        using var s = new Session(p, false, folder, () => authorized, folder);
        using var timeout = new CancellationTokenSource(15000);
        var ct = timeout.Token;
        int writes = 0, raw = 250;
        async Task Serve()
        {
            while (!ct.IsCancellationRequested)
            {
                using var client = await server.AcceptTcpClientAsync(ct);
                var stream = client.GetStream();
                byte[] q = new byte[12];
                while (!ct.IsCancellationRequested)
                {
                    await stream.ReadExactlyAsync(q, ct);
                    if (q[7] == 6)
                    {
                        Interlocked.Increment(ref writes);
                        raw = q[10] * 256 + q[11]; if (writes == 2) raw++;
                        if (writes == 3) break;
                        await Task.Delay(100, ct);
                        await stream.WriteAsync(q, ct);
                    }
                    else
                    {
                        await stream.WriteAsync(new byte[] { q[0], q[1], 0, 0, 0, 5, 1, 3, 2, (byte)(raw >> 8), (byte)raw }, ct);
                    }
                }
            }
        }
        var stub = Serve();
        s.Start(); await Until(() => s.Get(t.Id) == 25);
        Reject(() => s.Write(t.Id, 26, 25).GetAwaiter().GetResult(), "普通账户未发写包");
        authorized = true;
        object? first = s.Connection(t);
        var pending = s.Write(t.Id, 26.5m, 25);
        Reject(() => s.Write(t.Id, 26.5m, 25).GetAwaiter().GetResult(), "拦截重复点击");
        Check((await pending).StartsWith("成功") && raw == 265 && writes == 1, "06 写入后 03 回读");
        Check((await s.Write(t.Id, 26.6m, 26.5m)).StartsWith("回读冲突") && s.Get(t.Id) == 26.7m, "回读冲突保留实际值");
        Check((await s.Write(t.Id, 27, 26.7m)).StartsWith("结果未知") && s.Pending(t), "设备执行后丢响应");
        await Until(() => s.Get(t.Id) == 27);
        Reject(() => s.Write(t.Id, 28, 27).GetAwaiter().GetResult(), "重连未核对，禁止下一笔写入");
        s.Resolve(t);
        Reject(() => s.Write(t.Id, 28, 27, "", first).GetAwaiter().GetResult(), "拒绝失效会话的确认");
        Check(writes == 3 && !s.Pending(t), "重连无自动重发");
        timeout.Cancel(); try { await stub; } catch (OperationCanceledException) { }
    }
    static async Task Package(string root)
    {
        string zip = Path.Combine(work, "example.zip");
        var model = Project.Demo();
        await Pack.Build(model, Path.Combine(root, "runtime"), zip, default);
        string dir = Path.Combine(work, "unpacked"); ZipFile.ExtractToDirectory(zip, dir);
        int Run()
        {
            using var proc = Process.Start(new ProcessStartInfo(Path.Combine(dir, "Host.exe"), "--check") { UseShellExecute = false, WorkingDirectory = dir })!;
            if (!proc.WaitForExit(30000)) throw new TimeoutException(); return proc.ExitCode;
        }
        Check(Run() == 0 && File.Exists(Path.Combine(dir, "coreclr.dll")) && !File.Exists(Path.Combine(dir, "Studio.dll")), "独立运行包自检，无设计器依赖");
        File.AppendAllText(Path.Combine(dir, "project.json"), " "); Check(Run() != 0, "篡改配置被拒绝");
        Reject(() => Pack.Build(model, Path.Combine(root, "runtime"), zip, default).GetAwaiter().GetResult(), "同名版本拒绝覆盖");
    }
}
