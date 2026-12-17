using PanelForge;

static class TrendChecks
{
    public static void Run(Action<bool, string> check)
    {
        var series = new CurveSeries(); var start = DateTimeOffset.UtcNow;
        void Push(int i, decimal? value, Quality q = Quality.有效)
        {
            var time = start.AddMilliseconds(i * 100);
            series.Append(new Sample("T", value, q, time, i), time);
        }
        Push(0, 1); Push(1, 8); Push(2, -5); Push(3, 2); Push(4, null, Quality.过期); Push(5, 4);
        var line = series.Trace(start.UtcTicks, start.AddSeconds(2).UtcTicks, 1).ToArray();
        check(line.Length == 4 && line[0].Value == 8 && line[1].Value == -5 && !line[2].Valid && line[3].Value == 4,
            "同一像素保留时序极值和断点");
        Push(5, 99);
        check(series.Range(start.AddMilliseconds(450).UtcTicks, start.AddSeconds(1).UtcTicks) == (4, 4), "趋势去重且按可见范围计算纵轴");
        for (int i = 6; i <= 42000; i++) Push(i, i);
        check(series.Range(start.UtcTicks, start.AddHours(2).UtcTicks) == (6000, 42000), "一小时窗口清除旧点");
        check(series.Trace(start.UtcTicks, start.AddHours(2).UtcTicks, 640).Count() <= 1282, "密集有效点渲染按像素限制");
        Push(1, 6);
        check(series.Range(start.UtcTicks, start.AddHours(2).UtcTicks) == (6, 6), "时钟回拨不连接旧时间线");
        var p = Project.Demo();
        var chart = p.Sheets[0].Items.Single(w => w.Kind == Kind.趋势);
        chart.AutoScale = false; chart.Min = chart.Max;
        check(p.Errors().Any(e => e.Contains("量程")), "固定纵轴禁止无效范围");
    }
}
