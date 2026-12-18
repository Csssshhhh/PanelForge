using System.Globalization;

// Only for LoadProbe databases: P0 through P3 are millisecond counters,
// not engineering values. Keep the original wall-clock gate independent.
internal sealed class HistoryTiming
{
    readonly Dictionary<string, (DateTimeOffset Wall, long Stamp)> previous = [];
    public record Difference(string Point, DateTimeOffset Time, double WallIntervalMs, long SourceIntervalMs);
    public int Channels => previous.Count;
    public long SourceViolations { get; private set; }
    public long ClockViolations { get; private set; }
    public long MaxSourceIntervalMs { get; private set; }
    public List<Difference> FirstDifferences { get; } = [];
    public void Add(string utc, string point, string value)
    {
        var time = DateTimeOffset.Parse(utc, CultureInfo.InvariantCulture);
        if (!uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var stamp))
        {
            SourceViolations++;
            return;
        }
        if (previous.TryGetValue(point, out var prior))
        {
            long elapsed = stamp - prior.Stamp;
            double wall = (time - prior.Wall).TotalMilliseconds;
            MaxSourceIntervalMs = Math.Max(MaxSourceIntervalMs, elapsed);
            bool sourceError = elapsed is <= 0 or >= 1500;
            bool wallError = wall is <= 0 or >= 1500;
            if (sourceError) SourceViolations++;
            if (wallError) ClockViolations++;
            if ((sourceError || wallError) && FirstDifferences.Count < 8)
                FirstDifferences.Add(new(point, time, wall, elapsed));
        }
        previous[point] = (time, stamp);
    }
    public static void Test(Action<bool, string> check)
    {
        var timing = new HistoryTiming();
        timing.Add("2026-01-01T00:00:00Z", "P0", "2000");
        timing.Add("2026-01-01T00:00:00Z", "P1", "2005");
        timing.Add("2026-01-01T00:00:02.394Z", "P0", "3000");
        check(timing.ClockViolations == 1 && timing.SourceViolations == 0 &&
            timing.FirstDifferences.Single().SourceIntervalMs == 1000, "系统时间前跳独立报告，不计为模拟源中断");
        timing.Add("2026-01-01T00:00:01Z", "P1", "4005");
        check(timing.ClockViolations == 1 && timing.SourceViolations == 1 && timing.MaxSourceIntervalMs == 2000,
            "系统时钟正常时仍能识别源采样间隔超限");
        timing.Add("2026-01-01T00:00:00.1Z", "P0", "4000");
        check(timing.ClockViolations == 2 && timing.SourceViolations == 1, "按写入顺序发现时钟回拨");
        timing.Add("2026-01-01T00:00:02Z", "P1", "4005");
        timing.Add("2026-01-01T00:00:03Z", "P1", "invalid");
        check(timing.SourceViolations == 3 && timing.Channels == 2, "拒绝重复或不可解析的模拟源时间戳");
    }
}
