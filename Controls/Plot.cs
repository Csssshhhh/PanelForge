using System.Globalization;
using System.Windows;
using System.Windows.Media;
using static PanelForge.Ui;
namespace PanelForge;

public sealed class Plot(Widget w) : FrameworkElement
{
    static readonly string[] palette = [Teal, "#3E67DD", "#D87D18", "#8C54D5", "#D14073", "#0697B5", "#63762F", "#993810"];
    readonly Dictionary<string, CurveSeries> data = w.Points.Distinct().ToDictionary(k => k, _ => new CurveSeries());
    public int Span = w.Seconds;
    public bool Frozen;
    public void Zoom(int seconds) { Span = Math.Clamp(seconds, 2, 3600); InvalidateVisual(); }
    DateTimeOffset end;
    public void Push(IEnumerable<Sample> samples, DateTimeOffset now)
    {
        foreach (var s in samples) if (data.TryGetValue(s.Id, out var series)) series.Append(s, now);
        if (!Frozen) end = now;
        if (!Frozen) InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth - 60, height = ActualHeight - 56;
        if (width < 20 || height < 15) return;
        if (end == default) return;
        var start = end.AddSeconds(-Span);
        double lo = (double)w.Min, hi = (double)w.Max;
        if (w.AutoScale)
        {
            lo = double.PositiveInfinity; hi = double.NegativeInfinity;
            foreach (var series in data.Values)
            {
                var range = series.Range(start.UtcTicks, end.UtcTicks);
                lo = Math.Min(lo, range.Min); hi = Math.Max(hi, range.Max);
            }
            if (!double.IsFinite(lo)) { lo = 0; hi = 1; }
            double padding = Math.Max(1, Math.Abs(hi) * 1e-12);
            lo = Math.Floor(lo) - padding; hi = Math.Ceiling(hi) + padding;
        }
        if (hi <= lo) return;
        void Label(string text, double x, double y, string color = Muted) => dc.DrawText(new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 12, B(color), VisualTreeHelper.GetDpi(this).PixelsPerDip), new(x, y));
        for (int i = 0; i <= 4; i++)
        {
            double y = 26 + height * i / 4;
            dc.DrawLine(new Pen(B("#E3EAF1"), 1), new(47, y), new(width + 47, y)); Label((hi - (hi - lo) * i / 4).ToString("0.##"), 0, y - 9);
            Label(start.AddSeconds(Span * i / 4.0).ToLocalTime().ToString("HH:mm:ss"), Math.Max(0, Math.Min(ActualWidth - 55, 22 + i * width / 4)), height + 34);
        }
        int index = 0;
        foreach (var (key, values) in data)
        {
            string color = palette[index % palette.Length];
            Label("━  " + key, 46 + index++ * 84, 0, color);
            var path = new StreamGeometry(); bool gap = true;
            using (var ctx = path.Open())
            {
                foreach (var v in values.Trace(start.UtcTicks, end.UtcTicks, (int)width))
                {
                    if (!v.Valid) { gap = true; continue; }
                    double y = Math.Clamp((hi - v.Value) / (hi - lo), -1000, 1000);
                    Point pt = new(47 + (v.Time - start.UtcTicks) / (double)TimeSpan.TicksPerSecond / Span * width, 26 + height * y);
                    if (gap) ctx.BeginFigure(pt, false, false); else ctx.LineTo(pt, true, false);
                    gap = false;
                }
            }
            dc.PushClip(new RectangleGeometry(new Rect(47, 26, width, height)));
            dc.DrawGeometry(null, new Pen(B(color), 2.4), path);
            dc.Pop();
        }
    }
}
