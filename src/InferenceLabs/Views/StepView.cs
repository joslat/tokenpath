using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Input.Platform;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace InferenceLabs;

/// <summary>Turns console lines into bubbles. Step rules first, then the glossary's AIPerf-wide rules.</summary>
public sealed class BubbleMatcher
{
    readonly List<BubbleRule> _rules;
    readonly HashSet<BubbleRule> _fired = new();

    public BubbleMatcher(IEnumerable<BubbleRule> step, IEnumerable<BubbleRule> global) => _rules = step.Concat(global).ToList();

    public IEnumerable<(BubbleRule rule, string title, string text)> Match(string line)
    {
        foreach (var rule in _rules)
        {
            if (rule.Once && _fired.Contains(rule)) continue;
            Match m;
            try { m = rule.Rx.Match(line); } catch (RegexMatchTimeoutException) { continue; }
            if (!m.Success) continue;
            _fired.Add(rule);
            yield return (rule, Fill(rule.Title, m), Fill(rule.Text, m));
        }
    }

    static string Fill(string s, Match m) =>
        Regex.Replace(s, @"\{(\d+)\}", x => int.TryParse(x.Groups[1].Value, out var i) && i < m.Groups.Count ? m.Groups[i].Value.Trim() : x.Value);
}

public sealed class StepView : Border
{
    enum State { NotRun, Running, Ready, Done, Failed, Stopped, Skipped }

    readonly StepDef _s;
    readonly LabContext _ctx;
    readonly int _n;
    readonly Border _statusPill = new();
    readonly Button _runBtn, _stopBtn;
    readonly TextBlock _gate = Ui.T("", 13.5, Skin.Amb);
    readonly TextBlock _note = Ui.T("", 13.5, Skin.Soft);
    // Watching the run live in AIPerf's own dashboard (opt-in: it adds a metrics block to the console every few seconds).
    CheckBox? _live;
    Button? _liveBtn;

    /// <summary>Opens a step's link in the browser. Tests replace it to see what would open.</summary>
    public static Action<string> OpenLink { get; set; } = url =>
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    };
    string? _liveUrl;
    CancellationTokenSource? _liveCts;
    AiperfLive.MarkerReader? _liveReader;
    bool _liveSyncing;
    const string LiveParam = "aiperf_live";
    readonly Border _runArea;
    readonly TextBlock _runInfo = Ui.T("", 12.5, Skin.Dim, wrap: false);
    readonly ConsoleView _console = new();
    readonly BubbleFeed _feed = new();
    readonly StackPanel _results = new() { Spacing = 10 };
    readonly List<PredRow> _preds = new();
    readonly StackPanel? _keysPanel;
    readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(200) };
    ShellRunner? _runner;
    BubbleMatcher? _matcher;
    DateTime _start;
    /// <summary>The parameters as the command was built from them, at its start: a box edited during a long run
    /// doesn't change what the run is recorded with.</summary>
    Dictionary<string, string>? _startParams;
    State _state = State.NotRun;
    string _stateDetail = "";
    string _runDirArg = "";
    /// <summary>This server's record while it runs (written when it became ready), to stamp its stop on.</summary>
    RunRecord? _serviceRec;

    sealed class PredRow
    {
        public required PredictionDef Def { get; init; }
        public required TextBox Pred { get; init; }
        public required TextBlock Measured { get; init; }
        public required TextBox Gap { get; init; }
    }

    public StepView(StepDef step, LabContext ctx)
    {
        _s = step;
        _ctx = ctx;
        _n = ctx.StepNumber(step.Id);
        // A server a shared result maps: a measured step it answers can change which of its starts the report reads.
        if (step.Kind == "service" && ctx.Share is { } share && share.Served.ContainsValue(step.Id))
            ctx.RunCompleted += id => { if (share.Served.ContainsKey(id)) Dispatcher.UIThread.Post(FillMeasured); };

        Background = Skin.Card;
        BorderBrush = Skin.Line;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(14);
        Padding = new Thickness(20, 16);

        // Header: number, title, kind, status
        var badge = new Border
        {
            Background = Skin.Nv,
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(9, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = Ui.T(_n.ToString(), 15, Skin.OnNv, FontWeight.Bold, wrap: false),
        };
        var titleRow = new WrapPanel { Orientation = Orientation.Horizontal };
        var title = Ui.T(step.Title, 20, Skin.Ink, FontWeight.SemiBold);
        title.Margin = new Thickness(0, 0, 12, 0);
        title.VerticalAlignment = VerticalAlignment.Center;
        titleRow.Children.Add(title);
        foreach (var p in KindPills()) { p.Margin = new Thickness(0, 2, 6, 2); titleRow.Children.Add(p); }

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        header.Children.Add(badge);
        Grid.SetColumn(titleRow, 1);
        titleRow.Margin = new Thickness(12, 0, 12, 0);
        header.Children.Add(titleRow);
        Grid.SetColumn(_statusPill, 2);
        _statusPill.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(_statusPill);

        // Left column: explanation, what to watch, command, buttons
        var left = new StackPanel { Spacing = 12 };
        if (!string.IsNullOrWhiteSpace(step.Explain))
        {
            left.Children.Add(ctx.Rich(step.Explain, 15.5));
        }
        if (step.Links.Count > 0)
        {
            var links = new WrapPanel();
            for (int i = 0; i < step.Links.Count; i++)
            {
                var link = step.Links[i];
                string? Url() => link.Resolve(u => ctx.Expand(u, ""));
                var btn = Ui.Btn(link.Label + "  ↗", () => { if (Url() is { } url) OpenLink(url); });
                btn.Name = $"Link_{step.Id}_{i}";
                btn.Margin = new Thickness(0, 0, 8, 6);
                void Tip() { ToolTip.SetTip(btn, Url() ?? "Not an https address on the page's own site, or it names a parameter this lab doesn't have: this link stays closed."); btn.IsEnabled = Url() is not null; }
                ToolTip.SetShowOnDisabled(btn, true);   // a closed link still says why
                Tip();
                ctx.ParamsChanged += Tip;
                links.Children.Add(btn);
            }
            left.Children.Add(links);
        }
        if (!string.IsNullOrWhiteSpace(step.Watch))
            left.Children.Add(new Border
            {
                BorderBrush = Skin.Nv,
                BorderThickness = new Thickness(3, 0, 0, 0),
                Padding = new Thickness(12, 2, 0, 2),
                Child = Ui.V(2, Ui.T("Watch for", 12.5, Skin.G, FontWeight.SemiBold), ctx.Rich(step.Watch, 14.5, Skin.Soft)),
            });

        if (step.Kind == "keys")
        {
            _keysPanel = new StackPanel { Spacing = 8 };
            left.Children.Add(_keysPanel);
            ctx.App.KeysChanged += RefreshKeys;
        }
        else if (!string.IsNullOrWhiteSpace(step.Command))
        {
            left.Children.Add(Command = new CommandView(step, ctx));
        }

        _runBtn = Ui.Btn(step.Kind == "service" ? "▶  Start server" : "▶  Run", () => _ = RunAsync(), "nv");
        _runBtn.MinWidth = 120;
        _stopBtn = Ui.Btn("■  Stop", () => _ = StopAsync(), "stop");
        _stopBtn.IsVisible = false;
        if (step.Kind != "keys")
        {
            var bar = Ui.H(10, _runBtn, _stopBtn);
            if (step.Aiperf && AiperfLive.Applies(step.Command))
            {
                _liveBtn = Ui.Btn("AIPerf live  ▸", () => { if (_liveUrl != null) AiperfDashboard.Shared.OpenBrowser(_liveUrl); });
                _liveBtn.Name = $"AiperfLive_{step.Id}";
                _liveBtn.IsVisible = false;
                bar.Children.Add(_liveBtn);
                _live = new CheckBox
                {
                    Name = $"AiperfLiveSwitch_{step.Id}",
                    IsChecked = ctx.Notebook.Params.GetValueOrDefault(LiveParam) == "1",
                    Content = Ui.T("Watch live in AIPerf's dashboard", 13, Skin.Soft, wrap: false),
                };
                ToolTip.SetTip(_live, $"Adds --api-port and --stats-interval {AiperfLive.StatsSeconds} to this run. AIPerf then serves its live " +
                    "page while the run lasts, and the app opens it in your browser. The console also gets a metrics block every " +
                    $"{AiperfLive.StatsSeconds} s.");
                _live.IsCheckedChanged += (_, _) =>
                {
                    if (_liveSyncing) return;
                    bool on = _live.IsChecked == true;
                    // One switch for the lab: every AIPerf step follows it.
                    foreach (var other in ctx.Steps) if (other != this) other.SetLive(on);
                    if (Notebook.ReadOnly) return;
                    if (on) ctx.Notebook.Params[LiveParam] = "1"; else ctx.Notebook.Params.Remove(LiveParam);
                    ctx.Notebook.Save();
                };
            }
            var buttons = Ui.Tour(bar, $"TourRunBar_{step.Id}");
            left.Children.Add(buttons);
            if (_live != null) left.Children.Add(_live);
            left.Children.Add(_gate);
            left.Children.Add(_note);
        }

        // Right column: predictions
        Control body = left;
        var preds = ctx.Lab.Predictions.Where(p => p.Step == step.Id).ToList();
        if (preds.Count > 0)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,340") };
            grid.Children.Add(left);
            var box = Ui.Tour(PredictionBox(preds), $"TourPredict_{step.Id}");
            Grid.SetColumn(box, 1);
            box.Margin = new Thickness(20, 0, 0, 0);
            grid.Children.Add(box);
            body = grid;
        }

        // Run area: console (left) and bubbles (right)
        var copyOut = Ui.Btn("Copy output", () => _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(_console.AllText()));
        var runHead = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(copyOut, Dock.Right);
        runHead.Children.Add(copyOut);
        runHead.Children.Add(Ui.H(12, Ui.T("Live output", 13, Skin.Soft, FontWeight.SemiBold, wrap: false), _runInfo));
        var split = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,2*"), Height = 380 };
        Ui.Tour(_console, $"TourConsole_{step.Id}");
        split.Children.Add(_console);
        var feedBox = new Border
        {
            Background = Skin.Panel,
            BorderBrush = Skin.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 10, 2, 10),
            Margin = new Thickness(12, 0, 0, 0),
            Child = new DockPanel
            {
                Children =
                {
                    Docked(Ui.T("What's happening", 13, Skin.Soft, FontWeight.SemiBold, wrap: false), Avalonia.Controls.Dock.Top, new Thickness(2, 0, 0, 8)),
                    _feed,
                },
            },
        };
        Ui.Tour(feedBox, $"TourBubbles_{step.Id}");
        Grid.SetColumn(feedBox, 1);
        split.Children.Add(feedBox);
        _runArea = new Border { IsVisible = false, Child = Ui.V(0, runHead, split) };

        Child = Ui.V(14, header, body, _runArea, _results);

        _console.LineChanged += OnLine;
        _clock.Tick += (_, _) => { if (_state == State.Running || _state == State.Ready) Paint(); };

        LoadPrevious();
        Paint();
        RefreshKeys(); // after the buttons exist: the keys may already be checked when this view is built
    }

    static Control Docked(Control c, Avalonia.Controls.Dock d, Thickness m)
    {
        DockPanel.SetDock(c, d);
        c.Margin = m;
        return c;
    }

    public string Id => _s.Id;
    public string Kind => _s.Kind;
    public string Title => _s.Title;
    public string? Group => _s.Group;
    public StepDef Def => _s;
    public bool ServiceReady { get; private set; }

    /// <summary>Snapshot mode: shows this server step as up, so the steps that need it read as they do while it runs.
    /// Nothing is started or recorded.</summary>
    public void ShowReadyForSnapshot()
    {
        if (_s.Kind != "service") return;
        ServiceReady = true;
        foreach (var s in _ctx.Steps) s.RefreshGate();
    }
    public bool IsRunning => _runner?.IsRunning == true;
    /// <summary>The latest line the step printed (Observe shows it while it starts a server).</summary>
    public string LastLine { get; private set; } = "";
    // The last few lines, for a small live console elsewhere (Observe). A progress line that rewrites itself
    // (pip, downloads) stays one entry, updated in place.
    readonly List<(ConsoleView.LineItem item, string text)> _recent = new();
    /// <summary>The last lines the step printed, oldest first (at most 8).</summary>
    public IReadOnlyList<string> RecentLines { get { lock (_recent) return _recent.Select(r => r.text).ToList(); } }
    /// <summary>The exit code of the last run in this session, null before one ends.</summary>
    public int? LastExit { get; private set; }
    /// <summary>True when the last run ended because someone pressed Stop.</summary>
    public bool LastStopped { get; private set; }
    /// <summary>Why the step can't run now, or null when it can. From another page, its predictions aren't asked for.</summary>
    public string? WhyNot(bool fromElsewhere)
    {
        _fromElsewhere = fromElsewhere;
        try { return Gate(); }
        finally { _fromElsewhere = false; }
    }
    bool _fromElsewhere;

    IEnumerable<Border> KindPills()
    {
        yield return _s.Kind switch
        {
            "setup" => Ui.Pill($"setup · {ShellHost.Current.Short}", Skin.Soft, Skin.Line),
            "service" => Ui.Pill("background service", Skin.Info),
            "hosted" => Ui.Pill($"hosted · {_s.Requests} request{(_s.Requests == 1 ? "" : "s")}", Skin.Amb),
            "keys" => Ui.Pill("keys", Skin.Soft, Skin.Line),
            _ => Ui.Pill("local · free", Skin.G),
        };
        if (_s.Optional) yield return Ui.Pill("optional", Skin.Soft, Skin.Line);
    }

    // ---------------------------------------------------------------- predictions

    Border PredictionBox(List<PredictionDef> preds)
    {
        var stack = new StackPanel { Spacing = 10 };
        stack.Children.Add(Ui.T("Predict first", 15, Skin.G, FontWeight.SemiBold));
        stack.Children.Add(Ui.T("Write a number (or a range like 3–5) before you run. The measured value appears below it.", 12.5, Skin.Soft));
        foreach (var p in preds)
        {
            var pred = new TextBox { PlaceholderText = "your prediction", Text = _ctx.Notebook.Predictions.GetValueOrDefault(p.Id, ""), FontSize = 14 };
            var measured = Ui.T("measured: not yet", 13, Skin.Dim);
            var gap = new TextBox { PlaceholderText = "Why the gap?", Text = _ctx.Notebook.Gaps.GetValueOrDefault(p.Id, ""), FontSize = 13.5, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 34, IsVisible = false };
            pred.TextChanged += (_, _) =>
            {
                if ((pred.Text ?? "") == _ctx.Notebook.Predictions.GetValueOrDefault(p.Id, "")) return;
                _ctx.Notebook.Predictions[p.Id] = pred.Text ?? "";
                _ctx.Notebook.Save();
                _ctx.RaisePredictionsChanged();
                RefreshGate();
            };
            gap.TextChanged += (_, _) =>
            {
                if ((gap.Text ?? "") == _ctx.Notebook.Gaps.GetValueOrDefault(p.Id, "")) return;
                _ctx.Notebook.Gaps[p.Id] = gap.Text ?? "";
                _ctx.Notebook.Save();
                _ctx.RaisePredictionsChanged();
            };
            var label = Ui.T(_ctx.Prose(p.Label), 14, Skin.Ink);
            var def = p;
            if (p.Label.Contains("{{")) _ctx.ParamsChanged += () => label.Text = _ctx.Prose(def.Label); // "{{pool}} prefixes" follows the value
            var rows = Ui.V(4, label);
            if (p.Hint.Length > 0)
            {
                var hint = Ui.T("hint: " + _ctx.Prose(p.Hint), 12.5, Skin.Dim);
                _ctx.ParamsChanged += () => hint.Text = "hint: " + _ctx.Prose(def.Hint); // "÷ {{bandwidth}} GB/s" follows the value
                rows.Children.Add(hint);
            }
            rows.Children.Add(pred);
            rows.Children.Add(measured);
            rows.Children.Add(gap);
            stack.Children.Add(rows);
            _preds.Add(new PredRow { Def = p, Pred = pred, Measured = measured, Gap = gap });
        }
        return new Border
        {
            Background = Skin.Panel,
            BorderBrush = Skin.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14),
            VerticalAlignment = VerticalAlignment.Top,
            Child = stack,
        };
    }

    void FillMeasured()
    {
        var earlier = EarlierAnsweringStart();
        foreach (var row in _preds)
        {
            var v = _ctx.Measure(row.Def.Metric, row.Def.Step);
            if (v == null) { if (_ctx.Notebook.Latest(_s.Id) != null) row.Measured.Text = "measured: not in this run's results"; continue; }
            var (text, brush) = Compare(row.Pred.Text ?? "", v.Value, row.Def.Unit);
            if (earlier is var (start, steps) && MeasureAt(start, row.Def) is double r && r != v.Value)
            {
                bool whole = Math.Abs(r - Math.Round(r)) < 1e-9 && Math.Abs(r) < 1e7;
                text += $" · the report reads {Ui.Fmt(r, row.Def.Unit, whole ? 0 : -1)}, from this server's start at "
                      + $"{start.StartedUtc.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.InvariantCulture)}, which answered {steps}";
            }
            row.Measured.Text = text;
            row.Measured.Foreground = brush;
            row.Gap.IsVisible = true;
        }
    }

    /// <summary>For a server a lab's share block maps: the earlier start of it that answered the measurements, when it
    /// has been started again since (the report reads that one), with the steps it answered; else null.</summary>
    (RunRecord Start, string Steps)? EarlierAnsweringStart()
    {
        if (_s.Kind != "service" || _ctx.Share is not { } sh || !_ctx.AnsweringStarts(sh).TryGetValue(_s.Id, out var a)) return null;
        if (a.Starts.Count != 1 || ReferenceEquals(a.Starts[0], _ctx.Notebook.Latest(_s.Id))) return null;
        var nums = a.Steps.Select(id => _ctx.StepNumber(id).ToString(CultureInfo.InvariantCulture)).ToList();
        return (a.Starts[0], nums.Count == 1 ? $"step {nums[0]}" : $"steps {string.Join(", ", nums.Take(nums.Count - 1))} and {nums[^1]}");
    }

    /// <summary>A prediction's value read at another run of this server.</summary>
    double? MeasureAt(RunRecord start, PredictionDef def)
    {
        var was = _ctx.Pinned;
        _ctx.Pinned = new() { [_s.Id] = start };
        try { return _ctx.Measure(def.Metric, def.Step); }
        finally { _ctx.Pinned = was; }
    }

    /// <summary>readyPattern is a regular expression (e.g. "A|B"); an invalid one falls back to a plain substring.</summary>
    static bool IsReadyLine(string line, string pattern)
    {
        try { return Regex.IsMatch(line, pattern, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)); }
        catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException) { return line.Contains(pattern); }
    }

    /// <summary>The model a hosted step actually sent (--model X), which may be another parameter than "model".</summary>
    static string? ModelIn(string command) =>
        Regex.Match(command, @"--model\s+(?:'([^']+)'|""([^""]+)""|(\S+))") is { Success: true } m
            ? new[] { m.Groups[1], m.Groups[2], m.Groups[3] }.First(g => g.Success).Value : null;

    public static (string text, IBrush brush) Compare(string predicted, double measured, string unit)
    {
        bool whole = Math.Abs(measured - Math.Round(measured)) < 1e-9 && Math.Abs(measured) < 1e7;
        var m = $"measured: {Ui.Fmt(measured, unit, whole ? 0 : -1)}";
        // Only ASCII digits are read, so text double.Parse can't read never matches. A comma before exactly three digits
        // groups thousands ("1,000"); any other comma between digits is a decimal point ("3,5"). A minus counts at the
        // start of a number ("-2", "−2", "–2"); between two numbers it makes a range ("2-4", "-5 to -1", "80%-90%").
        var text = predicted.Replace('\u2212', '-');
        text = Regex.Replace(text, @"(?<![0-9.,])[1-9][0-9]{0,2}(?:,[0-9]{3})+(?![0-9]|,[0-9])", g => g.Value.Replace(",", ""));   // not after a lone 0: "0,001" is a decimal
        text = Regex.Replace(text, @"(?<=[0-9]),(?=[0-9])", ".");
        text = Regex.Replace(text, @"(^|\s)–(?=[0-9.])", "$1-");
        bool pct = unit == "%";
        const string Num = @"-?(?:[0-9]+(?:\.[0-9]+)?|\.[0-9]+)";
        static string P(double x) => x.ToString("0.##", CultureInfo.InvariantCulture);
        static double Clean(double x, int digits) => Math.Round(x, digits) + 0.0;   // + 0.0 turns -0 into 0
        static string Signed(double x) { var r = Clean(x, 2); return (r > 0 ? "+" : "") + P(r); }
        static string SignedPct(double fraction) { var r = Clean(fraction * 100, 0); return (r > 0 ? "+" : "") + r.ToString("0", CultureInfo.InvariantCulture) + "%"; }
        static bool Read(string v, out double x) => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out x) && double.IsFinite(x);
        var range = Regex.Match(text, $@"(?<![0-9.])(?<a>{Num})(?:\s*(?:%|(?!to(?!\p{{L}}))[A-Za-zµμ/]+))?(?<pre>\s*)(?<sep>-|–|(?<!\p{{L}})to(?!\p{{L}}))(?<post>\s*)(?<b>{Num})");
        if (range.Success && Read(range.Groups["a"].Value, out var a) && Read(range.Groups["b"].Value, out var b))
        {
            // "-3 -5": after a negative first number, a minus with a space before it and none after is the second's sign.
            if (a < 0 && b > 0 && range.Groups["sep"].Value == "-" && range.Groups["pre"].Length > 0 && range.Groups["post"].Length == 0) b = -b;
            double lo = Math.Min(a, b), hi = Math.Max(a, b);
            if (measured >= lo && measured <= hi) return ($"{m} · inside your range ✓", Skin.GoodText);
            double bound = measured < lo ? lo : hi, gap = measured - bound;
            if (pct) return ($"{m} · {Signed(gap)} points outside your range", Skin.Amb);
            if (bound == 0) return ($"{m} · {Signed(gap)}{(unit.Length > 0 ? " " + unit : "")} outside your range", Skin.Amb);
            return ($"{m} · {SignedPct(gap / Math.Abs(bound))} outside your range", Skin.Amb);
        }
        var one = Regex.Match(text, $@"(?<![0-9.]){Num}");
        if (!one.Success || !Read(one.Value, out var p)) return (m, Skin.Ink);
        if (pct)
        {
            var pts = Clean(measured - p, 1);
            var pb = Math.Abs(pts) <= Math.Max(2, .15 * Math.Abs(p)) ? Skin.GoodText : Math.Abs(pts) <= Math.Max(5, .5 * Math.Abs(p)) ? Skin.Amb : Skin.Serious;
            return ($"{m} · {Signed(pts)} points vs your {P(p)}%", pb);
        }
        if (p == 0) return (m, Skin.Ink);
        var d = (measured - p) / Math.Abs(p);
        var brush = Math.Abs(d) <= 0.15 ? Skin.GoodText : Math.Abs(d) <= 0.5 ? Skin.Amb : Skin.Serious;
        return ($"{m} · {SignedPct(d)} vs your {Ui.Fmt(p)}", brush);
    }

    // ---------------------------------------------------------------- keys step

    /// <summary>Its lab page is gone: the app's events no longer reach it.</summary>
    public void Detach() => _ctx.App.KeysChanged -= RefreshKeys;

    void RefreshKeys()
    {
        if (_keysPanel == null) return;
        _keysPanel.Children.Clear();
        var a = _ctx.App;
        var host = ShellHost.Current;
        if (!a.KeysChecked) { _keysPanel.Children.Add(Ui.T($"Checking {host.Short}…", 14, Skin.Soft)); return; }
        if (!a.WslOk)
        {
            _keysPanel.Children.Add(Ui.T(host.IsWsl
                ? $"Couldn't reach WSL distribution '{a.Distro}'. Is it installed? (Set INFERENCELABS_WSL_DISTRO to use another.)"
                : "Couldn't run bash to check the keys. Setup's Check again says what's wrong.", 14, Skin.CriticalText));
            return;
        }
        _keysPanel.Children.Add(KeyLine(a.NvKey, "NVIDIA_API_KEY", "for the hosted endpoint (section 3)"));
        _keysPanel.Children.Add(KeyLine(a.HfKey, "HF_TOKEN", "for gated tokenizers and model downloads in later labs"));
        _keysPanel.Children.Add(Ui.H(10,
            Ui.Btn("Set keys…", () => _ = a.OpenKeysDialog?.Invoke(), "nv"),
            Ui.Btn("Check again", () => _ = a.RefreshKeysAsync())));
        SetState(a.NvKey ? State.Done : State.NotRun, a.NvKey ? "keys set" : "");
    }

    static Control KeyLine(bool ok, string name, string what) => Ui.H(10,
        Ui.T(ok ? "●" : "○", 16, ok ? Skin.Good : Skin.Warn, wrap: false),
        Ui.T(name, 14, Skin.Ink, FontWeight.SemiBold, wrap: false),
        Ui.T(ok ? "set · " + KeyStore.Source(name) : "not set", 14, ok ? Skin.GoodText : Skin.Warn, wrap: false),
        Ui.T("· " + what, 14, Skin.Soft, wrap: false));

    // ---------------------------------------------------------------- gates

    string? Gate()
    {
        if (IsRunning) return null;
        if (_ctx.Exclusive != null && _ctx.Exclusive != this && _s.Kind != "service")
            return $"Step {_ctx.StepNumber(_ctx.Exclusive.Id)} is running. Wait for it to finish, or stop it.";
        if (_s.Target is string t && _ctx.Lab.Step(t) is { Kind: "service" } svc && !_ctx.ServiceReady(t))
            return $"Start step {_ctx.StepNumber(t)} first ({svc.Title.ToLowerInvariant()}) and wait until it's ready.";
        if (_s.Group is string grp && _ctx.Steps.FirstOrDefault(o => o != this && o.IsRunning && o.Group == grp && o.Id != _s.Target) is StepView busy)
            return busy.Kind == "service"
                ? $"Stop step {_ctx.StepNumber(busy.Id)} first ({busy.Title.ToLowerInvariant()}): only one model fits in the GPU at a time."
                : $"Step {_ctx.StepNumber(busy.Id)} is using the GPU. Wait for it to finish.";
        // A server keeps running when you leave its lab: another lab's GPU step would start a second one on the same port.
        if (_s.Group == "gpu" && _ctx.App.RunningGpuStep(_ctx) is var (other, held))
            return $"{LabContext.Name(other.Lab.Id)}'s step {other.StepNumber(held.Id)} ({held.Title.ToLowerInvariant()}) is still running and holds the GPU: stop it there first.";
        if (_s.IsHosted)
        {
            if (_ctx.App.KeysChecked && !_ctx.App.WslOk)
                return ShellHost.Current.IsWsl
                    ? "The app couldn't reach Ubuntu to check your keys. Press Check again on Setup, which says what's wrong with WSL."
                    : "The app couldn't run bash to check your keys. Press Check again on Setup, which says what's wrong.";
            if (_ctx.App.KeysChecked && !_ctx.App.NvKey) return $"Set your NVIDIA key first (step {_ctx.StepNumber("keys")}).";
            int wait = _ctx.Budget.SecondsUntil(_s.Requests);
            if (wait > 0)
                return $"Rate budget: {_ctx.Budget.UsedLastMinute()} of {_ctx.Budget.Limit} requests used in the last minute. Wait {wait} s so this run's {_s.Requests} fit.";
        }
        if (!_fromElsewhere && _ctx.Notebook.Strict && _preds.Any(p => string.IsNullOrWhiteSpace(p.Pred.Text)))
            return "Write your prediction first (on the right), or untick \"Predict first\" at the top.";
        return null;
    }

    string Soft()
    {
        if (_s.RecommendAfterStep is string after && _s.RecommendAfterMinutes > 0 && _ctx.Notebook.Latest(after) is RunRecord rec)
        {
            var mins = (DateTime.UtcNow - rec.StartedUtc).TotalMinutes;
            if (mins < _s.RecommendAfterMinutes)
                return $"Your {_ctx.Lab.Step(after)?.Title.Split(':')[0].ToLowerInvariant()} ran {mins:0} min ago. For a fair noise estimate wait about {_s.RecommendAfterMinutes - mins:0} more minutes (or run now and say so).";
        }
        return "";
    }

    public void RefreshGate()
    {
        if (_s.Kind == "keys") return;
        var g = Gate();
        _gate.Text = g ?? "";
        _gate.IsVisible = g != null;
        _note.Text = IsRunning ? "" : Soft();
        _note.IsVisible = _note.Text.Length > 0;
        _runBtn.IsEnabled = IsRunning ? _s.Kind == "service" : g == null;
    }

    // ---------------------------------------------------------------- running

    /// <param name="fromElsewhere">Started from another page (Observe): it doesn't ask for this step's predictions first.</param>
    public async Task RunAsync(bool fromElsewhere = false)
    {
        if (_s.Kind == "service" && IsRunning) { await StopAsync(); return; }
        if (IsRunning) return;
        // Run what you see: an edit still open is saved first, as Done would.
        Command?.CommitEdit();
        _fromElsewhere = fromElsewhere;
        var gate = Gate();
        _fromElsewhere = false;
        if (gate != null) { RefreshGate(); return; }
        LastLine = "";
        LastExit = null;
        lock (_recent) _recent.Clear();

        if (_s.Kind != "service") _ctx.Exclusive = this;
        var ts = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var abs = Path.Combine(Paths.Runs, _ctx.Lab.Id, _s.Id, ts);
        Directory.CreateDirectory(abs);
        var runDirArg = Paths.RunDirArg(abs);
        _runDirArg = runDirArg;
        var command = _ctx.Expand(_ctx.CommandFor(_s), runDirArg);
        bool live = _live?.IsChecked == true && AiperfLive.Applies(command);
        if (live) command = AiperfLive.Inject(command, AiperfDashboard.FreeWindowsPort(AiperfLive.FirstPort));
        _liveCts?.Cancel();
        _liveCts = live ? new CancellationTokenSource() : null;
        _liveReader = live ? new AiperfLive.MarkerReader() : null;
        _liveUrl = null;
        if (_liveBtn != null) _liveBtn.IsVisible = false;

        _runArea.IsVisible = true;
        _console.Clear();
        _feed.Clear();
        _results.Children.Clear();
        ServiceReady = false;
        foreach (var line in command.Replace("\r\n", "\n").Split('\n'))
            _console.AppLine("$ " + line, Skin.Nv, bold: true);
        _matcher = new BubbleMatcher(_s.Bubbles, _ctx.Glossary.Bubbles.Where(b => b.Id == null || !_s.Suppress.Contains(b.Id)));
        _start = DateTime.UtcNow;
        _startParams = _ctx.ParamSnapshot();
        if (!string.IsNullOrWhiteSpace(_s.Watch)) _feed.Add("watch", "What to watch", Plain(_ctx.Prose(_s.Watch)), "start");
        if (_s.IsHosted && _s.Requests > 0) _ctx.Budget.Add(_s.Requests);

        _runner = new ShellRunner();
        if (live) _runner.Output += OnLiveOutput;
        else _runner.Output += _console.Enqueue;
        SetState(State.Running);
        _clock.Start();
        RefreshAllGates();

        int code;
        try
        {
            code = await _runner.RunAsync(ScriptBuilder.Build(command, Paths.ToShell(Paths.Root)));
        }
        catch (Exception ex)
        {
            _console.AppLine($"Could not start {ShellHost.Current.Short}: " + ex.Message, Skin.CriticalText);
            code = -1;
        }
        if (live && _liveReader?.Flush() is { Length: > 0 } held) _console.Enqueue(held, false);
        _console.Finish();
        _clock.Stop();
        if (live)
        {
            // AIPerf's live page closes with the run.
            _liveCts?.Cancel();
            if (_liveBtn != null) _liveBtn.IsVisible = false;
            _feed.Add("info", "AIPerf's live page has closed", _liveUrl != null
                ? "It ends with the run. To look at finished runs in AIPerf's charts, use the report's Open in AIPerf's dashboard."
                : "AIPerf's live page never answered: the run may have ended before its API started (about 12 s in).", Stamp());
        }
        var secs = (DateTime.UtcNow - _start).TotalSeconds;
        bool stopped = _runner.StopRequested;
        // Keep the output with the run: the report and predictions can read numbers back from it ("out:regex").
        try { File.WriteAllText(Path.Combine(abs, "console.log"), _console.AllText()); } catch (IOException) { }
        bool skipped = code == RunRecord.SkipExit && !stopped;
        _console.AppLine(
            code == 0 ? $"✓ exit 0 · {secs:0.0} s" : stopped ? $"■ stopped · {secs:0.0} s" : skipped ? $"↷ skipped on this machine · {secs:0.0} s" : $"✕ exit {code} · {secs:0.0} s",
            code == 0 ? Skin.GoodText : stopped || skipped ? Skin.Amb : Skin.CriticalText, bold: true);

        RunRecord? rec = null;
        // A service is recorded when it becomes ready; one that decides not to start here is recorded as skipped.
        if (_s.Kind != "service" || skipped)
        {
            rec = new RunRecord
            {
                StepId = _s.Id,
                RunDir = runDirArg,
                StartedUtc = _start,
                Seconds = Math.Round(secs, 2),
                ExitCode = code,
                Stopped = stopped,
                Requests = _s.Requests,
                Kind = _s.Kind,
                Model = _s.IsHosted ? (ModelIn(command) ?? _startParams?.GetValueOrDefault("model") ?? _ctx.Param("model")) : "",
                Params = _startParams ?? _ctx.ParamSnapshot(),
            };
            _ctx.Notebook.Runs.Add(rec);
            _ctx.Notebook.Save();
        }

        if (_s.Aiperf && rec != null)
        {
            var r = AiperfResult.Load(abs);
            if (r != null) ShowResults(r, rec, live: true);
            else if (AiperfResult.LoadSweep(abs) is { Count: > 0 } pts) ShowSweep(pts, rec, live: true);
            else if (code == 0) _feed.Add("warn", "No results file", $"Expected profile_export_aiperf.json in {runDirArg}.", Stamp());
        }
        else if (rec != null) FillMeasured();
        if (code == 0 && !string.IsNullOrWhiteSpace(_s.After)) _feed.Add("after", "How to read it", Plain(_ctx.Prose(_s.After)), Stamp());
        if (skipped) _feed.Add("warn", "Skipped on this machine", "The step decided it isn't needed here: the last line above says why. It counts as done for its station.", Stamp());
        else if (code != 0 && !stopped) _feed.Add("error", $"The step failed (exit {code})", "The reason is usually in the last lines of the output.", Stamp());

        NoteServerEnded();

        LastExit = code;
        LastStopped = stopped;
        SetState(code == 0 ? State.Done : stopped ? State.Stopped : skipped ? State.Skipped : State.Failed);
        ServiceReady = false;
        if (_ctx.Exclusive == this) _ctx.Exclusive = null;
        _ctx.RaiseRunCompleted(_s.Id);
        RefreshAllGates();
    }

    /// <summary>A live run's output: the port marker is taken out of the console, and AIPerf's page opens once it answers.</summary>
    void OnLiveOutput(string chunk, bool isErr)
    {
        // The marker comes on stdout, which one thread reads: stderr goes straight to the console, so the reader
        // is never fed from two threads at once.
        if (isErr || _liveReader is not { } reader) { _console.Enqueue(chunk, isErr); return; }
        bool had = reader.Port != null;
        var rest = reader.Feed(chunk);
        if (rest.Length > 0) _console.Enqueue(rest, isErr);
        if (had || reader.Port is not int p || _liveCts is not { } cts) return;
        var runner = _runner;
        _ = Task.Run(async () =>
        {
            // As long as the run lasts: a step may start vLLM first, which takes minutes before AIPerf begins.
            if (!await AiperfLive.WaitReadyAsync(p, () => runner?.IsRunning == true, TimeSpan.FromHours(12), cts.Token)) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (cts.IsCancellationRequested) return;
                _liveUrl = AiperfLive.Url(p);
                if (_liveBtn != null) { _liveBtn.IsVisible = true; ToolTip.SetTip(_liveBtn, _liveUrl); }
                _feed.Add("info", "AIPerf's live page is up", $"Open at {_liveUrl}: requests, latencies and throughput as the run goes.", Stamp());
                AiperfDashboard.Shared.OpenBrowser(_liveUrl);
            });
        });
    }

    /// <summary>Follows the lab's live switch when another step's switch changes.</summary>
    public void SetLive(bool on)
    {
        if (_live == null || _live.IsChecked == on) return;
        _liveSyncing = true;
        try { _live.IsChecked = on; } finally { _liveSyncing = false; }
    }

    public async Task StopAsync()
    {
        if (_runner == null || !_runner.IsRunning) return;
        _stopBtn.IsEnabled = false;
        await _runner.StopAsync();
        _stopBtn.IsEnabled = true;
    }

    public void StopBlocking() => _runner?.StopBlocking();

    /// <summary>Stamps this server's stop on its record, once: when its run ends, or when the app closes with it up.</summary>
    public void NoteServerEnded()
    {
        if (_serviceRec is not { EndedUtc: null } rec) return;
        rec.EndedUtc = DateTime.UtcNow;
        _serviceRec = null;
        _ctx.Notebook.Save();
    }
    /// <summary>The runner of the current or last run, for stopping everything at once as the app closes.</summary>
    public ShellRunner? Runner => _runner;

    void RefreshAllGates()
    {
        foreach (var s in _ctx.Steps) s.RefreshGate();
    }

    string Stamp() => $"t+{(DateTime.UtcNow - _start).TotalSeconds:0.0}s";

    /// <summary>The step's command, with its chips (null for a step without one).</summary>
    public CommandView? Command { get; private set; }

    /// <summary>
    /// Snapshot mode: shows the last successful run's saved output again, through the same console and bubbles as a live
    /// run, without running anything (the docs' screenshots use it). False when there's no saved console.log.
    /// </summary>
    public bool ReplayLast()
    {
        // The newest successful run that kept its console.
        var rec = _ctx.Notebook.Runs.Where(r => r.StepId == _s.Id && r.ExitCode == 0 && r.RunDir.Length > 0)
            .OrderByDescending(r => r.StartedUtc)
            .FirstOrDefault(r => File.Exists(Path.Combine(Paths.ResolveRunDir(r.RunDir), "console.log")));
        if (rec == null) return false;
        var log = Path.Combine(Paths.ResolveRunDir(rec.RunDir), "console.log");
        _runArea.IsVisible = true;
        _console.Clear();
        _feed.Clear();
        _matcher = new BubbleMatcher(_s.Bubbles, _ctx.Glossary.Bubbles.Where(b => b.Id == null || !_s.Suppress.Contains(b.Id)));
        _start = DateTime.UtcNow.AddSeconds(-rec.Seconds);
        if (!string.IsNullOrWhiteSpace(_s.Watch)) _feed.Add("watch", "What to watch", Plain(_ctx.Prose(_s.Watch)), "start");
        _replaying = true; // bubbles and marks only: a replayed "ready" line doesn't start a server or record a run
        try
        {
            foreach (var line in File.ReadAllLines(log))
            {
                if (line.StartsWith("$ ", StringComparison.Ordinal)) { _console.AppLine(line, Skin.Nv, bold: true); continue; }
                _console.Enqueue(line + "\n", false);
            }
            _console.Finish();
        }
        finally { _replaying = false; }
        if (!string.IsNullOrWhiteSpace(_s.After)) _feed.Add("after", "How to read it", Plain(_ctx.Prose(_s.After)), Stamp());
        _matcher = null;
        return true;
    }

    bool _replaying;

    static string Plain(string markup) => Regex.Replace(markup, @"\[\[([^\]|]+)(?:\|([^\]]+))?\]\]", m => m.Groups[2].Success ? m.Groups[2].Value : m.Groups[1].Value).Replace("**", "").Replace("`", "");

    void OnLine(ConsoleView.LineItem item, bool committed)
    {
        if (item.Text.Trim() is { Length: > 0 } t && !t.StartsWith("IL_PGID", StringComparison.Ordinal))
        {
            LastLine = t;
            lock (_recent)
            {
                int i = _recent.FindIndex(r => ReferenceEquals(r.item, item));
                if (i >= 0) _recent[i] = (item, t);
                else { _recent.Add((item, t)); if (_recent.Count > 8) _recent.RemoveAt(0); }
            }
        }
        if (_matcher != null)
            foreach (var (rule, title, text) in _matcher.Match(item.Text))
            {
                ConsoleView.Mark(item, Skin.Kind(rule.Kind).brush);
                _feed.Add(rule.Kind, _ctx.Prose(title), _ctx.Prose(text), Stamp(), () => _console.Reveal(item));
            }
        if (!_replaying && _s.Kind == "service" && !ServiceReady && _s.ReadyPattern is string ready && IsReadyLine(item.Text, ready))
        {
            ServiceReady = true;
            SetState(State.Ready);
            _serviceRec = new RunRecord
            {
                StepId = _s.Id,
                RunDir = _runDirArg,
                StartedUtc = _start,
                Seconds = Math.Round((DateTime.UtcNow - _start).TotalSeconds, 2),
                ExitCode = 0,
                Kind = "service",
                Params = _startParams ?? _ctx.ParamSnapshot(),
            };
            _ctx.Notebook.Runs.Add(_serviceRec);
            _ctx.Notebook.Save();
            FillMeasured();
            _ctx.RaiseRunCompleted(_s.Id);
            RefreshAllGates();
        }
    }

    // ---------------------------------------------------------------- results

    void LoadPrevious()
    {
        var rec = _ctx.Notebook.Runs.Where(r => r.StepId == _s.Id).OrderByDescending(r => r.StartedUtc).FirstOrDefault();
        if (rec == null) return;
        var when = rec.StartedUtc.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
        if (rec.ExitCode == 0) SetState(State.Done, when);
        else if (rec.Skipped) SetState(State.Skipped, when);
        else if (rec.Stopped) SetState(State.Stopped, when);
        else SetState(State.Failed, when);
        if (_s.Aiperf && _ctx.Notebook.Latest(_s.Id) is RunRecord ok)
        {
            var dir = Paths.ResolveRunDir(ok.RunDir);
            if (AiperfResult.Load(dir) is AiperfResult r) ShowResults(r, ok, live: false);
            else if (AiperfResult.LoadSweep(dir) is { Count: > 0 } pts) ShowSweep(pts, ok, live: false);
        }
        else FillMeasured();
    }

    /// <summary>A concurrency sweep: one row per point, the checks that failed, and the measured predictions.</summary>
    void ShowSweep(List<AiperfResult> pts, RunRecord rec, bool live)
    {
        _results.Children.Clear();
        var when = rec.StartedUtc.ToLocalTime().ToString("d MMM HH:mm:ss", CultureInfo.InvariantCulture);
        var dir = Paths.ResolveRunDir(rec.RunDir);
        var open = Ui.Btn("Open results folder", () =>
        {
            ShellHost.Current.OpenFolder(dir);
        });
        var head = new DockPanel();
        DockPanel.SetDock(open, Avalonia.Controls.Dock.Right);
        head.Children.Add(open);
        head.Children.Add(Ui.V(2,
            Ui.T($"Results: {pts.Count} concurrency levels", 15, Skin.G, FontWeight.SemiBold),
            Ui.T($"{when} · {rec.Seconds:0.0} s · {rec.RunDir}", 12.5, Skin.Dim)));
        _results.Children.Add(head);

        var rows = pts.Select(r => new[]
        {
            (r.Concurrency ?? 0).ToString(CultureInfo.InvariantCulture),
            Ui.Fmt(r.Get("time_to_first_token", "p50")),
            Ui.Fmt(r.Get("inter_token_latency", "p50")),
            Ui.Fmt(r.Get("inter_token_latency", "p95")),
            Ui.Fmt(r.Get("output_token_throughput"), "", 0),
            Ui.Fmt(r.Get("output_token_throughput_per_user", "p50"), "", 0),
            r.Get("goodput") is double gp ? Ui.Fmt(gp, "", 2) : "–",
            $"{r.SuccessCount}{(r.ErrorCount > 0 ? $" (+{r.ErrorCount} ✕)" : "")}",
            string.Join(" ", Checks.Evaluate(r).Select(c => Checks.Look(c.Level).icon)),
        }).ToList();
        _results.Children.Add(ReportView.Table(
            new[] { "Users", "TTFT p50 ms", "ITL p50 ms", "ITL p95 ms", "Total tok/s", "Per user tok/s", "Goodput req/s", "Requests", "Checks" },
            rows, "0.7*,1*,1*,1*,1*,1*,1*,1*,1*"));

        var problems = pts.SelectMany(r => Checks.Evaluate(r).Where(c => c.Level is Level.Bad or Level.Warn).Select(c => (r, c))).ToList();
        var cl = new StackPanel { Spacing = 6 };
        foreach (var (r, c) in problems)
        {
            var (look, icon) = Checks.Look(c.Level);
            cl.Children.Add(Ui.H(8, Ui.T(icon, 14, look.Mark, FontWeight.Bold, wrap: false),
                Ui.T($"{r.Concurrency} users · {c.Name}", 14, look.Text, FontWeight.SemiBold, wrap: false), Ui.T(c.Text, 14, Skin.Ink)));
            if (live) _feed.Add(c.Level == Level.Bad ? "error" : "warn", $"{r.Concurrency} users · {c.Name}", c.Text, Stamp());
        }
        if (problems.Count == 0) cl.Children.Add(Ui.T($"✓ All {pts.Count} points passed the checks: no errors, full-length answers, token counts agree.", 14, Skin.GoodText));
        _results.Children.Add(Ui.V(6, Ui.T("Checks", 13, Skin.Soft, FontWeight.SemiBold), cl));
        if (live && problems.Count == 0) _feed.Add("success", "Every point is fit to quote", $"{pts.Count} concurrency levels, no errors, full-length answers.", Stamp());
        FillMeasured();
    }

    void ShowResults(AiperfResult r, RunRecord rec, bool live)
    {
        _results.Children.Clear();
        var when = rec.StartedUtc.ToLocalTime().ToString("d MMM HH:mm:ss", CultureInfo.InvariantCulture);
        var open = Ui.Btn("Open results folder", () =>
        {
            ShellHost.Current.OpenFolder(r.Dir);
        });
        var head = new DockPanel();
        DockPanel.SetDock(open, Avalonia.Controls.Dock.Right);
        head.Children.Add(open);
        head.Children.Add(Ui.V(2,
            Ui.T("Results", 15, Skin.G, FontWeight.SemiBold),
            Ui.T($"{when} · {rec.Seconds:0.0} s · {rec.RunDir}{(rec.Model.Length > 0 ? " · " + rec.Model : "")}", 12.5, Skin.Dim)));
        _results.Children.Add(head);

        var chips = new WrapPanel();
        void Chip(string label, string value)
        {
            chips.Children.Add(new Border
            {
                Background = Skin.Panel,
                BorderBrush = Skin.Line,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12, 6),
                Margin = new Thickness(0, 0, 8, 8),
                Child = Ui.V(0, Ui.T(label, 12, Skin.Soft, wrap: false), Ui.T(value, 17, Skin.Ink, FontWeight.SemiBold, wrap: false)),
            });
        }
        Chip("TTFT p50", Ui.Fmt(r.Get("time_to_first_token", "p50"), "ms"));
        if (r.Get("network_adjusted_time_to_first_token", "p50") is double adj) Chip("TTFT p50, network-adjusted", Ui.Fmt(adj, "ms"));
        Chip("ITL p50", Ui.Fmt(r.Get("inter_token_latency", "p50"), "ms"));
        if (r.Get("inter_token_latency", "p50") is double itl && itl > 0) Chip("≈ per-user speed", Ui.Fmt(1000 / itl, "tok/s", 0));
        Chip("Output length", $"{Ui.Fmt(r.Get("output_sequence_length"), "", 0)}{(r.RequestedOsl is int o ? $" / {o}" : "")} tok");
        Chip("Total throughput", Ui.Fmt(r.Get("output_token_throughput"), "tok/s"));
        if (r.Get("network_rtt") is double rtt) Chip("Network RTT", Ui.Fmt(rtt, "ms"));
        Chip("Requests", $"{r.SuccessCount} ok · {r.ErrorCount} failed");
        _results.Children.Add(chips);

        var checks = Checks.Evaluate(r);
        var cl = new StackPanel { Spacing = 6 };
        foreach (var c in checks)
        {
            var (look, icon) = Checks.Look(c.Level);
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("28,130,*") };
            row.Children.Add(Ui.T(icon, 15, look.Mark, FontWeight.Bold, wrap: false));
            var name = Ui.T(c.Name, 14, look.Text, FontWeight.SemiBold);
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            var text = Ui.T(c.Text, 14, Skin.Ink);
            Grid.SetColumn(text, 2);
            row.Children.Add(text);
            cl.Children.Add(row);
            if (live && c.Level is Level.Bad or Level.Warn)
                _feed.Add(c.Level == Level.Bad ? "error" : "warn", $"Check · {c.Name}", c.Text, Stamp());
        }
        if (live && checks.All(c => c.Level is Level.Good or Level.Info))
            _feed.Add("success", "Checks passed", "No errors, full-length answers, and the token counts agree. This run is fit to quote.", Stamp());
        _results.Children.Add(Ui.V(6, Ui.T("Checks", 13, Skin.Soft, FontWeight.SemiBold), cl));

        var timelineHost = new Border();
        var exp = new Expander
        {
            Header = Ui.T("Request timeline: every request as a bar (TTFT, then decode)", 13.5, Skin.Ink),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = timelineHost,
        };
        exp.Expanding += (_, _) =>
        {
            if (timelineHost.Child != null) return;
            var reqs = RequestLog.Load(r.Dir);
            timelineHost.Child = reqs.Count == 0
                ? Ui.T("No per-request records in this run.", 13.5, Skin.Soft)
                : new TimelineChart(reqs);
        };
        if (r.Concurrency is > 1) exp.IsExpanded = true;
        _results.Children.Add(exp);
        if (exp.IsExpanded)
        {
            var reqs = RequestLog.Load(r.Dir);
            if (reqs.Count > 0) timelineHost.Child = new TimelineChart(reqs);
        }

        FillMeasured();
    }

    // ---------------------------------------------------------------- status

    void SetState(State s, string detail = "")
    {
        _state = s;
        _stateDetail = detail;
        Paint();
    }

    void Paint()
    {
        var secs = (DateTime.UtcNow - _start).TotalSeconds;
        (string text, IBrush brush) = _state switch
        {
            State.Running => ($"running · {secs:0.0} s", Skin.Nv),
            State.Ready => ($"running · ready · {secs:0} s", Skin.Good),
            State.Done => (_stateDetail.Length > 0 ? $"✓ done · {_stateDetail}" : "✓ done", Skin.GoodText),
            State.Failed => (_stateDetail.Length > 0 ? $"✕ failed · {_stateDetail}" : "✕ failed", Skin.CriticalText),
            State.Stopped => ("■ stopped", Skin.Amb),
            State.Skipped => (_stateDetail.Length > 0 ? $"↷ skipped · {_stateDetail}" : "↷ skipped here", Skin.Amb),
            _ => ("not run yet", Skin.Dim),
        };
        if (_statusPill.Child is not TextBlock pillText)
            _statusPill.Child = pillText = new TextBlock { FontSize = 12.5 };
        pillText.Text = text;
        pillText.Foreground = brush;
        _statusPill.BorderBrush = brush == Skin.Dim ? Skin.Line : brush;
        _statusPill.BorderThickness = new Thickness(1);
        _statusPill.CornerRadius = new CornerRadius(99);
        _statusPill.Padding = new Thickness(10, 3);
        _runInfo.Text = _state is State.Running or State.Ready ? $"{secs:0.0} s · {_console.LineCount} lines" : "";
        bool running = _state is State.Running or State.Ready;
        _stopBtn.IsVisible = running && _s.Kind != "service";
        if (_s.Kind == "service") _runBtn.Content = running ? "■  Stop server" : "▶  Start server";
        if (_s.Kind == "service" && running) { _runBtn.Classes.Remove("nv"); if (!_runBtn.Classes.Contains("stop")) _runBtn.Classes.Add("stop"); }
        else if (_s.Kind == "service") { _runBtn.Classes.Remove("stop"); if (!_runBtn.Classes.Contains("nv")) _runBtn.Classes.Add("nv"); }
    }
}
