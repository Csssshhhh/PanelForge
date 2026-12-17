using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Principal;
using System.Text.Json;
namespace PanelForge;

public sealed partial class Session : IDisposable, IPanelSession
{
    public Project Project { get; }
    public Journal History { get; }
    public bool Preview { get; }
    public string Shared { get; }
    public static string Actor { get { using var id = WindowsIdentity.GetCurrent(); return id.Name; } }
    public static bool Member()
    {
        using var account = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(account).IsInRole(Environment.MachineName + @"\PanelForgeMaintainers");
    }
    readonly Func<bool> authorized;
    public bool Maintainer => Project.Simulation || (!Preview && authorized());
    public bool Writing => !busy.IsEmpty;
    readonly Guid simulationId = Guid.NewGuid();
    public Guid? Connection(Tag t) => Project.Simulation ? simulationId : links.GetValueOrDefault(Project.Devices.Single(x => x.Id == t.Device).Channel)?.Id;
    IReadOnlyDictionary<string, Sample> IPointStore.Values => Values;
    IReadOnlyDictionary<string, string> IPanelSession.Status => Status;
    public static string Site(Project p) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "PanelForge", p.Id);
    public static string Local(Project p) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PanelForge", p.Id, p.Simulation ? "simulation" : "field");
    public ConcurrentDictionary<string, Sample> Values { get; } = new();
    readonly ConcurrentDictionary<string, long> last = new();
    readonly ConcurrentDictionary<string, decimal> setpoints = new();
    public ConcurrentDictionary<string, string> Status { get; } = new();
    public ConcurrentDictionary<string, bool> Offline { get; } = new();
    readonly ConcurrentQueue<Packet> packets = new();
    public Packet[] Packets => packets.ToArray();
    readonly List<Alert> alerts;
    public Alert[] Alerts { get { lock (sync) return alerts.ToArray(); } }
    readonly Dictionary<string, long> rising = [];
    readonly object sync = new();
    readonly CancellationTokenSource stop = new();
    readonly List<Task> jobs = [];
    readonly Stopwatch watch = Stopwatch.StartNew();
    readonly DateTimeOffset epoch = DateTimeOffset.UtcNow;
    long seq, virtualTime, nextLog;
    public volatile bool Paused;
    public volatile int Speed = 1;
    public long Now => Project.Simulation ? Interlocked.Read(ref virtualTime) : watch.ElapsedMilliseconds;
    public DateTimeOffset At => Project.Simulation ? epoch.AddMilliseconds(Now) : DateTimeOffset.UtcNow;
    public volatile string Fault = "";
    public Session(Project p, bool preview = false, string? directory = null)
        : this(p, preview, directory, Member, Site(p)) { }
    internal Session(Project p, bool preview, string? directory, Func<bool> authorize, string site)
    {
        authorized = authorize;
        if (p.Errors() is { Count: > 0 } issues) throw new InvalidDataException(string.Join("\n", issues));
        Project = p; Preview = preview;
        string folder = directory ?? Local(p);
        Shared = p.Simulation ? folder : site;
        History = new Journal(folder, p); alerts = History.Alerts();
        foreach (var t in p.Tags) Values[t.Id] = new(t.Id, null, Quality.未初始化, At, 0);
        foreach (var d in p.Devices) Status[d.Id] = "未连接";
    }
    public void Packet(Device d, string dir, byte[] bytes, string result, byte[]? request = null)
    {
        packets.Enqueue(new(At, d.Id, dir, Convert.ToHexString(bytes), result, request == null ? "" : Convert.ToHexString(request)));
        while (packets.Count > 2000) packets.TryDequeue(out _);
    }
    public void Start()
    {
        if (jobs.Count > 0) return;
        if (!Project.Simulation)
        {
            foreach (var g in Project.Devices.GroupBy(d => d.Channel)) jobs.Add(Task.Run(() => RunChannel(g.ToArray(), stop.Token)));
        }
        jobs.Add(Task.Run(async () =>
        {
            long tick = watch.ElapsedMilliseconds;
            while (!stop.IsCancellationRequested)
            {
                long n = watch.ElapsedMilliseconds;
                try { if (!Project.Simulation || !Paused) Step((int)Math.Min(500, n - tick) * Speed); }
                catch (Exception e) { Fault = e.Message; }
                tick = n; await Task.Delay(20);
            }
        }));
    }
    public void Step(int ms = 200)
    {
        lock (sync)
        {
            if (Project.Simulation)
            {
                virtualTime += ms; TickReplay();
                foreach (var d in Project.Devices)
                {
                    if (Offline.GetValueOrDefault(d.Id)) { Disconnected(d, "模拟断线"); continue; }
                    if (events.Any(x => x.Device == d.Id && x.Data is not ("OFF" or "ON"))) continue;
                    Status[d.Id] = "模拟在线";
                    foreach (var t in Project.Tags.Where(t => t.Device == d.Id))
                    {
                        if (last.TryGetValue(t.Id, out var time) && Now - time < t.Period) continue;
                        decimal v = t.Base;
                        if (t.Wave == Wave.正弦) v += t.Amplitude * (decimal)Math.Sin(Now / 4200.0);
                        if (t.Wave == Wave.阶跃 && Now % 16000 >= 8000) v += t.Amplitude;
                        if (t.Wave == Wave.报文 && !d.Bus) { var b = Wire.Bytes(d.Sample); Wire.Verify(d, b); v = Wire.Decode(t, b, t.Address, d.Separator); Packet(d, "RX", b, t.Id + "=" + v); }
                        Publish(t, setpoints.GetValueOrDefault(t.Id, v));
                    }
                }
            }
            foreach (var t in Project.Tags)
                if (last.TryGetValue(t.Id, out long time) && Now - time >= (t.Expiry > 0 ? t.Expiry : 3L * t.Period) && Values[t.Id].Quality == Quality.有效)
                    Publish(t, null, Quality.过期);
            if (Now >= nextLog)
            {
                History.Log(Project.Tags.Where(t => t.Record).Select(t => Values[t.Id]), At); nextLog += ((Now - nextLog) / Project.LogMs + 1) * Project.LogMs;
            }
        }
    }
    void Store(Alert a)
    {
        int i = alerts.FindIndex(x => x.Key == a.Key);
        if (i < 0) alerts.Insert(0, a); else alerts[i] = a;
        try { History.Save(a); } catch (Exception e) { Fault = e.Message; }
    }
    public void Confirm(string id)
    {
        lock (sync)
        {
            var a = alerts.First(x => x.Key == id);
            if (a.Ack == "") Store(a with { Ack = Actor, Confirmed = At });
        }
    }
    void Disconnected(Device d, string reason)
    {
        lock (sync)
        {
            Status[d.Id] = reason;
            foreach (var t in Project.Tags.Where(t => t.Device == d.Id && Values[t.Id].Quality != Quality.过期)) Publish(t, null, Quality.过期);
            if (!alerts.Any(a => a.Point == "@" + d.Id && a.End == null)) Store(new(Project.Key(), "@" + d.Id, "通信中断 " + d.Id, At));
        }
    }
    public void Publish(Tag t, decimal? value, Quality q = Quality.有效)
    {
        lock (sync)
        {
            var old = Values[t.Id];
            if (q == Quality.有效)
            {
                last[t.Id] = Now;
                var link = alerts.FirstOrDefault(a => a.Point == "@" + t.Device && a.End == null);
                if (link != null) Store(link with { End = At });
            }
            var sample = new Sample(t.Id, value, q, q == Quality.有效 ? At : old.At, ++seq);
            Values[t.Id] = sample;
            if (old.Quality != q) try { History.Event($"{t.Id} {q}"); } catch (Exception e) { Fault = e.Message; }
            if (!t.Alarm) return;
            var active = alerts.FirstOrDefault(a => a.Point == t.Id && a.End == null);
            if (q != Quality.有效 || value <= t.High) rising.Remove(t.Id);
            if (q != Quality.有效) return;
            if (active != null && value <= t.High - t.Hysteresis) Store(active with { End = At });
            if (active == null && value > t.High)
            {
                rising.TryAdd(t.Id, Now);
                if (Now - rising[t.Id] >= t.HoldMs) Store(new(Project.Key(), t.Id, $"{t.Level} · {t.Name} > {t.High} {t.Unit}", At));
            }
        }
    }
    public decimal? Get(string id) => Values.TryGetValue(id, out var v) && v.Quality == Quality.有效 ? v.Value : null;
    readonly ConcurrentDictionary<string, byte> busy = new();
    string PendingFile(Tag t) => Path.Combine(Shared, "pending-" + t.Id + ".json");
    public bool Pending(Tag t) => File.Exists(PendingFile(t));
    void Audit(string info)
    {
        Directory.CreateDirectory(Shared);
        using var file = new FileStream(Path.Combine(Shared, "commands.jsonl"), FileMode.Append, FileAccess.Write, FileShare.Read);
        file.Write(System.Text.Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { time = DateTimeOffset.UtcNow, user = Actor, info }) + "\n"));
        file.Flush(true);
    }
    record PendingCommand(string request, string Actor, string Target);
    string Target(Tag t)
    {
        var d = Project.Devices.Single(x => x.Id == t.Device);
        return JsonSerializer.Serialize(new
        {
            Project.Id,
            Device = d.Id,
            d.Driver,
            d.Contract,
            d.Endpoint,
            d.Port,
            d.Station,
            d.Baud,
            d.Serial,
            Point = t.Id,
            t.Address,
            t.Function,
            t.Type,
            t.Scale,
            t.Offset,
            t.Unit,
            t.Order
        });
    }
    public void Resolve(Tag t, decimal? expected = null, Guid? confirmedConnection = null)
    {
        lock (sync)
        {
            if (!Maintainer || !Pending(t) || Get(t.Id) == null || busy.ContainsKey(t.Id)) throw new InvalidOperationException("请等待维护员读取最新值");
            if ((expected != null && Get(t.Id) != expected) || (confirmedConnection != null && confirmedConnection != Connection(t)))
                throw new InvalidOperationException("实际值或连接已变化，请重新核对");
            if (!Project.Simulation && JsonSerializer.Deserialize<PendingCommand>(File.ReadAllText(PendingFile(t)))?.Target != Target(t))
                throw new InvalidOperationException("待核对命令属于其他设备或旧版本，请在原版和原端点核对");
            Audit($"核对 {t.Id}={Get(t.Id)}");
            File.Move(PendingFile(t), PendingFile(t) + "." + Project.Key() + ".resolved");
        }
    }
    readonly ConcurrentDictionary<string, SemaphoreSlim> gates = new();
    SemaphoreSlim Gate(Device d) => gates.GetOrAdd(d.Channel, _ => new(1, 1));
    public async Task<string> Write(string id, decimal value, decimal expected, string condition = "", Guid? confirmedConnection = null)
    {
        Tag t = Project.Tags.Single(x => x.Id == id);
        var d = Project.Devices.Single(x => x.Id == t.Device);
        ushort raw = t.Encode(value);
        var gate = Gate(d);
        if (!busy.TryAdd(id, 1)) throw new InvalidOperationException("已有待定请求");
        bool taken = false;
        try
        {
            if (!Project.Simulation && !Project.AuthorizedDevices.Contains(d.Id)) throw new InvalidOperationException("运行包未授权此设备写入");
            var before = links.GetValueOrDefault(d.Channel);
            taken = await gate.WaitAsync(d.TimeoutMs, stop.Token);
            if (!taken) throw new TimeoutException("通道忙");
            var key = Project.Key();
            lock (sync)
            {
                if ((confirmedConnection != null && confirmedConnection != Connection(t)) || !Maintainer || Get(id) != expected || Pending(t) || !Rules.Evaluate(condition, Get) || History.Error != "" || Fault != "" ||
                   (!Project.Simulation && (before == null || before != links.GetValueOrDefault(d.Channel)))) throw new InvalidOperationException("权限、会话、旧值或写入条件已变化，或存在待核对命令");
                if (!Project.Simulation && Directory.Exists(Shared) && Directory.EnumerateFiles(Shared, "pending-*.json").Any())
                    throw new InvalidOperationException("工程仍有待核对命令，请在原设备核对后再写入");
                var request = $"{key} {d.Id} {d.Endpoint} {d.Port} {d.Station} {t.Address} {id} {expected} → {value}";
                Audit(request);
                using var pending = new FileStream(PendingFile(t), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                JsonSerializer.Serialize(pending, new PendingCommand(request, Actor, Target(t))); pending.Flush(true);
            }
            try
            {
                decimal actual = value;
                if (Project.Simulation) setpoints[id] = value;
                else
                {
                    await before!.Exchange(d, 6, t.Address, raw, stop.Token);
                    actual = before.Driver(d).Decode(t, await before.Exchange(d, 3, t.Address, 1, stop.Token), t.Address);
                }
                Publish(t, actual);
                var status = (actual == value ? "成功" : "回读冲突") + " · " + actual + " " + t.Unit;
                lock (sync) { Audit(key + " " + status); File.Move(PendingFile(t), PendingFile(t) + "." + key + ".done"); }
                return status;
            }
            catch (Exception e)
            {
                if (!Project.Simulation && d.Tcp) before?.Dispose();
                try { lock (sync) Audit(key + " 结果未知 " + e.Message); } catch (Exception failure) { Fault = failure.Message; }
                Publish(t, null, Quality.过期); return "结果未知，请重新读取并核对。" + e.Message;
            }
        }
        finally { if (taken) gate.Release(); busy.TryRemove(id, out _); }
    }
    public void Dispose()
    {
        stop.Cancel(); foreach (var link in links.Values) link.Dispose();
        try { Task.WhenAll(jobs).GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
        History.Dispose(); stop.Dispose();
    }
}
