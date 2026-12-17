using System.Text.Json;
namespace PanelForge;

public static class Activation
{
    public static string? Prepare(Project p, string bundleHash) => Prepare(p, bundleHash, Session.Local(p), Session.Site(p));

    // Called only by the exclusive Host instance, before retention or recovery writes.
    internal static string? Prepare(Project p, string bundleHash, string folder, string site)
    {
        Directory.CreateDirectory(folder);
        string active = Path.Combine(folder, "active-v1.json");
        string database = Path.Combine(folder, "records-v1.db");
        string state = JsonSerializer.Serialize(new { p.Id, p.Version, bundleHash }, Project.Json);
        if (File.Exists(active) && File.ReadAllText(active) == state) return null;
        string? backup = null;
        if (File.Exists(database) || File.Exists(active))
        {
            backup = Path.Combine(folder, "backups", DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ") + "-" + Project.Key());
            Directory.CreateDirectory(backup);
            if (File.Exists(database)) Journal.Backup(database, Path.Combine(backup, "records-v1.db"));
            foreach (string name in new[] { "active-v1.json", "unrecorded-v1.json", "last-project.json" })
                if (File.Exists(Path.Combine(folder, name))) File.Copy(Path.Combine(folder, name), Path.Combine(backup, name));
            if (!p.Simulation && Directory.Exists(site))
            {
                foreach (string file in Directory.EnumerateFiles(site, "endpoints-*.json"))
                    File.Copy(file, Path.Combine(backup, Path.GetFileName(file)));
            }
            File.WriteAllText(Path.Combine(backup, "complete.json"), state);
        }
        static void Replace(string path, string content)
        {
            string tmp = path + "." + Project.Key() + ".tmp";
            File.WriteAllText(tmp, content);
            File.Move(tmp, path, true);
        }
        Replace(Path.Combine(folder, "last-project.json"), p.Encode());
        Replace(active, state);
        return backup;
    }
}
