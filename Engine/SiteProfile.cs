using System.Security.Cryptography;
using System.Text.Json;
namespace PanelForge;

// Keep the shipped device defaults separate from the effective endpoints.
// A project ID alone does not identify a particular set of physical devices.
public sealed class SiteProfile
{
    record Endpoint(string Id, string Host, int Port, int Unit);
    record Config(string Contract, Endpoint[] Endpoints, string Checksum);
    readonly Project shipped;
    readonly string folder;
    readonly string contract;
    internal string FileName => Path.Combine(folder, $"endpoints-v2-{contract}.json");
    public string Notice { get; private set; } = "";
    public SiteProfile(Project source) : this(source, Session.Site(source)) { }
    internal SiteProfile(Project source, string directory)
    {
        folder = directory;
        shipped = Project.Clone(source);
        contract = Digest(new { source.Id, source.SchemaVersion, source.Devices, source.Tags, source.AuthorizedDevices });
    }
    static string Digest(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, Project.Json)));
    static Endpoint[] Rows(Project model) => model.Devices.Where(d => d.AllowOverride)
        .Select(d => new Endpoint(d.Id, d.Endpoint, d.Port, d.Station)).ToArray();
    Config Snapshot(Endpoint[] rows) => new(contract, rows, Digest(new { contract, rows }));
    Project Apply(Endpoint[]? rows)
    {
        var copy = Project.Clone(shipped);
        var allowed = copy.Devices.Where(d => d.AllowOverride).ToArray();
        if (rows == null || rows.Length != allowed.Length) throw new InvalidDataException("现场参数数量不符");
        for (int i = 0; i < allowed.Length; i++)
        {
            var d = allowed[i]; var r = rows[i];
            if (r == null || r.Id != d.Id || string.IsNullOrWhiteSpace(r.Host) ||
                (!d.Tcp && d.Port != r.Port) || (!d.Bus && d.Station != r.Unit))
                throw new InvalidDataException("现场参数与设备不符");
            d.Endpoint = r.Host; d.Port = r.Port; d.Station = r.Unit;
        }
        if (copy.Errors() is { Count: > 0 } errors) throw new InvalidDataException(string.Join("\n", errors));
        return copy;
    }
    Project Read()
    {
        if (!File.Exists(FileName)) throw new InvalidDataException("当前设备与点表尚未验证");
        var config = JsonSerializer.Deserialize<Config>(File.ReadAllText(FileName));
        if (config?.Contract != contract || config.Endpoints == null ||
            config.Checksum != Snapshot(config.Endpoints).Checksum) throw new InvalidDataException("现场参数校验失败");
        return Apply(config.Endpoints);
    }
    public bool Load(Project model)
    {
        try
        {
            var verified = Read();
            model.Devices = verified.Devices;
            Notice = "";
            return true;
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Notice = "仅离线 · " + (e is JsonException ? "现场参数无法解析" : e.Message) + "，请维护员测试并保存";
            return false;
        }
    }
    public void Verify(Project model)
    {
        if (Notice != "" || Read().Encode() != model.Encode())
            throw new InvalidOperationException("现场参数未验证或已变化，请重启或由维护员重新测试");
    }
    public Project Suggested(Project model)
    {
        var legacy = Path.Combine(folder, "endpoints-v1.json");
        if (!File.Exists(FileName) && File.Exists(legacy))
        {
            try { return Apply(JsonSerializer.Deserialize<Endpoint[]>(File.ReadAllText(legacy))); }
            catch (Exception e) when (e is JsonException or InvalidDataException or IOException or UnauthorizedAccessException) { }
        }
        return Project.Clone(model);
    }
    public void SaveTested(Project tested)
    {
        var rows = Rows(tested);
        if (Apply(rows).Encode() != tested.Encode()) throw new InvalidDataException("只允许修改已开放的现场参数");
        if (!Directory.Exists(folder)) throw new IOException("请管理员预先配置现场目录与访问权限");
        var temp = FileName + "." + Project.Key() + ".tmp";
        using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, Snapshot(rows), Project.Json);
            file.Flush(true);
        }
        if (File.Exists(FileName)) File.Replace(temp, FileName, FileName + "." + Project.Key() + ".bak");
        else File.Move(temp, FileName);
        Notice = "";
    }
}
