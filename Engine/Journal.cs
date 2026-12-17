using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Threading.Channels;
using System.Text;

namespace PanelForge;

public record Alert(string Key, string Point, string Text, DateTimeOffset Start, DateTimeOffset? End = null, string Ack = "", DateTimeOffset? Confirmed = null);
public record Entry(string Time, string Device, string Point, string Value, string Unit, string Quality, string Version);

public sealed class Journal : IDisposable
{
    static Journal() { SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3()); }
    readonly string connection;
    readonly Project project;
    readonly Channel<Entry[]> queue = Channel.CreateBounded<Entry[]>(512);
    readonly Task writer;
    public string Folder { get; }
    public volatile string Error = "";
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
    public Journal(string folder, Project p)
    {
        Folder = folder; project = p; Directory.CreateDirectory(folder);
        connection = new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "records-v1.db"), Pooling = false }.ToString();
        using var db = Open();
        Run(db, """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS history(time TEXT,device TEXT,point TEXT,value TEXT,unit TEXT,quality TEXT,version TEXT);
            CREATE INDEX IF NOT EXISTS bytime ON history(time,point);
            CREATE TABLE IF NOT EXISTS alerts(id TEXT PRIMARY KEY,body TEXT);
            CREATE TABLE IF NOT EXISTS changes(time TEXT,body TEXT);
            """);
        Prune(db); writer = Task.Run(Drain);
    }
    void Prune(SqliteConnection db) => Run(db, "DELETE FROM history WHERE time < @p0", DateTime.UtcNow.AddDays(-project.Days).ToString("O"));
    public void Event(string message)
    {
        using var db = Open(); Run(db, "INSERT INTO changes VALUES(@p0,@p1)", DateTimeOffset.UtcNow.ToString("O"), message);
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
            var tag = project.Tags.First(t => t.Id == s.Id);
            return new Entry(now.UtcDateTime.ToString("O"), tag.Device, s.Id, s.Value?.ToString(CultureInfo.InvariantCulture) ?? "", tag.Unit, s.Quality.ToString(), project.Version);
        }).ToArray();
        if (!queue.Writer.TryWrite(batch)) { Interlocked.Add(ref Missing, batch.Length); Error = "记录队列已满 " + now; }
    }
    async Task Drain()
    {
        var prune = DateTime.UtcNow.AddHours(1);
        using var db = Open(); string? gap = null;
        await foreach (var batch in queue.Reader.ReadAllAsync())
        {
            try
            {
                if (new DriveInfo(Path.GetPathRoot(Path.GetFullPath(Folder))!).AvailableFreeSpace < 1_073_741_824)
                    throw new IOException("可用空间不足 1 GB");
                if (DateTime.UtcNow > prune) { Prune(db); prune = DateTime.UtcNow.AddHours(1); }
                using var tx = db.BeginTransaction();
                foreach (var r in batch) Run(db, "INSERT INTO history VALUES(@p0,@p1,@p2,@p3,@p4,@p5,@p6)", r.Time, r.Device, r.Point, r.Value, r.Unit, r.Quality, r.Version);
                if (gap != null) Run(db, "INSERT INTO changes VALUES(@p0,@p1)", DateTimeOffset.UtcNow.ToString("O"), $"记录缺失，自 {gap}，累计 {Missing}");
                tx.Commit(); gap = null; Error = "";
            }
            catch (Exception e) { gap ??= DateTimeOffset.Now.ToString("O"); Error = gap + " " + e.Message; Interlocked.Add(ref Missing, batch.Length); }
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
    public static void Export(string path, IEnumerable<Entry> entries, CancellationToken ct)
    {
        string temp = path + "." + Project.Key() + ".tmp";
        static string Cell(string v)
        {
            if (v.TrimStart().FirstOrDefault() is '=' or '+' or '@' or '-' && !decimal.TryParse(v, out _)) v = "'" + v;
            return "\"" + v.Replace("\"", "\"\"") + "\"";
        }
        using (var file = new StreamWriter(temp, false, new UTF8Encoding(true)))
        {
            file.WriteLine("时间,设备,点,值,单位,质量,版本");
            foreach (var r in entries) { ct.ThrowIfCancellationRequested(); file.WriteLine(string.Join(",", new[] { r.Time, r.Device, r.Point, r.Value, r.Unit, r.Quality, r.Version }.Select(Cell))); }
        }
        ct.ThrowIfCancellationRequested(); File.Move(temp, path, true);
    }
    public void Dispose() { queue.Writer.TryComplete(); writer.GetAwaiter().GetResult(); }
}
