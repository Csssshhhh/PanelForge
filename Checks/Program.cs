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
        if (args is ["--report", var folderName, var duration]) return LoadReport.Analyze(folderName, int.Parse(duration));
        if (args is ["--interrupt-test-session"]) return RecoveryChecks.Interrupt().GetAwaiter().GetResult();
        Ui.App();
        if (args.Length == 3 && args[0] == "--load") return LoadProbe.Run(int.Parse(args[1]), args[2]);
        try
        {
            if (args is ["--host-cycle", var studioFolder]) { HostCycle.Run(studioFolder, work, Check).GetAwaiter().GetResult(); return 0; }
            if (args.Contains("--ui")) { DesignerCheck.Test(work, Check); return 0; }
            RecoveryChecks.Run(Check, Reject).GetAwaiter().GetResult();
            DeploymentChecks.Run(work, Check, Reject);
            TemplateChecks.Run(work, Check, Reject);
            TrendChecks.Run(Check);
            HistoryTiming.Test(Check);
            PauseChecks.Run(work, Check);
            var p = Project.Demo();
            Check(p.Errors().Count == 0, "示例配置有效");
            Check(Project.Decode(p.Encode()).Encode() == p.Encode(), "工程可逆序列化");
            foreach (var k in Enum.GetValues<Kind>())
            {
                var c = Widgets.Get(k).Create(p, new Widget { Kind = k, Bind = "T1" });
                c.Measure(new Size(340, 180)); c.Arrange(new Rect(0, 0, 340, 180));
            }
            Check(true, "12 种控件构造与布局");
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
            void ImportError(string text, string location, string test)
            {
                var original = p.Encode();
                try { Workspace.Import(p, text); }
                catch (InvalidDataException ex)
                {
                    Check(ex.Message.Contains(location) && p.Encode() == original, test + "，保留原工程");
                    return;
                }
                throw new InvalidOperationException(test + " 未拒绝");
            }
            const string headings = "Id,Device,Address,Name\r\n";
            const string first = "T1,A,2,\"临时\r\n名称\"\r\n\r\n";
            var multiline = Workspace.Import(p, headings + first + "S1,B,10,目标");
            Check(multiline.Count == 2 && multiline[0].Name.ReplaceLineEndings("") == "临时名称" && multiline[1].Name == "目标",
                "合法跨行字段与空行保留点位顺序");
            ImportError(headings + first + "T1,A,2,重复", "第 5 行，重复 ID T1", "多行字段及空行后定位重复 ID");
            ImportError(headings + first + "S1,B,10", "第 5 行，列数", "末行缺列定位到记录起始行");
            ImportError(headings + first + "S1,B,abc,目标", "第 5 行，Address", "类型转换错误定位到行与列");
            ImportError(headings + first + "S1,B,10,\"未结束", "第 5 行", "未闭合引号定位到记录起始行");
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
            var detail = new Packet(DateTimeOffset.Now, "A", "RX", "AA01FD0056", "").Describe(p);
            Check(detail.Contains("字节 2–3") && detail.Contains("T1") && detail.Contains("253"), "报文诊断显示数据范围和原值");
            Reject(() => Workspace.Import(p, csv.Replace("\"Int16\"", "\"999\"")), "CSV 未定义枚举拒绝导入");
            Reject(() => Project.Decode("{\"Devices\":[null]}"), "工程结构错误明确拒绝");
            var req = Modbus.Request(false, 0, 1, 3, 0, 1);
            Check(Convert.ToHexString(req) == "010300000001840A", "RTU 请求");
            Check(Modbus.Response(false, req, Wire.Bytes("010302000A3843"))[1] == 10, "RTU 响应");
            Reject(() => Modbus.Response(true, Modbus.Request(true, 1, 1, 3, 0, 1), Wire.Bytes("00020000000501030200FA")), "过期事务拒绝");
            Check(Session.Groups([new() { Address = 0 }, new() { Address = 1 }, new() { Address = 4 }]).Count() == 2, "仅合并连续区间");
            ReplayChecks(); Simulation(p).GetAwaiter().GetResult();
            Contracts();
            LossChecks().GetAwaiter().GetResult();
            SharedPort().GetAwaiter().GetResult();
            MixedChannels().GetAwaiter().GetResult();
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
            s.Publish(t, null, Quality.无效);
            Check(s.Alerts[0].State(s).Contains("数据中断") && s.Alerts[0].End == null, "报警在数据中断时不误恢复");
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
        var path = Path.Combine(dir, "events.csv");
        Journal.ExportAlerts(path, reopened.Alerts, false);
        string contents = File.ReadAllText(path);
        Check(contents.Contains(reopened.Alerts[1].Key) && !contents.Contains(Session.Actor), "报警导出含事件号且默认隐藏账户");
        Journal.ExportAlerts(path, reopened.Alerts, true);
        Check(File.ReadAllText(path).Contains(Session.Actor), "明确选择后导出确认人");
        var prior = Bundle.Hash(path);
        Reject(() => Journal.Export(path, samples, new CancellationToken(true)), "取消记录导出");
        Check(prior == Bundle.Hash(path), "取消导出保留已有文件");
        Journal.Export(Path.Combine(dir, "results.csv"), samples, default); Check(File.ReadAllLines(Path.Combine(dir, "results.csv")).Length == samples.Count + 1, "历史 CSV");
    }
    static async Task LossChecks()
    {
        var p = Project.Demo(); var start = DateTimeOffset.UtcNow;
        var sample = new Sample("T1", 25, Quality.有效, start, 1);
        var dir = Path.Combine(work, "low-space");
        using (var db = new Journal(dir, p, () => 100, 8))
        {
            db.Log([sample], start); db.Log([sample], start.AddSeconds(1));
            await Until(() => db.CurrentGap?.Count == 2);
            Check(db.Error.Contains("1 GB") && db.Missing == 2, "低磁盘空间告警与计数");
        }
        using (var fresh = new Journal(dir, p))
        {
            Check(fresh.CurrentGap?.Count == 2, "重启后保留待归档缺口");
            fresh.Log([sample], start.AddSeconds(2));
            await Until(() => fresh.CurrentGap == null);
            var gap = fresh.Gaps().Single();
            Check(gap.Count == 2 && gap.Start != gap.Last && fresh.Query(start.AddSeconds(-1), start.AddMinutes(1)).Count() == 1, "恢复后保留缺口起止，未补造记录");
        }
        using var block = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        using var small = new Journal(Path.Combine(work, "bounded"), p, () => { started.Set(); block.Wait(3000); return long.MaxValue; }, 1);
        small.Log([sample], start); started.Wait(3000);
        small.Log([sample], start.AddSeconds(1)); small.Log([sample], start.AddSeconds(2));
        try { Check(small.Missing == 1 && small.Error.Contains("队列已满"), "历史队列溢出可观测"); } finally { block.Set(); }
        await Until(() => small.CurrentGap == null);
        Check(small.Gaps().Single().Count == 1, "队列恢复归档缺口");
    }
    static void Contracts()
    {
        var p = Project.Demo();
        p.Devices[1].Contract = 900;
        Check(p.Errors().Any(m => m.Contains("契约")), "不兼容驱动禁止发布");
        Reject(() => Drivers.Open(p.Devices[1]), "驱动版本检查");
        p.Devices[1].Contract = 1;
        var r = (IPollDriver)Drivers.Open(p.Devices[1]);
        Reject(() => r.Request(1, 5, 10, 1), "未声明功能码拒绝执行");
        Check(r.Info.Write && r.Info.Poll && r.Info.Tcp, "驱动能力注册");
        var a = (IStreamDriver)Drivers.Open(p.Devices[0]);
        var b = (IStreamDriver)Drivers.Open(p.Devices[0]);
        a.Push([0xaa, 1], 0); b.Push([0xfd, 0, 0x56], 1);
        Check(a.Remaining == 2 && b.Remaining == 0 && a.Push([0xfd, 0, 0x56], 2).Count == 1, "会话不共享残帧");
        var card = p.Sheets[0].Items[1]; card.Kind = Kind.仪表盘; card.Min = 100; card.Max = 80;
        Check(p.Errors().Any(e => e.Contains("量程")), "仪表盘量程校验");
        card.Min = 0; card.Contract = 100;
        Check(p.Errors().Any(e => e.Contains("控件契约")), "未知控件版本禁止发布");
        var previous = p.Encode().Replace("\"Contract\": 100,", "").Replace("\"Contract\": 1,", "");
        Check(Project.Decode(previous).Errors().Count == 0, "缺省契约向后兼容");
    }
    static async Task SharedPort()
    {
        var p = new Project { Simulation = false };
        for (int unit = 1; unit <= 2; unit++)
        {
            var d = new Device { Driver = Driver.ModbusRTU, Id = "station" + unit, Station = unit, TimeoutMs = 65 };
            p.Devices.Add(d);
            p.Tags.Add(new Tag { Id = "t" + unit, Device = d.Id, Period = 45, Order = Order.ABCD, Expiry = 800 });
        }
        var transport = new SharedBus();
        using var session = new Session(p, true, Path.Combine(work, "rtu")) { CreateTransport = _ => transport };
        session.Start();
        await Until(() => session.Status["station1"].StartsWith("离线") && session.Get("t2") == 2);
        int previous = transport.Healthy;
        await Until(() => transport.Healthy >= previous + 3);
        Check(transport.Opens == 1 && transport.Timeouts == 3 && session.Get("t1") == null, "同口双站超时隔离与降频");
        transport.Recovered = true;
        await Until(() => session.Get("t1") == 1);
        Check(transport.Opens == 1 && session.Get("t2") == 2 && session.Alerts.Any(a => a.Point == "@station1" && a.End != null), "RTU 分片读取后重入及报警恢复");
    }
    static async Task MixedChannels()
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        var p = new Project { Simulation = false };
        for (int i = 1; i <= 2; ++i)
        {
            p.Devices.Add(new Device { Id = "R" + i, Driver = Driver.ModbusRTU, Station = i, TimeoutMs = 100 });
            p.Tags.Add(new Tag { Id = "R" + i, Device = "R" + i, Period = 60, Expiry = 1500, Order = Order.ABCD });
        }
        p.Devices.Add(new Device { Id = "C", Driver = Driver.TcpFrame, Endpoint = "127.0.0.1", Port = ((IPEndPoint)server.LocalEndpoint).Port });
        p.Tags.Add(new Tag { Device = "C", Id = "Temp", Expiry = 5000 });
        var bus = new SharedBus();
        using var session = new Session(p, true, Path.Combine(work, "mixed")) { CreateTransport = d => d.Tcp ? new TcpTransport() : bus };
        using var limit = new CancellationTokenSource(12000);
        session.Start();
        Guid? initial;
        using (var client = await server.AcceptTcpClientAsync(limit.Token))
        {
            var stream = client.GetStream();
            await stream.WriteAsync(Wire.Bytes("AA01FD0056"), limit.Token);
            await Until(() => session.Get("Temp") == 25.3m && session.Status["R1"].StartsWith("离线"));
            initial = session.Connection(p.Tags[2]);
            Check(initial != null && session.Get("R2") == 2, "共享串口一站超时，另一站与独立 TCP 同时有效");
            await stream.WriteAsync(Wire.Bytes("AA01"), limit.Token);
        }
        await Until(() => session.Values["Temp"].Quality == Quality.过期);
        int count = bus.Healthy;
        using var retry = await server.AcceptTcpClientAsync(limit.Token);
        await Until(() => bus.Healthy >= count + 3);
        Check(session.Get("R2") == 2 && bus.Opens == 1 && session.Get("Temp") == null,
            "TCP 重连等待期间健康站持续采集且串口未重开");
        await retry.GetStream().WriteAsync(Wire.Bytes("FD0056AA0136019C"), limit.Token);
        await Until(() => session.Get("Temp") == 31);
        Check(session.Connection(p.Tags[2]) != initial && session.Packets.Count(x => x.Device == "C" && x.Data == "AA01FD0056") == 1,
            "新会话丢弃上一连接残帧，恢复后只接受完整新帧");
        bus.Recovered = true;
        await Until(() => session.Get("R1") == 1);
        Check(session.Get("Temp") == 31 && session.Get("R2") == 2 && bus.Opens == 1, "三个数据源恢复后互不串值");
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
        Check(s.Packets.Any(x => x.Direction == "RX" && x.Describe(p).Contains(t.Id + "   字节 9–10")), "Modbus 诊断关联请求与响应");
        authorized = true;
        Reject(() => s.Write(t.Id, 26, 25).GetAwaiter().GetResult(), "现场包默认只读，维护员也不发写包");
        p.AuthorizedDevices.Add(d.Id); authorized = false;
        Reject(() => s.Write(t.Id, 26, 25).GetAwaiter().GetResult(), "普通账户未发写包");
        authorized = true;
        Guid? first = s.Connection(t);
        var pending = s.Write(t.Id, 26.5m, 25);
        Reject(() => s.Write(t.Id, 26.5m, 25).GetAwaiter().GetResult(), "拦截重复点击");
        Check((await pending).StartsWith("成功") && raw == 265 && writes == 1, "06 写入后 03 回读");
        Check((await s.Write(t.Id, 26.6m, 26.5m)).StartsWith("回读冲突") && s.Get(t.Id) == 26.7m, "回读冲突保留实际值");
        Check((await s.Write(t.Id, 27, 26.7m)).StartsWith("结果未知") && s.Pending(t), "设备执行后丢响应");
        await Until(() => s.Get(t.Id) == 27);
        Reject(() => s.Write(t.Id, 28, 27).GetAwaiter().GetResult(), "重连未核对，禁止下一笔写入");
        Reject(() => s.Resolve(t, 26.9m, s.Connection(t)), "核对期间值变化不解锁");
        var changedTag = Project.Clone(t); changedTag.Address++;
        Reject(() => s.Resolve(changedTag), "换寄存器后不可解除原命令锁");
        s.Resolve(t);
        Reject(() => s.Write(t.Id, 28, 27, "", first).GetAwaiter().GetResult(), "拒绝失效会话的确认");
        Check(writes == 3 && !s.Pending(t), "重连无自动重发");
        timeout.Cancel(); try { await stub; } catch (OperationCanceledException) { }
    }
    sealed class CancelOnSave(CancellationTokenSource cancel) : IProgress<string>
    {
        public void Report(string phase) { if (phase == "保存运行包") cancel.Cancel(); }
    }
    static async Task Package(string root)
    {
        string zip = Path.Combine(work, "example.zip");
        var model = Project.Demo();
        using var cancel = new CancellationTokenSource();
        string logs = Path.Combine(work, "build-logs");
        try { await Pack.Build(model, Path.Combine(root, "runtime"), zip, cancel.Token, new CancelOnSave(cancel), logs); }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        Check(cancel.IsCancellationRequested && !File.Exists(zip) && !Directory.EnumerateFiles(work, "*.tmp").Any(), "压缩完成后取消，未留下交付包或临时文件");
        await Pack.Build(model, Path.Combine(root, "runtime"), zip, default);
        string dir = Path.Combine(work, "unpacked"); ZipFile.ExtractToDirectory(zip, dir);
        int Run()
        {
            using var proc = Process.Start(new ProcessStartInfo(Path.Combine(dir, "Host.exe"), "--check") { UseShellExecute = false, WorkingDirectory = dir })!;
            if (!proc.WaitForExit(30000)) throw new TimeoutException(); return proc.ExitCode;
        }
        Check(Run() == 0 && File.Exists(Path.Combine(dir, "coreclr.dll")) && !File.Exists(Path.Combine(dir, "Studio.dll")), "独立运行包自检，无设计器依赖");
        using var workspace = new Workspace();
        Reject(() => workspace.Open(dir, false), "发布目录拒绝设计器锁文件");
        Check(Run() == 0 && !File.Exists(Path.Combine(dir, ".studio.lock")), "误选运行包仍可自检启动");
        File.AppendAllText(Path.Combine(dir, "project.json"), " "); Check(Run() != 0, "篡改配置被拒绝");
        var digest = Bundle.Hash(zip);
        Reject(() => Pack.Build(model, Path.Combine(root, "runtime"), zip, default, logDirectory: logs).GetAwaiter().GetResult(), "同名版本拒绝覆盖");
        Check(Bundle.Hash(zip) == digest && File.ReadAllText(Directory.EnumerateFiles(logs, "*.log").Single()).Contains("校验工程"), "失败保留上次成功包并记录出错阶段");
    }
}
