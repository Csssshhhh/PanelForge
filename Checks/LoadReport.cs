using System.Globalization;
using Microsoft.Data.Sqlite;
using System.Text.Json;

internal static class LoadReport
{
    record Reading(double Seconds, long Frames, long Observed, int Percentile, double WorkingSet, long Skipped, long Dropped, long Draws, string Error);
    static Reading Parse(string line)
    {
        var v = line.Split(',', 9);
        var inv = CultureInfo.InvariantCulture;
        return new(double.Parse(v[0], inv), long.Parse(v[1]), long.Parse(v[2]), int.Parse(v[3]), double.Parse(v[4], inv),
            long.Parse(v[5]), long.Parse(v[6]), long.Parse(v[7]), v[8]);
    }
    // Read only. A process exit code and this report should be evaluated together.
    public static int Analyze(string folder, int targetSeconds)
    {
        var log = File.ReadLines(Path.Combine(folder, "monitor.csv")).Skip(1).Select(Parse).ToArray();
        if (log.Length < 2 || targetSeconds < 5) throw new InvalidDataException("负载日志未就绪");
        var last = log[^1];
        var issues = new List<string>();
        void Require(bool valid, string reason) { if (!valid) issues.Add(reason); }
        Require(last.Seconds >= targetSeconds, "实际时长不足");
        Require(last.Frames >= targetSeconds * 19.8, "发送帧数不足");
        Require(last.Observed >= targetSeconds * 19, "显示采样数不足");
        Require(last.Percentile <= 250, "P95 超过 250 ms");
        Require(!log.Any(x => x.Error != "" || x.Dropped > 0), "曾报告采集或队列异常");
        Require(log.Zip(log.Skip(1)).All(r => r.Second.Seconds - r.First.Seconds is >= 0 and <= 15), "监测间隔异常，检查休眠或时钟漂移");
        double? Mean(double start, double end)
        {
            var range = log.Where(x => x.Seconds >= start && x.Seconds < end).ToList();
            return range.Count == 0 ? null : range.Average(x => x.WorkingSet);
        }
        var first = Mean(300, 2100);
        var tail = Mean(targetSeconds - 1800, targetSeconds);
        double? growth = targetSeconds >= 3900 && first > 0 ? 100 * (tail / first - 1) : null;
        if (targetSeconds >= 3900) Require(growth <= 15, "工作集增幅超过 15% 或缺少样本");
        SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(folder, "records-v1.db"),
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA quick_check";
        bool healthy = cmd.ExecuteScalar() as string == "ok";
        Require(healthy, "SQLite 完整性检查失败");
        // The first point of each loopback channel contains the monotonic source
        // timestamp (ms). Read in insertion order to catch wall-clock reversals.
        var timing = new HistoryTiming();
        cmd.CommandText = """
          SELECT time,point,value FROM history
          WHERE point IN ('P0','P1','P2','P3') AND quality='有效'
          ORDER BY rowid
          """;
        using (var samples = cmd.ExecuteReader())
            while (samples.Read())
                timing.Add(samples.GetString(0), samples.GetString(1), samples.GetString(2));
        Require(timing.SourceViolations == 0 && timing.Channels == 4, "存在源时间戳缺失、倒退或间隔异常");
        Require(timing.ClockViolations == 0, "系统时间间隔异常，请对照源时间戳和主机校时事件");
        cmd.CommandText = """
          SELECT time,count(*),count(distinct point),sum(case when quality='有效' and value is not null and value<>'' then 1 else 0 end)
          FROM history GROUP BY time ORDER BY time
          """;
        using var cursor = cmd.ExecuteReader();
        long rows = 0, slots = 0, invalid = 0, partial = 0;
        double maxInterval = 0;
        DateTimeOffset? previous = null;
        while (cursor.Read())
        {
            var time = DateTimeOffset.Parse(cursor.GetString(0), CultureInfo.InvariantCulture);
            if (previous != null) maxInterval = Math.Max(maxInterval, (time - previous.Value).TotalMilliseconds);
            previous = time;
            long count = cursor.GetInt64(1);
            if (count != 20 || cursor.GetInt64(2) != 20) partial++;
            if (slots > 0) invalid += count - cursor.GetInt64(3);
            rows += count; slots++;
        }
        Require(partial == 0, "发现不完整批次");
        Require(invalid == 0, "首批后存在无效或缺失读数");
        Require(slots >= targetSeconds - 1 && maxInterval < 1500, "历史记录缺口或保存间隔过大");
        var result = new
        {
            TargetSeconds = targetSeconds,
            last.Seconds,
            last.Frames,
            last.Observed,
            P95ms = last.Percentile,
            last.Skipped,
            last.Dropped,
            last.Draws,
            Rows = rows,
            Batches = slots,
            PartialBatches = partial,
            NonGoodAfterFirst = invalid,
            MaxHistoryIntervalMs = maxInterval,
            StorageQuickCheck = healthy,
            ClockComparison = timing,
            WorkingSetGrowthPct = growth,
            Findings = issues
        };
        Console.WriteLine(JsonSerializer.Serialize(result, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
        return issues.Count == 0 ? 0 : 1;
    }
}
