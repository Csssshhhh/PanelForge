using System.Collections.Concurrent;
namespace PanelForge;

public sealed partial class Session
{
    readonly ConcurrentDictionary<string, Link> links = new();
    internal Func<Device, ITransport> CreateTransport { get; init; } = d => d.Tcp ? new TcpTransport() : new PortTransport();
    long skipped;
    public long SkippedPolls => Interlocked.Read(ref skipped);
    sealed class Link(Session owner, ITransport transport, Device[] devices) : IDisposable
    {
        readonly Dictionary<string, IProtocolDriver> drivers = devices.ToDictionary(x => x.Id, Drivers.Open);
        ushort transaction;
        public Guid Id { get; } = Guid.NewGuid();
        public IProtocolDriver Driver(Device device) => drivers[device.Id];
        public Task Connect(Device d, CancellationToken ct) => transport.Connect(d, ct);
        public async ValueTask<int> Read(Memory<byte> bytes, CancellationToken ct)
        {
            int n = await transport.Receive(bytes, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return n > 0 ? n : throw new EndOfStreamException("对端关闭");
        }
        async Task Fill(Memory<byte> bytes, CancellationToken ct)
        {
            while (bytes.Length > 0) bytes = bytes[(await Read(bytes, ct).ConfigureAwait(false))..];
        }
        public async Task<byte[]> Exchange(Device d, int fn, int addr, ushort value, CancellationToken ct)
        {
            var driver = (IPollDriver)Driver(d);
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timer.CancelAfter(d.TimeoutMs);
            var request = driver.Request(++transaction, fn, addr, value);
            owner.Packet(d, "TX", request, $"功能 {fn:00} 地址 {addr}");
            await transport.Send(request, timer.Token).ConfigureAwait(false);
            byte[] header = new byte[driver.HeaderSize];
            await Fill(header, timer.Token).ConfigureAwait(false);
            int remaining = driver.PayloadSize(header);
            byte[] response = new byte[header.Length + remaining];
            header.CopyTo(response, 0);
            await Fill(response.AsMemory(header.Length), timer.Token).ConfigureAwait(false);
            try
            {
                var payload = driver.Response(request, response);
                owner.Packet(d, "RX", response, $"功能 {fn:00} 地址 {addr}", request);
                return payload;
            }
            catch (InvalidDataException e)
            {
                owner.Packet(d, "RX", response, e.Message, request);
                throw;
            }
        }
        public void Dispose() => transport.Dispose();
    }
    public static IEnumerable<Tag[]> Groups(IEnumerable<Tag> tags)
    {
        foreach (var group in tags.GroupBy(t => (t.Function, t.Period)))
        {
            List<Tag> chunk = []; int end = -1;
            foreach (var t in group.OrderBy(t => t.Address))
            {
                if (chunk.Count > 0 && (end < t.Address || t.Address + t.Words - chunk[0].Address > 125))
                {
                    yield return chunk.ToArray(); chunk.Clear(); end = -1;
                }
                chunk.Add(t); end = Math.Max(end, t.Address + t.Words);
            }
            if (chunk.Count > 0) yield return chunk.ToArray();
        }
    }
    async Task RunChannel(Device[] devices, CancellationToken token)
    {
        var first = devices[0]; int failures = 0;
        var next = new Dictionary<string, long>();
        var misses = new Dictionary<string, int>();
        while (!token.IsCancellationRequested)
        {
            using var link = new Link(this, CreateTransport(first), devices);
            try
            {
                await link.Connect(first, token);
                links[first.Channel] = link;
                foreach (var d in devices) Status[d.Id] = "等待有效数据";
                if (!first.Bus) { await StreamFrames(first, link, token); continue; }
                var schedule = devices.SelectMany(d => Groups(Project.Tags.Where(t => t.Device == d.Id)).Select(tags => (d, tags))).ToList();
                while (!token.IsCancellationRequested)
                {
                    foreach (var (d, tags) in schedule)
                    {
                        var t = tags[0];
                        long due = next.GetValueOrDefault(t.Id, Now);
                        if (due > Now) continue;
                        var gate = Gate(d); await gate.WaitAsync(token);
                        try
                        {
                            ushort count = (ushort)(tags.Max(x => x.Address + x.Words) - t.Address);
                            byte[] data = await link.Exchange(d, t.Function, t.Address, count, token);
                            foreach (var tag in tags) try { Publish(tag, link.Driver(d).Decode(tag, data, t.Address)); }
                                catch (Exception) { Publish(tag, null, Quality.无效); }
                            Status[d.Id] = "在线"; failures = 0; misses[d.Id] = 0; long late = Math.Max(0, Now - due) / t.Period;
                            Interlocked.Add(ref skipped, late);
                            next[t.Id] = due + (late + 1) * t.Period;
                        }
                        catch (Exception e) when (!token.IsCancellationRequested)
                        {
                            int m = misses[d.Id] = misses.GetValueOrDefault(d.Id) + 1;
                            next[t.Id] = Now + Math.Max(t.Period, m < 3 ? 100 : Math.Min(30000, 1000 << Math.Min(5, m - 3)));
                            if (m >= 3) Disconnected(d, "离线 " + e.Message);
                            else Status[d.Id] = $"失败 {m}/3 · " + e.Message;
                            if (d.Tcp || e is not (InvalidDataException or TimeoutException or OperationCanceledException)) throw;
                        }
                        finally { gate.Release(); }
                    }
                    await Task.Delay(10, token);
                }
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                int delay = Math.Min(30, 1 << Math.Min(5, failures++));
                links.TryRemove(first.Channel, out _);
                foreach (var d in devices)
                    Disconnected(d, $"{delay}s 后重连 · {e.Message}");
                link.Dispose();
                await Task.Delay(delay * 1000, token);
            }
            catch (Exception) when (token.IsCancellationRequested) { return; }
            finally { links.TryRemove(first.Channel, out _); }
        }
    }
    async Task StreamFrames(Device d, Link link, CancellationToken token)
    {
        var parser = (IStreamDriver)link.Driver(d); byte[] block = new byte[8192];

        while (!token.IsCancellationRequested)
        {
            int n = await link.Read(block, token);
            int lost = parser.Lost;
            foreach (var frame in parser.Push(block.AsSpan(0, n), Now)) ApplyFrame(d, parser, frame);
            if (lost != parser.Lost) Packet(d, "RX", [], "丢弃不同步字节或超时残帧");
        }
    }
}
