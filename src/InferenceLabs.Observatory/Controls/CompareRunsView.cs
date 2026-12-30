using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Rendering;
using InferenceLabs.Observatory.Replay;
using SkiaSharp;

namespace InferenceLabs.Observatory.Controls;

/// <summary>
/// Two recorded runs side by side, as data: pick A and B (one user against sixteen, prefix caching on against off), and
/// see what differs in a few sentences, a table of headline numbers, and four charts with both runs on the same axes,
/// timed from the moment each run's agents started.
/// </summary>
public sealed class CompareRunsView : UserControl
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly SKColor ColourA = SKColor.Parse("#338ced"), ColourB = SKColor.Parse("#f0c050");

    readonly IReadOnlyList<SessionListing> _sessions;
    readonly ComboBox _a, _b;
    readonly StackPanel _said = new() { Spacing = 6, Name = "CompareSaid" };
    readonly Grid _table = new() { Name = "CompareTable" };
    readonly MiniChart _tps = new("Output tokens per second (server)"), _wait = new("Requests waiting") { MinTop = 4 },
        _kv = new("KV cache used (%)"), _ttft = new("Time to first token per call (ms)") { Points = true };
    readonly Dictionary<string, RunProfile> _cache = new(StringComparer.OrdinalIgnoreCase);
    int _version;
    readonly TextBlock _problem = Text("", Palette.Warn, 13);

    public CompareRunsView(IReadOnlyList<SessionListing> sessions, int a = 0, int b = 1)
    {
        _sessions = sessions;
        _a = Picker("CompareA", a);
        _b = Picker("CompareB", b);
        _a.SelectionChanged += (_, _) => Update();
        _b.SelectionChanged += (_, _) => Update();

        var pickers = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children = { Swatch(ColourA), Text("A", Palette.Ink, 14, FontWeight.SemiBold), _a, Swatch(ColourB), Text("B", Palette.Ink, 14, FontWeight.SemiBold), _b },
        };
        var charts = new Grid { ColumnDefinitions = new("*,*"), RowDefinitions = new("230,230"), ColumnSpacing = 12, RowSpacing = 12 };
        Place(charts, _tps, 0, 0); Place(charts, _wait, 0, 1); Place(charts, _kv, 1, 0); Place(charts, _ttft, 1, 1);

        Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(18), Spacing = 14,
                Children =
                {
                    Text("Compare two runs", Palette.G, 18, FontWeight.SemiBold),
                    Text("Pick two recordings: one user against sixteen, or prefix caching off against on. Both are timed from the moment their agents started.", Palette.Soft, 13.5),
                    pickers, _problem,
                    Card(_said), Card(_table), charts,
                },
            },
        };
        Background = Brush(Palette.Bg);
        Update();
    }

    /// <summary>The sentences on show, for tests.</summary>
    public IReadOnlyList<string> Said => _said.Children.OfType<TextBlock>().Select(t => t.Text ?? "").ToList();

    ComboBox Picker(string name, int index) => new()
    {
        Name = name, Width = 520, ItemsSource = _sessions.Select(s => s.Label).ToList(),
        SelectedIndex = _sessions.Count == 0 ? -1 : Math.Clamp(index, 0, _sessions.Count - 1),
    };

    /// <summary>Done when the picked pair is on show (tests wait on it).</summary>
    public Task Comparing { get; private set; } = Task.CompletedTask;

    /// <summary>Reads a session off the UI thread, once per path: a long session holds hundreds of thousands of events.</summary>
    async Task<(RunProfile? Profile, string? Problem)> LoadAsync(int index)
    {
        if (index < 0 || index >= _sessions.Count) return (null, null);
        string path = _sessions[index].Path;
        if (_cache.TryGetValue(path, out var hit)) return (hit, null);
        try
        {
            var p = await Task.Run(() => RunProfile.From(ObserveSession.Load(path)));
            _cache[path] = p;
            return (p, null);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return (null, e.Message); }
    }

    void Update() => Comparing = UpdateAsync();

    async Task UpdateAsync()
    {
        int version = ++_version;
        int ia = _a.SelectedIndex, ib = _b.SelectedIndex;
        var (a, pa) = await LoadAsync(ia);
        var (b, pb) = await LoadAsync(ib);
        if (version != _version) return;                  // another pick came in meanwhile
        _problem.Text = pa is not null ? "A can't be read: " + pa : pb is not null ? "B can't be read: " + pb : "";
        _said.Children.Clear();
        _table.Children.Clear();
        if (a is null || b is null)
        {
            foreach (var chart in new[] { _tps, _wait, _kv, _ttft }) chart.Set([], []);
            return;
        }
        string na = RunName(a, "A"), nb = RunName(b, "B");
        var lines = RunProfile.Compare(a, b, na, nb);
        foreach (var line in lines.Count > 0 ? lines : ["These two runs have no calls to compare yet."])
            _said.Children.Add(Text(line, Palette.Ink, 14));
        if (ia == ib) _said.Children.Add(Text("A and B are the same recording: pick another for B.", Palette.Soft, 13));

        // Headline numbers. TTFT per kind of call: plan calls carry the long prompt, answer calls reuse it.
        string[] head = ["", "Card", "Agents", "Run", "Calls", "TTFT plan", "TTFT answer", "ITL", "Tokens/s", "Most waiting", "Prefix hits", "Failed"];
        string[] Row(RunProfile p, string n) =>
        [
            n, p.Card ?? "–", p.Agents.ToString(Inv) + (p.Batches > 1 ? F($" ×{p.Batches}") : ""), F($"{p.Seconds:0.0} s"), p.Calls.Count.ToString(Inv),
            Ms(p.TtftP50Ms(AgentStep.Plan), "#,0"), Ms(p.TtftP50Ms(AgentStep.Answer), "#,0"), Ms(p.ItlP50Ms, "0.0"),
            p.MeanTokensPerSecond is double t ? t.ToString("#,0", Inv) : "–", p.PeakWaiting is double w ? w.ToString("0", Inv) : "–",
            p.PrefixCachingOff ? "off" : p.PrefixHitPercent is double h ? F($"{h:0}%") : "–", p.Failed.ToString(Inv),
        ];
        var rows = new[] { head, Row(a, "A"), Row(b, "B") };
        _table.ColumnDefinitions = new ColumnDefinitions(string.Join(",", head.Select((_, i) => i == 0 ? "34" : i == 1 ? "1.6*" : "*")));
        _table.RowDefinitions = new RowDefinitions("Auto,Auto,Auto");
        for (int r = 0; r < rows.Length; r++)
            for (int c = 0; c < head.Length; c++)
            {
                var t = Text(rows[r][c], r == 0 ? Palette.Soft : c == 0 ? (r == 1 ? ColourA : ColourB) : Palette.Ink, r == 0 ? 12.5 : 14, r > 0 && c == 0 ? FontWeight.SemiBold : FontWeight.Normal);
                t.Margin = new Thickness(0, 3, 8, 3);
                Grid.SetRow(t, r); Grid.SetColumn(t, c);
                _table.Children.Add(t);
            }

        _tps.Set(a.TokensPerSecond, b.TokensPerSecond);
        _wait.Set(a.Waiting, b.Waiting);
        _kv.Set(a.KvPercent, b.KvPercent);
        _ttft.Set(a.Ttft, b.Ttft);
    }

    static string RunName(RunProfile p, string fallback) =>
        p.Agents > 0 ? $"{fallback} ({p.Agents} agent{(p.Agents == 1 ? "" : "s")})" : fallback;

    static string Ms(double? v, string fmt) => v is double d ? d.ToString(fmt, Inv) + " ms" : "–";
    static string F(FormattableString f) => f.ToString(Inv);

    static void Place(Grid g, Control c, int row, int col) { Grid.SetRow(c, row); Grid.SetColumn(c, col); g.Children.Add(c); }

    static Control Swatch(SKColor c) => new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(6), Background = Brush(c), VerticalAlignment = VerticalAlignment.Center };

    static Control Card(Control child) => new Border
    {
        Background = Brush(Palette.Card), CornerRadius = new CornerRadius(8), Padding = new Thickness(14, 10), Child = child,
    };

    static TextBlock Text(string text, SKColor color, double size, FontWeight weight = FontWeight.Normal) => new()
    {
        Text = text, Foreground = Brush(color), FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    static IBrush Brush(SKColor c) => new SolidColorBrush(Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue));

    /// <summary>Two series on one set of axes: lines (or points), seconds along the bottom, a value axis from 0.</summary>
    sealed class MiniChart : Control
    {
        readonly string _title;
        IReadOnlyList<(double T, double V)> _a = [], _b = [];
        public bool Points { get; init; }
        /// <summary>The value axis reaches at least this high (requests waiting: whole numbers, even when none waited).</summary>
        public double MinTop { get; init; }

        public MiniChart(string title) { _title = title; ClipToBounds = true; }

        public void Set(IReadOnlyList<(double, double)> a, IReadOnlyList<(double, double)> b) { _a = a; _b = b; InvalidateVisual(); }

        public override void Render(DrawingContext dc)
        {
            var b = Bounds;
            dc.FillRectangle(Brush(Palette.Card), new Rect(b.Size), 8);
            var title = Format(_title, 13, Palette.Ink);
            dc.DrawText(title, new Point(12, 8));
            // A legend in every chart, and B drawn differently (dashed, hollow), so colour isn't the only clue.
            double lx = b.Width - 12;
            foreach (var (name, colour, dashed) in new[] { ("B", ColourB, true), ("A", ColourA, false) })
            {
                var label = Format(name, 12, Palette.Soft);
                lx -= label.Width;
                dc.DrawText(label, new Point(lx, 9));
                lx -= 22;
                var pen = new Pen(Brush(colour), 2) { DashStyle = dashed ? new DashStyle([3, 2], 0) : null };
                dc.DrawLine(pen, new Point(lx, 17), new Point(lx + 16, 17));
                lx -= 12;
            }
            var all = _a.Concat(_b).ToList();
            if (all.Count == 0)
            {
                dc.DrawText(Format("not recorded in these runs", 12.5, Palette.Dim), new Point(12, 36));
                return;
            }
            var plot = new Rect(46, 34, Math.Max(20, b.Width - 60), Math.Max(20, b.Height - 62));
            // Ticks at a round step: 1, 2 or 5 times a power of ten, about four of them.
            double top = Math.Max(Math.Max(MinTop, 1e-9), all.Max(p => p.V) * 1.05);
            double xs = Nice(Math.Max(0.1, all.Max(p => p.T)) / 4), ys = Nice(top / 4);
            int nx = Math.Max(1, (int)Math.Ceiling(Math.Max(0.1, all.Max(p => p.T)) / xs - 1e-9));
            int ny = Math.Max(1, (int)Math.Ceiling(top / ys - 1e-9));
            double xmax = xs * nx, ymax = ys * ny;
            var grid = new Pen(Brush(Palette.Line), 1);
            for (int i = 0; i <= ny; i++)
            {
                double y = plot.Bottom - plot.Height * i / ny;
                dc.DrawLine(grid, new Point(plot.X, y), new Point(plot.Right, y));
                var lab = Format(Tick(ys * i), 11, Palette.Dim);
                dc.DrawText(lab, new Point(plot.X - lab.Width - 6, y - lab.Height / 2));
            }
            for (int i = 0; i <= nx; i++)
            {
                double x = plot.X + plot.Width * i / nx;
                var lab = Format(Tick(xs * i), 11, Palette.Dim);
                dc.DrawText(lab, new Point(x - lab.Width / 2, plot.Bottom + 4));
            }
            var unit = Format("seconds since the agents started", 11, Palette.Dim);
            dc.DrawText(unit, new Point(plot.Right - unit.Width, plot.Bottom + 16));
            Point P((double T, double V) p) => new(plot.X + plot.Width * Math.Clamp(p.T, 0, xmax) / xmax, plot.Bottom - plot.Height * p.V / ymax);
            void Series(IReadOnlyList<(double T, double V)> s, SKColor c, bool dashed)
            {
                var brush = Brush(c);
                if (Points || s.Count == 1)
                {
                    var ring = new Pen(brush, 1.6);
                    foreach (var p in s)
                        if (dashed) dc.DrawEllipse(null, ring, P(p), 3.8, 3.8); else dc.DrawEllipse(brush, null, P(p), 3.5, 3.5);
                    return;
                }
                var pen = new Pen(brush, 2) { DashStyle = dashed ? new DashStyle([3, 2], 0) : null };
                for (int i = 1; i < s.Count; i++) dc.DrawLine(pen, P(s[i - 1]), P(s[i]));
            }
            Series(_a, ColourA, false);
            Series(_b, ColourB, true);
        }

        static string Tick(double v) => Math.Abs(v - Math.Round(v)) < 1e-9 ? v.ToString("0", Inv) : v.ToString("0.##", Inv);

        static double Nice(double v)
        {
            double mag = Math.Pow(10, Math.Floor(Math.Log10(v)));
            double n = v / mag;
            return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * mag;
        }

        static FormattedText Format(string s, double size, SKColor c) =>
            new(s, Inv, FlowDirection.LeftToRight, new Typeface(FontFamily.Default), size, Brush(c));
    }
}
