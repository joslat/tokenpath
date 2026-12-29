using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace InferenceLabs;

public sealed record ChartPoint(double X, double Y, string Tip);

public sealed class ChartSeries
{
    public string Name { get; init; } = "";
    public IBrush Brush { get; init; } = Skin.S1;
    public List<ChartPoint> Points { get; } = new();
    /// <summary>y = a + b·x, drawn as a line through the points.</summary>
    public (double a, double b)? Fit { get; set; }
    public bool Connect { get; init; }
}

static class Draw
{
    public static readonly Typeface Face = new(Skin.Sans);

    public static FormattedText Text(string s, double size, IBrush brush, FontWeight weight = FontWeight.Normal) =>
        new(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(Skin.Sans, FontStyle.Normal, weight), size, brush);

    public static double NiceStep(double range, int ticks = 5)
    {
        if (range <= 0) return 1;
        double raw = range / ticks, mag = Math.Pow(10, Math.Floor(Math.Log10(raw))), f = raw / mag;
        return (f < 1.5 ? 1 : f < 3 ? 2 : f < 7 ? 5 : 10) * mag;
    }

    public static string Tick(double v) =>
        Math.Abs(v) >= 10000 ? (v / 1000).ToString("0.#", CultureInfo.InvariantCulture) + "k"
        : Math.Abs(v) >= 100 || v == Math.Round(v) ? v.ToString("N0", CultureInfo.InvariantCulture)
        : v.ToString("0.##", CultureInfo.InvariantCulture);

    public static void Tooltip(DrawingContext dc, Rect bounds, Point at, string text)
    {
        var lines = text.Split('\n').Select((l, i) => Text(l, 12.5, i == 0 ? Skin.Ink : Skin.Soft, i == 0 ? FontWeight.SemiBold : FontWeight.Normal)).ToList();
        double w = lines.Max(l => l.Width) + 20, h = lines.Sum(l => l.Height) + 14;
        double x = at.X + 14, y = at.Y - h - 8;
        if (x + w > bounds.Width - 4) x = at.X - w - 14;
        if (y < 4) y = at.Y + 14;
        dc.DrawRectangle(new SolidColorBrush(Color.Parse("#1d2617")), new Pen(Skin.Nv, 1), new Rect(x, y, w, h), 8, 8);
        double cy = y + 7;
        foreach (var l in lines) { dc.DrawText(l, new Point(x + 10, cy)); cy += l.Height; }
    }
}

/// <summary>Scatter with optional fitted lines. One y-axis, zero baseline, hover tooltips, legend + direct labels.</summary>
public sealed class ScatterChart : Control
{
    public string Title { get; set; } = "";
    public string XTitle { get; set; } = "";
    public string YTitle { get; set; } = "";
    public string EmptyText { get; set; } = "No runs yet.";
    public List<ChartSeries> Series { get; } = new();
    /// <summary>Horizontal reference lines (targets), drawn thin and dashed with their label at the right.</summary>
    public List<(string Label, double Y)> HLines { get; } = new();
    /// <summary>A log₂ x-axis, for sweeps that double each level (1, 2, 4 … 64): ticks at each power of two. Fits are not drawn.</summary>
    public bool Log2X { get; set; }

    (ChartPoint p, ChartSeries s)? _hover;
    Point _hoverPos;
    Rect _plot;
    double _x0, _x1, _y0, _y1;

    public ScatterChart()
    {
        Height = 300;
        ClipToBounds = true;
    }

    double Px(double x) => _plot.X + ((Log2X ? Math.Log2(Math.Max(x, 1)) : x) - _x0) / (_x1 - _x0) * _plot.Width;
    double Py(double y) => _plot.Bottom - (y - _y0) / (_y1 - _y0) * _plot.Height;

    public override void Render(DrawingContext dc)
    {
        var b = Bounds;
        dc.FillRectangle(Skin.Card, new Rect(b.Size));
        dc.DrawText(Draw.Text(Title, 14.5, Skin.Ink, FontWeight.SemiBold), new Point(4, 2));

        var all = Series.SelectMany(s => s.Points).ToList();
        if (all.Count == 0)
        {
            var t = Draw.Text(EmptyText, 13.5, Skin.Ink2);
            dc.DrawText(t, new Point((b.Width - t.Width) / 2, (b.Height - t.Height) / 2));
            return;
        }

        // Legend (only for 2+ series), top right.
        double lx = b.Width - 8;
        var named = Series.Where(s => s.Points.Count > 0).ToList();
        if (named.Count >= 2)
        {
            foreach (var s in Enumerable.Reverse(named))
            {
                var t = Draw.Text(s.Name, 12.5, Skin.Ink2);
                lx -= t.Width;
                dc.DrawText(t, new Point(lx, 5));
                lx -= 16;
                dc.DrawEllipse(s.Brush, null, new Point(lx + 6, 5 + t.Height / 2), 5, 5);
                lx -= 14;
            }
        }

        // The right margin holds the fit and target labels: wide enough for the longest target label, up to a third of
        // the chart; a label that still doesn't fit goes above its line.
        double rightPad = named.Any(s => s.Fit != null) || HLines.Count > 0 ? 96 : 22;
        if (HLines.Count > 0)
            rightPad = Math.Clamp(HLines.Max(h => Draw.Text(h.Label, 12, Skin.Ink2).Width) + 12, rightPad, Math.Max(rightPad, b.Width / 3));
        _plot = new Rect(58, 48, Math.Max(40, b.Width - 58 - rightPad), Math.Max(40, b.Height - 48 - 46));

        double xmax = all.Max(p => p.X), ymax = all.Max(p => p.Y);
        foreach (var s in named.Where(s => s.Fit != null))
            ymax = Math.Max(ymax, s.Fit!.Value.a + s.Fit.Value.b * xmax * 1.05);
        foreach (var (_, hy) in HLines) ymax = Math.Max(ymax, hy);
        double xs = Draw.NiceStep(xmax * 1.05), ys = Draw.NiceStep(ymax * 1.1);
        _x0 = 0; _x1 = Math.Ceiling(xmax * 1.05 / xs) * xs;
        if (Log2X) { xs = 1; _x1 = Math.Max(1, Math.Ceiling(Math.Log2(Math.Max(xmax, 1)))) + 0.25; }
        _y0 = 0; _y1 = Math.Ceiling(ymax * 1.1 / ys) * ys;
        if (_x1 <= 0) _x1 = 1;
        if (_y1 <= 0) _y1 = 1;

        // Y title above the axis labels.
        dc.DrawText(Draw.Text(YTitle, 12, Skin.Ink2), new Point(4, 26));

        var grid = new Pen(Skin.GridLine, 1);
        for (double y = _y0; y <= _y1 + ys / 2; y += ys)
        {
            double py = Py(y);
            dc.DrawLine(grid, new Point(_plot.X, py), new Point(_plot.Right, py));
            var t = Draw.Text(Draw.Tick(y), 12, Skin.Ink2);
            dc.DrawText(t, new Point(_plot.X - t.Width - 8, py - t.Height / 2));
        }
        for (double x = _x0; x <= (Log2X ? _x1 : _x1 + xs / 2); x += xs)
        {
            double px = Log2X ? _plot.X + (x - _x0) / (_x1 - _x0) * _plot.Width : Px(x);
            var t = Draw.Text(Draw.Tick(Log2X ? Math.Pow(2, x) : x), 12, Skin.Ink2);
            dc.DrawText(t, new Point(px - t.Width / 2, _plot.Bottom + 6));
        }
        dc.DrawLine(new Pen(Skin.Axis, 1), new Point(_plot.X, _plot.Bottom), new Point(_plot.Right, _plot.Bottom));
        var xt = Draw.Text(XTitle, 12, Skin.Ink2);
        dc.DrawText(xt, new Point(_plot.X + (_plot.Width - xt.Width) / 2, _plot.Bottom + 24));

        // Reference lines (targets): recessive, labelled at the right in text ink.
        foreach (var (label, hy) in HLines)
        {
            double py = Py(hy);
            dc.DrawLine(new Pen(Skin.Ink2, 1.5) { DashStyle = new DashStyle(new double[] { 3, 3 }, 0) }, new Point(_plot.X, py), new Point(_plot.Right, py));
            var t = Draw.Text(label, 12, Skin.Ink2);
            // Beside the line when the label fits in the right margin; otherwise above it, at the right, never across it.
            dc.DrawText(t, _plot.Right + 6 + t.Width <= b.Width - 2
                ? new Point(_plot.Right + 6, py - t.Height / 2)
                : new Point(_plot.Right - t.Width, py - t.Height - 3));
        }

        // Fits, with the series name at the line's end (direct label, in text ink).
        foreach (var s in named.Where(s => s.Fit != null && !Log2X))
        {
            var (a, bb) = s.Fit!.Value;
            var p1 = new Point(Px(0), Py(a));
            var p2 = new Point(Px(_x1), Py(a + bb * _x1));
            using (dc.PushOpacity(0.75))
                dc.DrawLine(new Pen(s.Brush, 2) { DashStyle = new DashStyle(new double[] { 5, 4 }, 0) }, p1, p2);
            var t = Draw.Text(s.Name, 12, Skin.Ink);
            dc.DrawText(t, new Point(Math.Min(p2.X + 6, b.Width - t.Width - 2), p2.Y - t.Height / 2));
        }

        // Connecting lines, then points with a 2px surface ring.
        foreach (var s in named.Where(s => s.Connect && s.Points.Count > 1))
        {
            var pts = s.Points.OrderBy(p => p.X).ToList();
            for (int i = 1; i < pts.Count; i++)
                dc.DrawLine(new Pen(s.Brush, 2), new Point(Px(pts[i - 1].X), Py(pts[i - 1].Y)), new Point(Px(pts[i].X), Py(pts[i].Y)));
        }
        var ring = new Pen(Skin.Card, 2);
        foreach (var s in named)
            foreach (var p in s.Points)
                dc.DrawEllipse(s.Brush, ring, new Point(Px(p.X), Py(p.Y)), 6, 6);

        if (_hover is { } h)
        {
            var c = new Point(Px(h.p.X), Py(h.p.Y));
            dc.DrawEllipse(null, new Pen(Skin.Ink, 2), c, 9, 9);
            Draw.Tooltip(dc, b, c, $"{h.s.Name}\n{h.p.Tip}");
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _hoverPos = e.GetPosition(this);
        (ChartPoint, ChartSeries)? best = null;
        double bestD = 18;
        foreach (var s in Series)
            foreach (var p in s.Points)
            {
                double d = Math.Sqrt(Math.Pow(Px(p.X) - _hoverPos.X, 2) + Math.Pow(Py(p.Y) - _hoverPos.Y, 2));
                if (d < bestD) { bestD = d; best = (p, s); }
            }
        if (!Equals(best, _hover)) { _hover = best; InvalidateVisual(); }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hover != null) { _hover = null; InvalidateVisual(); }
    }
}

/// <summary>
/// Every request of a run as a bar: waiting for the first token (network + queue + prefill), then decoding.
/// Overlapping requests go on separate lanes, so concurrency is visible.
/// </summary>
public sealed class TimelineChart : Control
{
    readonly List<RequestRec> _reqs;
    readonly List<int> _lane = new();
    readonly int _lanes;
    Rect _plot;
    double _t1;
    int _hover = -1;
    const double LaneH = 16, LaneGap = 6;

    public TimelineChart(List<RequestRec> reqs)
    {
        _reqs = reqs;
        var ends = new List<double>();
        foreach (var r in reqs)
        {
            int lane = ends.FindIndex(e => e <= r.StartS + 1e-4);
            if (lane < 0) { ends.Add(r.EndS); lane = ends.Count - 1; }
            else ends[lane] = r.EndS;
            _lane.Add(lane);
        }
        _lanes = Math.Max(1, ends.Count);
        Height = 64 + _lanes * (LaneH + LaneGap) + 30;
        ClipToBounds = true;
    }

    double Px(double t) => _plot.X + t / _t1 * _plot.Width;

    public override void Render(DrawingContext dc)
    {
        var b = Bounds;
        dc.FillRectangle(Skin.Card, new Rect(b.Size));
        dc.DrawText(Draw.Text("Request timeline", 14.5, Skin.Ink, FontWeight.SemiBold), new Point(4, 2));

        // Legend
        double lx = 4, ly = 26;
        foreach (var (name, brush) in new[] { ("Waiting for the first token (network + queue + prefill)", Skin.S2), ("Decoding (tokens streaming)", Skin.S1), ("Failed", Skin.Critical) })
        {
            if (name == "Failed" && !_reqs.Any(r => r.IsError)) continue;
            dc.DrawRectangle(brush, null, new Rect(lx, ly + 3, 14, 10), 2, 2);
            var t = Draw.Text(name, 12.5, Skin.Ink2);
            dc.DrawText(t, new Point(lx + 20, ly));
            lx += 20 + t.Width + 18;
        }

        if (_reqs.Count == 0) return;
        _t1 = Math.Max(0.001, _reqs.Max(r => r.EndS)) * 1.02;
        _plot = new Rect(58, 56, Math.Max(40, b.Width - 58 - 16), _lanes * (LaneH + LaneGap));

        var step = Draw.NiceStep(_t1, 8);
        var grid = new Pen(Skin.GridLine, 1);
        for (double t = 0; t <= _t1; t += step)
        {
            double px = Px(t);
            dc.DrawLine(grid, new Point(px, _plot.Y - 4), new Point(px, _plot.Bottom));
            var tt = Draw.Text(Draw.Tick(t) + " s", 12, Skin.Ink2);
            dc.DrawText(tt, new Point(px - tt.Width / 2, _plot.Bottom + 6));
        }
        for (int l = 0; l < _lanes; l++)
        {
            var lt = Draw.Text(_lanes <= 12 || l % 2 == 0 ? $"lane {l + 1}" : "", 11.5, Skin.Dim);
            dc.DrawText(lt, new Point(4, _plot.Y + l * (LaneH + LaneGap) + (LaneH - lt.Height) / 2));
        }

        for (int i = 0; i < _reqs.Count; i++)
        {
            var r = _reqs[i];
            double y = _plot.Y + _lane[i] * (LaneH + LaneGap);
            double x0 = Px(r.StartS), x2 = Math.Max(x0 + 2, Px(r.EndS));
            if (r.IsError)
            {
                dc.DrawRectangle(Skin.Critical, null, new Rect(x0, y, Math.Max(3, x2 - x0), LaneH), 3, 3);
                continue;
            }
            double x1 = r.TtftMs is double tt ? Math.Min(x2, Px(r.StartS + tt / 1000)) : x2;
            dc.DrawRectangle(Skin.S2, null, new Rect(x0, y, Math.Max(2, x1 - x0), LaneH), 3, 3);
            if (x2 - x1 > 1) dc.DrawRectangle(Skin.S1, null, new Rect(x1 + 1, y, x2 - x1 - 1, LaneH), 3, 3);
            if (i == _hover) dc.DrawRectangle(null, new Pen(Skin.Ink, 1.5), new Rect(x0 - 1, y - 1, x2 - x0 + 2, LaneH + 2), 4, 4);
        }

        if (_hover >= 0 && _hover < _reqs.Count)
        {
            var r = _reqs[_hover];
            double y = _plot.Y + _lane[_hover] * (LaneH + LaneGap);
            var tip = r.IsError
                ? $"Request {_hover + 1}: failed\n{Short(r.Error)}"
                : $"Request {_hover + 1}\nTTFT {Ui.Fmt(r.TtftMs, "ms")} · total {Ui.Fmt(r.LatencyMs, "ms")}\n{Ui.Fmt(r.Osl, "", 0)} output tokens · started at {r.StartS:0.00} s";
            Draw.Tooltip(dc, b, new Point(Px(r.StartS), y), tip);
        }
    }

    static string Short(string s) => s.Length > 90 ? s[..87] + "…" : s;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        int hit = -1;
        for (int i = 0; i < _reqs.Count; i++)
        {
            double y = _plot.Y + _lane[i] * (LaneH + LaneGap);
            double x0 = Px(_reqs[i].StartS) - 2, x2 = Math.Max(x0 + 6, Px(_reqs[i].EndS) + 2);
            if (p.Y >= y - 2 && p.Y <= y + LaneH + 2 && p.X >= x0 && p.X <= x2) { hit = i; break; }
        }
        if (hit != _hover) { _hover = hit; InvalidateVisual(); }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hover != -1) { _hover = -1; InvalidateVisual(); }
    }
}

public sealed record BarItem(string Label, double Value, string Shown);

/// <summary>
/// Horizontal bars for one measure across runs: one hue (the labels carry identity), bars from a zero baseline with
/// a rounded data end, the value at the end of each bar in text ink, and a hover tooltip.
/// </summary>
public sealed class BarChart : Control
{
    public string Title { get; set; } = "";
    public string Unit { get; set; } = "";
    public string EmptyText { get; set; } = "No runs yet.";
    public List<BarItem> Bars { get; } = new();

    const double Row = 34, Bar = 18, Top = 34;
    int _hover = -1;
    Point _hoverPos;
    double _labelW, _plotW;

    public BarChart() => ClipToBounds = true;

    protected override Size MeasureOverride(Size available) =>
        new(double.IsInfinity(available.Width) ? 600 : available.Width, Top + Math.Max(1, Bars.Count) * Row + 10);

    public override void Render(DrawingContext dc)
    {
        var b = Bounds;
        dc.FillRectangle(Skin.Card, new Rect(b.Size));
        dc.DrawText(Draw.Text(Title, 14.5, Skin.Ink, FontWeight.SemiBold), new Point(4, 2));
        if (Bars.Count == 0)
        {
            var t = Draw.Text(EmptyText, 13.5, Skin.Ink2);
            dc.DrawText(t, new Point((b.Width - t.Width) / 2, Top + 4));
            return;
        }
        _labelW = Math.Min(b.Width * 0.4, Bars.Max(x => Draw.Text(x.Label, 13, Skin.Ink).Width) + 16);
        var maxShown = Bars.Max(x => Draw.Text(x.Shown, 13, Skin.Ink).Width);
        _plotW = Math.Max(40, b.Width - _labelW - maxShown - 24);
        double max = Bars.Max(x => x.Value);
        if (max <= 0) max = 1;
        var baseline = new Pen(Skin.GridLine, 1);
        dc.DrawLine(baseline, new Point(_labelW, Top - 4), new Point(_labelW, Top + Bars.Count * Row - 4));
        for (int i = 0; i < Bars.Count; i++)
        {
            var it = Bars[i];
            double y = Top + i * Row;
            var lt = Draw.Text(it.Label, 13, Skin.Ink);
            dc.DrawText(lt, new Point(_labelW - lt.Width - 10, y + (Bar - lt.Height) / 2));
            double w = Math.Max(2, it.Value / max * _plotW);
            var brush = i == _hover ? Skin.S1Hover : Skin.S1;
            // Rounded data end, square at the baseline.
            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                double r = Math.Min(4, w / 2), x0 = _labelW + 1, x1 = _labelW + 1 + w;
                ctx.BeginFigure(new Point(x0, y), true);
                ctx.LineTo(new Point(x1 - r, y));
                ctx.ArcTo(new Point(x1, y + r), new Size(r, r), 0, false, SweepDirection.Clockwise);
                ctx.LineTo(new Point(x1, y + Bar - r));
                ctx.ArcTo(new Point(x1 - r, y + Bar), new Size(r, r), 0, false, SweepDirection.Clockwise);
                ctx.LineTo(new Point(x0, y + Bar));
                ctx.EndFigure(true);
            }
            dc.DrawGeometry(brush, null, geo);
            var vt = Draw.Text(it.Shown, 13, Skin.Ink);
            dc.DrawText(vt, new Point(_labelW + w + 8, y + (Bar - vt.Height) / 2));
        }
        if (_hover >= 0 && _hover < Bars.Count)
            Draw.Tooltip(dc, b, _hoverPos, $"{Bars[_hover].Label}\n{Bars[_hover].Shown}");
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        _hoverPos = e.GetPosition(this);
        int i = (int)Math.Floor((_hoverPos.Y - Top + (Row - Bar) / 2) / Row);
        int hit = i >= 0 && i < Bars.Count ? i : -1;
        if (hit != _hover) { _hover = hit; InvalidateVisual(); }
        else if (hit >= 0) InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hover != -1) { _hover = -1; InvalidateVisual(); }
    }
}
