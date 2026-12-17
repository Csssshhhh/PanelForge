namespace PanelForge;

public readonly record struct CurvePoint(long Time, double Value)
{
    public bool Valid => double.IsFinite(Value);
}

// Display samples only. A gap is kept even when several samples occupy the same pixel.
public sealed class CurveSeries
{
    readonly List<CurvePoint> points = [];
    const int Capacity = 40000;
    int first;
    long? sequence;
    int LowerBound(long time)
    {
        int a = first, b = points.Count;
        while (a < b)
        {
            int mid = a + (b - a) / 2;
            if (points[mid].Time < time) a = mid + 1; else b = mid;
        }
        return a;
    }
    public void Append(Sample s, DateTimeOffset now)
    {
        if (s.Seq == sequence) return;
        sequence = s.Seq;
        bool valid = s.Quality == Quality.有效 && s.Value.HasValue;
        long time = (valid ? s.At : now).UtcTicks;
        if (points.Count > 0 && time < points[^1].Time)
        {
            // A backwards wall-clock jump must not join two unrelated stretches.
            points.Clear(); first = 0;
        }
        points.Add(new(time, valid ? (double)s.Value!.Value : double.NaN));
        first = Math.Max(points.Count - Capacity, LowerBound(time - TimeSpan.TicksPerHour));
        if (first >= 1024) { points.RemoveRange(0, first); first = 0; }
    }
    public (double Min, double Max) Range(long start, long end)
    {
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        for (int i = LowerBound(start); i < points.Count && points[i].Time <= end; i++)
        {
            var point = points[i];
            if (!point.Valid) continue;
            lo = Math.Min(lo, point.Value); hi = Math.Max(hi, point.Value);
        }
        return (lo, hi);
    }
    public IEnumerable<CurvePoint> Trace(long start, long end, int pixels)
    {
        if (pixels < 1 || end <= start) yield break;
        int column = -1, low = 0, high = 0;
        for (int i = LowerBound(start); i < points.Count && points[i].Time <= end; i++)
        {
            var point = points[i];
            int x = (int)((point.Time - start) * (double)pixels / (end - start));
            if (column >= 0 && (x != column || !point.Valid))
            {
                yield return points[Math.Min(low, high)];
                if (low != high) yield return points[Math.Max(low, high)];
                column = -1;
            }
            if (!point.Valid) { yield return point; continue; }
            if (column < 0) { column = x; low = high = i; }
            if (point.Value < points[low].Value) low = i;
            if (point.Value > points[high].Value) high = i;
        }
        if (column < 0) yield break;
        yield return points[Math.Min(low, high)];
        if (low != high) yield return points[Math.Max(low, high)];
    }
}
