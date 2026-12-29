using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace InferenceLabs;

// ---------------------------------------------------------------------------------------------------- model

/// <summary>One page's walkthrough: content/walkthroughs/&lt;page&gt;.json.</summary>
public sealed class WalkthroughDef
{
    public string Page { get; set; } = "";
    public string Title { get; set; } = "";
    public List<WalkStep> Steps { get; set; } = new();
}

/// <summary>
/// One stop: the part to frame (a Tour name or a Name; several mean their union), what to say, and optionally
/// something to do first (open a step, run agents). A stop whose part can't be found is skipped.
/// </summary>
public sealed class WalkStep
{
    [JsonConverter(typeof(OneOrMany))] public List<string> Target { get; set; } = new();
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    /// <summary>Done before the stop is shown: nav:&lt;page&gt;, tab:&lt;run|report|glossary&gt;, calc:&lt;step:X|task:N|home&gt;, observe:agents:&lt;n&gt;.</summary>
    public string? Do { get; set; }
    /// <summary>Where the card goes: auto (default), below, above, right, left.</summary>
    public string Place { get; set; } = "auto";
    /// <summary>How long to let the page settle after <see cref="Do"/> before looking for the part.</summary>
    public int WaitMs { get; set; }
}

sealed class OneOrMany : JsonConverter<List<string>>
{
    public override List<string> Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) =>
        r.TokenType == JsonTokenType.String ? new() { r.GetString()! } : JsonSerializer.Deserialize<List<string>>(ref r, o) ?? new();
    public override void Write(Utf8JsonWriter w, List<string> v, JsonSerializerOptions o) => JsonSerializer.Serialize(w, v, o);
}

public static class Walkthroughs
{
    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>The walkthrough for a page ("start", "setup", "calculator", "observe", or "lab" for every lab), or null.</summary>
    public static WalkthroughDef? Load(string page)
    {
        var path = Path.Combine(Paths.Content, "walkthroughs", page + ".json");
        if (!File.Exists(path)) return null;
        return Parse(File.ReadAllText(path));
    }

    public static WalkthroughDef? Parse(string json)
    {
        var w = JsonSerializer.Deserialize<WalkthroughDef>(json, Json);
        if (w == null) return null;
        w.Steps ??= new();
        w.Steps.RemoveAll(s => s == null || s.Target == null || s.Target.Count == 0);
        foreach (var s in w.Steps) { s.Title ??= ""; s.Text ??= ""; s.Place ??= "auto"; }
        return w;
    }

    /// <summary>The page key a page id uses: every lab shares "lab".</summary>
    public static string KeyFor(string pageId) => pageId.StartsWith("lab", StringComparison.Ordinal) ? "lab" : pageId;
}

// ---------------------------------------------------------------------------------------------------- targets

/// <summary>
/// Finds the parts the walkthroughs and the docs' screenshots point at: controls with a Tour name (or a Name), and
/// the regions Observe draws in Skia, which aren't controls.
/// </summary>
public static class TourTargets
{
    public static string? NameOf(Control c) => c.GetValue(Ui.TourProperty) ?? (string.IsNullOrEmpty(c.Name) ? null : c.Name);

    /// <summary>Every visible named part, as a rectangle in <paramref name="relativeTo"/>'s coordinates, clipped to it. The first of a name wins.</summary>
    public static Dictionary<string, Rect> Collect(Visual root, Visual relativeTo)
    {
        var items = new Dictionary<string, Rect>();
        var size = relativeTo.Bounds.Size;
        foreach (var v in root.GetVisualDescendants())
        {
            if (v is not Control c || !c.IsEffectivelyVisible || NameOf(c) is not string name || items.ContainsKey(name)) continue;
            if (BoxOf(c, relativeTo) is Rect r && Clip(r, size) is Rect k) items[name] = k;
        }
        foreach (var (name, r) in SceneRegions(root, relativeTo))
            if (!items.ContainsKey(name) && Clip(r, size) is Rect k) items[name] = k;
        return items;
    }

    /// <summary>The part's box in <paramref name="relativeTo"/>'s coordinates, cut to what its scroll viewers and
    /// panels actually show; null when none of it is visible.</summary>
    public static Rect? BoxOf(Control c, Visual relativeTo)
    {
        if (c.Bounds.Width <= 0 || c.Bounds.Height <= 0 || c.TranslatePoint(new Point(0, 0), relativeTo) is not Point p) return null;
        var box = new Rect(p, c.Bounds.Size);
        if (c.GetTransformedBounds() is { } tb && TopLevel.GetTopLevel(relativeTo) is { } top && relativeTo.TranslatePoint(new Point(0, 0), top) is Point o)
        {
            var clip = tb.Clip.Translate(new Vector(-o.X, -o.Y));
            box = box.Intersect(clip);
            if (box.Width <= 0.5 || box.Height <= 0.5) return null;
        }
        return box;
    }

    static Rect? Clip(Rect r, Size s)
    {
        var k = r.Intersect(new Rect(s));
        return k.Width > 0 && k.Height > 0 ? k : null;
    }

    static IEnumerable<(string, Rect)> SceneRegions(Visual root, Visual relativeTo)
    {
        foreach (var ov in root.GetVisualDescendants().OfType<InferenceLabs.Observatory.Controls.ObservatoryView>())
        {
            if (!ov.IsEffectivelyVisible || ov.TranslatePoint(new Point(0, 0), relativeTo) is not Point o) continue;
            foreach (var (name, box) in ov.TourRegions()) yield return (name, box.Translate(new Vector(o.X, o.Y)));
        }
    }

    /// <summary>The control with this name, if it is on screen (for scrolling it into view).</summary>
    public static Control? Find(Visual root, string name) =>
        root.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.IsEffectivelyVisible && NameOf(c) == name);

    /// <summary>Where a set of parts sits now: the union of their boxes, cut to the union of what's visible of them
    /// (so "the first heading to the last item" of a list frames the list's visible part); null if none is on screen.</summary>
    public static Rect? Union(Visual root, Visual relativeTo, IReadOnlyList<string> names, Dictionary<string, Control> cache)
    {
        Rect? box = null, seen = null;
        List<(string, Rect)>? scene = null;
        foreach (var n in names)
        {
            Rect? b = null, k = null;
            if (cache.TryGetValue(n, out var c) && (!c.IsEffectivelyVisible || TopLevel.GetTopLevel(c) == null)) { cache.Remove(n); c = null; }
            c ??= FindAny(root, n);
            if (c != null)
            {
                cache[n] = c;
                if (c.Bounds.Width > 0 && c.Bounds.Height > 0 && c.TranslatePoint(new Point(0, 0), relativeTo) is Point p) b = new Rect(p, c.Bounds.Size);
                k = BoxOf(c, relativeTo);
            }
            else
            {
                scene ??= SceneRegions(root, relativeTo).ToList();
                foreach (var (sn, sr) in scene) if (sn == n) { b = k = sr; break; }
            }
            if (b is Rect bb) box = box is Rect a ? a.Union(bb) : bb;
            if (k is Rect kk) seen = seen is Rect s ? s.Union(kk) : kk;
        }
        if (box is not Rect u || seen is not Rect v) return null;
        return Clip(u.Intersect(v), relativeTo.Bounds.Size);
    }

    /// <summary>Whether any of these parts is on the page at all, laid out or not (a control, or a region Observe draws).</summary>
    public static bool Exists(Visual root, Visual relativeTo, IReadOnlyList<string> names) =>
        names.Any(n => FindAny(root, n) != null) || SceneRegions(root, relativeTo).Any(r => names.Contains(r.Item1));

    /// <summary>A named control that is shown, even if it is scrolled out of view.</summary>
    static Control? FindAny(Visual root, string name) =>
        root.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.IsEffectivelyVisible && NameOf(c) == name);

    /// <summary>Scrolls the nearest scroll viewer so the part sits in its upper third, when it isn't fully in view.</summary>
    public static void EnsureVisible(Control c)
    {
        var sv = c.FindAncestorOfType<ScrollViewer>();
        if (sv?.Content is not Visual content || c.TranslatePoint(new Point(0, 0), content) is not Point p) return;
        double top = p.Y, h = c.Bounds.Height, view = sv.Viewport.Height;
        if (view <= 0) return;
        double y0 = sv.Offset.Y;
        if (top >= y0 + 8 && top + Math.Min(h, view * 0.7) <= y0 + view - 8) return; // already in view
        double y = Math.Clamp(top - Math.Max(24, view * 0.18), 0, Math.Max(0, sv.Extent.Height - view));
        sv.Offset = new Vector(sv.Offset.X, y);
    }
}

// ---------------------------------------------------------------------------------------------------- overlay

/// <summary>
/// Draws over the whole window: dims everything but the part being explained, frames it, and floats a card beside
/// it with Back and Next. The card glides from part to part. Clicks outside the card reach the app, so you can try
/// what the card describes. Also shows Observe's narration cues, the same way.
/// </summary>
public sealed class CoachOverlay : Panel
{
    readonly Spotlight _spot = new() { IsHitTestVisible = false };
    readonly Border _card;
    readonly StackPanel _cardBody = new() { Spacing = 8 };
    readonly DispatcherTimer _tick;
    readonly Dictionary<string, Control> _cache = new();
    Visual? _root;

    WalkthroughDef? _tour;
    int _index;             // the stop on the card
    int _pending;           // the stop being moved to (the card's own while still): Back and Next count from it
    int _token;
    IReadOnlyList<string> _targets = Array.Empty<string>();
    string _place = "auto";
    Rect? _shown;           // the frame as drawn (it glides toward the target)
    Point? _cardAt;         // the card as drawn
    bool _narration;
    string[][] _keepClear = Array.Empty<string[]>(); // a narration card stays below these parts (the page's controls)

    /// <summary>Runs a stop's "do" (navigation, opening a Calculator step, running agents).</summary>
    public Func<string, Task>? Act { get; set; }
    /// <summary>Fills placeholders in a target name ({step}: the lab's first measured step).</summary>
    public Func<string, string>? Expand { get; set; }
    public Glossary? Glossary { get; set; }
    /// <summary>The narration card's Continue (a paused replay goes on) and Hide.</summary>
    public event Action? CueContinue;
    public event Action? CueHide;
    public event Action<string>? Finished;

    public bool IsTourActive => _tour != null;
    public bool IsNarrating => _narration;
    public int Index => _index;

    public CoachOverlay()
    {
        IsHitTestVisible = true;
        Background = null; // empty areas pass clicks through to the app
        _card = new Border
        {
            Width = 370,
            Background = Skin.Card,
            BorderBrush = Skin.Amb,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 13, 16, 14),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            BoxShadow = BoxShadows.Parse("0 10 30 0 #C0000000"),
            Child = _cardBody,
            IsVisible = false,
        };
        Ui.Tour(_card, "TourCoachCard");
        Children.Add(_spot);
        Children.Add(_card);
        IsVisible = false;
        _tick = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) => Follow());
    }

    /// <summary>The window's content (the overlay looks for parts in it).</summary>
    public void Attach(Visual root) => _root = root;

    // ---- walkthrough

    public void Start(WalkthroughDef tour, int index = 0)
    {
        HideCue(silent: true);
        _tour = tour;
        _index = _pending = Math.Clamp(index, 0, Math.Max(0, tour.Steps.Count - 1));
        _shown = null; _cardAt = null;
        IsVisible = true;
        _tick.Start();
        _ = StartAt(Math.Clamp(index, 0, Math.Max(0, tour.Steps.Count - 1)));
    }

    async Task StartAt(int index, int dir = +1)
    {
        int token = ++_token;
        _pending = index;
        Moving();
        // Put the page where this stop expects it: the earlier stops' actions, the last one of each kind (the tab
        // they left open, the step they scrolled to, the page they opened), in order. Running agents is a
        // demonstration, not a place, so it isn't repeated.
        if (_tour != null)
            foreach (var act in Restoring(_tour, index))
            {
                if (token != _token || Act == null) return;
                try { await Act(act); } catch { }
            }
        if (token == _token) await GoTo(index, dir);
    }

    /// <summary>The actions that put the page where stop <paramref name="index"/> expects it: of the stops before it,
    /// the last "do" of each kind (nav, tab, scroll, calc), in their order. "observe" actions are left out.</summary>
    public static IReadOnlyList<string> Restoring(WalkthroughDef tour, int index)
    {
        var last = new Dictionary<string, (int at, string act)>();
        for (int i = 0; i < Math.Min(index, tour.Steps.Count); i++)
            if (tour.Steps[i].Do is { Length: > 0 } act && act.Split(':')[0] is var verb && verb != "observe")
                last[verb] = (i, act);
        return last.Values.OrderBy(v => v.at).Select(v => v.act).ToList();
    }

    public void Stop()
    {
        var page = _tour?.Page;
        _tour = null;
        _token++;
        _card.IsVisible = false;
        _spot.Hole = null; _spot.Dim = 0; _spot.InvalidateVisual();
        _cache.Clear();
        if (!_narration) { IsVisible = false; _tick.Stop(); }
        if (page != null) Finished?.Invoke(page);
    }

    /// <summary>The next stop, counted from the one being moved to, so a quick second press isn't lost.</summary>
    public void Next() { if (_tour != null) _ = GoTo(_pending + 1, +1); }
    /// <summary>The stop before: the page is first put back where that stop expects it (a later stop may have
    /// opened another tab).</summary>
    public void Back() { if (_tour != null && _pending > 0) _ = StartAt(_pending - 1, -1); }

    /// <summary>While moving, the card on screen is the old stop's: dim it, and keep its buttons from acting on it.</summary>
    void Moving()
    {
        if (!_card.IsVisible || _narration) return;
        _card.Opacity = 0.55;
        _cardBody.IsEnabled = false;
    }

    async Task GoTo(int index, int dir)
    {
        if (_tour == null) return;
        int token = ++_token;
        Moving();
        while (index >= 0 && index < _tour.Steps.Count)
        {
            _pending = index;
            var s = _tour.Steps[index];
            if (s.Do is { Length: > 0 } act && Act != null)
            {
                try { await Act(act); } catch { /* a stop that can't act still explains */ }
                if (token != _token) return;
            }
            var names = s.Target.Select(t => Expand?.Invoke(t) ?? t).ToList();
            // Parts appear after layout; give them a moment.
            int wait = Math.Max(0, s.WaitMs);
            if (wait > 0) await Task.Delay(wait);
            Rect? r = null;
            for (int i = 0; i < 12 && token == _token; i++)
            {
                _cache.Clear();
                if (i == 0 && _root != null && names.Select(n => TourTargets.Find(_root, n)).FirstOrDefault(c => c != null) is Control first)
                    TourTargets.EnsureVisible(first);
                await Task.Delay(40);
                if (_root != null && (r = TourTargets.Union(_root, this, names, _cache)) != null) break;
                // A part that's there but not laid out yet gets the full 1.4 s; one that isn't on the page at all
                // after a few layout passes (a console with no run yet) is skipped now, not after the full wait.
                if (i >= 3 && _root != null && !TourTargets.Exists(_root, this, names)) break;
                await Task.Delay(80);
            }
            if (token != _token || _tour == null) return;
            if (r != null)
            {
                _index = index;
                _targets = names;
                _place = s.Place;
                _narration = false;
                BuildTourCard(s);
                return;
            }
            index += dir; // its part isn't on this page now: skip it
        }
        if (token != _token || _tour == null) return;
        if (index >= _tour.Steps.Count) { Stop(); return; }
        // Back found nothing before: stay on the card that's shown.
        _pending = _index;
        _card.Opacity = 1;
        _cardBody.IsEnabled = true;
    }

    void BuildTourCard(WalkStep s)
    {
        var t = _tour!;
        _cardBody.Children.Clear();
        _cardBody.IsEnabled = true;
        _card.Opacity = 1;
        var close = Ui.Btn("✕", Stop);
        close.Padding = new Thickness(8, 2); close.MinHeight = 24; close.FontSize = 12;
        ToolTip.SetTip(close, "Close the tour (Esc)");
        var head = new DockPanel();
        DockPanel.SetDock(close, Dock.Right);
        head.Children.Add(close);
        head.Children.Add(Ui.T($"{t.Title} · {_index + 1} of {t.Steps.Count}", 12, Skin.Dim, wrap: false).Also(x => x.VerticalAlignment = VerticalAlignment.Center));
        _cardBody.Children.Add(head);
        _cardBody.Children.Add(Ui.T(s.Title, 17, Skin.Ink, FontWeight.SemiBold));
        if (s.Text.Length > 0)
            _cardBody.Children.Add(Glossary != null ? RichText.Build(s.Text, Glossary, 14, Skin.Soft) : Ui.T(s.Text, 14, Skin.Soft));

        var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        for (int i = 0; i < t.Steps.Count; i++)
            dots.Children.Add(new Border { Width = i == _index ? 14 : 6, Height = 6, CornerRadius = new CornerRadius(3), Background = i == _index ? Skin.Amb : Skin.Line });
        var back = Ui.Btn("← Back", Back);
        back.IsEnabled = _index > 0;
        bool last = _index >= t.Steps.Count - 1;
        var next = Ui.Btn(last ? "Done" : "Next →", last ? Stop : Next, "nv");
        var foot = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        var buttons = Ui.H(8, back, next);
        DockPanel.SetDock(buttons, Dock.Right);
        foot.Children.Add(buttons);
        foot.Children.Add(dots);
        _cardBody.Children.Add(foot);
        _card.BorderBrush = Skin.Amb;
        _card.IsVisible = true;
        _spot.Dim = 0.58;
        Dispatcher.UIThread.Post(() => next.Focus(), DispatcherPriority.Background);
    }

    // ---- narration (Observe's cues)

    /// <summary>
    /// Shows a narration cue next to its part; null hides it. A tour in progress wins: cues wait. The card stays below
    /// <paramref name="keepClear"/> (each in turn, while the card still fits under it), so it never covers the buttons
    /// the page is used with while it narrates.
    /// </summary>
    public void ShowCue(string? target, string title, string text, bool pause, IReadOnlyList<string>? keepClear = null)
    {
        if (_tour != null) return;
        if (target == null) { HideCue(silent: true); return; }
        _narration = true;
        _targets = new[] { target };
        _keepClear = keepClear?.Select(n => new[] { n }).ToArray() ?? Array.Empty<string[]>();
        _place = "auto";
        _cache.Clear();
        _cardBody.Children.Clear();
        _cardBody.IsEnabled = true;
        _card.Opacity = 1;
        var hide = Ui.Btn("Hide narration", () => { HideCue(silent: false); });
        var head = Ui.T("Narration", 12, Skin.Info, wrap: false);
        _cardBody.Children.Add(head);
        _cardBody.Children.Add(Ui.T(title, 17, Skin.Ink, FontWeight.SemiBold));
        if (text.Length > 0)
            _cardBody.Children.Add(Glossary != null ? RichText.Build(text, Glossary, 14, Skin.Soft) : Ui.T(text, 14, Skin.Soft));
        var foot = Ui.H(8, hide);
        if (pause)
        {
            var go = Ui.Btn("Continue ▸", () => { HideCue(silent: true); CueContinue?.Invoke(); }, "nv");
            foot.Children.Add(go);
            Dispatcher.UIThread.Post(() => go.Focus(), DispatcherPriority.Background);
        }
        foot.HorizontalAlignment = HorizontalAlignment.Right;
        foot.Margin = new Thickness(0, 6, 0, 0);
        _cardBody.Children.Add(foot);
        _card.BorderBrush = Skin.Info;
        _card.IsVisible = true;
        _spot.Dim = pause ? 0.45 : 0.25;
        IsVisible = true;
        _tick.Start();
    }

    void HideCue(bool silent)
    {
        if (!_narration) return;
        _narration = false;
        if (_tour == null)
        {
            _card.IsVisible = false;
            _spot.Hole = null; _spot.Dim = 0; _spot.InvalidateVisual();
            IsVisible = false;
            _tick.Stop();
        }
        if (!silent) CueHide?.Invoke();
    }

    // ---- following the part

    void Follow()
    {
        if (_root == null || !_card.IsVisible) return;
        var target = TourTargets.Union(_root, this, _targets, _cache);
        if (target is not Rect t) { _spot.Hole = null; _spot.InvalidateVisual(); return; }
        t = t.Inflate(6);
        _shown = _shown is Rect s ? Lerp(s, t, 0.28) : t;
        _spot.Hole = _shown;
        _spot.InvalidateVisual();

        _card.Measure(new Size(_card.Width + _card.Margin.Left, double.PositiveInfinity));
        // DesiredSize includes the margin that positions the card: take it out.
        var size = new Size(_card.Width, Math.Max(0, _card.DesiredSize.Height - _card.Margin.Top - _card.Margin.Bottom));
        var area = CardArea(size);
        var want = Place(t, size, area, _place);
        // Glide, unless the card is in the space it keeps clear (the control row just grew a row): jump out of it.
        _cardAt = _cardAt is Point c && c.Y >= area.Top ? new Point(c.X + (want.X - c.X) * 0.25, c.Y + (want.Y - c.Y) * 0.25) : want;
        _card.Margin = new Thickness(Math.Round(_cardAt.Value.X), Math.Round(_cardAt.Value.Y), 0, 0);
    }

    /// <summary>Where the card may go: the whole overlay, or for a narration card, the part below the parts it keeps clear.</summary>
    Rect CardArea(Size card)
    {
        double top = 0;
        if (_narration && _tour == null && _root != null)
            foreach (var name in _keepClear)
                if (TourTargets.Union(_root, this, name, _cache) is Rect k && k.Bottom > top && Bounds.Height - k.Bottom >= card.Height + 24)
                    top = k.Bottom;
        return new Rect(0, top, Bounds.Width, Math.Max(0, Bounds.Height - top));
    }

    static Rect Lerp(Rect a, Rect b, double k) => new(
        a.X + (b.X - a.X) * k, a.Y + (b.Y - a.Y) * k, a.Width + (b.Width - a.Width) * k, a.Height + (b.Height - a.Height) * k);

    /// <summary>Where the card goes: beside the part on the preferred side if it fits, else the first side that
    /// fits (below, above, right, left), else inside the part's lower right corner. Always inside the window.</summary>
    public static Point Place(Rect part, Size card, Size window, string prefer = "auto") => Place(part, card, new Rect(window), prefer);

    /// <summary>The same, inside <paramref name="area"/> (a narration card: below the page's controls).</summary>
    public static Point Place(Rect part, Size card, Rect area, string prefer = "auto")
    {
        const double gap = 14, m = 12;
        double cx = part.X + part.Width / 2 - card.Width / 2, cy = part.Y + part.Height / 2 - card.Height / 2;
        double ClampX(double x) => Math.Clamp(x, area.Left + m, Math.Max(area.Left + m, area.Right - card.Width - m));
        double ClampY(double y) => Math.Clamp(y, area.Top + m, Math.Max(area.Top + m, area.Bottom - card.Height - m));
        var sides = new List<string> { "below", "above", "right", "left" };
        if (sides.Remove(prefer)) sides.Insert(0, prefer);
        foreach (var side in sides)
        {
            switch (side)
            {
                case "below" when part.Bottom + gap + card.Height <= area.Bottom - m: return new(ClampX(cx), Math.Max(part.Bottom + gap, area.Top + m));
                case "above" when part.Top - gap - card.Height >= area.Top + m: return new(ClampX(cx), part.Top - gap - card.Height);
                case "right" when part.Right + gap + card.Width <= area.Right - m: return new(part.Right + gap, ClampY(cy));
                case "left" when part.Left - gap - card.Width >= area.Left + m: return new(part.Left - gap - card.Width, ClampY(cy));
            }
        }
        return new(ClampX(part.Right - card.Width - 16), ClampY(part.Bottom - card.Height - 16));
    }

    /// <summary>The dim layer with a hole for the part, and the amber frame around it.</summary>
    sealed class Spotlight : Control
    {
        public Rect? Hole { get; set; }
        public double Dim { get; set; }

        public override void Render(DrawingContext ctx)
        {
            var all = new Rect(Bounds.Size);
            if (Dim <= 0) return;
            var dim = new SolidColorBrush(Color.FromArgb((byte)(Dim * 255), 0, 0, 0));
            if (Hole is not Rect h) { ctx.DrawRectangle(dim, null, all); return; }
            const double r = 10;
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.SetFillRule(FillRule.EvenOdd);
                c.BeginFigure(all.TopLeft, true); c.LineTo(all.TopRight); c.LineTo(all.BottomRight); c.LineTo(all.BottomLeft); c.EndFigure(true);
                double rr = Math.Min(r, Math.Min(h.Width, h.Height) / 2);
                c.BeginFigure(new Point(h.Left + rr, h.Top), true);
                c.LineTo(new Point(h.Right - rr, h.Top)); c.ArcTo(new Point(h.Right, h.Top + rr), new Size(rr, rr), 0, false, SweepDirection.Clockwise);
                c.LineTo(new Point(h.Right, h.Bottom - rr)); c.ArcTo(new Point(h.Right - rr, h.Bottom), new Size(rr, rr), 0, false, SweepDirection.Clockwise);
                c.LineTo(new Point(h.Left + rr, h.Bottom)); c.ArcTo(new Point(h.Left, h.Bottom - rr), new Size(rr, rr), 0, false, SweepDirection.Clockwise);
                c.LineTo(new Point(h.Left, h.Top + rr)); c.ArcTo(new Point(h.Left + rr, h.Top), new Size(rr, rr), 0, false, SweepDirection.Clockwise);
                c.EndFigure(true);
            }
            ctx.DrawGeometry(dim, null, g);
            var amber = Color.Parse("#ffc233");
            for (int i = 3; i >= 1; i--) // a soft glow, then the frame
                ctx.DrawRectangle(null, new Pen(new SolidColorBrush(amber, 0.10), 2 + i * 3), new RoundedRect(h, r));
            ctx.DrawRectangle(null, new Pen(new SolidColorBrush(amber), 2.5), new RoundedRect(h, r));
        }
    }
}
