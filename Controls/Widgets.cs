using System.Windows;
using System.Windows.Media;
using System.Globalization;
using static PanelForge.Ui;
namespace PanelForge;

public interface IWidgetFactory
{
    WidgetSpec Spec { get; }
    Card Create(Project project, Widget widget, IPanelSession? runtime = null, Action<string>? navigate = null);
}
public static class Widgets
{
    sealed class Standard(WidgetSpec spec) : IWidgetFactory
    {
        public WidgetSpec Spec => spec;
        public Card Create(Project project, Widget widget, IPanelSession? runtime = null, Action<string>? navigate = null)
        {
            if (widget.Kind != Spec.Kind || widget.Contract != WidgetSpec.Contract) throw new InvalidDataException("控件类型或契约版本不匹配");
            return new Card(project, widget, runtime, navigate);
        }
    }
    static readonly IReadOnlyDictionary<Kind, IWidgetFactory> factories = WidgetCatalog.Definitions
        .ToDictionary(kv => kv.Key, kv => (IWidgetFactory)new Standard(kv.Value));
    public static IWidgetFactory Get(Kind kind) => factories[kind];
}

internal sealed class Gauge(Widget widget, string unit) : FrameworkElement
{
    decimal? current;
    public void Update(decimal? value)
    {
        if (current == value) return;
        current = value; InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth, height = ActualHeight;
        if (width < 65 || height < 42) return;
        var center = new Point(width / 2, height * .69);
        double radius = Math.Min(width * .39, height * .53);
        Point At(double fraction, double r)
        {
            double angle = (204 - 228 * fraction) * Math.PI / 180;
            return new(center.X + Math.Cos(angle) * r, center.Y - Math.Sin(angle) * r);
        }
        void Arc(double span, string color)
        {
            if (span <= 0) return;
            var shape = new StreamGeometry();
            using (var ctx = shape.Open())
            {
                ctx.BeginFigure(At(0, radius), false, false);
                ctx.ArcTo(At(span, radius), new Size(radius, radius), 0, span * 228 > 180, SweepDirection.Clockwise, true, false);
            }
            dc.DrawGeometry(null, new Pen(B(color), Math.Max(3, radius * .14)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, shape);
        }
        void Label(string s, Point pt, double size, string color)
        {
            var text = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), size, B(color), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new Point(pt.X - text.Width / 2, pt.Y - text.Height / 2));
        }
        Arc(1, Line);
        if (widget.Max <= widget.Min) { Label("量程无效", center, 12, Red); return; }
        var accent = current >= widget.Threshold ? Red : widget.Color;
        if (current != null) Arc(Math.Clamp(((double)current - (double)widget.Min) / ((double)widget.Max - (double)widget.Min), 0, 1), accent);
        for (int n = 0; n <= 10; n++) dc.DrawLine(new Pen(B(Muted), 1), At(n * .1, radius * .8), At(n * .1, radius * .86));
        Label(current?.ToString("F" + Math.Clamp(widget.Digits, 0, 8)) ?? "—", new Point(center.X, center.Y - radius * .25), Math.Clamp(radius * .32, 12, 34), accent);
        Label(unit, new Point(center.X, center.Y + radius * .16), 12, Muted);
        Label(widget.Min.ToString("G4"), At(0, radius * .66), 11, Muted);
        Label(widget.Max.ToString("G4"), At(1, radius * .66), 11, Muted);
    }
}
