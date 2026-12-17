namespace PanelForge;

public sealed record WidgetSpec(Kind Kind, string Glyph, int MinBindings, int MaxBindings,
    int Width, int Height, params string[] Options)
{
    public const int Contract = 1;
    public IEnumerable<string> Fields => new[] { "Title", "X", "Y", "Width", "Height", "Color", "Locked", "VisibleIf" }.Concat(Options);
    public bool Allows(Widget widget, Tag tag) => MaxBindings > 0 && (!Writes(widget) || tag.Writable);
    public bool Writes(Widget w) => Kind == Kind.输入框 || Kind == Kind.按钮 && w.Action == ActionKind.提交;
    public bool ValidBindings(Widget w) => Writes(w) ? w.Points.Length == 1 : w.Points.Length >= MinBindings && w.Points.Length <= MaxBindings;
}

public static class WidgetCatalog
{
    public static readonly IReadOnlyDictionary<Kind, WidgetSpec> Definitions = new WidgetSpec[]{
        new(Kind.数值,"123",1,1,260,136,"Bind","FontSize","Digits"),
        new(Kind.指示灯,"●",1,1,260,136,"Bind","FontSize","Threshold"),
        new(Kind.趋势,"↗",1,8,550,330,"Bind","Seconds","AutoScale","Min","Max"),
        new(Kind.数据表,"▦",0,int.MaxValue,520,290,"Bind"),
        new(Kind.输入框,"✎",1,1,350,144,"Bind","Condition"),
        new(Kind.按钮,"▣",0,1,240,64,"Bind","Action","Target","Condition"),
        new(Kind.报警列表,"△",0,0,390,244,"FilterDevice","FilterLevel"),
        new(Kind.连接状态,"⇄",0,0,360,200,"FilterDevice"),
        new(Kind.文本,"T",0,0,260,60,"FontSize"),
        new(Kind.图片,"▧",0,0,240,160,"Image"),
        new(Kind.容器,"□",0,0,400,260),
        new(Kind.仪表盘,"◔",1,1,300,232,"Bind","Min","Max","Digits","Threshold")
    }.ToDictionary(s => s.Kind);
}
