using System.Globalization;
using System.Windows;
using System.Windows.Media;
using static PanelForge.Ui;
namespace PanelForge;

public sealed class Plot(Widget w) : FrameworkElement
{
    static readonly string[] palette = [Teal, "#3E67DD", "#D87D18", "#8C54D5", "#D14073", "#0697B5", "#63762F", "#993810"];
    readonly Dictionary<string, List<Sample>> data = w.Points.Distinct().ToDictionary(k => k, _ => new List<Sample>());
    public int Span = w.Seconds;
    public bool Frozen;
    DateTimeOffset end;
    public void Push(IEnumerable<Sample> samples, DateTimeOffset now)
    {
        foreach (var s in samples) if (data.TryGetValue(s.Id, out var series) && series.LastOrDefault()?.Seq != s.Seq) series.Add(s);
        if (!Frozen) end = now;
        foreach (var series in data.Values) if (series.Count > 50000) series.RemoveRange(0, 5000);
        if (!Frozen) InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth - 60, height = ActualHeight - 56;
        if (width < 20 || height < 15) return;
        var start = end.AddSeconds(-Span);
        var points = data.Values.SelectMany(s => s).Where(x => x.At >= start && x.At <= end && x.Value != null).Select(x => (double)x.Value!).ToArray();
        double lo = Math.Floor(points.DefaultIfEmpty(0).Min()) - 1, hi = Math.Ceiling(points.DefaultIfEmpty(1).Max()) + 1;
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
                foreach (var group in values.Where(s => s.At >= start && s.At <= end).GroupBy(s => (int)((s.At - start).TotalSeconds / Span * width)))
                {
                    var valid = group.Where(x => x.Value != null).ToList();
                    if (valid.Count != group.Count()) gap = true;
                    if (valid.Count == 0) continue;
                    foreach (var v in new[] { valid.MinBy(v => v.Value)!, valid.MaxBy(v => v.Value)! }.Distinct().OrderBy(v => v.Seq))
                    {
                        Point pt = new(47 + (v.At - start).TotalSeconds / Span * width, 26 + height * (hi - (double)v.Value!) / (hi - lo));
                        if (gap) ctx.BeginFigure(pt, false, false); else ctx.LineTo(pt, true, false); gap = false;
                    }
                }
            }
            dc.DrawGeometry(null, new Pen(B(color), 2.4), path);
        }
    }
}
