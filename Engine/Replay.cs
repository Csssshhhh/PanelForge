namespace PanelForge;

public sealed record Replay(long Offset, string Device, string Data)
{
    public static Replay[] Parse(string text, Project p)
    {
        var result = new List<Replay>();
        foreach (var line in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (line.StartsWith('#')) continue;
            var parts = line.Split(',', 3, StringSplitOptions.TrimEntries);
            if (parts.Length != 3 || !long.TryParse(parts[0], out var ms) || ms < 0 || ms < result.LastOrDefault()?.Offset) throw new InvalidDataException("按时间升序填写 毫秒,设备ID,十六进制报文 或 OFF/ON");
            var d = p.Devices.Single(x => x.Id == parts[1]);
            if (parts[2] is not ("OFF" or "ON"))
            {
                if (d.Bus) throw new InvalidDataException("寄存器设备支持 OFF / ON 事件，原始报文回放请选择自定义帧");
                Wire.Bytes(parts[2]);
            }
            result.Add(new(ms, d.Id, parts[2]));
        }
        return result.Count == 0 ? throw new InvalidDataException("空回放文件") : result.ToArray();
    }
}
public sealed partial class Session
{
    Replay[] events = [];
    readonly Dictionary<string, IStreamDriver> parsers = [];
    long origin;
    int cursor;
    public bool Loop;
    public void Play(Replay[] replay)
    {
        if (!Project.Simulation) throw new InvalidOperationException();
        lock (sync)
        {
            events = replay; parsers.Clear(); cursor = 0; origin = Now; Offline.Clear(); last.Clear();
            foreach (var t in Project.Tags) Publish(t, null, Quality.未初始化);
        }
    }
    void TickReplay()
    {
        if (events.Length == 0) return;
        while (cursor < events.Length && events[cursor].Offset <= Now - origin)
        {
            var entry = events[cursor++]; var d = Project.Devices.First(x => x.Id == entry.Device);
            if (entry.Data is "OFF" or "ON")
            {
                Offline[d.Id] = entry.Data == "OFF"; parsers.Remove(d.Id);
                if (Offline[d.Id]) Disconnected(d, "回放断线"); continue;
            }
            if (Offline.GetValueOrDefault(d.Id)) continue;
            if (!parsers.TryGetValue(d.Id, out var framer)) parsers[d.Id] = framer = (IStreamDriver)Drivers.Open(d);
            foreach (var frame in framer.Push(Wire.Bytes(entry.Data), Now)) ApplyFrame(d, framer, frame);
        }
        if (cursor == events.Length && Loop && Now - origin >= events[^1].Offset + 1000) { cursor = 0; origin = Now; parsers.Clear(); }
    }
    void ApplyFrame(Device d, IStreamDriver driver, byte[] frame)
    {
        var tags = Project.Tags.Where(t => t.Device == d.Id).ToArray();
        try
        {
            driver.Verify(frame);
            var values = tags.Select(t => (t, v: driver.Decode(t, frame))).ToArray();
            foreach (var (t, v) in values) Publish(t, v);
            Status[d.Id] = "在线"; Packet(d, "RX", frame, string.Join(" ", values.Select(x => $"{x.t.Id} [{x.t.Address}]={x.v}")));
        }
        catch (Exception e)
        {
            foreach (var t in tags) Publish(t, null, Quality.无效);
            Status[d.Id] = e.Message; Packet(d, "RX", frame, e.Message);
        }
    }
}
