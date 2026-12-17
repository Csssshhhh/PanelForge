using System.Text.RegularExpressions;

namespace PanelForge;

public static partial class References
{
    [GeneratedRegex(@"(?<![\w.-])[\w.-]+(?=\s*(?:==|!=|>=|<=|>|<))")]
    private static partial Regex Operands();

    public static IEnumerable<string> Sources(this Widget widget) =>
        widget.Points.Concat(Operands().Matches(widget.Condition + " && " + widget.VisibleIf).Select(m => m.Value)).Distinct();

    public static void Remap(this Widget widget, IReadOnlyDictionary<string, string> map)
    {
        string Resolve(string id) => map.GetValueOrDefault(id, id);
        widget.Bind = string.Join(",", widget.Points.Select(Resolve));
        widget.Condition = Operands().Replace(widget.Condition, m => Resolve(m.Value));
        widget.VisibleIf = Operands().Replace(widget.VisibleIf, m => Resolve(m.Value));
    }

    public static IEnumerable<string> Impact(this Project p, IEnumerable<string> keys)
    {
        var ids = keys.ToHashSet();
        foreach (var t in p.Tags.Where(t => ids.Contains(t.Id)))
        {
            if (t.Alarm) yield return $"报警    {t.Id} 高于 {t.High} {t.Unit}";
            if (t.Writable) yield return $"命令    {t.Id}  允许 {t.Min}–{t.Max} {t.Unit}";
        }
        foreach (var sheet in p.Sheets)
            foreach (var item in sheet.Items.Where(w => w.Sources().Any(ids.Contains)))
                yield return $"{sheet.Name} / {item.Title}    {item.Kind}";
    }

    public static List<string> Diff(List<Tag> old, List<Tag> next)
    {
        var changes = new List<string>();
        var props = typeof(Tag).GetProperties().Where(x => x.CanWrite).ToList();
        foreach (var t in next)
        {
            var previous = old.SingleOrDefault(i => i.Id == t.Id);
            if (previous == null) changes.Add($"新增    {t.Id}    {t.Name}   {t.Device}/{t.Address}   {t.Unit}");
            else foreach (var prop in props)
            {
                var a = prop.GetValue(previous); var b = prop.GetValue(t);
                if (!Equals(a, b)) changes.Add($"修改    {t.Id}   {prop.Name}    {a} → {b}");
            }
        }
        foreach (var t in old.Where(t => next.All(i => i.Id != t.Id))) changes.Add("删除    " + t.Id);
        return changes;
    }
    public static List<string> Warnings(this Project p)
    {
        List<string> warnings = [];
        if (!p.Tags.Any(x => x.Record)) warnings.Add("未启用历史记录点。");
        foreach (var sheet in p.Sheets.Where(s => s.Items.Count == 0)) warnings.Add($"页面 {sheet.Name} 没有控件。");
        foreach (var d in p.Devices)
        {
            var tags = p.Tags.Where(t => t.Device == d.Id).ToList();
            if (tags.Count == 0) warnings.Add(d.Id + " 未配置点位。");
            if (tags.Any(t => t.Writable)) warnings.Add(d.Id + " 存在可写点，现场发布前请核对地址、限幅和授权。");
            if (d.Driver == Driver.ModbusRTU && d.Baud > 0)
            {
                // Optimistic lower bound: one request and response per contiguous read group.
                double load = 0;
                foreach (var g in tags.GroupBy(t => (t.Function, t.Period)))
                {
                    int end = -1;
                    foreach (var tag in g.OrderBy(t => t.Address))
                    {
                        if (tag.Period <= 0) continue;
                        int bytes = (tag.Address > end ? 13 : 0) + 2 * tag.Words;
                        load += 11000.0 * bytes / (d.Baud * (double)tag.Period); end = tag.Address + tag.Words;
                    }
                }
                if (load >= .8) warnings.Add($"{d.Id} 估计占用率 {load:P0}，建议降低轮询频率。");
            }
        }
        foreach (var t in p.Tags.Where(t => t.Expiry > 0 && t.Expiry <= t.Period)) warnings.Add(t.Id + " 过期阈值不高于采集周期。");
        return warnings;
    }
}
