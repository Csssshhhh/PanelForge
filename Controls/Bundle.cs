using System.Security.Cryptography;
using System.Text.Json;
namespace PanelForge;

public static class Bundle
{
    public static string Hash(string file) { using var stream = File.OpenRead(file); return Convert.ToHexString(SHA256.HashData(stream)); }
    public static Dictionary<string, string> Inventory(string dir) => Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
        .Where(f => f != Path.Combine(dir, "manifest.json")).ToDictionary(f => Path.GetRelativePath(dir, f), Hash);
    public static Project Load(string dir)
    {
        var files = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(dir, "manifest.json")))!;
        var present = Inventory(dir);
        if (!files.ContainsKey("project.json") || files.Count != present.Count || files.Any(k => present.GetValueOrDefault(k.Key) != k.Value))
            throw new InvalidDataException("文件清单校验失败，请重新解压到空目录");
        return Project.Decode(File.ReadAllText(Path.Combine(dir, "project.json")));
    }
}
