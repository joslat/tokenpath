using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory;
using InferenceLabs.Observatory.Controls;
using InferenceLabs.Calculator;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace InferenceLabs;

/// <summary>
/// The app header across the top (it is also the window's title bar), pages on the left
/// (Setup, then one per lab) and the selected page on the right.
/// </summary>
public sealed class MainWindow : Window
{
    readonly AppState? _app;
    /// <summary>The app's state (cards, keys, labs' shared values), for tests that change it while a page is open.</summary>
    public AppState? State => _app;
    readonly List<LabDef> _labs = new();
    readonly List<string> _pages = new();
    readonly Dictionary<string, Control> _views = new();
    readonly ContentControl _host = new() { Name = "TourPage" };
    readonly ListBox _nav = new() { Name = "TourNav" };
    readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Name = "TourStatus" };
    readonly Border _setupBadge = new() { Width = 30, Height = 30, CornerRadius = new CornerRadius(15), VerticalAlignment = VerticalAlignment.Top };
    readonly TextBlock _setupSub = Ui.T("", 12, Skin.Dim);
    readonly CoachOverlay _coach = new();
    readonly bool _observeSimulated;
    /// <summary>The first key check (WSL, NVIDIA key, HF token): snapshot mode waits for it, so the header's chips are the same every time.</summary>
    public Task KeysChecked { get; private set; } = Task.CompletedTask;

    public MainWindow() : this(new CliOptions()) { }

    public MainWindow(CliOptions o)
    {
        // A picture of Observe shows its simulator unless it was asked to start the server: a server left running
        // on :8000 must not change the docs, or put its model path in them.
        _observeSimulated = o.SnapshotPath != null && !(o.Observe?.StartsWith("start", StringComparison.Ordinal) ?? false);
        Title = "Tokenpath · LLM Inference Performance Lab";
        Width = o.Width;
        Height = o.Height;
        MinWidth = 1100;
        MinHeight = 700;
        Background = Skin.Bg;
        FontFamily = Skin.Sans;
        try { Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://InferenceLabs/Assets/app.ico"))); } catch { }

        bool extend = !o.SystemTitleBar && OperatingSystem.IsWindows() && o.SnapshotPath == null;
        if (extend)
        {
            ExtendClientAreaToDecorationsHint = true;
            ExtendClientAreaTitleBarHeightHint = 56;
            // Our header shows the name and icon; keep only the window buttons from the drawn title bar.
            WindowDrawnDecorations.SetTitleBarDecorations(this,
                TitleBarDecorations.MinimizeButton | TitleBarDecorations.MaximizeButton | TitleBarDecorations.CloseButton);
        }

        Glossary glossary;
        try
        {
            glossary = ContentLoader.LoadGlossary();
            _labs = ContentLoader.LoadLabs();
        }
        catch (Exception ex)
        {
            Content = new TextBlock
            {
                Text = $"Couldn't load the lab content from {Paths.Content}.\n\n{ex.Message}",
                Foreground = Skin.CriticalText,
                Margin = new Thickness(30, 70, 30, 30),
                TextWrapping = TextWrapping.Wrap,
                FontSize = 15,
            };
            return;
        }

        _app = new AppState(glossary)
        {
            OpenKeysDialog = OpenKeysAsync,
            Navigate = Navigate,
            Lab1Params = Lab1Params,
        };
        _app.KeysChanged += PaintStatus;
        _app.ReadyChanged += PaintStatus;
        _app.Labs = _labs;
        // An import cut off last time (the app closed, the machine stopped) is put back before any notebook is read.
        if (!Notebook.ReadOnly)
        {
            // While this window holds it, an import from another window refuses. Taken before the recovery, so none
            // starts during it.
            _instance = ProgressArchive.HoldInstance(Paths.Runs);
            // Whatever a damaged stage throws, the app still opens; the stage stays for the next start to try.
            try { _app.ImportRecovery = ProgressArchive.Recover(Paths.Runs); }
            // Only a failure outside any one stage reaches here (runs/ couldn't be listed): nothing was retired.
            catch (Exception ex) { _app.ImportRecovery = ($"Tokenpath couldn't check for an import that was cut off ({ProgressArchive.Mask(ex.Message).TrimEnd('.')}). It checks again at the next start.", true); }
        }
        _app.AutoRecheck = o.SnapshotPath == null; // a snapshot runs nothing it wasn't asked to
        // The open lab's notebook is the live one; a lab that isn't open is read from disk.
        _app.NotebookFor = id => _views.GetValueOrDefault(id) is LabView v ? v.Ctx.Notebook : Notebook.Load(id);
        _app.ProgressChanged += PaintNav;
        _app.SaveOpenPages = () => { foreach (var c in _views.Values.OfType<CalculatorView>()) c.Save(); };
        _app.ProgressImported = ReopenAfterImport;
        _app.ImportingChanged += () =>
        {
            _nav.IsEnabled = !_app.Importing;
            if (!_app.Importing && _closeAfterImport) Close();
        };
        _app.UseInCalculator = (rps, source) =>
        {
            Navigate("calculator", null);
            if (_views.GetValueOrDefault("calculator") is CalculatorView cv) cv.SetMeasured(rps, source);
        };
        _app.PriceInCalculator = run =>
        {
            Navigate("calculator", null);
            if (_views.GetValueOrDefault("calculator") is CalculatorView cv) cv.SetMeasured(run);
        };

        // Pages: Start here and Setup, then the tools that span every lab, then the labs by stage of the route.
        _pages.Add("start");
        _nav.Items.Add(Ui.Tour(ToolNavItem("→", "Start here", "what you'll learn, the route, your progress"), "TourNavStart"));
        _pages.Add("setup");
        _nav.Items.Add(Ui.Tour(SetupNavItem(), "TourNavSetup"));
        _pages.Add("calculator");
        _nav.Items.Add(Ui.Tour(ToolNavItem("∑", "Calculator", "size a service, one formula at a time"), "TourNavCalculator"));
        _pages.Add("observe");
        _nav.Items.Add(Ui.Tour(ToolNavItem("◉", "Observe", "watch an agent and the server, side by side"), "TourNavObserve"));
        var stages = _app.Guide.Stages;
        var placed = new HashSet<string>();
        int stageNo = 0;
        foreach (var st in stages)
        {
            var inStage = st.Labs.Select(id => _labs.FirstOrDefault(l => l.Id == id)).OfType<LabDef>().Where(l => placed.Add(l.Id)).ToList();
            if (inStage.Count == 0) continue;
            Heading($"{++stageNo} · {st.Title.ToUpperInvariant()}", $"TourNavStage{stageNo}");
            foreach (var lab in inStage) { _pages.Add(lab.Id); _nav.Items.Add(NavItem(lab)); }
        }
        var rest = _labs.Where(l => !placed.Contains(l.Id)).ToList();
        if (rest.Count > 0)
        {
            Heading(stageNo == 0 ? "LABS" : "MORE LABS");
            foreach (var lab in rest) { _pages.Add(lab.Id); _nav.Items.Add(NavItem(lab)); }
        }
        if (_nav.Items.Count > 0 && _nav.Items[^1] is Control last && string.IsNullOrEmpty(last.Name)) last.Name = "TourNavLast";
        PaintNav();
        _nav.Classes.Add("nav");
        _nav.SelectionChanged += (_, _) => Show(_nav.SelectedIndex);

        var left = new ScrollViewer { Content = _nav, Margin = new Thickness(12, 14, 10, 14) };
        var leftPane = new Border { Background = Skin.Panel, BorderBrush = Skin.Line, BorderThickness = new Thickness(0, 0, 1, 0), Child = left };
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("270,*") };
        body.Children.Add(leftPane);
        Grid.SetColumn(_host, 1);
        body.Children.Add(_host);

        var root = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        root.Children.Add(Header(extend));
        Grid.SetRow(body, 1);
        root.Children.Add(body);
        // The walkthroughs and Observe's narration draw over everything.
        _coach.Attach(root);
        _coach.Glossary = _app.Glossary;
        _coach.Act = TourAction;
        _coach.Expand = TourName;
        _coach.CueContinue += () => (_host.Content as ObservatoryView)?.ContinueAfterCue();
        // A tour covers a narration card; when it ends, the card (and the replay waiting on it) comes back.
        _coach.Finished += _ => { if (_host.Content is ObservatoryView ov && ov.CurrentCue is { } cue) ShowObserveCue(ov, cue); };
        _coach.CueHide += () => { if (_host.Content is ObservatoryView ov) ov.Narrate = false; };
        Content = new Panel { Children = { root, _coach } };
        AddHandler(KeyDownEvent, OnTourKey, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Home and End scroll the page, when nothing focused used them (a text box or a list keeps them).
        AddHandler(KeyDownEvent, OnPageKey, Avalonia.Interactivity.RoutingStrategies.Bubble);

        // Start where it makes sense: the page asked for, else Setup while something blocks Lab 1, else Start here.
        // Setup's headline is about what blocks Lab 1, so once Lab 1 is done it no longer decides the first page.
        bool lab1Done = _labs.FirstOrDefault(l => l.Id == "lab1") is { } l1 && Route.Done(_app, l1);
        var start = FirstPage(o.Lab, _app.Headline().level, lab1Done, _app.ImportRecovery != null);
        int idx = _pages.IndexOf(start);
        _nav.SelectedIndex = idx >= 0 ? idx : 0;
        if (_views.GetValueOrDefault(start) is LabView lv) lv.SelectTab(o.Tab);

        PaintStatus();
        KeysChecked = _app.RefreshKeysAsync();
        if (o.SnapshotPath == null) _ = _app.RunChecksAsync(online: false);
    }

    // ------------------------------------------------------------------ header

    Control Header(bool extend)
    {
        var word = new TextBlock { FontSize = 19, FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
        word.Inlines = new InlineCollection { new Run("Token") { Foreground = Skin.Ink }, new Run("path") { Foreground = new SolidColorBrush(Color.Parse("#9be01c")) } };
        var brand = Ui.H(12,
            new AppIcon { Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Center },
            Ui.V(0, word, Ui.T("LLM Inference Performance Lab", 12, Skin.Soft, wrap: false)));
        brand.VerticalAlignment = VerticalAlignment.Center;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions($"Auto,*,Auto,Auto,{(extend ? 150 : 16)}") };
        grid.Children.Add(brand);
        var tour = Ui.Tour(new Button
        {
            Content = Ui.H(6, Ui.T("?", 13, Skin.Amb, FontWeight.Bold, wrap: false), Ui.T("Tour", 12.5, Skin.Ink, wrap: false)),
            Padding = new Thickness(10, 4), MinHeight = 28, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
        }, "TourHelp");
        tour.Classes.Add("ghost");
        ToolTip.SetTip(tour, "A guided tour of this page (F1)");
        tour.Click += (_, _) => StartTour();
        // The bar is the window's title bar (it drags the window): a button in it must say it's a button, or
        // Windows takes the click as the start of a drag and the button never gets it.
        WindowDecorationProperties.SetElementRole(tour, WindowDecorationsElementRole.User);
        Grid.SetColumn(tour, 2);
        grid.Children.Add(tour);
        Grid.SetColumn(_chips, 3);
        grid.Children.Add(_chips);

        var bar = new Border
        {
            Height = 56,
            Padding = new Thickness(16, 0, 0, 0),
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(Color.Parse("#1b2a0e"), 0),
                    new GradientStop(Color.Parse("#121a0b"), 0.35),
                    new GradientStop(Color.Parse("#0e130a"), 1),
                },
            },
            BorderBrush = Skin.Line,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = grid,
        };
        // The whole bar drags the window; Tour and the chips stay clickable (their role is User).
        WindowDecorationProperties.SetElementRole(bar, WindowDecorationsElementRole.TitleBar);
        bar.DoubleTapped += (_, _) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

        // A thin NVIDIA-green line under the brand.
        var accent = new Border
        {
            Height = 2,
            Width = 270,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.Parse("#76b900"), 0), new GradientStop(Color.Parse("#0076b900"), 1) },
            },
        };
        return new Panel { Children = { bar, accent } };
    }

    Button Chip(string text, IBrush dot, string? tip, Action onClick)
    {
        var b = new Button
        {
            Content = Ui.H(7, Ui.T("●", 11, dot, wrap: false), Ui.T(text, 12.5, Skin.Ink, wrap: false)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        b.Classes.Add("chip");
        b.Click += (_, _) => onClick();
        if (tip != null) ToolTip.SetTip(b, tip);
        WindowDecorationProperties.SetElementRole(b, WindowDecorationsElementRole.User);
        return b;
    }

    void PaintStatus()
    {
        if (_app == null) return;
        _chips.Children.Clear();
        var (level, headline, chip) = _app.Headline();
        if (_app.Checking) (level, chip) = (Level.Info, "Checking…");
        var (look, icon) = Checks.Look(level);
        _chips.Children.Add(Chip(chip, look.Mark, headline + " · open Setup", () => Navigate("setup", null)));
        if (_app.KeysChecked)
        {
            _chips.Children.Add(Chip(ShellHost.Current.IsWsl ? $"WSL {_app.Distro}" : "bash", _app.WslOk ? Skin.Good : Skin.Critical, null, () => Navigate("setup", null)));
            _chips.Children.Add(Chip("NVIDIA key", _app.NvKey ? Skin.Good : Skin.Warn,
                _app.NvKey ? $"NVIDIA_API_KEY from {KeyStore.Source("NVIDIA_API_KEY")}" : "Not set: open Setup", () => Navigate("setup", null)));
            _chips.Children.Add(Chip("HF token", _app.HfKey ? Skin.Good : Skin.Warn,
                _app.HfKey ? $"HF_TOKEN from {KeyStore.Source("HF_TOKEN")}" : "Not set: open Setup", () => Navigate("setup", null)));
        }

        _setupBadge.Background = look.Mark;
        _setupBadge.Child = new TextBlock
        {
            Text = _app.Checking ? "…" : icon,
            FontWeight = FontWeight.Bold,
            FontSize = 14,
            Foreground = Skin.OnNv,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _setupSub.Text = chip.ToLowerInvariant();
        _setupSub.Foreground = level == Level.Good ? Skin.G : level == Level.Bad ? Skin.CriticalText : level == Level.Warn ? Skin.Amb : Skin.Dim;
    }

    // ------------------------------------------------------------------ navigation

    Control SetupNavItem()
    {
        var text = Ui.V(2, Ui.T("Setup", 14, Skin.Ink, FontWeight.SemiBold), _setupSub);
        text.Margin = new Thickness(10, 0, 0, 0);
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        g.Children.Add(_setupBadge);
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        return g;
    }

    /// <summary>A page that isn't a lab: a glyph in an outlined badge, a name and one line on what it's for.</summary>
    static Control ToolNavItem(string glyph, string title, string sub)
    {
        var badge = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(8),
            BorderBrush = Skin.Nv,
            BorderThickness = new Thickness(1.5),
            Background = Skin.Card,
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock { Text = glyph, FontWeight = FontWeight.Bold, FontSize = 15, Foreground = Skin.G, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };
        var text = Ui.V(2, Ui.T(title, 14, Skin.Ink, FontWeight.SemiBold), Ui.T(sub, 12, Skin.Soft));
        text.Margin = new Thickness(10, 0, 0, 0);
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        g.Children.Add(badge);
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        return g;
    }

    readonly Dictionary<string, (Border badge, TextBlock sub)> _navProgress = new();

    void Heading(string text, string? tour = null)
    {
        _pages.Add("");
        _nav.Items.Add(new ListBoxItem { IsEnabled = false, Focusable = false, MinHeight = 0, Padding = new Thickness(10, 14, 10, 2), Content = Ui.T(text, 11.5, Skin.Dim, FontWeight.Bold), Name = tour });
    }

    /// <summary>Each lab's line in the sidebar: its progress, and a tick once every step has run.</summary>
    void PaintNav()
    {
        if (_app == null) return;
        foreach (var lab in _labs)
        {
            if (!_navProgress.TryGetValue(lab.Id, out var nav)) continue;
            var (d, t) = Route.Progress(_app, lab);
            bool done = t > 0 && d == t;
            var minutes = _app.Guide.For(lab.Id)?.Minutes ?? 0;
            nav.sub.Text = done ? $"✓ done · {t} steps" : d > 0 ? $"{d} of {t} steps done" : minutes > 0 ? $"{t} steps · {Route.Minutes(minutes)}" : $"ready · {t} steps";
            nav.sub.Foreground = done ? Skin.GoodText : d > 0 ? Skin.Amb : Skin.G;
            if (nav.badge.Child is TextBlock tb) tb.Text = done ? "✓" : lab.Number.ToString();
        }
    }

    Control NavItem(LabDef lab)
    {
        var badge = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(15),
            Background = lab.IsReady ? Skin.Nv : Skin.Line,
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = lab.Number.ToString(),
                FontWeight = FontWeight.Bold,
                FontSize = 14,
                Foreground = lab.IsReady ? Skin.OnNv : Skin.Soft,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var sub = Ui.T(lab.IsReady ? "" : "planned", 12, lab.IsReady ? Skin.G : Skin.Dim);
        if (lab.IsReady) _navProgress[lab.Id] = (badge, sub);
        var text = Ui.V(2,
            Ui.T(lab.Title, 14, lab.IsReady ? Skin.Ink : Skin.Soft, lab.IsReady ? FontWeight.SemiBold : FontWeight.Normal),
            sub);
        text.Margin = new Thickness(10, 0, 0, 0);
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        g.Children.Add(badge);
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        return g;
    }

    /// <summary>The page the sidebar picked; none opens while an import runs.</summary>
    void Show(int index)
    {
        if (_app?.Importing != true) ShowPage(index);
    }

    void ShowPage(int index)
    {
        if (_app == null || index < 0 || index >= _pages.Count) return;
        var id = _pages[index];
        if (id.Length == 0) return; // a heading, not a page
        if (!_views.TryGetValue(id, out var view))
        {
            if (id == "setup") view = new SetupView(_app);
            else if (id == "start") view = new StartView(_app);
            else if (id == "observe")
            {
                // Observe installs and starts vLLM through the labs' own steps (Lab 2 installs, Lab 5 serves),
                // so there is one server, recorded in its lab. With nothing running it shows its simulator.
                var server = new LabServer(LabFor, () => _views.Values.OfType<LabView>(), Navigate);
                var ov = new ObservatoryView(new ObservatoryOptions
                {
                    Endpoint = server.Endpoint,
                    TraceFolder = Notebook.ReadOnly ? null : Path.Combine(Paths.Runs, "observe"),
                    // Recordings stay with your runs (git ignores them); a picture that runs nothing records nothing.
                    SessionsFolder = Notebook.ReadOnly ? null : Path.Combine(Paths.Runs, "observe", "sessions"),
                    ContentFolder = Path.Combine(Paths.Content, "observe"),
                    LocalServer = server,
                    Mode = _observeSimulated ? ObservatoryMode.Simulated : null,
                    // Simulated can model a data-center card or yours; Live's decode floor uses the card in this PC.
                    SimulatedCards = SimulatedCards.From(_app.Gpus, _app.Gpu),
                    LiveBandwidth = () => _app.Gpu is { BandwidthGbs: > 0 } g ? g.BandwidthGbs * 1e9 : null,
                    // Live and replays size the model actually served, from the labs' list of models.
                    WeightsFor = id => _app.Models.WeightsGb(id) * 1e9,
                });
                // The menu lists your own card: follow Setup and the card you pick, while the page stays open.
                _app.GpuChanged += () => ov.Options.SimulatedCards = SimulatedCards.From(_app.Gpus, _app.Gpu);
                // Narration cards are drawn by the walkthrough overlay, next to the part they explain.
                ov.CueInStatusLine = false;
                ov.CueChanged += cue => ShowObserveCue(ov, cue);
                view = ov;
            }
            else if (id == "calculator")
                view = new CalculatorView(new CalculatorOptions(
                    Path.Combine(Paths.Content, "calculator", "catalog.json"),
                    // Kept with your runs (git ignores them); a snapshot that runs nothing remembers nothing.
                    Notebook.ReadOnly ? null : Path.Combine(Paths.Runs, "calculator", "last-workload.json"))
                {
                    // A card file with BF16 TFLOPS is listed too, so a card is added in one place for every tool.
                    MoreGpus = _app.Gpus.All.Select(g => g.ToGpuSpec()).OfType<InferenceSizer.Core.GpuSpec>().ToList(),
                });
            else
            {
                var lab = _labs.First(l => l.Id == id);
                view = lab.IsReady ? new LabView(lab, _app) : new PlannedLabView(lab, _app.Glossary);
            }
            _views[id] = view;
        }
        // A tour explains the page it started on: opening another page from the sidebar ends it (a stop that
        // opens a page itself is part of the tour).
        if (_coach.IsTourActive && !_tourNavigating && !ReferenceEquals(_host.Content, view)) _coach.Stop();
        if (view is not ObservatoryView) _coach.ShowCue(null, "", "", false); // a card belongs to Observe's page
        _host.Content = view;
        // Back on Observe while a replay waits on a card: show that card again, once the page is laid out.
        if (view is ObservatoryView back && back.CurrentCue is { } held)
            Dispatcher.UIThread.Post(() => { if (ReferenceEquals(_host.Content, back) && back.CurrentCue == held) ShowObserveCue(back, held); },
                DispatcherPriority.Background);
    }

    bool _tourNavigating;

    /// <summary>Shows one of Observe's narration cards beside its part (or the part that holds it, when that one
    /// isn't drawn at this window size); null hides the card.</summary>
    static readonly string[] ObserveKeepClear = { ObserveRegions.ObserveBar, ObserveRegions.Road };

    void ShowObserveCue(ObservatoryView ov, ObserveCue? cue)
    {
        if (cue == null || !ReferenceEquals(_host.Content, ov)) { _coach.ShowCue(null, "", "", false); return; }
        var drawn = ov.TourRegions().Select(r => r.Name).ToHashSet();
        string? target = cue.Target;
        while (target != null && !drawn.Contains(target) && !target.StartsWith("TourObserveBar", StringComparison.Ordinal)
               && !target.StartsWith("TourRoad", StringComparison.Ordinal))
            target = ObserveRegions.Parent(target);
        // Below the control row and the Road to Live strip: the card must not sit on ● Record, Replay ▾ or Narrate.
        _coach.ShowCue(target ?? "TourAgentPane", cue.Title, cue.Text, cue.Pause, ObserveKeepClear);
    }

    // ------------------------------------------------------------------ walkthroughs

    string? CurrentPage => _nav.SelectedIndex >= 0 && _nav.SelectedIndex < _pages.Count && _pages[_nav.SelectedIndex].Length > 0 ? _pages[_nav.SelectedIndex] : null;

    /// <summary>Starts the walkthrough of the page on screen (at a stop, for the docs' pictures).</summary>
    /// <summary>Starts this page's walkthrough at <paramref name="stop"/>. False when the page has none or there's no such stop.</summary>
    /// <summary>The walkthrough stop on screen, or null when no walkthrough is showing.</summary>
    public int? TourStop => _coach.IsTourActive ? _coach.Index : null;

    public bool StartTour(int stop = 0)
    {
        if (CurrentPage is not string page || Walkthroughs.Load(Walkthroughs.KeyFor(page)) is not { Steps.Count: > 0 } tour) return false;
        if (stop < 0 || stop >= tour.Steps.Count) return false;
        _coach.Start(tour, stop);
        return true;
    }

    /// <summary>A list whose items stack top to bottom: it moves with Up and Down only.</summary>
    static bool IsVerticalList(Control? c)
    {
        var list = c as ListBox ?? c?.FindAncestorOfType<ListBox>();
        return list?.ItemsPanelRoot switch
        {
            StackPanel sp => sp.Orientation == Orientation.Vertical,
            VirtualizingStackPanel vp => vp.Orientation == Orientation.Vertical,
            null => true, // not laid out yet: the default panel is vertical
            _ => false,
        };
    }

    void OnPageKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None || e.Key is not (Key.Home or Key.End)) return;
        if (FocusManager?.GetFocusedElement() is TextBox) return;
        if (PageScroller() is not { } sv) return;
        e.Handled = true;
        if (e.Key == Key.Home) sv.ScrollToHome(); else sv.ScrollToEnd();
    }

    /// <summary>The current page's main scroller: the tallest visible one that has something to scroll.</summary>
    ScrollViewer? PageScroller() =>
        (_host.Content as Visual)?.GetSelfAndVisualDescendants().OfType<ScrollViewer>()
            .Where(v => v.IsEffectivelyVisible && v.Extent.Height > v.Viewport.Height + 1)
            .OrderByDescending(v => v.Viewport.Height)
            .FirstOrDefault();

    void OnTourKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.F1) { e.Handled = true; if (_coach.IsTourActive) _coach.Stop(); else StartTour(); return; }
        if (!_coach.IsTourActive) return;
        var focus = FocusManager?.GetFocusedElement();
        if (focus is TextBox) return; // typing: Esc and the arrows are the text box's
        // Controls that use the arrows themselves keep them (a slider, a list, a drop-down, tabs). A vertical list uses
        // only Up and Down, so Left and Right still move the tour.
        bool typing = focus is Slider or ComboBox or ComboBoxItem or NumericUpDown or TabItem or Avalonia.Controls.Primitives.ScrollBar
            || (focus is ListBox or ListBoxItem && !IsVerticalList(focus as Control));
        switch (e.Key)
        {
            case Key.Escape: e.Handled = true; _coach.Stop(); break;
            case Key.Right or Key.PageDown when !typing: e.Handled = true; _coach.Next(); break;
            case Key.Left or Key.PageUp when !typing: e.Handled = true; _coach.Back(); break;
        }
    }

    /// <summary>A stop's "do": nav:&lt;page&gt;, tab:&lt;run|report|glossary&gt;, scroll:&lt;step&gt;, calc:&lt;step:X|task:N|home&gt;, observe:agents:&lt;n&gt;.</summary>
    async Task TourAction(string act)
    {
        var (verb, arg) = act.IndexOf(':') is int i and > 0 ? (act[..i], act[(i + 1)..]) : (act, "");
        switch (verb)
        {
            case "nav":
                _tourNavigating = true;
                try { Navigate(arg, null); } finally { _tourNavigating = false; }
                break;
            case "tab": if (_host.Content is LabView lv) lv.SelectTab(arg); break;
            case "scroll": if (_host.Content is LabView lv2) lv2.ScrollTo(TourName(arg)); break;
            case "calc":
                CalcForSnapshot(arg);
                break;
            case "observe" when arg.StartsWith("agents:", StringComparison.Ordinal) && int.TryParse(arg[7..], out var n):
                if (_host.Content is ObservatoryView ov && !ov.Controller.AgentsRunning) ov.RunAgents(n);
                break;
        }
        await Task.Delay(60);
    }

    /// <summary>Fills a target's placeholders: {step} is the lab's first step that asks for a prediction.</summary>
    string TourName(string name)
    {
        if (!name.Contains('{') || CurrentPage is not string page || _labs.FirstOrDefault(l => l.Id == page) is not LabDef lab) return name;
        var step = lab.AllSteps.FirstOrDefault(s => s.Command.Length > 0 && lab.Predictions.Any(p => p.Step == s.Id))
                   ?? lab.AllSteps.FirstOrDefault(s => s.Command.Length > 0);
        return name.Replace("{step}", step?.Id ?? "");
    }

    /// <summary>A lab's view, created (not shown) if it isn't open yet, so another page can run its steps.</summary>
    LabView? LabFor(string id)
    {
        if (_app == null) return null;
        if (_views.GetValueOrDefault(id) is LabView lv) return lv;
        if (_labs.FirstOrDefault(l => l.Id == id) is not { IsReady: true } lab) return null;
        lv = new LabView(lab, _app);
        _views[id] = lv;
        return lv;
    }

    void Navigate(string page, string? step)
    {
        int idx = _pages.IndexOf(page);
        if (idx < 0 || _app?.Importing == true) return;
        _nav.SelectedIndex = idx;
        Show(idx);
        if (_views.GetValueOrDefault(page) is LabView lv)
        {
            lv.SelectTab("run");
            if (step != null) Dispatcher.UIThread.Post(() => lv.ScrollTo(step), DispatcherPriority.Background);
        }
    }

    (string model, string tokenizer, string url) Lab1Params()
    {
        var lab = _labs.FirstOrDefault(l => l.Id == "lab1");
        if (lab == null) return ("", "", "");
        Func<string, string> p;
        if (_views.GetValueOrDefault("lab1") is LabView lv) p = lv.Ctx.Param;
        else
        {
            var nb = Notebook.Load("lab1");
            p = id => nb.Params.TryGetValue(id, out var v) && v.Length > 0 ? v : lab.Params.FirstOrDefault(x => x.Id == id)?.Default ?? "";
        }
        return (p("model"), p("tokenizer"), p("url"));
    }

    async Task OpenKeysAsync()
    {
        if (_app == null) return;
        await new KeysDialog(_app).ShowDialog(this);
    }

    /// <summary>
    /// An import replaced notebooks and the Calculator's state on disk. The pages that hold the old ones are dropped
    /// (their notebooks retired, so nothing they still do can write over the import) and open again when shown. Nothing
    /// was running: the import refuses while a step runs. Observe stays: it lists its recordings each time.
    /// </summary>
    void ReopenAfterImport()
    {
        if (_app == null) return;
        foreach (var (id, view) in _views.ToList())
        {
            if (view is LabView lv)
            {
                lv.Detach();
                lv.Ctx.Notebook.Retire();
                _app.OpenLabs.Remove(lv.Ctx);
                _views.Remove(id);
            }
            else if (view is CalculatorView) _views.Remove(id);
        }
        // The page on screen may be one just dropped: it opens again, from the files now there.
        if (CurrentPage is { } shown && !_views.ContainsKey(shown)) ShowPage(_nav.SelectedIndex);
        _app.RaiseProgressChanged();
    }

    bool _closeAfterImport;
    IDisposable? _instance;

    protected override void OnClosed(EventArgs e)
    {
        _instance?.Dispose();
        _instance = null;
        base.OnClosed(e);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // An import moves files under runs/ for a few seconds: the window closes when it is done, not half-way.
        if (_app?.Importing == true)
        {
            e.Cancel = true;
            _closeAfterImport = true;
            (_views.GetValueOrDefault("start") as StartView)?.ClosingAfterImport();
            return;
        }
        foreach (var c in _views.Values.OfType<CalculatorView>()) c.Save();
        foreach (var o in _views.Values.OfType<ObservatoryView>()) o.Dispose();
        // A server still up stops with the app: its record says so, for the reports' check of which server answered.
        foreach (var v in _views.Values.OfType<LabView>())
            foreach (var s in v.Ctx.Steps) s.NoteServerEnded();
        // Everything still running in Ubuntu, in every lab (a server keeps going when you leave its page) and the
        // AIPerf dashboard, stopped together: one wsl.exe, a few seconds at most.
        ShellRunner.StopAllBlocking(_views.Values.OfType<LabView>().SelectMany(v => v.Ctx.Steps.Select(s => s.Runner))
            .Append(AiperfDashboard.Shared.Runner));
        AiperfDashboard.Shared.StopBlocking();
        base.OnClosing(e);
    }

    /// <summary>The page asked for, else Setup while something blocks Lab 1, else Start here. Start here too when
    /// start-up put back an import cut off: it says so there.</summary>
    public static string FirstPage(string? asked, Level setup, bool lab1Done, bool recovered = false) =>
        asked ?? (setup == Level.Bad && !lab1Done && !recovered ? "setup" : "start");

    // ---- snapshot helpers (developer mode, see Program.Snapshot)

    LabView? Current => _host.Content as LabView;

    public Task RunStepForSnapshot(string stepId)
    {
        var lv = Current;
        var step = lv?.Ctx.Steps.FirstOrDefault(s => s.Id == stepId);
        if (lv == null || step == null) return Task.CompletedTask;
        lv.SelectTab("run");
        lv.ScrollTo(stepId);
        return step.RunAsync();
    }

    /// <summary>Snapshot mode: drive the Observe page's local server ("start"), then run agents ("start+16").</summary>
    /// <summary>
    /// "+16": run 16 agents and catch the busy moment. "start+16": start the local server first. "start+16+record":
    /// also record the run as a session, print where it was saved, and stop the server this call started.
    /// </summary>
    public async Task<bool> ObserveForSnapshot(string spec)
    {
        if (_host.Content is not ObservatoryView ov || ov.Options.LocalServer is not { } ls)
        {
            Console.Error.WriteLine($"--observe {spec}: Observe isn't the page on screen");
            return false;
        }
        if (spec.StartsWith("replay", StringComparison.Ordinal))
        {
            // "replay:4": the bundled session, held on its fourth pausing card (the earlier ones are continued).
            // Cards are counted from 1: "replay:0" would play the whole replay before failing.
            if (System.Text.RegularExpressions.Regex.Match(spec, @"^replay(?::([1-9]\d*))?$") is not { Success: true } rm)
            {
                Console.Error.WriteLine($"--observe {spec}: expected replay or replay:N, with N from 1");
                return false;
            }
            int want = rm.Groups[1].Success ? int.Parse(rm.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 1, seen = 0;
            await ov.StartReplayAsync(Path.Combine(Paths.Content, "observe", "sample-session.jsonl"), 1.0);
            ObserveCue? last = null;
            var until = DateTime.UtcNow.AddSeconds(90);
            while (DateTime.UtcNow < until && ov.IsReplaying)
            {
                if (ov.CurrentCue is { Pause: true } c && !ReferenceEquals(c, last))
                {
                    last = c;
                    if (++seen == want) { await Task.Delay(600); return true; }
                    ov.ContinueAfterCue();
                }
                await Task.Delay(50);
            }
            Console.Error.WriteLine($"--observe {spec}: the replay had only {seen} pausing cards");
            return false;
        }
        if (spec.StartsWith("scenario:", StringComparison.Ordinal))
        {
            // "scenario:kv-pressure": run that scenario and catch it at its busiest (a preemption, or a queue).
            if (ov.Controller.Scenarios.FirstOrDefault(x => x.Id == spec["scenario:".Length..]) is not { } sc)
            {
                Console.Error.WriteLine($"--observe {spec}: no such scenario (there are: {string.Join(", ", ov.Controller.Scenarios.Select(x => x.Id))}) {ov.Controller.ScenarioError}");
                return false;
            }
            var connected = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < connected && !ov.Hub.Server.Connected) await Task.Delay(100);
            ov.RunScenario(sc);
            var until = DateTime.UtcNow.AddSeconds(40);
            while (DateTime.UtcNow < until && !ov.Controller.AgentsRunning) await Task.Delay(50);
            double pre0 = ov.Hub.Metrics?.Preemptions ?? 0;
            while (DateTime.UtcNow < until && ov.Controller.AgentsRunning
                   && !((ov.Hub.Metrics?.Preemptions ?? 0) > pre0 || ov.Hub.Waiting.Last >= 4)) await Task.Delay(20);
            await Task.Delay(400);
            return ov.Controller.ActiveScenario == sc;
        }
        // +record needs agents to record: [sim[@card]|start][+other[S]][+assist][+N[+record]]; sim@h100-sxm simulates
        // that card; +other turns on the simulated AIPerf-like client (+other30: and lets it run 30 s first).
        if (spec.Length == 0 || !System.Text.RegularExpressions.Regex.IsMatch(spec, @"^(sim(@[a-z0-9-]+)?|start)?(\+other\d*)?(\+assist)?(\+\d+(\+record)?)?$"))
        {
            Console.Error.WriteLine($"--observe {spec}: expected [sim[@card]|start][+other[seconds]][+assist][+N agents[+record]], or replay:N");
            return false;
        }
        await ls.CheckAsync();
        if (System.Text.RegularExpressions.Regex.Match(spec, @"^sim@([a-z0-9-]+)") is { Success: true } cm)
        {
            if (ov.Options.SimulatedCards.FirstOrDefault(c => c.Id == cm.Groups[1].Value) is not { } card)
            {
                Console.Error.WriteLine($"--observe {spec}: no simulated card '{cm.Groups[1].Value}' (there are: {string.Join(", ", ov.Options.SimulatedCards.Select(c => c.Id))})");
                return false;
            }
            var ready = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < ready && !ov.Hub.Server.Connected) await Task.Delay(100);
            // The page may still be finishing its first Connect: ask again until it takes the card.
            while (DateTime.UtcNow < ready && !ov.PickGpu(card)) await Task.Delay(100);
            while (DateTime.UtcNow < ready && !(ov.Controller.Simulator?.Spec == card.Spec && ov.Hub.Server.Connected && ov.Hub.Gpu?.Name == card.Spec.GpuName)) await Task.Delay(100);
            if (ov.Controller.Simulator?.Spec != card.Spec)
            {
                Console.Error.WriteLine($"--observe {spec}: the simulator didn't start on {card.Id}");
                return false;
            }
        }
        bool startedHere = false, ok = true, record = spec.EndsWith("+record", StringComparison.Ordinal);
        if (spec.StartsWith("start", StringComparison.Ordinal))
        {
            if (ls.State == LocalServerState.Stopped) { ls.Start(); startedHere = true; }
            var until = DateTime.UtcNow.AddMinutes(4);
            while (DateTime.UtcNow < until && ls.State is LocalServerState.Starting or LocalServerState.Ready
                   && !(ov.Hub.Server.Mode == ObservatoryMode.Live && ov.Hub.Server.Connected)) await Task.Delay(200);
            if (!(ov.Hub.Server.Mode == ObservatoryMode.Live && ov.Hub.Server.Connected))
            {
                Console.Error.WriteLine($"--observe {spec}: the local server didn't go live ({ls.State})");
                ok = false;
            }
        }
        if (System.Text.RegularExpressions.Regex.Match(spec, @"\+other(\d*)") is { Success: true } om)
        {
            var connectedO = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < connectedO && !ov.Hub.Server.Connected) await Task.Delay(100);
            ov.ToggleOtherClient();
            int warm = om.Groups[1].Value.Length > 0 ? int.Parse(om.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : 8;
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(warm, 1, 120)));
        }
        if (spec.Contains("+assist", StringComparison.Ordinal) && !ov.Controller.Assist)
        {
            var connectedA = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < connectedA && !ov.Hub.Server.Connected) await Task.Delay(100);
            ov.ToggleAssist();
        }
        if (System.Text.RegularExpressions.Regex.Match(spec, @"\+(\d+)") is { Success: true } m)
        {
            var connected = DateTime.UtcNow.AddSeconds(30);
            while (DateTime.UtcNow < connected && !ov.Hub.Server.Connected) await Task.Delay(100);
            if (!ov.Hub.Server.Connected) { Console.Error.WriteLine($"--observe {spec}: never connected"); ok = false; }
            if (record)
                try { ov.StartRecording(); }
                catch (InvalidOperationException e) { Console.Error.WriteLine($"--observe …+record: {e.Message}"); record = false; ok = false; }
            ov.RunAgents(int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)); // lights the 1/4/16 button too
            if (record)
            {
                var done = DateTime.UtcNow.AddMinutes(3);
                await Task.Delay(500);
                while (DateTime.UtcNow < done && ov.Controller.AgentsRunning) await Task.Delay(100);
                await Task.Delay(1200); // the last metrics poll
                var saved = ov.StopRecording();
                Console.WriteLine($"recorded: {saved ?? "(nothing saved)"}");
                if (saved == null) ok = false;
            }
            else
            {
                // Catch the busy moment: requests queue behind a full batch. Return at once: a second later
                // the agents are in their tool pause and the engine is empty.
                var busy = DateTime.UtcNow.AddSeconds(8);
                while (DateTime.UtcNow < busy && !(ov.Hub.Waiting.Last >= 2 && ov.Hub.Running.Last >= 4)) await Task.Delay(20);
            }
        }
        if (startedHere && record && ls is LabServer server) await server.StopAsync();
        return ok;
    }

    public Task RunChecksForSnapshot(bool online) => _app?.RunChecksAsync(online) ?? Task.CompletedTask;

    public void ScrollToForSnapshot(string stepId) => Current?.ScrollTo(stepId);

    public bool ReadyForSnapshot(string stepId)
    {
        if (Current?.Ctx.Steps.FirstOrDefault(s => s.Def.Id == stepId && s.Def.Kind == "service") is not { } sv)
        {
            Console.Error.WriteLine($"--ready {stepId}: no server step with that id on this page");
            return false;
        }
        sv.ShowReadyForSnapshot();
        return true;
    }

    public bool ReplayForSnapshot(string stepId)
    {
        if (Current?.Ctx.Steps.FirstOrDefault(s => s.Def.Id == stepId) is not { } sv)
        {
            Console.Error.WriteLine($"--replay {stepId}: no such step on this page");
            return false;
        }
        if (sv.ReplayLast()) return true;
        Console.Error.WriteLine($"--replay {stepId}: no saved console.log to show");
        return false;
    }

    public bool PinForSnapshot(string spec)
    {
        var i = spec.IndexOf(':');
        if (i > 0 && Current?.Ctx.Steps.FirstOrDefault(s => s.Def.Id == spec[..i]) is { Command: { } cmd } && cmd.Pin(spec[(i + 1)..])) return true;
        Console.Error.WriteLine($"--pin {spec}: no such step or chip");
        return false;
    }

    /// <summary>"step:Copies" opens that step of the hand's task; "task:2" opens the third task; "home" the hand.</summary>
    public bool CalcForSnapshot(string spec)
    {
        if (_host.Content is not CalculatorView cv)
        {
            Console.Error.WriteLine($"--calc {spec}: the Calculator isn't the page on screen");
            return false;
        }
        var vm = cv.ViewModel;
        if (spec.StartsWith("step:", StringComparison.Ordinal) && Enum.TryParse<InferenceLabs.Calculator.Guide.StepId>(spec[5..], out var id)
            && Enum.IsDefined(id) && !int.TryParse(spec[5..], out _))
            vm.OpenStepCommand.Execute(id);
        else if (spec.StartsWith("task:", StringComparison.Ordinal) && int.TryParse(spec[5..], out var n) && n >= 0 && n < vm.Tasks.Length)
            vm.OpenTaskCommand.Execute(vm.Tasks[n]);
        else if (spec == "recall") vm.StartRecallCommand.Execute(null);
        else if (spec == "home") vm.HomeCommand.Execute(null);
        else
        {
            Console.Error.WriteLine($"--calc {spec}: not understood (step:<name>, task:<n>, recall or home)");
            return false;
        }
        return true;
    }
}
