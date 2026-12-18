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
    public static bool IsBundle(string folder) =>
        File.Exists(Path.Combine(folder, "manifest.json")) || File.Exists(Path.Combine(folder, "Host.exe"));
    public void Open(string folder, bool trackRecent = true)
    {
        if (IsBundle(folder)) throw new IOException("已发布的运行目录不能作为可写工程，请从模板创建副本");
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
        // ReadFields skips blank lines and can consume several physical lines per record.
        // Track the record start before parsing, even for the last record at EOF.
        using var lines = new StringReader(text);
        long cursor = 0;
        string[] ReadRow(out long line)
        {
            var start = parser.LineNumber;
            string? value;
            do
            {
                value = lines.ReadLine();
                cursor++;
            } while (value != null && (cursor < start || string.IsNullOrWhiteSpace(value)));
            line = cursor;
            try { return parser.ReadFields() ?? throw new InvalidDataException("缺少列名"); }
            catch (Microsoft.VisualBasic.FileIO.MalformedLineException ex)
            {
                throw new InvalidDataException($"第 {line} 行，CSV 格式无效，请检查引号和分隔符", ex);
            }
        }
        var head = ReadRow(out _);
        if (head.Distinct().Count() != head.Length || !new[] { "Id", "Device", "Address" }.All(head.Contains)) throw new InvalidDataException("需包含 Id,Device,Address，且列名不能重复。Address 从 0 起");
        var p = Project.Clone(source); HashSet<string> ids = [];
        while (!parser.EndOfData)
        {
            var row = ReadRow(out var line);
            if (row.Length != head.Length) throw new InvalidDataException($"第 {line} 行，列数不符，应为 {head.Length} 列，实际 {row.Length} 列");
            var id = row[Array.IndexOf(head, "Id")];
            if (!ids.Add(id)) throw new InvalidDataException($"第 {line} 行，重复 ID {id}");
            var t = p.Tags.Find(q => q.Id == id);
            if (t == null) { t = new(); p.Tags.Add(t); }
            for (int i = 0; i < head.Length; i++)
            {
                var prop = typeof(Tag).GetProperty(head[i]);
                try
                {
                    if (prop?.CanWrite != true) throw new InvalidDataException();
                    object value = prop.PropertyType.IsEnum ? Enum.Parse(prop.PropertyType, row[i]) : Convert.ChangeType(row[i], prop.PropertyType, System.Globalization.CultureInfo.InvariantCulture);
                    if (prop.PropertyType.IsEnum && !Enum.IsDefined(prop.PropertyType, value)) throw new InvalidDataException();
                    prop.SetValue(t, value);
                }
                catch { throw new InvalidDataException($"第 {line} 行，{head[i]} 无效"); }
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
    public static async Task<string> Build(Project source, string template, string destination, CancellationToken token,
        IProgress<string>? progress = null, string? logDirectory = null)
    {
        string phase = "校验工程";
        void Stage(string step) { phase = step; progress?.Report(step); token.ThrowIfCancellationRequested(); }
        try
        {
            Stage(phase);
            return await Assemble(source, template, destination, token, Stage);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception e)
        {
            string note;
            try
            {
                string logs = logDirectory ?? Path.Combine(Workspace.Settings, "build-logs");
                Directory.CreateDirectory(logs);
                string path = Path.Combine(logs, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Project.Key() + ".log");
                File.WriteAllText(path, $"{DateTime.UtcNow:O}  {phase}\n{e}");
                note = "本地日志 " + path;
            }
            catch (Exception logError) { note = "本地日志无法保存，" + logError.Message; }
            throw new IOException($"{phase}失败 · {e.Message}\n{note}", e);
        }
    }
    static async Task<string> Assemble(Project source, string template, string destination, CancellationToken token, Action<string> stageChanged)
    {
        var p = Project.Decode(source.Encode());
        var issues = p.Errors();
        if (issues.Count != 0) throw new InvalidDataException(string.Join("\n", issues));
        if (!File.Exists(Path.Combine(template, "Host.exe"))) throw new IOException("缺少运行模板，请执行 build.ps1");
        if (File.Exists(destination)) throw new IOException("目标版本已存在，请更换文件名");
        stageChanged("组装运行模板");
        using var scratch = new Scratch();
        string stage = scratch.Folder;
        string temp = destination + "." + Project.Key() + ".tmp";
        Directory.CreateDirectory(stage);
        foreach (var file in Directory.GetFiles(template, "*", SearchOption.AllDirectories))
        {
            token.ThrowIfCancellationRequested();
            var target = Path.Combine(stage, Path.GetRelativePath(template, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target);
        }
        stageChanged("生成快照和清单");
        File.WriteAllText(Path.Combine(stage, "project.json"), p.Encode());
        File.WriteAllText(Path.Combine(stage, "交付说明.txt"), $"{p.Name} v{p.Version}   {(p.Simulation ? "模拟包" : "现场包")}\n解压至空目录，保留全部文件，双击 Host.exe。\n工程 ID  {p.Id}\n允许现场写入的设备  {(p.AuthorizedDevices.Count == 0 ? "无" : string.Join("、", p.AuthorizedDevices))}\n真实设备模式不会自动连接。管理员需预设 %ProgramData%\\PanelForge\\{p.Id}，为 PanelForgeMaintainers 本地组授予修改权限，操作员只读。维护员在现场设置中核对设备，执行只读测试后保存。\n升级请保留旧目录和备份，新包首次切换会备份当前账户的历史库。\n" + string.Join("\n", p.Devices.Select(d => $"{d.Id}   {d.Driver}   {d.Endpoint}   {(d.Tcp ? "端口 " + d.Port : "串口 " + d.Baud + " " + d.Serial)}   {(d.Bus ? "站号 " + d.Station : "")}   {(d.AllowOverride ? "可配置" : "固定")}")));
        File.WriteAllText(Path.Combine(stage, "build.json"), JsonSerializer.Serialize(new { p.Id, p.Version, p.Simulation, p.AuthorizedDevices, time = DateTimeOffset.UtcNow, controls = p.Sheets.Sum(s => s.Items.Count), points = p.Tags.Count, errors = issues, warnings = p.Warnings() }, Project.Json));
        File.WriteAllText(Path.Combine(stage, "manifest.json"), JsonSerializer.Serialize(Bundle.Inventory(stage), Project.Json));
        stageChanged("离线启动自检");
        using var check = Process.Start(new ProcessStartInfo(Path.Combine(stage, "Host.exe"), "--check") { UseShellExecute = false, WorkingDirectory = stage, CreateNoWindow = true })!;
        try { await check.WaitForExitAsync(token).WaitAsync(TimeSpan.FromSeconds(45), token); }
        catch (Exception e) when (e is OperationCanceledException or TimeoutException)
        {
            if (!check.HasExited)
            {
                try { check.Kill(); } catch (InvalidOperationException) when (check.HasExited) { }
                await check.WaitForExitAsync();
            }
            throw;
        }
        if (check.ExitCode != 0) throw new InvalidDataException("运行包自检失败");
        stageChanged("压缩运行文件");
        bool owned = false;
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                owned = true;
                using var archive = new ZipArchive(file, ZipArchiveMode.Create);
                foreach (var path in Directory.GetFiles(stage, "*", SearchOption.AllDirectories))
                {
                    token.ThrowIfCancellationRequested();
                    var entry = archive.CreateEntry(Path.GetRelativePath(stage, path).Replace('\\', '/'), CompressionLevel.Fastest);
                    using var input = File.OpenRead(path);
                    using var output = entry.Open();
                    await input.CopyToAsync(output, token);
                }
            }
            stageChanged("保存运行包");
            File.Move(temp, destination);
            owned = false;
            return destination;
        }
        finally
        {
            if (owned) File.Delete(temp);
        }
    }
}
