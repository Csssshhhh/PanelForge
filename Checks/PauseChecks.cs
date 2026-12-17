using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PanelForge;

internal static class PauseChecks
{
    public static void Run(string root, Action<bool, string> check)
    {
        const int width = 560, height = 256;
        var model = new Project { Devices = [new()], Tags = [new Tag { Wave = Wave.固定, Base = 25 }] };
        var path = Path.Combine(root, "paused-trend");
        using var live = new Session(model, true, path);
        var chart = new Plot(new Widget { Kind = Kind.趋势, Bind = "T1", AutoScale = false, Min = 0, Max = 50, Seconds = 10 });
        chart.Measure(new Size(width, height));
        chart.Arrange(new Rect(0, 0, width, height));
        byte[] Pixels()
        {
            chart.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(chart);
            byte[] bytes = new byte[width * height * 4];
            bitmap.CopyPixels(bytes, width * 4, 0);
            return bytes;
        }
        static bool IsTrace(byte[] pixels, int seconds)
        {
            int x = 47 + seconds * 50;
            for (int y = 124; y <= 128; y++)
            {
                int b = (y * width + x) * 4;
                if (pixels[b + 3] > 128 && pixels[b + 1] > pixels[b + 2] + 40) return true;
            }
            return false;
        }
        DateTimeOffset start = live.At;
        void Step(int seconds)
        {
            live.Offline["A"] = seconds is >= 4 and <= 6;
            live.Step(seconds == 0 ? 0 : 1000);
            chart.Push([live.Values["T1"]], live.At);
        }
        for (int i = 0; i <= 2; i++) Step(i);
        var before = Pixels();
        chart.Frozen = true;
        for (int i = 3; i <= 9; i++) Step(i);
        check(IsTrace(before, 9) && before.SequenceEqual(Pixels()), "暂停趋势画面保持不动，采集时钟继续推进");
        chart.Frozen = false; Step(10);
        var after = Pixels();
        check(IsTrace(after, 2) && !IsTrace(after, 5) && IsTrace(after, 8), "恢复趋势后断线区间像素无连线，两侧有有效轨迹");
        Entry[] Query() => live.History.Query(start, start.AddSeconds(10), "A", "T1").ToArray();
        if (!SpinWait.SpinUntil(() => Query().Length == 11, 3000)) throw new TimeoutException("历史写入未在限时内完成");
        var rows = Query();
        check(rows.Count(r => r.Quality == "过期" && r.Value == "") == 3 &&
            rows.Count(r => r.Quality == "有效" && r.Value == "25") == 8, "暂停期间每秒记录，三次断线采样为空并标记过期");
        var file = Path.Combine(path, "paused.csv");
        Journal.Export(file, rows, default);
        var csv = File.ReadAllLines(file);
        check(csv.Length == 12 && csv.Count(s => s.Contains("过期")) == 3 &&
            csv.Skip(1).Zip(rows).All(pair => pair.First.Contains(pair.Second.Time)), "趋势同一时间窗导出与 SQLite 时间和质量一致");
    }
}
