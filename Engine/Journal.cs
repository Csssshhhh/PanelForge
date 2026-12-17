using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Threading.Channels;
using System.Text;

namespace PanelForge;

public record Entry(string Time, string Device, string Point, string Value, string Unit, string Quality, string Version);

public sealed class Journal : IDisposable
{
    static Journal() { SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3()); }
    internal static void Backup(string database, string destination)
    {
        if (File.Exists(destination)) throw new IOException("备份目标已存在");
        static SqliteConnection Connect(string name, SqliteOpenMode mode)
        {
            var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = name, Pooling = false, Mode = mode }.ToString());
            db.Open();
            return db;
        }
        using var source = Connect(database, SqliteOpenMode.ReadOnly);
        CheckVersion(source);
        using var target = Connect(destination, SqliteOpenMode.ReadWriteCreate);
        source.BackupDatabase(target);
        using var check = target.CreateCommand();
        check.CommandText = "PRAGMA quick_check";
        if (check.ExecuteScalar() as string != "ok") throw new InvalidDataException("备份历史库完整性检查失败");
    }
    static void CheckVersion(SqliteConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "PRAGMA user_version";
        if (Convert.ToInt64(cmd.ExecuteScalar()) is not (0 or 1))
            throw new InvalidDataException("历史库版本不兼容，请使用原运行包。保留当前库，不执行原地迁移");
    }
    readonly string connection;
    readonly Project project;
    readonly Channel<Entry[]> queue;
    readonly Func<long> freeBytes;
    readonly Dictionary<string, Tag> tags;
    readonly object lossGuard = new();
    Gap? gap;
    string GapFile => Path.Combine(Folder, "unrecorded-v1.json");
    public record Gap(string Id, string Start, string Last, long Count, string Reason);
    public Gap? CurrentGap { get { lock (lossGuard) return gap; } }
    public IEnumerable<Gap> Gaps()
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id,start,last,count,reason FROM gaps ORDER BY start DESC LIMIT 1000";
        using var r = cmd.ExecuteReader();
        while (r.Read()) yield return new Gap(r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt64(3), r.GetString(4));
    }
    readonly Task writer, changesWriter;
    readonly Channel<(DateTimeOffset Time, string Message)> changes = Channel.CreateBounded<(DateTimeOffset, string)>(8192);
    volatile string changesError = "", samplesError = "";
    public string Folder { get; }
    public string Error { get => samplesError + changesError; private set => samplesError = value; }
    public long Missing;
    SqliteConnection Open()
    {
        var db = new SqliteConnection(connection); db.Open(); return db;
    }
    static void Run(SqliteConnection db, string sql, params object?[] values)
    {
        using var cmd = db.CreateCommand(); cmd.CommandText = sql;
        for (int i = 0; i < values.Length; i++) cmd.Parameters.AddWithValue("@p" + i, values[i] ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }
    public Journal(string folder, Project p) : this(folder, p, () => new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace, 512) { }
    internal Journal(string folder, Project p, Func<long> available, int capacity)
    {
        tags = p.Tags.ToDictionary(x => x.Id);
        freeBytes = available;
        queue = Channel.CreateBounded<Entry[]>(capacity);
        Folder = folder; project = p; Directory.CreateDirectory(folder);
        connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "records-v1.db"), Pooling = false }.ToString();
        using var db = Open();
        CheckVersion(db);
        Run(db, """
            PRAGMA journal_mode=WAL;
            PRAGMA user_version=1;
            CREATE TABLE IF NOT EXISTS history(time TEXT,device TEXT,point TEXT,value TEXT,unit TEXT,quality TEXT,version TEXT);
            CREATE INDEX IF NOT EXISTS bytime ON history(time,point);
            CREATE TABLE IF NOT EXISTS alerts(id TEXT PRIMARY KEY,body TEXT);
            CREATE TABLE IF NOT EXISTS changes(time TEXT,body TEXT);
            CREATE TABLE IF NOT EXISTS gaps(id TEXT PRIMARY KEY,start TEXT,last TEXT,count INTEGER,reason TEXT);
            """);
        if (File.Exists(GapFile))
        {
            gap = System.Text.Json.JsonSerializer.Deserialize<Gap>(File.ReadAllText(GapFile));
            if (gap != null) { Missing = gap.Count; Error = gap.Start + " " + gap.Reason; }
        }
        Prune(db); writer = Task.Run(Drain); changesWriter = Task.Run(DrainChanges);
    }
    void Prune(SqliteConnection db) => Run(db, "DELETE FROM history WHERE time < @p0", DateTime.UtcNow.AddDays(-project.Days).ToString("O"));
    public void Event(string message)
    {
        if (!changes.Writer.TryWrite((DateTimeOffset.UtcNow, message)))
            throw new IOException("状态变化队列已满，记录不完整");
    }
    async Task DrainChanges()
    {
        using var db = Open();
        while (await changes.Reader.WaitToReadAsync())
        {
            var batch = new List<(DateTimeOffset Time, string Message)>();
            while (batch.Count < 500 && changes.Reader.TryRead(out var next)) batch.Add(next);
            try
            {
                using var tx = db.BeginTransaction();
                foreach (var item in batch) Run(db, "INSERT INTO changes VALUES(@p0,@p1)", item.Time.ToString("O"), item.Message);
                tx.Commit();
            }
            catch (Exception e)
            {
                changesError = "状态变化记录不完整 · " + e.Message;
            }
        }
    }
    public List<Alert> Alerts()
    {
        using var db = Open(); using var cmd = db.CreateCommand(); cmd.CommandText = "SELECT body FROM alerts ORDER BY rowid DESC";
        using var reader = cmd.ExecuteReader(); List<Alert> list = [];
        while (reader.Read()) list.Add(System.Text.Json.JsonSerializer.Deserialize<Alert>(reader.GetString(0))!);
        return list;
    }
    public void Save(Alert a)
    {
        using var db = Open(); Run(db, "INSERT OR REPLACE INTO alerts VALUES(@p0,@p1)", a.Key, System.Text.Json.JsonSerializer.Serialize(a));
    }
    public void Log(IEnumerable<Sample> samples, DateTimeOffset now)
    {
        var batch = samples.Select(s =>
        {
            var tag = tags[s.Id];
            return new Entry(now.UtcDateTime.ToString("O"), tag.Device, s.Id, s.Value?.ToString(CultureInfo.InvariantCulture) ?? "", tag.Unit, s.Quality.ToString(), project.Version);
        }).ToArray();
        if (!queue.Writer.TryWrite(batch)) Lost(batch, "记录队列已满");
    }
    void Lost(Entry[] batch, string message)
    {
        if (batch.Length == 0) return;
        lock (lossGuard)
        {
            var time = batch[0].Time;
            gap = gap == null ? new Gap(Project.Key(), time, time, batch.Length, message) :
                gap with
                {
                    Start = string.CompareOrdinal(time, gap.Start) < 0 ? time : gap.Start,
                    Last = string.CompareOrdinal(time, gap.Last) > 0 ? time : gap.Last,
                    Count = gap.Count + batch.Length
                };
            Interlocked.Add(ref Missing, batch.Length);
            Error = gap.Start + " " + message;
            // Best effort sidecar for a clean restart before storage recovers.
            try
            {
                File.WriteAllText(GapFile + ".new", System.Text.Json.JsonSerializer.Serialize(gap));
                File.Move(GapFile + ".new", GapFile, true);
            }
            catch (Exception e) { Error += " · 无法保存缺口 " + e.Message; }
        }
    }
    async Task Drain()
    {
        var prune = DateTime.UtcNow.AddHours(1);
        using var db = Open();
        await foreach (var batch in queue.Reader.ReadAllAsync())
        {
            try
            {
                if (freeBytes() < 1_073_741_824) throw new IOException("可用空间不足 1 GB");
                if (DateTime.UtcNow > prune) { Prune(db); prune = DateTime.UtcNow.AddHours(1); }
                using var tx = db.BeginTransaction();
                foreach (var r in batch) Run(db, "INSERT INTO history VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6)", r.Time, r.Device, r.Point, r.Value, r.Unit, r.Quality, r.Version);
                var pending = CurrentGap;
                if (pending != null) Run(db, "INSERT OR REPLACE INTO gaps VALUES(@p0,@p1,@p2,@p3,@p4)", pending.Id, pending.Start, pending.Last, pending.Count, pending.Reason);
                tx.Commit();
                if (pending != null) lock (lossGuard)
                {
                    if (gap == pending)
                    {
                        gap = null;
                        try { File.WriteAllText(GapFile, "null"); Error = ""; }
                        catch (Exception e) { Error = "缺口已归档，标志更新失败 " + e.Message; }
                    }
                }
            }
            catch (Exception e) { Lost(batch, e.Message); }
        }
    }
    public IEnumerable<Entry> Query(DateTimeOffset begin, DateTimeOffset end, string device = "", string id = "")
    {
        using var db = Open(); using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT * FROM history WHERE time BETWEEN $a AND $b AND ($d='' OR device=$d) AND ($i='' OR point=$i) ORDER BY time DESC";
        cmd.Parameters.AddWithValue("$a", begin.UtcDateTime.ToString("O")); cmd.Parameters.AddWithValue("$b", end.UtcDateTime.ToString("O"));
        cmd.Parameters.AddWithValue("$d", device); cmd.Parameters.AddWithValue("$i", id);
        using var r = cmd.ExecuteReader();
        while (r.Read()) yield return new(DateTimeOffset.Parse(r.GetString(0)).ToLocalTime().ToString("O"), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6));
    }
    public static void Export(string path, IEnumerable<Entry> entries, CancellationToken ct) =>
        ExportRows(path, "时间,设备,点,值,单位,质量,版本", entries.Select(r => new[] { r.Time, r.Device, r.Point, r.Value, r.Unit, r.Quality, r.Version }), ct);

    public static void ExportAlerts(string path, IEnumerable<Alert> alerts, bool includeUser, CancellationToken ct = default) =>
        ExportRows(path, "事件编号,点位,报警,开始,恢复,确认,确认人", alerts.Select(a => new[] {
            a.Key, a.Point, a.Text, a.Start.ToLocalTime().ToString("O"), a.End?.ToLocalTime().ToString("O") ?? "",
            a.Confirmed?.ToLocalTime().ToString("O") ?? "", includeUser ? a.Ack : ""
        }), ct);

    static void ExportRows(string path, string header, IEnumerable<string[]> entries, CancellationToken ct)
    {
        string temp = path + "." + Project.Key() + ".tmp";
        static string Cell(string v)
        {
            if (v.TrimStart().FirstOrDefault() is '=' or '+' or '@' or '-' && !decimal.TryParse(v, out _)) v = "'" + v;
            return "\"" + v.Replace("\"", "\"\"") + "\"";
        }
        using (var file = new StreamWriter(temp, false, new UTF8Encoding(true)))
        {
            file.WriteLine(header);
            foreach (var r in entries) { ct.ThrowIfCancellationRequested(); file.WriteLine(string.Join(",", r.Select(Cell))); }
        }
        ct.ThrowIfCancellationRequested(); File.Move(temp, path, true);
    }
    public void Dispose()
    {
        queue.Writer.TryComplete(); changes.Writer.TryComplete();
        Task.WhenAll(writer, changesWriter).GetAwaiter().GetResult();
    }
}
