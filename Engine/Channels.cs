using System.Collections.Concurrent;
using System.IO.Ports;
using System.Net.Sockets;
using System.Buffers.Binary;

namespace PanelForge;

public sealed partial class Session
{
    readonly ConcurrentDictionary<string, Link> links = new();
    sealed class Link(Session owner) : IDisposable
    {
        SerialPort? serial;
        TcpClient? socket;
        Stream stream = null!;
        ushort transaction;
        public async Task Connect(Device d, CancellationToken ct)
        {
            if (d.Tcp)
            {
                socket = new TcpClient { NoDelay = true };
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(3000);
                await socket.ConnectAsync(d.Endpoint, d.Port, timeout.Token); stream = socket.GetStream();
            }
            else
            {
                serial = new SerialPort(d.Endpoint, d.Baud, d.Serial[1] switch { 'O' => Parity.Odd, 'E' => Parity.Even, _ => Parity.None }, d.Serial[0] - '0', d.Serial[2] == '2' ? StopBits.Two : StopBits.One) { ReadTimeout = d.TimeoutMs, WriteTimeout = d.TimeoutMs };
                serial.Open(); stream = serial.BaseStream;
            }
        }
        public async Task<int> Read(byte[] data, CancellationToken ct)
        {
            var n = await stream.ReadAsync(data.AsMemory(), ct);
            return n == 0 ? throw new EndOfStreamException("对端关闭") : n;
        }
        public async Task<byte[]> Exchange(Device d, int fn, int addr, ushort n, CancellationToken ct)
        {
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timer.CancelAfter(d.TimeoutMs);
            using var cancel = timer.Token.Register(Dispose);
            var token = timer.Token;
            var q = Modbus.Request(d.Tcp, ++transaction, (byte)d.Station, (byte)fn, (ushort)addr, n);
            if (!d.Tcp) { await Task.Delay(Math.Max(2, (int)Math.Ceiling(39000d / d.Baud)), token); serial!.DiscardInBuffer(); }
            owner.Packet(d, "TX", q, $"功能 {fn:00} 地址 {addr}");
            await stream.WriteAsync(q, token);
            byte[] head = new byte[d.Tcp ? 6 : 3]; await stream.ReadExactlyAsync(head, token);
            int length = d.Tcp ? BinaryPrimitives.ReadUInt16BigEndian(head.AsSpan(4)) : head[1] >= 128 ? 2 : head[1] == 6 ? 5 : head[2] + 2;
            if (length < 2 || length > 254) throw new InvalidDataException("帧长度非法");
            byte[] bytes = new byte[length]; await stream.ReadExactlyAsync(bytes, token);
            byte[] all = [.. head, .. bytes];
            owner.Packet(d, "RX", all, $"功能 {fn:00} 地址 {addr}");
            return Modbus.Response(d.Tcp, q, all);
        }
        public void Dispose() { socket?.Dispose(); serial?.Dispose(); }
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
            using var link = new Link(this);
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
                        if (next.GetValueOrDefault(t.Id) > Now) continue;
                        var gate = Gate(d); await gate.WaitAsync(token);
                        try
                        {
                            ushort count = (ushort)(tags.Max(x => x.Address + x.Words) - t.Address);
                            byte[] data = await link.Exchange(d, t.Function, t.Address, count, token);
                            foreach (var tag in tags) try { Publish(tag, Wire.Decode(tag, data, (tag.Address - t.Address) * 2)); }
                                catch (Exception) { Publish(tag, null, Quality.无效); }
                            Status[d.Id] = "在线"; failures = 0; misses[d.Id] = 0; next[t.Id] = Now + t.Period;
                        }
                        catch (Exception e) when (!token.IsCancellationRequested)
                        {
                            int m = misses[d.Id] = misses.GetValueOrDefault(d.Id) + 1;
                            next[t.Id] = Now + Math.Max(t.Period, m < 3 ? 100 : Math.Min(30000, 1000 << Math.Min(5, m - 3)));
                            if (m >= 3) Disconnected(d, "离线 " + e.Message);
                            else Status[d.Id] = $"失败 {m}/3 · " + e.Message;
                            if (d.Tcp || e is not InvalidDataException) throw;
                        }
                        finally { gate.Release(); }
                    }
                    await Task.Delay(10, token);
                }
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                int delay = Math.Min(30, 1 << Math.Min(5, failures++));
                foreach (var d in devices) if (devices.Length == 1 || misses.GetValueOrDefault(d.Id) >= 3)
                    Disconnected(d, $"{delay}s 后重连 · {e.Message}");
                link.Dispose();
                await Task.Delay(devices.Length > 1 ? 50 : delay * 1000, token);
            }
            finally { links.TryRemove(first.Channel, out _); }
        }
    }
    async Task StreamFrames(Device d, Link link, CancellationToken token)
    {
        var parser = new Framer(d); byte[] block = new byte[8192];
        var tags = Project.Tags.Where(t => t.Device == d.Id).ToArray();
        while (!token.IsCancellationRequested)
        {
            int n = await link.Read(block, token);
            int lost = parser.Lost;
            foreach (var frame in parser.Push(block.AsSpan(0, n), Now)) ApplyFrame(d, frame);
            if (lost != parser.Lost) Packet(d, "RX", [], "丢弃不同步字节或超时残帧");
        }
    }
}
