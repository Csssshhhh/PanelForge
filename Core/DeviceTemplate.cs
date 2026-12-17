using System.Text.Json;

namespace PanelForge;

public sealed record DeviceTemplate(Device Device, List<Tag> Points, string TemplateId = "", string Version = "1.0.0")
{
    public static DeviceTemplate Read(string path)
    {
        var data = JsonSerializer.Deserialize<DeviceTemplate>(File.ReadAllText(path), Project.Json);
        if (data?.Device == null || data.Points == null || data.Points.Any(t => t == null) ||
            !System.Version.TryParse(data.Version, out _))
            throw new InvalidDataException("设备模板缺少设备、点表或有效版本");
        var source = new Project { Devices = [data.Device], Tags = data.Points };
        if (source.Errors() is { Count: > 0 } issues) throw new InvalidDataException(string.Join("\n", issues));
        return string.IsNullOrEmpty(data.TemplateId) ? data with { TemplateId = Path.GetFileNameWithoutExtension(path) } : data;
    }
    public Device Instance(string alias)
    {
        var copy = Project.Clone(Device);
        copy.Id = alias;
        copy.Source = TemplateId + "@" + Version;
        return copy;
    }
    public Tag[] Candidates(Tag old) => Points
        .Where(q => q.Unit == old.Unit && (!old.Writable || q.Writable))
        .OrderBy(q => q.Id == old.Id ? 0 : q.Name == old.Name ? 1 : 2).ToArray();
    public Tag Map(Tag old, string selected)
    {
        var src = Candidates(old).SingleOrDefault(t => t.Id == selected)
            ?? throw new InvalidDataException(old.Id + " 映射缺失、单位不同或写入权限不匹配");
        var dst = Project.Clone(old);
        if (old.Writable)
        {
            dst.Min = Math.Max(old.Min, src.Min); dst.Max = Math.Min(old.Max, src.Max);
            // Never silently relax the original write constraints.
            if (src.Step <= 0 || old.Step <= 0 || dst.Min >= dst.Max ||
                (dst.Min - src.Min) % src.Step != 0 || (dst.Min - old.Min) % old.Step != 0 ||
                Math.Max(src.Step, old.Step) % Math.Min(src.Step, old.Step) != 0)
                throw new InvalidDataException(old.Id + " 写入范围或步长不兼容，请先核对两个设备的限制");
            dst.Step = Math.Max(src.Step, old.Step);
        }
        dst.Type = src.Type; dst.Function = src.Function; dst.Address = src.Address;
        dst.Scale = src.Scale; dst.Offset = src.Offset; dst.Order = src.Order;
        dst.Bit = src.Bit; dst.Expected = src.Expected;
        return dst;
    }
    public Project Add(Project original, Device configured)
    {
        var copy = Project.Clone(original);
        var device = Project.Clone(configured);
        var ids = copy.Tags.Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (copy.Devices.Any(d => d.Id.Equals(device.Id, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidDataException("设备别名已存在");
        copy.Devices.Add(device);
        foreach (var t in Project.Clone(Points))
        {
            t.Id = device.Id + "." + t.Id; t.Device = device.Id;
            if (!ids.Add(t.Id)) throw new InvalidDataException("模板点位已存在 " + t.Id);
            copy.Tags.Add(t);
        }
        Validate(copy);
        return copy;
    }
    public Project Replace(Project original, string alias, IReadOnlyDictionary<string, string> selections)
    {
        var copy = Project.Clone(original);
        int i = copy.Devices.FindIndex(d => d.Id == alias);
        if (i < 0) throw new InvalidDataException("未找到待替换设备");
        copy.Devices[i] = Instance(alias);
        for (int k = 0; k < copy.Tags.Count; k++)
        {
            var tag = copy.Tags[k];
            if (tag.Device == alias) copy.Tags[k] = Map(tag, selections.GetValueOrDefault(tag.Id, ""));
        }
        copy.AuthorizedDevices.Remove(alias);
        Validate(copy);
        return copy;
    }
    static void Validate(Project model)
    {
        if (model.Errors() is { Count: > 0 } issues) throw new InvalidDataException(string.Join("\n", issues));
    }
}
