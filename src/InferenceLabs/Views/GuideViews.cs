using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace InferenceLabs;

/// <summary>Where you are on the learning route: what's done, what's next, whether a lab's needs are met.</summary>
public static class Route
{
    /// <summary>Failed: Setup found it broken, or the step that provides it ran and failed (a red ✕, as on Setup).</summary>
    public enum NeedState { Met, Missing, Warning, Failed, Unknown }

    /// <summary>A need's state, and a few words on it ("not checked yet", "Lab 2 hasn't run it").</summary>
    public static (NeedState state, string note) Need(AppState app, NeedDef n)
    {
        if (n.Kind == "step" && n.Lab is { } lab && n.Step is { } step)
        {
            if (StepDone(app, lab, step)) return (NeedState.Met, "done");
            var nb = app.NotebookFor(lab);
            return nb.Failed(step) ? (NeedState.Failed, $"ran in Lab {LabNumber(app, lab)} but failed: open it to see why")
                : nb.Stopped(step) ? (NeedState.Missing, $"stopped before it finished in Lab {LabNumber(app, lab)}: run it again")
                : (NeedState.Missing, $"not run yet in Lab {LabNumber(app, lab)}");
        }
        if (n.Kind == "setup" && n.Check is { } check)
        {
            // The keys dialog updates the key state at once, without a new Setup check.
            // (A key check that couldn't reach Ubuntu says nothing about the key.)
            if (check == "key-nv" && app.KeysChecked && app.WslOk)
                return app.NvKey ? (NeedState.Met, "set") : (NeedState.Missing, "not set");
            var row = app.Ready.Rows.FirstOrDefault(r => r.Id == check);
            // The earlier lab step that provides it (uv and AIPerf, from Lab 1) settles it when Setup hasn't answered,
            // or answered before that step ran.
            if (row is not { Level: Level.Good } && n.Lab is { } l && n.Step is { } s && StepDone(app, l, s)
                && (row is null || app.NotebookFor(l).LastSuccess(s) is { } at && at > app.Ready.LocalAt))
                return (NeedState.Met, $"done in Lab {LabNumber(app, l)}");
            if (row is null) return (NeedState.Unknown, WhyUnchecked(app, check));
            return row.Level switch
            {
                Level.Good => (NeedState.Met, row.Summary),
                Level.Warn => (NeedState.Warning, row.Summary),
                Level.Bad => (NeedState.Failed, row.Summary),
                // Setup reports a missing GPU, Docker or key as Info ("not available", "not set"): for a lab that needs it, it's missing.
                _ => (NeedState.Missing, row.Summary),
            };
        }
        return (NeedState.Unknown, "");
    }

    static bool StepDone(AppState app, string lab, string step) =>
        app.Labs.FirstOrDefault(l => l.Id == lab) is { } def && def.Step(step) is { } sd
            ? app.NotebookFor(lab).Done(def, sd)
            : app.NotebookFor(lab).Settled(step);

    /// <summary>Online checks run only when you ask; the local ones stop when Ubuntu doesn't answer.</summary>
    static readonly HashSet<string> Online = new() { "online", "hf-token", "hf-tokenizer", "hf-meta", "nv-endpoint" };

    static string WhyUnchecked(AppState app, string check)
    {
        var r = app.Ready;
        if (app.Checking) return "checking…";
        if (r.Rows.Count == 0) return "Setup hasn't checked yet";
        if (Online.Contains(check)) return "needs Setup's online checks";
        if (r.Rows.FirstOrDefault(x => x.Id == "wsl") is { Level: Level.Bad })
            return ShellHost.Current.IsWsl ? "not checked: Setup couldn't reach Ubuntu at its last check" : "not checked: Setup couldn't run bash at its last check";
        return "not checked";
    }

    public static int LabNumber(AppState app, string labId) => app.Labs.FirstOrDefault(l => l.Id == labId)?.Number ?? 0;

    public static (int done, int total) Progress(AppState app, LabDef lab) => app.NotebookFor(lab.Id).Progress(lab);

    public static bool Done(AppState app, LabDef lab)
    {
        var (d, t) = Progress(app, lab);
        return t > 0 && d == t;
    }

    /// <summary>The first lab on the route that isn't done, or null when every lab is.</summary>
    public static LabDef? Next(AppState app)
    {
        foreach (var id in app.Guide.Route)
            if (app.Labs.FirstOrDefault(l => l.Id == id) is { IsReady: true } lab && !Done(app, lab)) return lab;
        return null;
    }

    public static (IBrush brush, string label) Realness(string r) => r switch
    {
        "hosted" => (Skin.Info, "Real · hosted server"),
        "measured" => (Skin.GoodText, "Real · your GPU"),
        "mixed" => (MixedInk, "Partly real"),
        "predicted" => (Skin.Insight, "Predicted"),
        "simulated" => (SimulatedInk, "Simulated"),
        _ => (Skin.Soft, r),
    };

    // Their own hues: amber already means "missing" in the needs lists, and predicted and simulated must differ.
    static readonly IBrush MixedInk = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#4fd1c5"));
    static readonly IBrush SimulatedInk = new Avalonia.Media.Immutable.ImmutableSolidColorBrush(Color.Parse("#f29ad8"));

    /// <summary>A measured number as the report shows it: ×2.31 for a ratio, 62.5% for a share, 3 for a count.</summary>
    public static string FormatValue(double v, string? unit)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        unit ??= "";
        if (unit is "×" or "x") return "×" + v.ToString("0.00", inv);
        if (unit == "%") return v.ToString("0.#", inv) + "%";
        if (Math.Abs(v - Math.Round(v)) < 1e-9 && Math.Abs(v) < 1e6) return Ui.Fmt(v, unit, 0);
        return Ui.Fmt(v, unit);
    }

    public static (string icon, IBrush brush) Look(NeedState s) => s switch
    {
        NeedState.Met => ("✓", Skin.GoodText),
        NeedState.Missing => ("○", Skin.Amb),
        NeedState.Warning => ("!", Skin.Warn),
        NeedState.Failed => ("✕", Skin.CriticalText),
        _ => ("·", Skin.Dim),
    };

    public static string Minutes(int m) => m >= 60 ? $"about {m / 60} h{(m % 60 > 0 ? $" {m % 60} min" : "")}" : $"about {m} min";
}

/// <summary>
/// The card on top of a lab: its stage, time, what's real, what it teaches, what you'll be able to explain, and
/// what it needs, each with its state and a way to fix it.
/// </summary>
public sealed class LabGuideCard : Border
{
    readonly LabContext _ctx;
    readonly LabGuideDef _g;
    readonly StackPanel _needs = new() { Spacing = 6 };
    readonly TextBlock _progress = Ui.T("", 13, Skin.Soft, wrap: false);

    public LabGuideCard(LabContext ctx, LabGuideDef g)
    {
        _ctx = ctx;
        _g = g;
        var app = ctx.App;
        var stage = app.Guide.StageOf(ctx.Lab.Id);
        int stageNo = stage is null ? 0 : app.Guide.Stages.IndexOf(stage) + 1;
        var (rb, rl) = Route.Realness(g.Realness);

        var facts = new WrapPanel { Orientation = Orientation.Horizontal };
        void Fact(Control c) { c.Margin = new Thickness(0, 0, 10, 6); facts.Children.Add(c); }
        if (stage is not null) Fact(Ui.Pill($"Stage {stageNo} of {app.Guide.Stages.Count} · {stage.Title}", Skin.Ink, Skin.Line));
        Fact(Ui.Pill(Route.Minutes(g.Minutes), Skin.Soft, Skin.Line));
        Fact(Ui.Pill(rl, rb));
        Fact(_progress);
        _progress.VerticalAlignment = VerticalAlignment.Center;

        var left = Ui.V(10,
            facts,
            Ui.T(g.Teaches, 15, Skin.G, FontWeight.SemiBold),
            Ui.V(4,
                Ui.T("Outcome", 12.5, Skin.Dim, FontWeight.SemiBold),
                RichText.Build(g.Outcome, ctx.Glossary, 15.5)));
        var right = Ui.V(8, _needsTitle, _needs);
        right.MinWidth = 280;
        right.MaxWidth = 380; // long Setup notes wrap rather than squeeze the outcome

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,28,Auto") };
        grid.Children.Add(left);
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        Child = grid;
        Background = Skin.Card;
        BorderBrush = Skin.Line;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(14);
        Padding = new Thickness(20, 16);

        app.ReadyChanged += Paint;
        app.ProgressChanged += Paint;
        app.KeysChanged += Paint;
        Paint();
    }

    /// <summary>Its lab page is gone: the app's events no longer reach it.</summary>
    public void Detach()
    {
        _ctx.App.ReadyChanged -= Paint;
        _ctx.App.ProgressChanged -= Paint;
        _ctx.App.KeysChanged -= Paint;
    }

    readonly TextBlock _needsTitle = Ui.T("", 14, Skin.Ink, FontWeight.SemiBold);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Paint();
    }

    public void Paint()
    {
        var app = _ctx.App;
        var (d, t) = _ctx.Notebook.Progress(_ctx.Lab);
        _progress.Text = t == 0 ? "" : d == t ? $"✓ all {t} steps done" : $"{d} of {t} steps done";
        _progress.Foreground = t > 0 && d == t ? Skin.GoodText : Skin.Soft;
        _needsTitle.Text = _g.Needs.Count == 0 ? "Needs nothing from earlier labs" : t > 0 && d == t ? "What it needed" : "Before you start";
        _needs.Children.Clear();
        bool setupOpen = false;
        foreach (var n in _g.Needs)
        {
            var (state, note) = Route.Need(app, n);
            var (icon, brush) = Route.Look(state);
            var mark = Ui.T(icon, 15, brush, FontWeight.Bold, wrap: false);
            var text = Ui.V(1, Ui.T(n.Label, 14, Skin.Ink), Ui.T(note, 12, state == Route.NeedState.Met ? Skin.Dim : brush));
            var row = Ui.Bullet(mark, text, 8);
            ToolTip.SetTip(row, n.Why);
            if (state != Route.NeedState.Met && n.Kind == "step" && n.Lab is { } lab)
            {
                // Each earlier lab gets its own button, scrolled to the step that's needed.
                var go = Small($"Open Lab {Route.LabNumber(app, lab)} →", () => app.Navigate?.Invoke(lab, n.Step));
                _needs.Children.Add(Ui.V(0, row, go));
            }
            else
            {
                setupOpen |= state != Route.NeedState.Met;
                _needs.Children.Add(row);
            }
        }
        // Setup's needs share one button: it's one page, and it checks them all at once.
        if (setupOpen) _needs.Children.Add(Small("Open Setup →", () => app.Navigate?.Invoke("setup", null)));
    }

    static Button Small(string text, Action go)
    {
        var b = Ui.Btn(text, go);
        b.Padding = new Thickness(10, 3);
        b.MinHeight = 28;
        b.FontSize = 12.5;
        b.Margin = new Thickness(23, 4, 0, 0);
        b.HorizontalAlignment = HorizontalAlignment.Left;
        return b;
    }
}

/// <summary>A pointer under a step: "while this runs, open Observe", "after this step, take it to the Calculator".</summary>
public sealed class PointerCallout : Border
{
    readonly PointerDef _p;
    readonly StepView _step;
    readonly LabContext _ctx;
    readonly Func<string, (double? n, string? s)>? _value;
    readonly TextBlock _when = Ui.T("", 12.5, Skin.Dim, FontWeight.SemiBold, wrap: false);

    public PointerCallout(PointerDef p, StepView step, LabContext ctx, Func<string, (double? n, string? s)>? value)
    {
        _p = p;
        _step = step;
        _ctx = ctx;
        _value = value;
        bool observe = p.To == "observe";
        var go = Ui.Btn(observe ? "Open Observe →" : "Open the Calculator →", Go, "ghost");
        var text = Ui.V(3, _when, RichText.Build(p.Text, ctx.Glossary, 14.5, Skin.Soft));
        var icon = Ui.T(observe ? "◉" : "∑", 18, Skin.G, FontWeight.Bold, wrap: false);
        var dock = new DockPanel();
        DockPanel.SetDock(go, Dock.Right);
        DockPanel.SetDock(icon, Dock.Left);
        icon.Margin = new Thickness(0, 0, 12, 0);
        go.Margin = new Thickness(12, 0, 0, 0);
        dock.Children.Add(go);
        dock.Children.Add(icon);
        dock.Children.Add(text);
        Child = dock;
        CornerRadius = new CornerRadius(10);
        BorderThickness = new Thickness(1);
        Padding = new Thickness(14, 10);
        Margin = new Thickness(24, -8, 0, 0);
        Paint();
    }

    /// <summary>Lit while it matters: during the run for "while", once the step has run for "after".</summary>
    public void Paint()
    {
        bool running = _step.IsRunning;
        bool ran = _ctx.Notebook.Settled(_p.Step);
        bool now = _p.When == "after" ? ran && !running : running;
        _when.Text = _p.When == "after" ? (ran ? "NOW THAT THIS STEP HAS RUN" : "AFTER THIS STEP") : (running ? "NOW, WHILE IT RUNS" : "WHILE THIS STEP RUNS");
        _when.Foreground = now ? Skin.G : Skin.Dim;
        Background = now ? Skin.CardHi : Skin.Panel;
        BorderBrush = now ? Skin.Nv : Skin.Line;
    }

    void Go()
    {
        if (_p.To == "calculator" && _p.Value is { } id && _value?.Invoke(id).n is double rps && rps > 0 && _ctx.App.UseInCalculator is { } use)
            use(rps, $"Lab {_ctx.Lab.Number}, {_step.Def.Title}");
        else _ctx.App.Navigate?.Invoke(_p.To, null);
    }
}

/// <summary>
/// Explain it back: three questions on the Report tab, about your own results. Before the lab has any, they wait in
/// one line above the report. Once it has, the report waits behind them until you answer or skip; a skip before the
/// lab was finished asks once more when it is. Afterwards they fold to one line, and opened they show what a good
/// answer covers beside yours.
/// </summary>
public sealed class RecallPanel : Border
{
    readonly LabContext _ctx;
    readonly List<RecallDef> _qs;
    readonly Func<string, (double? n, string? s)>? _value;
    readonly Func<string, double, string?, string?>? _format;
    readonly Action _changed;
    bool _expanded;

    public RecallPanel(LabContext ctx, List<RecallDef> questions, Func<string, (double? n, string? s)>? value, Action changed,
        Func<string, double, string?, string?>? format = null)
    {
        Name = "TourRecall";
        _ctx = ctx;
        _qs = questions;
        _value = value;
        _format = format;
        _changed = changed;
        Background = Skin.Card;
        BorderBrush = Skin.Line;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(14);
        Padding = new Thickness(22, 18);
        Margin = new Thickness(28, 16, 28, 0);
        VerticalAlignment = VerticalAlignment.Top;
        Build();
    }

    /// <summary>The report waits behind the questions.</summary>
    public bool Gating
    {
        get
        {
            var nb = _ctx.Notebook;
            if (!HasResults) return false;
            if (!nb.ReportOpened) return true;
            if (nb.RecallSkippedAt < 0) return false;
            // Skipped mid-lab: ask once more now that it's finished, until you open the report again (typing the last
            // answer doesn't open it for you).
            var (d, t) = nb.Progress(_ctx.Lab);
            return d == t && nb.RecallSkippedAt < t;
        }
    }

    /// <summary>Something the questions are about has run: a measurement, not setup or a server starting.</summary>
    public bool HasResults => Notebook.Counted(_ctx.Lab).Any(s => s.Kind is not ("setup" or "service") && _ctx.Notebook.Done(_ctx.Lab, s));

    int Answered => _qs.Count(q => _ctx.Notebook.Recall.GetValueOrDefault(q.Id, "").Trim().Length > 0);

    /// <summary>Rebuild after a run: the first results open the gate.</summary>
    public void Refresh() => Build();

    void Build()
    {
        var nb = _ctx.Notebook;
        if (!HasResults && !nb.ReportOpened && !_expanded)
        {
            Child = Ui.V(2,
                Ui.T("Explain it back", 16, Skin.Ink, FontWeight.SemiBold),
                Ui.T($"{_qs.Count} questions about your results wait here. They open before the report once you've run the lab's first measurements.", 13, Skin.Soft));
            return;
        }
        if (!Gating && !_expanded)
        {
            var open = Ui.Btn("Show the questions and what a good answer covers", () => { _expanded = true; Build(); });
            var line = new DockPanel();
            DockPanel.SetDock(open, Dock.Right);
            line.Children.Add(open);
            line.Children.Add(Ui.V(2,
                Ui.T("Explain it back", 16, Skin.Ink, FontWeight.SemiBold),
                Ui.T(Answered == _qs.Count ? $"You answered all {_qs.Count} questions." : $"You answered {Answered} of {_qs.Count} questions.", 13, Skin.Soft)));
            Child = line;
            return;
        }

        var body = new StackPanel { Spacing = 16 };
        body.Children.Add(Ui.V(4,
            Ui.T("Explain it back", 20, Skin.Ink, FontWeight.SemiBold),
            Ui.T(Gating
                ? "Before the report: answer in your own words, as if explaining it to a colleague. Then compare with what a good answer covers."
                : "Your answers, beside what a good answer covers.", 14, Skin.Soft)));
        int i = 0;
        foreach (var q in _qs)
        {
            i++;
            var box = new TextBox
            {
                Text = nb.Recall.GetValueOrDefault(q.Id, ""),
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 64,
                FontSize = 14,
                PlaceholderText = "Your answer…",
            };
            box.TextChanged += (_, _) =>
            {
                nb.Recall[q.Id] = box.Text ?? "";
                // Answering all of them with the report open settles an earlier skip, so finishing the lab won't ask again.
                if (!Gating && Answered == _qs.Count) nb.RecallSkippedAt = -1;
                nb.Save();
                if (_check is { } c) c.IsEnabled = Answered == _qs.Count;
            };
            var item = Ui.V(8, Ui.T($"{i}. {q.Question}", 15.5, Skin.Ink, FontWeight.SemiBold), box);
            Ui.Tour(item, $"TourRecallQuestion_{i - 1}");
            if (!Gating)
            {
                var covers = Ui.V(4, Ui.T("A good answer covers", 12.5, Skin.G, FontWeight.SemiBold), RichText.Build(q.Answer, _ctx.Glossary, 14.5, Skin.Soft));
                if (q.Value is { } v && _value?.Invoke(v) is var (n, s) && (n is not null || s is { Length: > 0 }))
                    covers.Children.Add(Ui.T("Your run: " + (n is double d ? _format?.Invoke(v, d, q.Unit) ?? Route.FormatValue(d, q.Unit) : s), 13.5, Skin.Ink, FontWeight.SemiBold));
                item.Children.Add(new Border { BorderBrush = Skin.Nv, BorderThickness = new Thickness(3, 0, 0, 0), Padding = new Thickness(12, 4, 0, 4), Child = covers });
            }
            body.Children.Add(item);
        }

        if (Gating)
        {
            _check = Ui.Btn("Compare with a good answer and open the report", () => Open(skipped: false), "nv");
            _check.IsEnabled = Answered == _qs.Count;
            var skip = Ui.Btn("Open the report without answering", () => Open(skipped: true));
            body.Children.Add(Ui.Tour(Ui.H(10, _check, skip), "TourRecallGate"));
        }
        else
            body.Children.Add(Ui.Btn("Fold the questions away", () => { _expanded = false; Build(); }));
        Child = body;
    }

    Button? _check;

    /// <summary>The questions with your answers and what a good answer covers, for report.md.</summary>
    public string Markdown()
    {
        var sb = new System.Text.StringBuilder("## Explain it back\n\n");
        int i = 0;
        foreach (var q in _qs)
        {
            var mine = _ctx.Notebook.Recall.GetValueOrDefault(q.Id, "").Trim();
            sb.Append($"**{++i}. {q.Question}**\n\n");
            sb.Append($"Your answer: {(mine.Length > 0 ? mine : "(not answered)")}\n\n");
            sb.Append($"A good answer covers: {Plain(q.Answer)}\n\n");
        }
        return sb.ToString();
    }

    static string Plain(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"\[\[(?:[^\]|]+\|)?([^\]]+)\]\]", "$1");

    void Open(bool skipped)
    {
        var nb = _ctx.Notebook;
        nb.ReportOpened = true;
        nb.RecallSkippedAt = skipped && Answered < _qs.Count ? nb.Progress(_ctx.Lab).done : -1;
        nb.Save();
        _expanded = Answered > 0;
        Build();
        _changed();
    }
}
