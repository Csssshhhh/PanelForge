using System.Buffers.Binary;
using System.Diagnostics;
using System.Text.Json;
using PanelForge;

static class RecoveryChecks
{
    // No socket or serial device. The simulated register survives the client's exit.
    sealed class Instrument(string root, bool interrupt) : ITransport
    {
        readonly string file = Path.Combine(root, "register.txt");
        ReadOnlyMemory<byte> reply;
        public int Writes;
        public int Reads;
        public Task Connect(Device device, CancellationToken token) => Task.CompletedTask;
        public ValueTask Send(ReadOnlyMemory<byte> bytes, CancellationToken token)
        {
            var q = bytes.Span;
            if (q[7] == 6)
            {
                Interlocked.Increment(ref Writes);
                var number = BinaryPrimitives.ReadUInt16BigEndian(q[10..]);
                File.AppendAllText(file, number + "\n");
                if (interrupt) Environment.Exit(73); // after execution, before ACK or cleanup
                reply = bytes.ToArray();
            }
            else
            {
                Interlocked.Increment(ref Reads);
                int n = File.Exists(file) ? int.Parse(File.ReadAllLines(file)[^1]) : 250;
                reply = new byte[] { q[0], q[1], 0, 0, 0, 5, 1, 3, 2, (byte)(n >> 8), (byte)n };
            }
            return ValueTask.CompletedTask;
        }
        public ValueTask<int> Receive(Memory<byte> destination, CancellationToken token)
        {
            int count = Math.Min(reply.Length, destination.Length);
            reply[..count].CopyTo(destination); reply = reply[count..];
            return ValueTask.FromResult(count);
        }
        public void Dispose() { }
    }
    static async Task Wait(Func<bool> ready)
    {
        using var deadline = new CancellationTokenSource(10000);
        while (!ready()) await Task.Delay(15, deadline.Token);
    }
    static Session Open(Project model, string root, Instrument fake, bool maintainer, string account) =>
        new(model, false, Path.Combine(root, account), () => maintainer, Path.Combine(root, "machine")) { CreateTransport = _ => fake };

    public static async Task<int> Interrupt()
    {
        var root = Directory.CreateTempSubdirectory("PF-Recovery-").FullName;
        Console.WriteLine(JsonSerializer.Serialize(root)); Console.Out.Flush();
        var p = Project.Demo();
        p.Simulation = false; p.AuthorizedDevices = ["B"]; p.Sheets = [new()];
        p.Devices.RemoveAt(0); p.Tags.RemoveAt(0); p.Tags[0].Period = 100; p.LogMs = 100;
        using var editor = new Workspace();
        editor.Open(Path.Combine(root, "source"), false);
        editor.Save(p); p.Sheets[0].Name = "草稿中的修改"; editor.Save(p, true);

        using var session = Open(p, root, new Instrument(root, true), true, "first");
        session.Start();
        await Wait(() => session.Get("S1") == 25m &&
            session.History.Query(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow).Any(r => r.Quality == "有效"));
        await session.Write("S1", 26.5m, 25m);
        return 1;
    }

    public static async Task Run(Action<bool, string> check, Action<Action, string> reject)
    {
        var exe = Environment.ProcessPath ?? throw new IOException("无法定位检查程序");
        var info = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(typeof(RecoveryChecks).Assembly.Location);
        info.ArgumentList.Add("--interrupt-test-session");
        using var worker = Process.Start(info)!;
        await worker.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        check(worker.ExitCode == 73, "测试子进程在模拟设备执行后、返回确认前非正常退出");
        var root = JsonSerializer.Deserialize<string>(await worker.StandardOutput.ReadToEndAsync())!;
        var source = Path.Combine(root, "source");
        var path = Path.Combine(source, "project.json");
        var formal = Project.Decode(File.ReadAllText(path));
        var draft = Project.Decode(File.ReadAllText(Path.Combine(source, "draft.json")));
        using var editor = new Workspace(); editor.Open(source, false);
        check(!editor.ReadOnly && formal.Sheets[0].Name == "总览" && draft.Sheets[0].Name == "草稿中的修改" &&
            formal.Id == draft.Id, "进程退出释放工程锁，正式版和最后草稿独立可读");
        var previous = Bundle.Hash(path);
        using (var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            reject(() => editor.Save(draft), "正式工程被独占时不能替换");
        check(Bundle.Hash(path) == previous, "替换失败不改变正式工程");
        var copy = Path.Combine(root, "recovered");
        using (var recovered = new Workspace())
        {
            recovered.Open(copy, false);
            draft.Id = Project.Key(); recovered.Save(draft);
        }
        check(Project.Decode(File.ReadAllText(Path.Combine(copy, "project.json"))).Sheets[0].Name == "草稿中的修改" &&
            Bundle.Hash(path) == previous, "草稿可恢复到独立副本");
        var t = formal.Tags[0]; var device = new Instrument(root, false);
        var audit = Path.Combine(root, "machine", "commands.jsonl");
        check(File.ReadAllLines(audit).Length == 1 && File.ReadAllLines(Path.Combine(root, "register.txt")).Single() == "265",
            "中断前只执行一次 06，审计已落盘");
        using (var op = Open(formal, root, device, false, "other"))
        {
            op.Start(); await Wait(() => op.Get("S1") == 26.5m);
            check(op.Pending(t), "不同账户数据目录仍读取机器级待核对命令");
            reject(() => op.Resolve(t), "模拟普通角色不可解除跨重启命令锁");
        }
        using var restored = Open(formal, root, device, true, "first");
        check(restored.History.Query(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow).Any(r => r.Quality == "有效"),
            "未正常关闭的 SQLite 库重开后可读取已提交数据");
        reject(() => restored.Resolve(t), "重启后取得有效回读前不能核对");
        int baseline = device.Reads;
        restored.Start();
        await Wait(() => restored.Get("S1") == 26.5m && device.Reads >= baseline + 3);
        reject(() => restored.Write("S1", 27m, 26.5m).GetAwaiter().GetResult(), "重启后未核对不能发起新命令");
        check(device.Writes == 0 && restored.Pending(t), "重新读取三次未自动重发写入");
        restored.Resolve(t, 26.5m, restored.Connection(t));
        check(!restored.Pending(t) && File.ReadAllLines(audit).Length == 2, "核对真实回读后归档待定命令并追加审计");
        using (var locked = File.Open(audit, FileMode.Open, FileAccess.Read, FileShare.None))
            reject(() => restored.Write("S1", 27m, 26.5m).GetAwaiter().GetResult(), "审计文件独占时禁止写命令");
        check(device.Writes == 0 && !restored.Pending(t), "审计失败无发送且不制造未决命令");
    }
}
