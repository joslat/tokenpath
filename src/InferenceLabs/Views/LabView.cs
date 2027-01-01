using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace InferenceLabs;

/// <summary>One lab: its own page with guidance, live runs, a report and the glossary.</summary>
public sealed class LabView : Grid
{
    readonly TabControl _tabs = new();
    readonly ScrollViewer _runScroll;
    readonly StackPanel _runStack = new() { Spacing = 18, Margin = new Thickness(28, 12, 28, 80) };
    readonly ReportView _report;
    readonly TextBlock _budget = Ui.T("", 13.5, Skin.Soft, wrap: false);

    public LabView(LabDef lab, AppState app)
    {
        Ctx = new LabContext(lab, app);
        RowDefinitions = new RowDefinitions("Auto,*");

        // Top bar: always visible.
        var strict = new CheckBox { Content = Ui.T("Predict first", 14, Skin.Ink, wrap: false), IsChecked = Ctx.Notebook.Strict, VerticalAlignment = VerticalAlignment.Center, Name = "TourPredictFirst" };
        ToolTip.SetTip(strict, "When on, a step with prediction boxes won't run until you've written your predictions. Predicting first is what makes a measurement teach you something.");
        strict.IsCheckedChanged += (_, _) =>
        {
            Ctx.Notebook.Strict = strict.IsChecked == true;
            Ctx.Notebook.Save();
            foreach (var s in Ctx.Steps) s.RefreshGate();
        };
        var right = Ui.H(18, _budget, strict);
        var bar = new DockPanel { Margin = new Thickness(28, 14, 28, 4) };
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        bar.Children.Add(Ui.H(12,
            new Border { Background = Skin.Nv, CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 2), VerticalAlignment = VerticalAlignment.Center, Child = Ui.T($"LAB {lab.Number}", 13, Skin.OnNv, FontWeight.Bold, wrap: false) },
            Ui.T(lab.Title, 19, Skin.Ink, FontWeight.SemiBold, wrap: false)));
        Children.Add(bar);

        // Run page: readiness first (Lab 1 is where the setup gets used), then the lab.
        if (lab.Id == "lab1")
        {
            _runStack.Children.Add(_readyCard);
            app.ReadyChanged += PaintReady;
            _detach += () => app.ReadyChanged -= PaintReady;
            PaintReady();
        }
        _runStack.Children.Add(Ui.Tour(IntroCard(lab), "TourIntro"));
        var guide = app.Guide.For(lab.Id);
        if (guide != null) _runStack.Children.Add(GuideCard = Ui.Tour(new LabGuideCard(Ctx, guide), "TourGuideCard"));
        if (lab.HasStations) _runStack.Children.Add(StationHero(lab));
        _paramsCard = ParamsCard(lab);
        _runStack.Children.Add(_paramsCard);
        int stationNo = 0;
        foreach (var section in lab.Sections)
        {
            int idx = lab.Sections.IndexOf(section) + 1;
            if (lab.HasStations && section.IsStation)
            {
                var block = new StationBlock(section, ++stationNo, Ctx, PaintStations, FocusLayers);
                _stations.Add(block);
                _runStack.Children.Add(block.Header);
                foreach (var step in section.Steps) AddStep(step, guide);
                _runStack.Children.Add(block.Footer);
                continue;
            }
            _runStack.Children.Add(Ui.V(6,
                Ui.T($"{idx} · {section.Title}", 24, Skin.Ink, FontWeight.SemiBold),
                Ctx.Rich(section.Intro, 15.5, Skin.Soft)));
            foreach (var step in section.Steps) AddStep(step, guide);
        }
        _runStack.Children.Add(Ui.T(guide is { Recall.Count: > 0 }
            ? "Done? Open the Report tab. It asks you to explain three things back first, then turns your runs into the numbers you get to say \"I measured\" about."
            : "Done? Open the Report tab: it turns your runs into the numbers you get to say \"I measured\" about.", 15, Skin.Soft));
        _runScroll = new ScrollViewer { Content = _runStack, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

        _report = new ReportView(Ctx);
        if (guide is { Recall.Count: > 0 })
        {
            _recall = new RecallPanel(Ctx, guide.Recall, _report.ValueOf, PlaceRecall, _report.Formatted);
            PlaceRecall();
            // The first results (or finishing the lab after a skip) can close the report behind the questions. Only a
            // change of state rebuilds the panel, so an answer you're typing keeps its focus through other runs.
            _recallState = (_recall.Gating, _recall.HasResults);
            void Recheck()
            {
                var now = (_recall.Gating, _recall.HasResults);
                if (now == _recallState) return;
                _recallState = now;
                _recall.Refresh();
                PlaceRecall();
            }
            Ctx.RunCompleted += _ => Dispatcher.UIThread.Post(Recheck);
            Ctx.App.ProgressChanged += Recheck;
            _detach += () => Ctx.App.ProgressChanged -= Recheck;
        }
        else _reportTab.Content = _report;
        _tabs.Classes.Add("lab");
        _tabs.Margin = new Thickness(16, 0, 0, 0);
        _tabs.Items.Add(new TabItem { Header = "Run the lab", Content = _runScroll, Name = "TourTabRun" });
        _tabs.Items.Add(_reportTab);
        _tabs.Items.Add(new TabItem { Header = "Glossary", Content = new GlossaryView(Ctx.Glossary), Name = "TourTabGlossary" });
        _tabs.SelectionChanged += (_, _) => { if (_tabs.SelectedIndex == 1) _report.Refresh(); };
        SetRow(_tabs, 1);
        Children.Add(_tabs);

        var tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        tick.Tick += (_, _) => Tick();
        tick.Start();
        app.KeysChanged += Tick;
        _detach += () => { tick.Stop(); app.KeysChanged -= Tick; };
        Tick();
        if (lab.HasStations)
        {
            Ctx.RunCompleted += _ => PaintStations();
            PaintStations();
        }
    }

    // ---------------------------------------------------------------- guide: header, pointers, explain it back

    public LabGuideCard? GuideCard { get; private set; }
    readonly List<PointerCallout> _pointers = new();
    Action? _detach;

    /// <summary>The page is gone (an import dropped it): its timer stops, and the app's events no longer reach it.</summary>
    public void Detach()
    {
        _detach?.Invoke();
        _detach = null;
        GuideCard?.Detach();
        foreach (var s in Ctx.Steps) s.Detach();
        Ctx.Detach();
    }
    readonly TabItem _reportTab = new() { Header = "Report", Name = "TourTabReport" };
    RecallPanel? _recall;
    (bool gating, bool results) _recallState;
    readonly ScrollViewer _recallScroll = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

    void AddStep(StepDef step, LabGuideDef? guide)
    {
        var sv = Ui.Tour(new StepView(step, Ctx), $"TourStep_{step.Id}");
        Ctx.Steps.Add(sv);
        _runStack.Children.Add(sv);
        if (guide == null) return;
        foreach (var p in guide.Pointers.Where(p => p.Step == step.Id))
        {
            var c = new PointerCallout(p, sv, Ctx, n => _report?.ValueOf(n) ?? (null, null));
            _pointers.Add(c);
            _runStack.Children.Add(c);
        }
    }

    /// <summary>Before you've answered (or skipped), the Report tab shows only the questions; afterwards they lead the report.</summary>
    void PlaceRecall()
    {
        if (_recall == null) return;
        _recallState = (_recall.Gating, _recall.HasResults);
        _recallScroll.Content = null;
        _report.Lead = null;
        if (_recall.Gating)
        {
            _recall.Margin = new Thickness(28, 18, 28, 60);
            _recall.MaxWidth = 1100;
            _recall.HorizontalAlignment = HorizontalAlignment.Left;
            _recallScroll.Content = _recall;
            _reportTab.Content = _recallScroll;
        }
        else
        {
            _recall.Margin = new Thickness(0);
            _recall.MaxWidth = double.PositiveInfinity;
            _recall.HorizontalAlignment = HorizontalAlignment.Stretch;
            _report.Lead = _recall;
            _report.LeadMarkdown = _recall.Markdown;
            _reportTab.Content = _report;
            _report.Refresh();
        }
    }

    // ---------------------------------------------------------------- stations

    readonly List<StationBlock> _stations = new();
    StackDiagram? _diagram;
    readonly TextBlock _progressBig = Ui.T("", 30, Skin.Ink, FontWeight.SemiBold, wrap: false);
    readonly TextBlock _progressSub = Ui.T("", 14, Skin.Soft);
    readonly ProgressBar _progressBar = new() { Minimum = 0, Height = 8, Foreground = Skin.Nv, Background = Skin.Line };

    /// <summary>The stack the stations build, and how far you are.</summary>
    Control StationHero(LabDef lab)
    {
        _diagram = new StackDiagram(Ctx);
        Ctx.ParamsChanged += () => _diagram?.InvalidateVisual(); // layer names may name a parameter (the port)
        int n = 0;
        foreach (var s in lab.Sections.Where(s => s.IsStation))
        {
            n++;
            foreach (var l in s.Layers)
            {
                if (!_diagram.Stations.TryGetValue(l, out var list)) _diagram.Stations[l] = list = new();
                list.Add(n);
            }
        }
        _progressBar.Maximum = n;
        var right = Ui.V(10,
            Ui.T("Your stack", 16, Skin.Ink, FontWeight.SemiBold),
            _progressBig, _progressBar, _progressSub,
            Ui.T("Point at a station's title further down and its layers are outlined here.", 12.5, Skin.Dim),
            Ui.Btn("Watch station 6's server in Observe →", () => Ctx.App.Navigate?.Invoke("observe", null)));
        if (lab.Coach.Length > 0)
            right.Children.Add(Ui.V(6,
                Ui.T("Coach Kernel", 14, Skin.G, FontWeight.SemiBold),
                Ui.T("Rather have an IDE agent walk you through all nine stations? This prompt makes it a coach: it teaches, asks you to predict, quizzes you, and never touches your keys.", 13, Skin.Soft),
                Ui.Btn("Copy the coach prompt", () => _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(lab.Coach))));
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,28,330") };
        Grid.SetColumn(right, 2);
        g.Children.Add(_diagram);
        g.Children.Add(right);
        return Ui.Card(g, 20);
    }

    void PaintStations()
    {
        if (_diagram == null) return;
        foreach (var b in _stations) b.Paint();
        int done = _stations.Count(b => b.Done);
        _diagram.Lit.Clear();
        foreach (var b in _stations.Where(b => b.Done))
            foreach (var l in b.Def.Layers) _diagram.Lit.Add(l);
        _progressBig.Text = $"{done} of {_stations.Count} stations";
        _progressBar.Value = done;
        _progressSub.Text = $"{_diagram.Lit.Count} of {Ctx.Lab.Stack.Count} layers covered" + (done == _stations.Count ? ". The whole stack is yours: open the Report tab." : "");
        _diagram.InvalidateVisual();
    }

    void FocusLayers(HashSet<string> layers)
    {
        if (_diagram == null) return;
        _diagram.Outlined.Clear();
        foreach (var l in layers) _diagram.Outlined.Add(l);
        _diagram.InvalidateVisual();
    }

    public LabContext Ctx { get; }

    readonly Border _readyCard = new();
    Border? _paramsCard;

    /// <summary>A compact copy of the Setup page's verdict, with what still needs doing.</summary>
    void PaintReady()
    {
        var app = Ctx.App;
        var r = app.Ready;
        var (level, headline, _) = app.Headline();
        if (app.Checking) (level, headline) = (Level.Info, "Checking your setup…");
        var (look, icon) = Checks.Look(level);
        var head = Ui.H(10,
            Ui.T(icon, 18, look.Mark, FontWeight.Bold, wrap: false),
            Ui.T("Setup: " + headline, 16, level == Level.Info ? Skin.Ink : look.Text, FontWeight.SemiBold, wrap: false),
            Ui.T(r.LocalAt is DateTime t ? $"checked {t.ToLocalTime():HH:mm}" : "not checked yet", 12.5, Skin.Dim, wrap: false));
        var open = Ui.Btn("Open Setup →", () => app.Navigate?.Invoke("setup", null));
        var again = Ui.Btn("↻  Check again", () => _ = app.RunChecksAsync(online: false));
        again.IsEnabled = !app.Checking;
        var bar = new DockPanel();
        var btns = Ui.H(8, again, open);
        DockPanel.SetDock(btns, Dock.Right);
        bar.Children.Add(btns);
        bar.Children.Add(head);
        var body = Ui.V(8, bar);
        foreach (var c in r.Rows.Where(x => x.Group != "For later labs" && x.Level is Level.Bad or Level.Warn).Take(5))
        {
            var (lk, ic) = Checks.Look(c.Level);
            var line = Ui.H(8, Ui.T(ic, 13.5, lk.Mark, FontWeight.Bold, wrap: false), Ui.T(c.Title, 13.5, Skin.Ink, FontWeight.SemiBold, wrap: false), Ui.T(c.Summary, 13.5, Skin.Soft, wrap: false));
            if (c.FixLabel != null && c.FixAction != null)
            {
                var b = Ui.Btn(c.FixLabel, () => _ = app.FixAsync(c.FixAction));
                b.MinHeight = 26;
                b.Padding = new Thickness(10, 2);
                b.FontSize = 12.5;
                line.Children.Add(b);
            }
            body.Children.Add(line);
        }
        _readyCard.Child = body;
        _readyCard.Background = Skin.Card;
        _readyCard.BorderBrush = look.Mark;
        _readyCard.BorderThickness = new Thickness(1, 1, 1, 1);
        _readyCard.CornerRadius = new CornerRadius(14);
        _readyCard.Padding = new Thickness(18, 12);
    }

    void Tick()
    {
        foreach (var s in Ctx.Steps) s.RefreshGate();
        foreach (var p in _pointers) p.Paint();
        if (Ctx.Lab.AllSteps.Any(s => s.IsHosted))
        {
            int used = Ctx.Budget.UsedLastMinute();
            _budget.Text = $"Hosted budget: {used} / {Ctx.Budget.Limit} requests in the last minute";
            _budget.Foreground = used == 0 ? Skin.Soft : used < Ctx.Budget.Limit * 0.75 ? Skin.Amb : Skin.Serious;
        }
    }

    Border IntroCard(LabDef lab)
    {
        var tags = new WrapPanel();
        // The guide card below gives the time; a tag with another estimate would only contradict it.
        bool timed = Ctx.App.Guide.For(lab.Id) is { Minutes: > 0 };
        foreach (var t in lab.Tags)
        {
            if (timed && IsTimeTag(t)) continue;
            var p = Ui.Pill(t, t.StartsWith("Free") ? Skin.G : Skin.Soft, t.StartsWith("Free") ? Skin.Nv : Skin.Line);
            p.Margin = new Thickness(0, 0, 8, 0);
            tags.Children.Add(p);
        }
        var why = RichText.Build(lab.Why, Ctx.Glossary, 16.5);
        why.MaxWidth = 1000;
        why.HorizontalAlignment = HorizontalAlignment.Left;
        return Ui.Card(Ui.V(14, tags, why,
            Ui.T("Tip: words in green with a dotted underline explain themselves on hover. So does every part of every command.", 13.5, Skin.Dim)), 22);
    }

    Border ParamsCard(LabDef lab)
    {
        var wrap = new WrapPanel();
        var fromCard = new List<Action>();
        var refill = new List<Action>();
        foreach (var p in lab.Params)
        {
            var box = new TextBox { Text = Ctx.Param(p.Id), FontFamily = Skin.Mono, FontSize = 13.5, Foreground = Skin.ParamInk, PlaceholderText = Ctx.DefaultFor(p.Id) is { Length: > 0 } d ? d : "(set before its step)" };
            // TextBox raises TextChanged later, on the dispatcher, even for the text it was built with: save only a
            // real change, or a value that was the default when the box was built becomes "your own" later.
            var last = box.Text;
            box.TextChanged += (_, _) =>
            {
                if (box.Text == last) return;
                last = box.Text;
                Ctx.SetParam(p.Id, box.Text ?? "");
            };
            var help = Ui.T(Ctx.Prose(p.Help), 12, Skin.Dim);
            if (p.Help.Contains("{{")) Ctx.ParamsChanged += () => help.Text = Ctx.Prose(p.Help);   // "{{model_big.weights_gb}} GB"
            var col = Ui.V(4, Ui.T(p.Label, 13, Skin.Soft, FontWeight.SemiBold), box, help);
            refill.Add(() => { if (box.Text != Ctx.Param(p.Id)) { last = Ctx.Param(p.Id); box.Text = last; } });
            if (p.Gpu != null)
            {
                // Where the value comes from, and the box follows the card unless you've typed your own.
                var where = Ui.T("", 12, Skin.GoodText);
                where.Name = $"ParamFrom_{p.Id}";
                col.Children.Insert(2, where);
                void Show(bool refill)
                {
                    var g = Ctx.App.Gpu;
                    // A new card refills a box you haven't typed into; while you type, the box is yours.
                    if (refill && !(Ctx.Notebook.Params.TryGetValue(p.Id, out var own) && own.Length > 0) && box.Text != Ctx.Param(p.Id))
                    {
                        last = Ctx.Param(p.Id);
                        box.Text = last;
                    }
                    box.PlaceholderText = Ctx.DefaultFor(p.Id);
                    where.Text = Ctx.FromCard(p.Id) && g != null
                        ? $"From your {g.Name}, {Ctx.App.GpuFrom?.Describe}." + (Ctx.App.GpuWarning != null ? " Setup found a different card: see Setup's Your GPU." : "")
                        : GpuText.Value(g, p.Gpu) is { } cv
                            ? $"Your own value. The {g!.Name}'s is {cv}: clear the box to use it."
                            : g != null
                                ? $"Setup doesn't know the {g.Name}'s value: look it up for your card."
                                : "Setup hasn't found your GPU yet: this is the RTX 3070's.";
                    where.Foreground = Ctx.App.GpuWarning != null && Ctx.FromCard(p.Id) ? Skin.Warn : Ctx.FromCard(p.Id) ? Skin.GoodText : Skin.Dim;
                }
                Show(false);
                box.TextChanged += (_, _) => Show(false);
                fromCard.Add(() => Show(true));
            }
            else
            {
                // A value the card's plan may set (a longer sweep on a bigger card): say so, and follow the card.
                var where = Ui.T("", 12, Skin.GoodText);
                where.Name = $"ParamFrom_{p.Id}";
                where.IsVisible = false;
                col.Children.Insert(2, where);
                void ShowPlan(bool refill)
                {
                    if (refill && !(Ctx.Notebook.Params.TryGetValue(p.Id, out var own) && own.Length > 0) && box.Text != Ctx.Param(p.Id))
                    {
                        last = Ctx.Param(p.Id);
                        box.Text = last;
                    }
                    box.PlaceholderText = Ctx.DefaultFor(p.Id) is { Length: > 0 } dd ? dd : "(set before its step)";
                    var planned = Ctx.Plan.Values.GetValueOrDefault(p.Id);
                    var bigger = Ctx.IdeaFromBiggerCard(p.Id);
                    where.Text = bigger is not null
                        ? $"Your own value, from an idea for {bigger.Label} cards: this card has {Ctx.App.Gpu!.MemoryGb:0.#} GB, so it may not fit. Clear the box to use the lab's value."
                        : planned is null ? ""
                        : Ctx.FromPlan(p.Id) is { } pv ? $"From {Ctx.Plan.Source}: {pv.Why}"
                        : $"Your own value. {Upper(Ctx.Plan.Source)} gives {planned.Value}: clear the box to use it.";
                    where.Foreground = bigger is not null ? Skin.Warn : Ctx.FromPlan(p.Id) != null ? Skin.GoodText : Skin.Dim;
                    where.IsVisible = where.Text.Length > 0;
                }
                ShowPlan(false);
                box.TextChanged += (_, _) => ShowPlan(false);
                fromCard.Add(() => ShowPlan(true));
            }
            col.Width = 360;
            col.Margin = new Thickness(0, 0, 18, 14);
            wrap.Children.Add(col);
        }
        if (fromCard.Count > 0)
        {
            void OnGpu() => Avalonia.Threading.Dispatcher.UIThread.Post(() => fromCard.ForEach(f => f()));
            // Shown again (after picking a card on Setup, say): catch up, then follow the card while shown.
            wrap.AttachedToVisualTree += (_, _) => { fromCard.ForEach(f => f()); Ctx.App.GpuChanged += OnGpu; };
            wrap.DetachedFromVisualTree += (_, _) => Ctx.App.GpuChanged -= OnGpu;
        }
        void OnApplied() => refill.ForEach(f => f());
        wrap.AttachedToVisualTree += (_, _) => { refill.ForEach(f => f()); Ctx.ValuesApplied += OnApplied; };
        wrap.DetachedFromVisualTree += (_, _) => Ctx.ValuesApplied -= OnApplied;

        var ideas = new StackPanel { Spacing = 8, Name = "PlanIdeas" };
        void ShowIdeas()
        {
            ideas.Children.Clear();
            foreach (var idea in Ctx.Plan.Ideas)
            {
                bool inUse = Ctx.IdeaInUse(idea);
                var chosen = idea;
                var use = Ui.Btn(inUse ? "In use ✓" : "Use it", () => Ctx.ApplyIdea(chosen), inUse ? "ghost" : "primary");
                use.IsEnabled = !inUse;
                use.Name = "PlanIdeaUse";
                var set = string.Join(" · ", idea.Values.Select(kv => $"{(Ctx.ParamDefs.TryGetValue(kv.Key, out var d) ? d.Label : kv.Key)}: {kv.Value}"));
                var body = Ui.V(4,
                    Ui.T($"Your card can do more · {idea.Title}", 14, Skin.Ink, FontWeight.SemiBold),
                    Ui.T(idea.Text, 13, Skin.Soft),
                    Ui.T($"Sets {set}. Clear a box to go back to the lab's value.", 12, Skin.Dim));
                var row = new DockPanel();
                DockPanel.SetDock(use, Dock.Right);
                use.VerticalAlignment = VerticalAlignment.Top;
                use.Margin = new Thickness(12, 0, 0, 0);
                row.Children.Add(use);
                row.Children.Add(body);
                ideas.Children.Add(new Border { Child = row, Padding = new Thickness(12, 10), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1), BorderBrush = Skin.Line, Background = Skin.CardHi });
            }
            ideas.IsVisible = ideas.Children.Count > 0;
        }
        ShowIdeas();
        void OnPlan() => Avalonia.Threading.Dispatcher.UIThread.Post(ShowIdeas);
        ideas.AttachedToVisualTree += (_, _) => { ShowIdeas(); Ctx.PlanChanged += OnPlan; Ctx.ParamsChanged += OnPlan; };
        ideas.DetachedFromVisualTree += (_, _) => { Ctx.PlanChanged -= OnPlan; Ctx.ParamsChanged -= OnPlan; };

        return Ui.Tour(Ui.Card(Ui.V(10,
            Ui.H(10, Ui.T("Parameters", 16, Skin.Ink, FontWeight.SemiBold, wrap: false), Ui.T("filled into the commands below, in yellow · saved in your notebook", 13, Skin.Dim, wrap: false)),
            ideas, wrap), 18), "TourParams");
    }

    static string Upper(string s) => s.Length > 0 ? char.ToUpperInvariant(s[0]) + s[1..] : s;

    /// <summary>A tag that only says how long the lab takes ("About 45 min", "2 hours"): the route's card says it.</summary>
    public static bool IsTimeTag(string tag) =>
        System.Text.RegularExpressions.Regex.IsMatch(tag, @"^(About|Around|~)?\s*(an?|\d+)\s*(min|minutes|hour|hours|h)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public void SelectTab(string tab) =>
        _tabs.SelectedIndex = tab switch { "report" => 1, "glossary" => 2, _ => 0 };

    public void ScrollTo(string stepId)
    {
        Control? sv = stepId == "params" ? _paramsCard : Ctx.Steps.FirstOrDefault(s => s.Id == stepId);
        if (sv == null) return;
        var p = sv.TranslatePoint(new Point(0, 0), _runStack);
        if (p is Point pt) _runScroll.Offset = new Vector(0, Math.Max(0, pt.Y - 8));
    }

    public void StopAll()
    {
        foreach (var s in Ctx.Steps) s.StopBlocking();
    }
}

/// <summary>A lab that isn't built yet: what it's for, and how it will be built.</summary>
public sealed class PlannedLabView : ScrollViewer
{
    // Without this a class derived from ScrollViewer gets no theme, so no template: nothing scrolls.
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    public PlannedLabView(LabDef lab, Glossary g)
    {
        var tags = new WrapPanel();
        foreach (var t in lab.Tags)
        {
            var p = Ui.Pill(t, Skin.Soft, Skin.Line);
            p.Margin = new Thickness(0, 0, 8, 0);
            tags.Children.Add(p);
        }
        Content = new StackPanel
        {
            Margin = new Thickness(28, 24),
            Spacing = 16,
            MaxWidth = 1000,
            HorizontalAlignment = HorizontalAlignment.Left,
            Children =
            {
                Ui.H(12,
                    new Border { Background = Skin.Line, CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 2), Child = Ui.T($"LAB {lab.Number}", 13, Skin.Ink, FontWeight.Bold, wrap: false) },
                    Ui.Pill("planned", Skin.Amb)),
                Ui.T(lab.Title, 28, Skin.Ink, FontWeight.SemiBold),
                tags,
                Ui.Card(RichText.Build(lab.Why, g, 16.5), 22),
                Ui.Card(Ui.V(8,
                    Ui.T("Not built yet", 16, Skin.Amb, FontWeight.SemiBold),
                    Ui.T($"This lab will use the same format as Lab 1: one file, content/labs/lab{lab.Number}.json, with sections, steps, commands, annotations, bubbles and predictions. Add it to content/labs/catalog.json and it appears here with its own runs, checks and report.", 15, Skin.Soft)), 18),
            },
        };
    }
}

/// <summary>Every term, searchable.</summary>
public sealed class GlossaryView : DockPanel
{
    public GlossaryView(Glossary g)
    {
        var search = new TextBox { PlaceholderText = "Search terms…", Width = 360, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(28, 16, 28, 12) };
        DockPanel.SetDock(search, Dock.Top);
        Children.Add(search);
        var wrap = new WrapPanel { Margin = new Thickness(28, 0, 28, 40) };
        Children.Add(new ScrollViewer { Content = wrap });

        void Fill()
        {
            wrap.Children.Clear();
            var q = search.Text?.Trim() ?? "";
            foreach (var (_, t) in g.Terms.OrderBy(kv => kv.Value.Title, StringComparer.OrdinalIgnoreCase))
            {
                if (q.Length > 0 && !t.Title.Contains(q, StringComparison.OrdinalIgnoreCase) && !t.Text.Contains(q, StringComparison.OrdinalIgnoreCase)) continue;
                var card = Ui.Card(Ui.V(6, Ui.T(t.Title, 15.5, Skin.G, FontWeight.SemiBold), Ui.T(t.Text, 14, Skin.Ink)), 16);
                card.Width = 400;
                card.Margin = new Thickness(0, 0, 14, 14);
                wrap.Children.Add(card);
            }
        }
        search.TextChanged += (_, _) => Fill();
        Fill();
    }
}
