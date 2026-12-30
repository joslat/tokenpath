using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using InferenceLabs.Calculator.Guide;
using InferenceLabs.Calculator.ViewModels;
using InferenceSizer.Core;
using static InferenceLabs.Calculator.Guide.Fmt;

namespace InferenceLabs.Calculator.Views;

/// <summary>Draws the current step to scale, so that a change of input is a change of shape.</summary>
public class StepPicture : Control
{
    public static readonly StyledProperty<Sizing?> SizingProperty = AvaloniaProperty.Register<StepPicture, Sizing?>(nameof(Sizing));
    public static readonly StyledProperty<Step?> StepProperty = AvaloniaProperty.Register<StepPicture, Step?>(nameof(Step));
    public static readonly StyledProperty<bool> HideAnswerProperty = AvaloniaProperty.Register<StepPicture, bool>(nameof(HideAnswer));
    public Sizing? Sizing { get => GetValue(SizingProperty); set => SetValue(SizingProperty, value); }
    public Step? Step { get => GetValue(StepProperty); set => SetValue(StepProperty, value); }
    public bool HideAnswer { get => GetValue(HideAnswerProperty); set => SetValue(HideAnswerProperty, value); }

    static StepPicture() => AffectsRender<StepPicture>(SizingProperty, StepProperty, HideAnswerProperty);

    // The picture keeps a light ground in both themes, so its colours always read the same.
    static readonly IBrush Ground = Brush.Parse("#F1F7E6"), Ink = Brush.Parse("#0B0E0A"), Soft = Brush.Parse("#566052"), Paper = Brushes.White, Bright = Brush.Parse("#76B900"),
        Memory = Colours.Of(Unit.Memory), Speed = Colours.Of(Unit.Speed), Time = Colours.Of(Unit.Time), Count = Colours.Of(Unit.Count), Hot = Colours.Of(Unit.Money);
    static readonly IPen InkPen = new Pen(Ink, 2), HotDash = new Pen(Hot, 2, new DashStyle([4, 3], 0)), InkDash = new Pen(Ink, 1.5, new DashStyle([4, 3], 0)), SoftDash = new Pen(Soft, 1, new DashStyle([3, 4], 0));

    DrawingContext _c = null!;
    double _w, _h;
    const double L = 18;
    double R => _w - 18;

    void Box(double x, double y, double w, double h, IBrush? fill, IPen? pen = null, double radius = 0) =>
        _c.DrawRectangle(fill, pen, new Rect(x, y, Math.Max(0, w), Math.Max(0, h)), radius, radius);
    void Line(double x1, double y1, double x2, double y2, IPen pen) => _c.DrawLine(pen, new Point(x1, y1), new Point(x2, y2));
    /// <summary>Text with its top at y. Align: 0 left, 0.5 centre, 1 right of x.</summary>
    void Text(double x, double y, string text, IBrush? brush = null, double align = 0, double size = 14)
    {
        var f = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Inter", FontStyle.Normal, FontWeight.SemiBold), size, brush ?? Ink);
        _c.DrawText(f, new Point(Math.Clamp(x - f.Width * align, 4, Math.Max(4, _w - f.Width - 4)), y));
    }
    static double Nice(double v)
    {
        var p = Math.Pow(10, Math.Floor(Math.Log10(v)));
        return new[] { 1, 1.5, 2, 3, 4, 5, 7.5, 10 }.First(x => x * p >= v * .999999) * p;
    }
    static int Scale(double count, double most)
    {
        for (var p = 1; ; p *= 10) foreach (var u in new[] { 1, 2, 5 }) if (count / (u * p) <= most) return u * p;
    }
    static double Fraction(double v) => Math.Clamp(v, 0, 1);

    public override void Render(DrawingContext context)
    {
        _c = context; (_w, _h) = (Bounds.Width, Bounds.Height);
        Box(0, 0, _w, _h, Ground, null, 10);
        if (Sizing is not { } s || Step is null || _w < 60) return;
        using var _ = context.PushClip(new Rect(0, 0, _w, _h));
        switch (Step.Id)
        {
            case StepId.Weights: DrawWeights(s); break;
            case StepId.Kv: DrawKv(s); break;
            case StepId.Fit: DrawFit(s); break;
            case StepId.Prefill: DrawLanes(s, s.PrefillWithAttention * 1000, s.W.TtftTarget * 1000, Count, false, "Solid: reading the prompt, attention included"); break;
            case StepId.Decode: DrawLanes(s, s.DecodeFloorMs, s.W.ItlTargetMs, Memory, true, "Solid: one token. Pale: the next ones"); break;
            case StepId.Drafting: DrawDrafting(s); break;
            case StepId.Peak: DrawPeak(s); break;
            case StepId.InFlight: DrawInFlight(s); break;
            case StepId.Copies: DrawCopies(s); break;
            case StepId.Servers: DrawServers(s); break;
            case StepId.Cost: DrawCost(s); break;
        }
    }

    void DrawWeights(Sizing s)
    {
        double billions = s.W.Model.TotalB, bits = s.W.Weights.Bytes * 8, top = 38, bottom = _h - 36, row = (bottom - top) / 16;
        double width = (R - L) * billions / Nice(billions * 1.05), step = Nice(billions / 16), cell = width * step / billions;
        Box(L, top, width, bottom - top, null, SoftDash);
        for (double y = 0; y < bits; y++)
        {
            var f = Math.Min(1, bits - y);
            for (double x = 0; x < width - .5; x += cell)
                Box(L + x + .7, bottom - (y + f) * row + .7, Math.Min(cell, width - x) - 1.4, row * f - 1.4, Memory, null, 1);
        }
        Text(L, 12, $"Height: {N(bits, 1)} bits per number");
        if (bits < 16) Text(L + 8, top + 6, "BF16 would fill this box", Soft);
        Text(L, _h - 27, $"Width: {N(billions)} billion numbers");
    }

    void DrawKv(Sizing s)
    {
        var m = s.W.Model;
        int cards = Math.Min(m.Layers, 26), heads = Math.Min(m.KvHeads, 16);
        double dx = 6, dy = 4, cell = Math.Min(42, (R - L - cards * dx - 16) / heads), ch = s.W.Kv.Bytes > 1 ? 40 : 20;
        double w = heads * cell + 14, h = ch * 2 + 22, y0 = _h - 58 - h;
        for (var i = cards - 1; i > 0; i--) Box(L + i * dx, y0 - i * dy, w, h, Paper, new Pen(Memory, .7), 6);
        Box(L, y0, w, h, Paper, new Pen(Memory, 2.5), 6);
        for (var r = 0; r < 2; r++)
            for (var i = 0; i < heads; i++)
            {
                double x = L + 8 + i * cell, y = y0 + 8 + r * (ch + 6);
                Box(x, y, cell - 3, ch, r == 0 ? Memory : Speed, null, 3);
                Text(x + (cell - 3) / 2, y + ch / 2 - 9, r == 0 ? "K" : "V", Paper, .5);
            }
        Text(L, 12, $"One token, {m.Layers} layers deep");
        Text(L, _h - 48, $"Front card: one layer with {m.KvHeads} KV heads.");
        Text(L, _h - 28, $"Each box: {m.HeadDim} numbers of {N(s.W.Kv.Bytes)} byte{(s.W.Kv.Bytes > 1 ? "s" : "")}");
    }

    void DrawFit(Sizing s)
    {
        // The same reserve as the formula: 10% for the runtime, and on a desktop card the share Windows and vLLM keep.
        double kept = 1 - Sizing.UsableMemory + (s.Desktop ? Sizing.DesktopReserveGb * s.W.Tp / s.CopyMemoryGb : 0);
        double top = 36, bottom = _h - 32, h = bottom - top, w = R - L, reserve = Fraction(kept) * h;
        // Weights that don't fit beside the reserve fill the rest and say by how much they're over, so the reserve stays visible.
        double over = s.WeightsGb - s.UsableGb, weights = Math.Min(Fraction(s.WeightsGb / s.CopyMemoryGb) * h, h - reserve), free = Math.Max(0, h - reserve - weights);
        Box(L, top, w, h, Paper);
        Box(L, top, w, reserve, Brush.Parse("#C6D3B4"));
        Text(L + 8, top + reserve / 2 - 9, s.Desktop ? $"10% for the runtime, {N(Sizing.DesktopReserveGb * s.W.Tp)} GB for the desktop" : "10% kept for the runtime");
        Box(L, bottom - weights, w, weights, Memory);
        if (weights > 22) Text(L + 10, bottom - weights / 2 - 9, over > 0 ? $"Weights {N(s.WeightsGb)} GB: {N(over)} GB more than fits" : $"Weights {N(s.WeightsGb)} GB", Paper);
        if (s.RequestsThatFit > 0 && free > 4)
        {
            int unit = Scale(s.RequestsThatFit, Math.Max(12, w * free / 130)), n = Math.Max(1, s.RequestsThatFit / unit);
            int cols = Math.Clamp((int)Math.Ceiling(Math.Sqrt(n * w / free)), 1, n), rows = (n + cols - 1) / cols, used = (int)Math.Ceiling(s.InFlightPerCopy / unit);
            double cw = w / cols, ch = free / rows;
            for (var i = 0; i < n; i++)
                Box(L + i % cols * cw + 1.5, top + reserve + i / cols * ch + 1.5, cw - 3, ch - 3, i < used ? Count : null, new Pen(Count, .8), 2);
            Text(R, 12, HideAnswer ? "Each small box: some requests" : unit == 1 ? "Each small box: one request" : $"Each small box: {unit} requests", Count, 1);
        }
        for (var i = 1; i < s.W.Tp; i++) Line(L + w * i / s.W.Tp, top, L + w * i / s.W.Tp, bottom, InkDash);
        Box(L, top, w, h, null, new Pen(Ink, 3), 3);
        Text(L, 12, $"One copy: {s.W.Tp} × {s.W.Gpu.Name}, {N(s.CopyMemoryGb)} GB");
        Text(L, _h - 25, s.RequestsThatFit > 0 ? "Filled boxes: requests in flight at peak" + (s.W.Tp > 1 ? ". Dashed: split between GPUs" : "") : "No room for requests", s.RequestsThatFit > 0 ? Ink : Hot);
    }

    /// <summary>Height is GPUs, width is time, so the area is the work. More GPUs make it taller and shorter in time.</summary>
    void DrawLanes(Sizing s, double ms, double target, IBrush brush, bool repeat, string caption)
    {
        double max = Nice(Math.Max(ms, target) * 1.12), b = _h - 50, lane = (b - 56) / 8, h = lane * s.W.Tp;
        double X(double t) => L + (R - L) * t / max;
        string T(double t) => t >= 99.5 ? N(t / 1000) + " s" : N(t) + " ms";
        Box(L, b - lane * 8, R - L, lane * 8, null, SoftDash);
        if (repeat)
            using (_c.PushOpacity(.25))
                for (var t = ms; t < max && t / ms < 100; t += ms) Box(X(t) + 1, b - h, Math.Min(X(t + ms), R) - X(t) - 2, h, brush);
        for (var i = 0; i < s.W.Tp; i++) Box(L, b - lane * (i + 1) + 1, Math.Max(3, X(ms) - L), lane - 2, brush, null, 2);
        Line(L, b, R, b, InkPen);
        Line(X(target), 32, X(target), b + 5, HotDash);
        Text(X(target), 10, "target " + T(target), Hot, .5);
        Text(L, b - h - 21, Count(s.W.Tp, "GPU", "GPUs working together"));
        Text(L, b + 5, HideAnswer ? "?" : T(ms), Time, 0, 16);
        Text(R, b + 6, T(max), null, 1);
        Text(L, b + 27, caption);
        static string Count(int n, string one, string many) => n == 1 ? "1 " + one : $"{n} {many}";
    }

    void DrawDrafting(Sizing s)
    {
        const int units = 6;
        double kept = s.W.TokensKept, draft = s.W.GuessCostPercent / 100 * s.W.TokensDrafted;
        int d = (int)s.W.TokensDrafted;
        double X(double v) => L + (R - L) * v / units;
        Text(L, 12, "Without: one token per step");
        for (var i = 0; i < units; i++) Box(X(i) + 1, 34, X(1) - L - 2, 26, Soft, null, 5);
        Text(L, 78, $"With: draft {d}, keep {N(kept, 1)}");
        for (double c = 0; c + s.DraftStepCost <= units + .01; c += s.DraftStepCost)
        {
            double a = X(c), e = X(c + draft), z = X(c + s.DraftStepCost), f = (z - a) / (d + 1);
            Box(a, 100, e - a, 12, Hot); Box(e + 1, 100, z - e - 2, 12, Speed);
            for (var i = 0; i <= d; i++)
            {
                Box(a + i * f + 1, 118, f - 2, 26, null, new Pen(Hot, 1), 4);
                if (Fraction(kept - i) is > 0 and var p) Box(a + i * f + 1, 118, (f - 2) * p, 26, Bright, null, 4);
            }
        }
        Text(L, 156, "Red: drafting. Blue: one check by the big model.");
        Text(L, 176, "Green: tokens kept. Empty: thrown away.");
        Line(L, 208, R, 208, InkPen);
        for (var i = 0; i <= units; i++) Line(X(i), 203, X(i), 213, InkPen);
        Text(L, 218, "Time, in normal decode steps");
    }

    void DrawPeak(Sizing s)
    {
        double mean = s.W.AverageLoad, sd = Math.Sqrt(mean), b = _h - 46;
        int from = Math.Max(0, (int)(mean - 3.6 * sd)), to = (int)Math.Ceiling(mean + 4.2 * sd) + 1, group = Math.Max(1, (to - from) / 120);
        double bw = (R - L) / ((to - from) / group + 1), max = Sizing.Poisson(mean, (int)mean);
        double X(double k) => L + (k - from) / group * bw;
        for (var k = from; k <= to; k += group)
            Box(X(k) + .5, b - (b - 64) * Sizing.Poisson(mean, k) / max, bw - 1, (b - 64) * Sizing.Poisson(mean, k) / max, !HideAnswer && k > s.Peak ? Hot : Speed);
        Line(L, b, R, b, InkPen);
        Line(X(mean) + bw / 2, 40, X(mean) + bw / 2, b, InkDash);
        Text(X(mean) + bw / 2, 18, "average " + N(mean), null, .5);
        if (!HideAnswer) { Line(X(s.Peak) + bw, 58, X(s.Peak) + bw, b, new Pen(Hot, 2)); Text(X(s.Peak) + bw, b + 4, "size here: " + N(s.Peak, 0), Hot, .5); }
        Text(L, b + 23, HideAnswer ? "Requests arriving in one second" : "Requests arriving in one second. Red: the busiest 5%", Soft);
    }

    void DrawInFlight(Sizing s)
    {
        double w = (R - L) * s.StaySeconds / Nice(s.StaySeconds * 1.02), top = 38, b = _h - 52, h = b - top;
        int unit = Scale(s.InFlight, Math.Max(20, w * h / 80)), n = Math.Max(1, (int)Math.Round(s.InFlight / unit)), cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(n * w / h))), rows = (n + cols - 1) / cols;
        double cw = w / cols, ch = h / rows, r = Math.Clamp(Math.Min(cw, ch) * .36, 1.4, 7);
        Box(L, top, w, h, Paper, InkPen);
        using (_c.PushOpacity(.45)) Box(L, top, w * s.W.TtftTarget / s.StaySeconds, h, Brush.Parse("#F0C050"));
        for (var i = 0; i < n; i++) _c.DrawEllipse(Count, null, new Point(L + (i / rows + .5) * cw, b - (i % rows + .5) * ch), r, r);
        Text(L, 13, $"Height: {N(s.Peak, 0)} arrive per second");
        Text(R, 13, HideAnswer ? "The area is the answer" : unit == 1 ? "Each dot: one request" : $"Each dot: {unit} requests", Count, 1);
        Text(L, b + 6, $"Width: each one stays {N(s.StaySeconds, 1)} s");
        Text(L, b + 26, "Yellow strip: waiting for the first token", Time);
    }

    void DrawCopies(Sizing s)
    {
        int n = Math.Min(s.Copies, 60), cols = n > 24 ? 12 : Math.Clamp(n, 6, 8), rows = (n + cols - 1) / cols;
        double gap = 6, cw = Math.Min(90, (R - L - gap * (cols - 1)) / cols), h = Math.Min(130, (_h - 80 - gap * rows) / rows);
        for (var i = 0; i < n; i++)
        {
            double x = L + i % cols * (cw + gap), y = 40 + i / cols * (h + gap), f = Fraction((s.Peak - i * s.W.CopyLoad) / s.W.CopyLoad);
            Box(x, y, cw, h, Paper, null, 4);
            Box(x, y + h * (1 - f), cw, h * f, Speed, null, 4);
            Box(x, y, cw, h, null, InkPen, 4);
        }
        Text(L, 13, $"Pour {N(s.Peak, 0)} req/s into buckets of {N(s.W.CopyLoad)}");
        Text(L, _h - 27, HideAnswer ? "Count the buckets" : s.Copies > n ? $"{N(s.Copies, 0)} copies ({n} shown)" : Fmt.Count(s.Copies, "copy", "copies"));
    }

    void DrawServers(Sizing s)
    {
        // A desktop card: one PC per copy, with its own card or cards, not an 8-GPU server.
        int slots = s.ServerGpus, n = Math.Min(s.Servers, 12), cols = n > 8 ? 4 : n > 3 ? (n + 1) / 2 : n, rows = (n + cols - 1) / cols, per = slots / s.W.Tp;
        double gap = 12, w = Math.Min(330, (R - L - gap * (cols - 1)) / cols), h = Math.Min(150, (_h - 72 - gap * rows) / rows), g = (w - 12) / slots;
        for (var i = 0; i < n; i++)
        {
            double x = L + i % cols * (w + gap), y = 38 + i / cols * (h + gap);
            Box(x, y, w, h, Paper, InkPen, 6);
            for (var c = 0; c < per; c++)
            {
                var on = i * per + c < s.Copies;
                Box(x + 6 + c * s.W.Tp * g + 1.5, y + 7, s.W.Tp * g - 3, h - 14, on ? Count : null, on ? null : SoftDash, 5);
                for (var q = 1; q < s.W.Tp; q++) Line(x + 6 + (c * s.W.Tp + q) * g, y + 12, x + 6 + (c * s.W.Tp + q) * g, y + h - 12, new Pen(on ? Paper : Soft, 1));
            }
        }
        string one = s.Desktop ? "PC" : "server", many = s.Desktop ? "PCs" : "servers";
        Text(L, 12, s.Desktop ? $"One box: a PC with {Fmt.Count(slots, "GPU", "GPUs")}. One solid block: a copy on {Fmt.Count(s.W.Tp, "GPU", "GPUs")}"
            : $"One box: a server with 8 GPUs. One solid block: a copy on {Fmt.Count(s.W.Tp, "GPU", "GPUs")}");
        Text(L, _h - 27, HideAnswer ? "Count the boxes" : s.Servers > n ? $"{N(s.Servers, 0)} {many} ({n} shown)" : Fmt.Count(s.Servers, one, many));
    }

    void DrawCost(Sizing s)
    {
        double r = Math.Min(92, (_h - 80) / 2), a = s.W.BusyPercent / 100 * 2 * Math.PI;
        var centre = new Point(L + r + 6, _h / 2 + 2);
        _c.DrawEllipse(Brush.Parse("#E8C4B4"), null, centre, r, r);
        if (s.W.BusyPercent >= 99.9) _c.DrawEllipse(Speed, null, centre, r, r);
        else
        {
            var g = new StreamGeometry();
            using (var p = g.Open())
            {
                p.BeginFigure(centre, true);
                p.LineTo(new Point(centre.X, centre.Y - r));
                p.ArcTo(new Point(centre.X + r * Math.Sin(a), centre.Y - r * Math.Cos(a)), new Size(r, r), 0, a > Math.PI, SweepDirection.Clockwise);
                p.EndFigure(true);
            }
            _c.DrawGeometry(Speed, null, g);
        }
        _c.DrawEllipse(null, new Pen(Ink, 3), centre, r, r);
        Text(L, 12, "One GPU-hour");
        Text(centre.X, _h - 27, $"{N(s.W.BusyPercent)}% busy", null, .5);

        double left = centre.X + r + 30, jars = s.MillionTokensPerGpuHour;
        int n = Math.Clamp((int)Math.Ceiling(jars - 1e-9), 1, 40), cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(n * (R - left) / (_h - 90)))), rows = (n + cols - 1) / cols;
        double cw = Math.Min(104, (R - left) / cols), ch = Math.Min(170, (_h - 86) / rows);
        for (var i = 0; i < n; i++)
        {
            double x = left + i % cols * cw, y = 40 + i / cols * ch, f = Fraction(jars - i);
            Box(x, y, cw - 8, ch - 8, Paper, null, 4);
            Box(x, y + (ch - 8) * (1 - f), cw - 8, (ch - 8) * f, Memory, null, 4);
            Box(x, y, cw - 8, ch - 8, null, InkPen, 4);
        }
        Text(left, 12, "Jars of 1M output tokens");
        Text(left, _h - 27, $"{N(jars)} jars for ${N(s.W.PricePerGpuHour)}{(jars > 40 ? " (40 shown)" : "")}");
    }
}
