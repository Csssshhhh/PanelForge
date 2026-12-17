using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using TextFieldParser = Microsoft.VisualBasic.FileIO.TextFieldParser;
namespace PanelForge;

public sealed class Workspace : IDisposable
{
    public string? Folder { get; private set; }
    public bool ReadOnly => Folder != null && lease == null;
    FileStream? lease;
    public static string Settings => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PanelForge", "Studio");
    public static string Recent => Path.Combine(Settings, "recent.txt");
    public static void Atomic(string path, string text)
    {
        var temp = path + "." + Project.Key() + ".tmp";
        File.WriteAllText(temp, text);
        if (File.Exists(path)) File.Replace(temp, path, path + ".bak"); else File.Move(temp, path);
    }
    public void Open(string folder, bool trackRecent = true)
    {
        if (Folder == folder) return;
        Directory.CreateDirectory(folder);
        FileStream? next;
        try { next = File.Open(Path.Combine(folder, ".studio.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { next = null; }
        catch (UnauthorizedAccessException) { next = null; }
        lease?.Dispose(); Folder = folder; lease = next;
        if (!trackRecent) return;
        Directory.CreateDirectory(Settings);
        Atomic(Recent, string.Join("\n", (File.Exists(Recent) ? File.ReadAllLines(Recent) : []).Prepend(folder).Distinct().Take(10)));
    }
    public void Save(Project project, bool draft = false)
    {
        if (ReadOnly || Folder == null) throw new IOException("当前工程只读，请另存");
        var json = project.Encode();
        Project.Decode(json);
        if (!draft)
        {
            foreach (var name in new[] { "devices", "pages", "tests", "assets" }) Directory.CreateDirectory(Path.Combine(Folder, name));
            foreach (var sheet in project.Sheets.Where(s => System.Text.RegularExpressions.Regex.IsMatch(s.Id, @"^\w[\w.-]{0,63}$"))) Atomic(Path.Combine(Folder, "pages", sheet.Id + ".json"), JsonSerializer.Serialize(sheet, Project.Json));
            Atomic(Path.Combine(Folder, "devices", "points.json"), JsonSerializer.Serialize(project.Tags, Project.Json));
            Atomic(Path.Combine(Folder, "devices", "channels.json"), JsonSerializer.Serialize(project.Devices, Project.Json));
            Atomic(Path.Combine(Folder, "tests", "frames.json"), JsonSerializer.Serialize(project.Devices.Select(d => new { d.Id, d.Sample }), Project.Json));
        }
        Atomic(Path.Combine(Folder, draft ? "draft.json" : "project.json"), json);
    }
    public void Dispose() => lease?.Dispose();

    public static string Csv(Project p)
    {
        static string Escape(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        var props = typeof(Tag).GetProperties().Where(x => x.CanWrite).ToArray();
        return string.Join(",", props.Select(x => x.Name)) + "\r\n" + string.Join("\r\n", p.Tags.Select(t => string.Join(",", props.Select(x => Escape(Convert.ToString(x.GetValue(t), System.Globalization.CultureInfo.InvariantCulture) ?? "")))));
    }
    public static List<Tag> Import(Project source, string text)
    {
        using var parser = new TextFieldParser(new StringReader(text)) { HasFieldsEnclosedInQuotes = true };
        parser.SetDelimiters(",");
        var head = parser.ReadFields() ?? throw new InvalidDataException("缺少列名");
        if (head.Distinct().Count() != head.Length || !new[] { "Id", "Device", "Address" }.All(head.Contains)) throw new InvalidDataException("需包含 Id,Device,Address，且列名不能重复。Address 从 0 起");
        var p = Project.Clone(source); HashSet<string> ids = [];
        while (!parser.EndOfData)
        {
            var row = parser.ReadFields()!;
            if (row.Length != head.Length) throw new InvalidDataException($"行 {parser.LineNumber} 列数不符");
            var id = row[Array.IndexOf(head, "Id")];
            if (!ids.Add(id)) throw new InvalidDataException("重复 ID " + id);
            var t = p.Tags.Find(q => q.Id == id);
            if (t == null) { t = new(); p.Tags.Add(t); }
            for (int i = 0; i < head.Length; i++)
            {
                var prop = typeof(Tag).GetProperty(head[i]);
                try
                {
                    if (prop?.CanWrite != true) throw new InvalidDataException();
                    prop.SetValue(t, prop.PropertyType.IsEnum ? Enum.Parse(prop.PropertyType, row[i]) : Convert.ChangeType(row[i], prop.PropertyType, System.Globalization.CultureInfo.InvariantCulture));
                }
                catch { throw new InvalidDataException($"第 {ids.Count + 1} 行，{head[i]} 无效"); }
            }
        }
        if (p.Errors() is { Count: > 0 } errors) throw new InvalidDataException(string.Join("\n", errors));
        return p.Tags;
    }
}
public static class Pack
{
    sealed class Scratch : IDisposable
    {
        public string Folder { get; } = Directory.CreateTempSubdirectory("PanelForge-").FullName;
        public void Dispose()
        {
            try { Directory.Delete(Folder, true); } catch (IOException) { }
        }
    }
    public static async Task<string> Build(Project source, string template, string destination, CancellationToken token)
    {
        var p = Project.Decode(source.Encode());
        var issues = p.Errors();
        if (issues.Count != 0) throw new InvalidDataException(string.Join("\n", issues));
        if (!File.Exists(Path.Combine(template, "Host.exe"))) throw new IOException("缺少运行模板，请执行 build.ps1");
        if (File.Exists(destination)) throw new IOException("目标版本已存在，请更换文件名");
        using var scratch = new Scratch();
        string stage = scratch.Folder;
        string temp = destination + "." + Project.Key() + ".tmp";
        Directory.CreateDirectory(stage);
        foreach (var file in Directory.GetFiles(template, "*", SearchOption.AllDirectories))
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(stage, Path.GetRelativePath(template, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target);
        }
        File.WriteAllText(Path.Combine(stage, "project.json"), p.Encode());
        File.WriteAllText(Path.Combine(stage, "交付说明.txt"), $"{p.Name} v{p.Version}   {(p.Simulation ? "模拟包" : "现场包")}\n解压至空目录，保留全部文件，双击 Host.exe。\n真实设备模式不会自动连接。核对地址、角色及授权范围后再连接。\n" + string.Join("\n", p.Devices.Select(d => $"{d.Id}   {d.Driver}   {d.Endpoint}   {d.Station}")));
        File.WriteAllText(Path.Combine(stage, "build.json"), JsonSerializer.Serialize(new { p.Id, p.Version, p.Simulation, time = DateTimeOffset.UtcNow, controls = p.Sheets.Sum(s => s.Items.Count), points = p.Tags.Count, errors = issues, warnings = p.Warnings() }, Project.Json));
        File.WriteAllText(Path.Combine(stage, "manifest.json"), JsonSerializer.Serialize(Bundle.Inventory(stage), Project.Json));
        using var check = Process.Start(new ProcessStartInfo(Path.Combine(stage, "Host.exe"), "--check") { UseShellExecute = false, WorkingDirectory = stage, CreateNoWindow = true })!;
        await check.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(45), token);
        if (check.ExitCode != 0) throw new InvalidDataException("运行包自检失败");
        using (var archive = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            foreach (var path in Directory.GetFiles(stage, "*", SearchOption.AllDirectories))
            {
                token.ThrowIfCancellationRequested();
                archive.CreateEntryFromFile(path, Path.GetRelativePath(stage, path).Replace('\\', '/'), CompressionLevel.Fastest);
            }
        }
        token.ThrowIfCancellationRequested(); File.Move(temp, destination);
        return destination;
    }
}
