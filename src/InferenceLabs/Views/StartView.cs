using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace InferenceLabs;

/// <summary>
/// The front door: what Tokenpath teaches and how, the route in four stages with your progress and what's next,
/// a map of the token's path with every lab pinned to the layers it works on, and when to use Observe and the
/// Calculator. Built from content/guide.json; repaints when Setup or any lab's notebook changes.
/// </summary>
public sealed partial class StartView : ScrollViewer
{
    // Without this a class derived from ScrollViewer gets no theme, so no template: nothing scrolls.
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    readonly AppState _app;
    readonly StackPanel _root = new() { Spacing = 26, Margin = new Thickness(32, 22, 32, 70), MaxWidth = 1280, HorizontalAlignment = HorizontalAlignment.Left };
    readonly Dictionary<string, Border> _mapRows = new();
    readonly Dictionary<string, Border> _labCards = new();
    string? _hover, _nextId;
    bool _dirty;

    public StartView(AppState app)
    {
        _app = app;
        Content = _root;
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        app.ReadyChanged += Changed;
        app.ProgressChanged += Changed;
        app.KeysChanged += Changed;
        if (app.ImportRecovery is { } r)
        {
            // Said once: an import cut off last time, and what start-up did about it.
            _transferNote = r.Text;
            _transferBad = r.Failed;
            app.ImportRecovery = null;
        }
        Build();
    }

    /// <summary>Rebuild now if the page is showing, else when it's shown next.</summary>
    void Changed()
    {
        if (TopLevel.GetTopLevel(this) != null) Build();
        else _dirty = true;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_dirty) Build();
    }

    GuideDef G => _app.Guide;

    LabDef? Lab(string id) => _app.Labs.FirstOrDefault(l => l.Id == id);

    void Build()
    {
        // One build reads each lab's notebook once, however many cards and chips ask for it.
        var source = _app.NotebookFor;
        var cache = new Dictionary<string, Notebook>();
        _app.NotebookFor = id => cache.TryGetValue(id, out var nb) ? nb : cache[id] = source(id);
        try { BuildPage(); }
        finally { _app.NotebookFor = source; }
        _dirty = false;
    }

    void BuildPage()
    {
        _root.Children.Clear();
        _nextId = Route.Next(_app)?.Id;
        _mapRows.Clear();
        _labCards.Clear();
        if (G.Stages.Count == 0)
        {
            _root.Children.Add(Ui.T("The learning route (content/guide.json) is missing or couldn't be read. The labs still work: pick one on the left.", 15, Skin.Soft));
            return;
        }
        _root.Children.Add(Hero());
        if (G.Method.Count > 0) _root.Children.Add(Method());
        _root.Children.Add(Section("The route", "Four stages, in order. Each lab says what it needs, and shows ✓ once you have it."));
        int n = 0;
        foreach (var s in G.Stages) _root.Children.Add(Stage(s, ++n));
        if (G.Layers.Count > 0)
        {
            _root.Children.Add(Section("The map", "The path a request takes, top to bottom, and which labs work on each layer. Point at a lab to see its layers."));
            _root.Children.Add(Map());
        }
        if (G.Tools.Count > 0)
        {
            _root.Children.Add(Section("Beside every lab", "Two pages work with whichever lab you're on."));
            _root.Children.Add(Tools());
        }
        PaintHover();
    }

    static Control Section(string title, string sub) => Ui.V(3,
        Ui.T(title, 22, Skin.Ink, FontWeight.SemiBold),
        Ui.T(sub, 14, Skin.Soft));

    // ---------------------------------------------------------------- hero

    Control Hero()
    {
        var ready = _app.Headline();
        var next = Route.Next(_app);
        var labs = G.Route.Select(Lab).OfType<LabDef>().Where(l => l.IsReady).ToList();
        int labsDone = labs.Count(l => Route.Done(_app, l));
        int stepsDone = 0, steps = 0;
        foreach (var l in labs) { var (d, t) = Route.Progress(_app, l); stepsDone += d; steps += t; }
        int minutesLeft = labs.Where(l => !Route.Done(_app, l)).Sum(l => G.For(l.Id)?.Minutes ?? 0);

        var actions = new WrapPanel { Orientation = Orientation.Horizontal };
        void Act(Control c) { c.Margin = new Thickness(0, 0, 10, 8); actions.Children.Add(c); }
        // Setup's headline is about what blocks Lab 1: it comes first only while Lab 1 is still to do.
        bool setupFirst = ready.level == Level.Bad && Lab("lab1") is { } l1 && !Route.Done(_app, l1);
        if (setupFirst)
            Act(Ui.Btn($"Setup first: {ready.chip} →", () => _app.Navigate?.Invoke("setup", null), "nv"));
        if (next is not null)
        {
            var (d, _) = Route.Progress(_app, next);
            Act(Ui.Tour(Ui.Btn($"{(d > 0 ? "Continue" : stepsDone > 0 ? "Next" : "Start")} with Lab {next.Number}: {next.Title} →",
                () => _app.Navigate?.Invoke(next.Id, null), setupFirst ? "ghost" : "nv"), "TourStartNext"));
        }
        else Act(Ui.T("You've done every lab. Each lab's Report tab keeps your numbers and the sentence to say about them.", 15, Skin.GoodText));
        if (!setupFirst)
            Act(Ui.Btn("Setup: " + ready.chip, () => _app.Navigate?.Invoke("setup", null)));

        var bar = new ProgressBar { Minimum = 0, Maximum = Math.Max(1, steps), Value = stepsDone, Height = 8, Foreground = Skin.Nv, Background = Skin.Line, Width = 360, HorizontalAlignment = HorizontalAlignment.Left };
        var progress = Ui.Tour(Ui.V(6,
            Ui.T($"{labsDone} of {labs.Count} labs done · {stepsDone} of {steps} steps" + (minutesLeft > 0 ? $" · {Route.Minutes(minutesLeft)} to go" : ""), 13.5, Skin.Soft, wrap: false),
            bar), "TourStartProgress");

        var text = Ui.V(14,
            Ui.T("START HERE", 12.5, Skin.G, FontWeight.Bold, wrap: false),
            Ui.T("Follow a token from prompt to GPU and back", 30, Skin.Ink, FontWeight.SemiBold),
            Wide(RichText.Build(G.Intro, _app.Glossary, 16.5), 900),
            actions,
            progress,
            Transfer());
        var mark = new AppIcon { Width = 132, Height = 132, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 26, 0) };
        var dock = new DockPanel();
        DockPanel.SetDock(mark, Dock.Left);
        dock.Children.Add(mark);
        dock.Children.Add(text);
        return Ui.Tour(Ui.Card(dock, 26), "TourStartHero");
    }

    static Control Wide(Control c, double max)
    {
        c.MaxWidth = max;
        c.HorizontalAlignment = HorizontalAlignment.Left;
        return c;
    }

    // ---------------------------------------------------------------- method

    Control Method()
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(",16,", G.Method.Select(_ => "*"))) };
        int i = 0;
        foreach (var m in G.Method)
        {
            var num = new Border
            {
                Width = 30, Height = 30, CornerRadius = new CornerRadius(15), Background = Skin.Nv,
                Child = new TextBlock { Text = (i + 1).ToString(), FontWeight = FontWeight.Bold, FontSize = 14, Foreground = Skin.OnNv, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            };
            var card = Ui.Card(Ui.V(10,
                Ui.H(10, num, Ui.T(m.Title, 17, Skin.Ink, FontWeight.SemiBold, wrap: false)),
                RichText.Build(m.Text, _app.Glossary, 14.5, Skin.Soft)), 18);
            Grid.SetColumn(card, i * 2);
            g.Children.Add(card);
            i++;
        }
        return g;
    }

    // ---------------------------------------------------------------- route

    Control Stage(StageDef s, int n)
    {
        var labs = s.Labs.Select(Lab).OfType<LabDef>().ToList();
        int done = labs.Count(l => l.IsReady && Route.Done(_app, l));
        var num = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(18),
            BorderBrush = done == labs.Count && labs.Count > 0 ? Skin.Nv : Skin.Line, BorderThickness = new Thickness(2),
            Background = done == labs.Count && labs.Count > 0 ? Skin.Nv : Skin.Card,
            Child = new TextBlock
            {
                Text = done == labs.Count && labs.Count > 0 ? "✓" : n.ToString(),
                FontWeight = FontWeight.Bold, FontSize = 15,
                Foreground = done == labs.Count && labs.Count > 0 ? Skin.OnNv : Skin.Ink,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        };
        int minutes = labs.Sum(l => G.For(l.Id)?.Minutes ?? 0);
        var head = Ui.Tour(Ui.V(3,
            Ui.H(12, num, Ui.T($"Stage {n} · {s.Title}", 18, Skin.Ink, FontWeight.SemiBold, wrap: false),
                Ui.T($"{done} of {labs.Count} done · {Route.Minutes(minutes)}", 13, Skin.Dim, wrap: false))), $"TourStageHead_{s.Id}");
        foreach (var c in ((StackPanel)head.Children[0]).Children) c.VerticalAlignment = VerticalAlignment.Center;
        var summary = Ui.T(s.Summary, 14.5, Skin.Soft);
        summary.Margin = new Thickness(48, 0, 0, 0);
        var cards = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(48, 4, 0, 0) };
        foreach (var l in labs)
        {
            Control card = LabCard(l, l.Id == _nextId);
            // The next lab's card also answers to a fixed name, so a tour or a docs shot can point at it whichever lab it is.
            if (l.Id == _nextId)
            {
                // The wrapper takes the card's margin, so both names frame the same box.
                var margin = card.Margin;
                card.Margin = default;
                card = new Border { Margin = margin, Child = Ui.Tour(card, "TourLabCard_next") };
            }
            cards.Children.Add(Ui.Tour(card, $"TourLabCard_{l.Id}"));
        }
        return Ui.Tour(Ui.V(8, head, summary, cards), $"TourStage_{s.Id}");
    }

    Control LabCard(LabDef lab, bool isNext)
    {
        var g = G.For(lab.Id);
        var (d, t) = Route.Progress(_app, lab);
        bool done = t > 0 && d == t;
        var badge = new Border
        {
            Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = done ? Skin.Nv : Skin.Line,
            Child = new TextBlock { Text = done ? "✓" : lab.Number.ToString(), FontWeight = FontWeight.Bold, FontSize = 13, Foreground = done ? Skin.OnNv : Skin.Ink, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var title = Ui.T(lab.Title, 15, Skin.Ink, FontWeight.SemiBold);
        var top = Ui.Bullet(badge, title, 10);
        var body = Ui.V(9, top);
        if (isNext)
        {
            var nextPill = Ui.Pill(d > 0 ? "CONTINUE HERE" : "NEXT", Skin.OnNv, Skin.Nv, Skin.Nv, 11.5);
            nextPill.HorizontalAlignment = HorizontalAlignment.Left;
            body.Children.Insert(0, nextPill);
        }
        if (g is not null)
        {
            body.Children.Add(Ui.T(g.Teaches, 13, Skin.G));
            if (g.Where.Length > 0) body.Children.Add(Ui.T(g.Where, 12, Skin.Dim));
            var (rb, rl) = Route.Realness(g.Realness);
            var pills = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var p in new[] { Ui.Pill(Route.Minutes(g.Minutes), Skin.Soft, Skin.Line, size: 11.5), Ui.Pill(rl, rb, size: 11.5) })
            {
                p.Margin = new Thickness(0, 0, 6, 4);
                pills.Children.Add(p);
            }
            body.Children.Add(pills);
        }
        if (lab.IsReady && t > 0)
            body.Children.Add(Ui.V(4,
                new ProgressBar { Minimum = 0, Maximum = t, Value = d, Height = 5, Foreground = Skin.Nv, Background = Skin.Line },
                Ui.T(done ? $"✓ all {t} steps done" : d == 0 ? $"{t} steps, none run yet" : $"{d} of {t} steps done", 12, done ? Skin.GoodText : Skin.Dim, wrap: false)));
        if (g is { Needs.Count: > 0 } && !done)
        {
            var states = g.Needs.Select(n => (n, s: Route.Need(_app, n).state)).ToList();
            var missing = states.Where(x => x.s is Route.NeedState.Missing or Route.NeedState.Warning or Route.NeedState.Failed).ToList();
            int unknown = states.Count(x => x.s == Route.NeedState.Unknown);
            // Every lab runs in Ubuntu: when Setup last couldn't reach it, that's the one thing to say.
            bool wslDown = _app.Ready.Rows.FirstOrDefault(r => r.Id == "wsl") is { Level: Level.Bad };
            var line = missing.Count > 0
                ? Ui.T($"{(missing.Count == 1 ? "Needs" : $"Needs {missing.Count}, first")}: {missing[0].n.Label}", 12, Skin.Amb)
                : wslDown
                    ? Ui.T($"Setup couldn't reach {(ShellHost.Current.IsWsl ? "Ubuntu" : "bash")} at its last check: open Setup and press Check again", 12, Skin.Amb)
                    : unknown > 0
                        ? Ui.T($"{unknown} of its needs not checked yet: run Setup's checks", 12, Skin.Dim)
                        : Ui.T("✓ everything it needs is in place", 12, Skin.GoodText);
            body.Children.Add(line);
        }
        if (!lab.IsReady) body.Children.Add(Ui.T("planned", 12, Skin.Dim));

        var card = new Border
        {
            Width = 300,
            Margin = new Thickness(0, 0, 14, 14),
            Padding = new Thickness(16, 14),
            CornerRadius = new CornerRadius(12),
            Background = isNext ? Skin.CardHi : Skin.Card,
            BorderBrush = isNext ? Skin.Nv : Skin.Line,
            BorderThickness = new Thickness(isNext ? 2 : 1),
            Child = body,
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        ToolTip.SetTip(card, g?.Outcome is { Length: > 0 } o ? StripMarkup(o) : lab.Why);
        card.PointerPressed += (_, e) => { if (e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) _app.Navigate?.Invoke(lab.Id, null); };
        // Reachable with Tab too: Enter or Space opens the lab, and focus lights its layers like the pointer does.
        card.Focusable = true;
        card.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; _app.Navigate?.Invoke(lab.Id, null); } };
        card.GotFocus += (_, _) => { _hover = lab.Id; PaintHover(); };
        card.LostFocus += (_, _) => { if (_hover == lab.Id) { _hover = null; PaintHover(); } };
        Hover(card, lab.Id);
        _labCards[lab.Id] = card;
        return card;
    }

    static string StripMarkup(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"\[\[(?:[^\]|]+\|)?([^\]]+)\]\]|\*\*(.+?)\*\*|`([^`]+)`", m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value);

    // ---------------------------------------------------------------- map

    Control Map()
    {
        var rows = new StackPanel { Spacing = 5 };
        var legend = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        foreach (var r in G.Labs.Values.Select(l => l.Realness).Distinct().OrderBy(RealOrder))
        {
            var (b, label) = Route.Realness(r);
            var p = Ui.Pill(label, b, size: 11.5);
            p.Margin = new Thickness(0, 0, 8, 0);
            legend.Children.Add(p);
        }
        var arrows = new DockPanel { Margin = new Thickness(4, 0, 4, 2) };
        var up = Ui.T("↑ tokens come back up", 11.5, Skin.Dim, wrap: false);
        DockPanel.SetDock(up, Dock.Right);
        arrows.Children.Add(up);
        arrows.Children.Add(Ui.T("requests go down ↓", 11.5, Skin.Dim, wrap: false));
        rows.Children.Add(legend);
        rows.Children.Add(arrows);

        foreach (var layer in G.Layers)
        {
            if (layer.Id == "fleet")
                rows.Children.Add(Ui.T("BEYOND ONE GPU", 11.5, Skin.Dim, FontWeight.Bold, wrap: false).Also(t => t.Margin = new Thickness(4, 10, 0, 0)));
            // Chips wrap within a third of the row, so the description keeps room at the smallest window.
            var chips = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 300 };
            foreach (var id in G.Route.Where(id => G.For(id)?.Layers.Contains(layer.Id) == true))
                if (Lab(id) is { } lab) chips.Children.Add(Chip(lab));
            var name = Ui.T(layer.Name, 14.5, Skin.Ink, FontWeight.SemiBold);
            var desc = Ui.T(layer.Desc, 12.5, Skin.Dim);
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("230,*,Auto") };
            name.VerticalAlignment = desc.VerticalAlignment = VerticalAlignment.Center;
            g.Children.Add(name);
            Grid.SetColumn(desc, 1);
            g.Children.Add(desc);
            Grid.SetColumn(chips, 2);
            g.Children.Add(chips);
            var row = new Border { Background = Skin.Panel, BorderBrush = Skin.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(9), Padding = new Thickness(14, 7), MinHeight = 42, Child = g, Name = $"TourMapRow_{layer.Id}" };
            Ui.Tour(chips, $"TourMapChips_{layer.Id}");
            _mapRows[layer.Id] = row;
            rows.Children.Add(row);
        }
        Ui.Tour(legend, "TourMapLegend");
        return Ui.Tour(Ui.Card(rows, 18), "TourStartMap");
    }

    static int RealOrder(string r) => r switch { "hosted" => 0, "measured" => 1, "mixed" => 2, "predicted" => 3, "simulated" => 4, _ => 5 };

    Control Chip(LabDef lab)
    {
        var g = G.For(lab.Id);
        var (b, label) = Route.Realness(g?.Realness ?? "");
        bool done = Route.Done(_app, lab);
        var chip = new Button
        {
            Content = (done ? "✓ " : "") + $"Lab {lab.Number}",
            FontSize = 12, Padding = new Thickness(9, 2), MinHeight = 24, Margin = new Thickness(6, 2, 0, 2),
            BorderBrush = b, BorderThickness = new Thickness(1.5), Foreground = Skin.Ink,
        };
        chip.Classes.Add("ghost");
        ToolTip.SetTip(chip, $"Lab {lab.Number}: {lab.Title}\n{label}");
        chip.Click += (_, _) => _app.Navigate?.Invoke(lab.Id, null);
        Hover(chip, lab.Id);
        return chip;
    }

    // ---------------------------------------------------------------- hover: a lab lights its layers, a layer its labs

    void Hover(Control c, string labId)
    {
        c.PointerEntered += (_, _) => { _hover = labId; PaintHover(); };
        c.PointerExited += (_, _) => { if (_hover == labId) { _hover = null; PaintHover(); } };
    }

    void PaintHover()
    {
        var layers = _hover is { } id && G.For(id) is { } g ? g.Layers.ToHashSet() : new HashSet<string>();
        foreach (var (lid, row) in _mapRows)
        {
            bool on = layers.Contains(lid);
            row.BorderBrush = on ? Skin.Nv : Skin.Line;
            row.Background = on ? Skin.CardHi : Skin.Panel;
        }
        foreach (var (lid, card) in _labCards)
            card.BorderBrush = lid == _hover || lid == _nextId ? Skin.Nv : Skin.Line;
    }

    // ---------------------------------------------------------------- tools

    Control Tools()
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions(string.Join(",16,", G.Tools.Select(_ => "*"))) };
        int i = 0;
        foreach (var t in G.Tools)
        {
            var (glyph, open) = t.Page == "observe" ? ("◉", "Open Observe →") : ("∑", "Open the Calculator →");
            var page = t.Page;
            var card = Ui.Card(Ui.V(10,
                Ui.H(10, Ui.T(glyph, 18, Skin.G, FontWeight.Bold, wrap: false), Ui.T(t.Title, 17, Skin.Ink, FontWeight.SemiBold, wrap: false)),
                RichText.Build(t.Text, _app.Glossary, 14.5, Skin.Soft),
                Ui.Btn(open, () => _app.Navigate?.Invoke(page, null)).Also(b => b.HorizontalAlignment = HorizontalAlignment.Left)), 18);
            Grid.SetColumn(card, i * 2);
            g.Children.Add(card);
            i++;
        }
        return g;
    }
}

static class ControlExt
{
    public static T Also<T>(this T c, Action<T> a) { a(c); return c; }
}
