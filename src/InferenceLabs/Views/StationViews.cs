using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;

namespace InferenceLabs;

/// <summary>
/// The lab's stack, top to bottom (AIPerf down to GPU memory). A layer lights up once a station that works on it is done;
/// the layers of the station you point at are outlined. Drawn to scale of nothing: it's a map, not a chart.
/// </summary>
public sealed class StackDiagram : Control
{
    const double RowH = 40, Gap = 5;
    readonly LabContext _ctx;
    public HashSet<string> Lit { get; } = new();
    public HashSet<string> Outlined { get; } = new();
    /// <summary>For each layer, the numbers of the stations that work on it.</summary>
    public Dictionary<string, List<int>> Stations { get; } = new();

    public StackDiagram(LabContext ctx)
    {
        _ctx = ctx;
        Height = ctx.Lab.Stack.Count * (RowH + Gap) + 22;
        MinWidth = 380;
    }

    public override void Render(DrawingContext dc)
    {
        double w = Bounds.Width, y = 0;
        var layers = _ctx.Lab.Stack;
        dc.DrawText(Draw.Text("requests go down ↓", 11.5, Skin.Dim), new Point(4, y));
        var up = Draw.Text("↑ tokens come back up", 11.5, Skin.Dim);
        dc.DrawText(up, new Point(w - up.Width - 4, y));
        y += 20;
        foreach (var l in layers)
        {
            bool lit = Lit.Contains(l.Id), focus = Outlined.Contains(l.Id);
            var r = new Rect(0, y, w, RowH);
            dc.DrawRectangle(lit ? Skin.CardHi : Skin.Panel, new Pen(focus ? Skin.G : lit ? Skin.Nv : Skin.Line, focus ? 2.5 : lit ? 1.5 : 1), r, 9, 9);
            if (lit) dc.FillRectangle(Skin.Nv, new Rect(0, y + 6, 4, RowH - 12));
            var mark = Draw.Text(lit ? "✓" : "○", 14, lit ? Skin.G : Skin.Dim, FontWeight.Bold);
            dc.DrawText(mark, new Point(14, y + (RowH - mark.Height) / 2));
            var name = Draw.Text(_ctx.Prose(l.Name), 14.5, lit ? Skin.Ink : Skin.Soft, FontWeight.SemiBold);
            dc.DrawText(name, new Point(38, y + (RowH - name.Height) / 2));
            var st = Stations.TryGetValue(l.Id, out var ns) && ns.Count > 0 ? "station " + string.Join(" · ", ns) : "";
            var stT = Draw.Text(st, 11.5, focus ? Skin.G : Skin.Dim);
            dc.DrawText(stT, new Point(w - stT.Width - 12, y + (RowH - stT.Height) / 2));
            double descX = 38 + Math.Max(name.Width, 170) + 16, room = w - stT.Width - 28 - descX;
            if (room > 80)
            {
                var desc = Draw.Text(Fit(l.Desc, room, 12.5), 12.5, Skin.Dim);
                dc.DrawText(desc, new Point(descX, y + (RowH - desc.Height) / 2));
            }
            y += RowH + Gap;
        }
    }

    static string Fit(string s, double width, double size)
    {
        while (s.Length > 4 && Draw.Text(s, size, Skin.Dim).Width > width) s = s[..^5] + "…";
        return s;
    }
}

/// <summary>One station of a lab: its header above the steps, its teaching and its done-mark below them.</summary>
public sealed class StationBlock
{
    readonly LabContext _ctx;
    readonly Action _changed;
    readonly Border _dot = new() { Width = 34, Height = 34, CornerRadius = new CornerRadius(17), VerticalAlignment = VerticalAlignment.Top };
    readonly TextBlock _dotText = new() { FontSize = 15, FontWeight = FontWeight.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _state = Ui.T("", 13.5, Skin.Soft, wrap: false);
    readonly Button _mark;

    public SectionDef Def { get; }
    public int Number { get; }
    public Control Header { get; }
    public Control Footer { get; }
    public CurvePanel? Curve { get; }

    public StationBlock(SectionDef def, int number, LabContext ctx, Action changed, Action<HashSet<string>> focus)
    {
        Def = def; Number = number; _ctx = ctx; _changed = changed;
        _dot.Child = _dotText;
        _dotText.Text = number.ToString(CultureInfo.InvariantCulture);

        var chips = new WrapPanel();
        foreach (var id in def.Layers)
        {
            var l = ctx.Lab.Stack.FirstOrDefault(x => x.Id == id);
            if (l == null) continue;
            var p = Ui.Pill(ctx.Prose(l.Name), Skin.Soft, Skin.Line);
            if (l.Name.Contains("{{") && p.Child is TextBlock pt) ctx.ParamsChanged += () => pt.Text = ctx.Prose(l.Name); // "OpenAI API :{{port}}"
            p.Margin = new Thickness(0, 0, 6, 0);
            ToolTip.SetTip(p, l.Desc);
            chips.Children.Add(p);
        }
        var title = Ui.V(6,
            Ui.H(10, Ui.T($"Station {number}", 13, Skin.Nv, FontWeight.Bold, wrap: false), _state),
            Ui.T(def.Title, 24, Skin.Ink, FontWeight.SemiBold),
            chips);
        var head = new DockPanel();
        DockPanel.SetDock(_dot, Dock.Left);
        _dot.Margin = new Thickness(0, 4, 14, 0);
        head.Children.Add(_dot);
        head.Children.Add(title);

        var parts = Ui.V(10, head, ctx.Rich(def.Intro, 15.5, Skin.Soft));
        if (def.Fundamental is { } f)
            parts.Children.Add(Ui.Card(Ui.V(4,
                Ui.T("The fundamental · " + f.Title, 13.5, Skin.G, FontWeight.SemiBold),
                ctx.Rich(f.Text, 15, Skin.Ink)), 14, Skin.Panel));
        var headBox = new Border { Child = parts, Padding = new Thickness(0, 14, 0, 0) };
        headBox.PointerEntered += (_, _) => focus(def.Layers.ToHashSet());
        headBox.PointerExited += (_, _) => focus(new HashSet<string>());
        Header = headBox;

        var foot = Ui.V(10);
        if (def.Panel == "curve" && ctx.Lab.Curve != null)
        {
            Curve = new CurvePanel(ctx, ctx.Lab.Curve);
            foot.Children.Add(Curve);
        }
        if (def.See.Length > 0)
        {
            var see = new SelectableTextBlock { Text = def.See, FontFamily = Skin.Mono, FontSize = 12.5, Foreground = Skin.CodeInk, TextWrapping = TextWrapping.Wrap };
            foot.Children.Add(Ui.Card(Ui.V(6,
                Ui.H(8, Ui.T("You should see something like this", 13.5, Skin.Soft, FontWeight.SemiBold, wrap: false), Ui.T("illustrative, from an RTX 3070: your numbers will differ", 12, Skin.Dim, wrap: false)),
                see), 14, Skin.Code));
        }
        if (def.Highlight.Length > 0)
            foot.Children.Add(Ui.Bullet(Ui.T("★", 14, Skin.G, FontWeight.Bold, wrap: false), ctx.Rich(def.Highlight, 15, Skin.Ink)));
        if (def.Fix.Length > 0)
            foot.Children.Add(Ui.Bullet(Ui.T("If it breaks", 13.5, Skin.Amb, FontWeight.SemiBold, wrap: false), ctx.Rich(def.Fix, 14.5, Skin.Soft)));
        if (def.Quiz is { } q) foot.Children.Add(QuizCard(q));
        if (def.Prompt.Length > 0) foot.Children.Add(PromptCard(def.Prompt));

        _mark = Ui.Btn("Mark station done", Toggle);
        var bar = Ui.H(12, _mark, Ui.T("A station is done when each of its steps has run successfully, or when you mark it.", 12.5, Skin.Dim));
        foot.Children.Add(bar);
        Footer = new Border { Child = foot, Padding = new Thickness(0, 4, 0, 10), BorderBrush = Skin.Line, BorderThickness = new Thickness(0, 0, 0, 1) };
        Paint();
    }

    Control QuizCard(QuizDef q)
    {
        var answer = _ctx.Rich(q.A, 15, Skin.Ink);
        answer.IsVisible = false;
        Button? show = null;
        show = Ui.Btn("Show the answer", () =>
        {
            answer.IsVisible = !answer.IsVisible;
            show!.Content = answer.IsVisible ? "Hide the answer" : "Show the answer";
        });
        return Ui.Card(Ui.V(8,
            Ui.T("Check yourself", 13.5, Skin.Insight, FontWeight.SemiBold),
            _ctx.Rich(q.Q, 16, Skin.Ink),
            Ui.T("Answer it out loud first, then check.", 12.5, Skin.Dim),
            show, answer), 16);
    }

    Control PromptCard(string prompt)
    {
        // The prompt names parameters ({{levels}}): it shows, and copies, the current values.
        string Filled() => _ctx.Expand(prompt, "{{run_dir}}");
        var text = new SelectableTextBlock { Text = Filled(), FontFamily = Skin.Mono, FontSize = 12.5, Foreground = Skin.CodeInk, TextWrapping = TextWrapping.Wrap, IsVisible = false };
        if (prompt.Contains("{{")) _ctx.ParamsChanged += () => text.Text = Filled();
        Button? toggle = null;
        toggle = Ui.Btn("Show", () => { text.IsVisible = !text.IsVisible; toggle!.Content = text.IsVisible ? "Hide" : "Show"; });
        var copy = Ui.Btn("Copy prompt", () => _ = TopLevel.GetTopLevel(Footer)?.Clipboard?.SetTextAsync(Filled()));
        return Ui.Card(Ui.V(8,
            Ui.H(10, Ui.T("Prefer an IDE agent? This station as a prompt", 13.5, Skin.Soft, FontWeight.SemiBold, wrap: false), toggle, copy),
            text), 14, Skin.Panel);
    }

    void Toggle()
    {
        var nb = _ctx.Notebook;
        if (nb.Stations.GetValueOrDefault(Def.Title)) nb.Stations.Remove(Def.Title);
        else nb.Stations[Def.Title] = true;
        nb.Save();
        _changed();
        _ctx.App.RaiseProgressChanged(); // the route and the sidebar count marked stations as done
    }

    public bool StepsDone => Def.Steps.Where(s => !s.Optional).All(s => _ctx.Notebook.Settled(s.Id));
    public bool Marked => _ctx.Notebook.Stations.GetValueOrDefault(Def.Title);
    public bool Done => StepsDone || Marked;

    public void Paint()
    {
        bool steps = StepsDone, marked = Marked;
        int ran = Def.Steps.Count(s => _ctx.Notebook.Settled(s.Id));
        _dot.Background = steps || marked ? Skin.Nv : Skin.Line;
        _dotText.Foreground = steps || marked ? Skin.OnNv : Skin.Ink;
        _state.Text = steps ? "✓ done: every step has run or was skipped here" : marked ? "✓ marked done" : $"{ran} of {Def.Steps.Count} steps run";
        _state.Foreground = steps || marked ? Skin.GoodText : Skin.Soft;
        _mark.Content = marked ? "Unmark station" : "Mark station done";
        _mark.IsVisible = !steps || marked;
    }
}

/// <summary>
/// The throughput–latency curve of a concurrency sweep, with targets you can move: where the knee is, what one
/// instance can sell inside the targets, and the sentence to say. Reads the lab's latest sweep by itself; you can
/// also paste lines (from an IDE agent's run) or look at a labelled sample.
/// </summary>
public sealed class CurvePanel : Border
{
    const string SampleCsv = "1,25,6.0,166\n2,28,6.5,307\n4,35,7.2,555\n8,55,8.8,909\n16,95,12.5,1280\n32,210,21.0,1523";
    const string PasteKey = "curve_paste";
    readonly LabContext _ctx;
    readonly CurveDef _def;
    readonly StackPanel _body = new() { Spacing = 12 };
    readonly TextBox _itl = new() { Width = 90, FontFamily = Skin.Mono };
    readonly TextBox _ttft = new() { Width = 90, FontFamily = Skin.Mono };
    readonly TextBox _paste = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontFamily = Skin.Mono, FontSize = 12.5, MinHeight = 110, PlaceholderText = "concurrency,ttft_ms,itl_ms,tokens_per_s\none line per level, no header" };
    readonly StackPanel _sources = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    string _source = "";

    sealed record Pt(int C, double Ttft, double Itl, double Tps, double? Rps);

    public CurvePanel(LabContext ctx, CurveDef def)
    {
        _ctx = ctx; _def = def;
        _itl.Text = ctx.Param(def.ItlSlo);
        _ttft.Text = ctx.Param(def.TtftSlo);
        _paste.Text = ctx.Notebook.Params.GetValueOrDefault(PasteKey, "");
        _itl.TextChanged += (_, _) => Paint();
        _ttft.TextChanged += (_, _) => Paint();
        _paste.TextChanged += (_, _) =>
        {
            var t = _paste.Text ?? "";
            if (t.Trim().Length == 0) ctx.Notebook.Params.Remove(PasteKey); else ctx.Notebook.Params[PasteKey] = t;
            ctx.Notebook.Save();
            Paint();
        };
        Background = Skin.Card;
        BorderBrush = Skin.Nv;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(14);
        Padding = new Thickness(18, 14);
        Child = Ui.V(12,
            Ui.H(10, Ui.T("Your curve", 20, Skin.Ink, FontWeight.SemiBold, wrap: false), Ui.T("throughput against latency, from the sweep", 13.5, Skin.Dim, wrap: false)),
            _sources,
            Ui.H(18,
                Ui.H(8, Ui.T("ITL target (ms)", 13.5, Skin.Soft, wrap: false), _itl),
                Ui.H(8, Ui.T("TTFT target (ms)", 13.5, Skin.Soft, wrap: false), _ttft),
                Ui.T("Move a target: the knee follows. The lab's parameters stay as they are.", 12.5, Skin.Dim, wrap: false)),
            _body);
        ctx.RunCompleted += id => { if (id == def.Step) Refresh(); };
        Refresh();
    }

    List<Pt> Yours() =>
        _ctx.LatestSweep(_def.Step)
            .Where(r => r.Concurrency is > 0)
            .Select(r => new Pt(r.Concurrency!.Value, r.Get("time_to_first_token", "p50") ?? double.NaN, r.Get("inter_token_latency", "p50") ?? double.NaN,
                                r.Get("output_token_throughput") ?? double.NaN, r.Get("request_throughput")))
            .Where(p => !double.IsNaN(p.Itl) && !double.IsNaN(p.Tps))
            .OrderBy(p => p.C).ToList();

    static List<Pt> Parse(string text)
    {
        var list = new List<Pt>();
        foreach (var raw in text.Split('\n'))
        {
            var f = raw.Trim().Split(',', StringSplitOptions.TrimEntries);
            if (f.Length < 4) continue;
            if (!int.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var c) || c <= 0) continue;
            if (!double.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var ttft)) continue;
            if (!double.TryParse(f[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var itl)) continue;
            if (!double.TryParse(f[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var tps)) continue;
            list.Add(new Pt(c, ttft, itl, tps, null));
        }
        return list.OrderBy(p => p.C).GroupBy(p => p.C).Select(g => g.Last()).ToList();
    }

    public void Refresh()
    {
        var yours = Yours();
        if (_source == "" || (_source == "yours" && yours.Count == 0)) _source = yours.Count > 0 ? "yours" : Parse(_paste.Text ?? "").Count > 0 ? "pasted" : "sample";
        _sources.Children.Clear();
        void Src(string id, string label, bool enabled)
        {
            var b = Ui.Btn(label, () => { _source = id; Refresh(); }, _source == id ? "nv" : "ghost");
            b.IsEnabled = enabled;
            _sources.Children.Add(b);
        }
        var rec = _ctx.Notebook.Latest(_def.Step);
        Src("yours", yours.Count > 0 ? $"Your sweep · {yours.Count} levels · {rec!.StartedUtc.ToLocalTime():d MMM HH:mm}" : "Your sweep: not run yet", yours.Count > 0);
        Src("pasted", "Paste lines", true);
        Src("sample", "Sample shape", true);
        Paint();
    }

    double Num(TextBox b, double fallback) =>
        double.TryParse((b.Text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : fallback;

    void Paint()
    {
        _body.Children.Clear();
        var pts = _source switch { "yours" => Yours(), "pasted" => Parse(_paste.Text ?? ""), _ => Parse(SampleCsv) };
        if (_source == "pasted")
            _body.Children.Add(Ui.V(4, Ui.T("From an IDE agent's run, or your own: one line per level, concurrency,ttft_ms,itl_ms,tokens_per_s (p50 TTFT, p50 ITL, total output tokens/s).", 13, Skin.Soft), _paste));
        if (_source == "sample")
            _body.Children.Add(Ui.Card(Ui.T("Illustrative sample: the shape a sweep like this usually has, not a measurement from your PC. Run station 8 to see yours.", 14, Skin.Amb, FontWeight.SemiBold), 12, Skin.Panel));
        if (pts.Count == 0)
        {
            _body.Children.Add(Ui.T(_source == "pasted" ? "No valid lines yet." : "Nothing to draw yet.", 14, Skin.Soft));
            return;
        }

        double itlSlo = Num(_itl, 20), ttftSlo = Num(_ttft, 300);
        bool Inside(Pt p) => p.Itl <= itlSlo && p.Ttft <= ttftSlo;
        var knee = pts.Where(Inside).OrderByDescending(p => p.C).FirstOrDefault();
        var one = pts.FirstOrDefault(p => p.C == 1);
        double? floor = Floor();

        // Figures first: what the curve says.
        var tiles = new WrapPanel();
        void Tile(string label, string value, string sub)
        {
            var t = Ui.Card(Ui.V(2, Ui.T(label, 13, Skin.Soft), Ui.T(value, 26, Skin.Ink, FontWeight.SemiBold, wrap: false), Ui.T(sub, 12.5, Skin.Dim)), 14, Skin.Panel);
            t.Width = 250;
            t.Margin = new Thickness(0, 0, 12, 12);
            tiles.Children.Add(t);
        }
        double? rps = knee == null ? null : knee.Rps ?? (Osl() is int osl && osl > 0 ? knee.Tps / osl : null);
        Tile("The knee", knee == null ? "none" : $"{knee.C} user{(knee.C == 1 ? "" : "s")}", knee == null ? "even one user misses a target" : knee == pts[^1] ? "the highest level measured: the real knee may lie further" : "the most users still inside both targets");
        Tile("Tokens/s inside the targets", knee == null ? "–" : knee.Tps.ToString("N0", CultureInfo.InvariantCulture), knee == null ? "" : $"at {knee.C} users: p50 ITL {knee.Itl:0.0} ms, TTFT {knee.Ttft:0} ms");
        Tile("Requests/s one instance holds", rps is double r ? r.ToString("0.0", CultureInfo.InvariantCulture) : "–", rps == null ? "" : knee!.Rps != null ? "measured by AIPerf at the knee" : "tokens/s ÷ output tokens per request");
        Tile("ITL with one user", one == null ? "–" : $"{one.Itl:0.00} ms", one != null && floor is double fl ? $"the floor for reading the weights is {fl:0.00} ms: {Math.Max(0, (one.Itl - fl) / one.Itl * 100):0}% of each step goes on other work" : "compare with station 1's floor");
        _body.Children.Add(tiles);

        // Two charts, one measure each: never two scales on one axis.
        var ok = new ChartSeries { Name = "Inside the targets", Brush = Skin.S1, Connect = false };
        var over = new ChartSeries { Name = "Over a target", Brush = Skin.S2, Connect = false };
        var okI = new ChartSeries { Name = "Inside the targets", Brush = Skin.S1 };
        var overI = new ChartSeries { Name = "Over a target", Brush = Skin.S2 };
        foreach (var p in pts)
        {
            string tip = $"{p.C} user{(p.C == 1 ? "" : "s")}\nTTFT {p.Ttft:0} ms · ITL {p.Itl:0.0} ms\n{p.Tps:N0} tokens/s";
            (Inside(p) ? ok : over).Points.Add(new ChartPoint(p.C, p.Tps, tip));
            (Inside(p) ? okI : overI).Points.Add(new ChartPoint(p.C, p.Itl, tip));
        }
        var tput = new ScatterChart { Title = "Total throughput", XTitle = "users at once (log scale)", YTitle = "tokens/s", Log2X = true, Height = 270 };
        tput.Series.Add(ok); tput.Series.Add(over);
        var lat = new ScatterChart { Title = "Inter-token latency, p50", XTitle = "users at once (log scale)", YTitle = "ms", Log2X = true, Height = 270 };
        lat.Series.Add(okI); lat.Series.Add(overI);
        lat.HLines.Add(($"ITL target {itlSlo:0.#} ms", itlSlo));
        var charts = new Grid { ColumnDefinitions = new ColumnDefinitions("*,14,*") };
        Grid.SetColumn(lat, 2);
        charts.Children.Add(tput);
        charts.Children.Add(lat);
        _body.Children.Add(charts);

        var rows = pts.Select(p => new[]
        {
            p.C.ToString(CultureInfo.InvariantCulture), p.Ttft.ToString("N0", CultureInfo.InvariantCulture), $"{p.Itl:0.0}", p.Tps.ToString("N0", CultureInfo.InvariantCulture),
            Inside(p) ? "✓ inside" : p.Itl > itlSlo ? "✕ ITL over" : "✕ TTFT over",
        }).ToList();
        _body.Children.Add(ReportView.Table(new[] { "Users", "TTFT p50 (ms)", "ITL p50 (ms)", "Tokens/s", "Targets" }, rows, "90,140,130,130,*"));

        // The sentence, and the hand-off to the Calculator.
        var model = (_source == "yours" ? _ctx.LatestSweep(_def.Step).FirstOrDefault()?.Model : null) is { Length: > 0 } m ? m : _ctx.Param("model");
        string say = knee == null
            ? $"Even with one user, {model} missed the targets (ITL {itlSlo:0.#} ms, TTFT {ttftSlo:0} ms) on this GPU, so the fix is a faster GPU, fewer bytes per weight or looser targets, not more instances."
            : $"One instance of {model} on this GPU holds {knee.C} users at {knee.Tps:N0} tokens/s, with p50 ITL {knee.Itl:0.0} ms and TTFT {knee.Ttft:N0} ms inside its {itlSlo:0.#} ms ITL and {ttftSlo:N0} ms TTFT targets"
              + (rps is double rr ? $": about {rr:0.0} requests/s per instance, so instances = peak requests/s ÷ {rr:0.0}." : ".")
              + (one != null && floor is double f2 ? $" At one user, ITL was {one.Itl:0.00} ms against a {f2:0.00} ms floor for reading the weights: the rest is per-step overhead and KV reads." : "");
        if (_source == "sample") say = "(From the sample, not your numbers.) " + say;
        var sayBox = new SelectableTextBlock { Text = say, FontSize = 15.5, Foreground = Skin.Ink, TextWrapping = TextWrapping.Wrap };
        var actions = Ui.H(10, Ui.Btn("Copy the sentence", () => _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(say)));
        if (_ctx.App.UseInCalculator is { } use && rps is double perCopy && _source != "sample")
            actions.Children.Add(Ui.Btn("Use in the Calculator →", () => use(perCopy, $"{(_source == "yours" ? "your Lab 5 sweep" : "pasted sweep")}, {model}, knee at {knee!.C} users"), "nv"));
        _body.Children.Add(Ui.Card(Ui.V(8, Ui.T("Say it in one sentence", 13.5, Skin.G, FontWeight.SemiBold), sayBox, actions), 16, Skin.Panel));
    }

    int? Osl() => _ctx.LatestSweep(_def.Step).FirstOrDefault()?.RequestedOsl ?? (int.TryParse(_ctx.Param("osl"), out var o) ? o : 256);

    /// <summary>The decode floor a station-1 step wrote to floor.txt, if it has run.</summary>
    double? Floor()
    {
        foreach (var s in _ctx.Lab.AllSteps)
        {
            var rec = _ctx.Notebook.Latest(s.Id);
            if (rec == null) continue;
            var f = Path.Combine(Paths.ResolveRunDir(rec.RunDir), "floor.txt");
            if (!File.Exists(f)) continue;
            var m = Regex.Match(File.ReadAllText(f), @"decode floor: .*= ([\d.]+) ms");
            if (m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return v;
        }
        return null;
    }
}
