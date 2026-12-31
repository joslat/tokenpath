using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace InferenceLabs;

/// <summary>
/// The report's link to AIPerf's own web dashboard: a button that starts it over this lab's runs and opens it in the
/// browser, Stop, a line that says what it's doing, and what it runs.
/// </summary>
public sealed class AiperfDashboardBar : Border
{
    readonly string _labId;
    readonly Func<List<DashboardRun>> _runs;
    readonly AiperfDashboard _dash;
    readonly Button _open;
    readonly Button _stop;
    readonly Button _what;
    readonly TextBlock _status;
    readonly SelectableTextBlock _command;
    bool _showCommand;

    public AiperfDashboardBar(string labId, Func<List<DashboardRun>> runs, AiperfDashboard? dash = null)
    {
        _labId = labId;
        _runs = runs;
        _dash = dash ?? AiperfDashboard.Shared;
        _open = Ui.Btn("Open in AIPerf's dashboard ▸", OnOpen);
        _open.Name = "AiperfDashboardOpen";
        ToolTip.SetTip(_open, "Opens AIPerf's own web dashboard over this lab's runs, in your browser: charts that compare the runs " +
            "(each step is a point, each level of a sweep too) and, for one run, timelines of every request. " +
            $"It runs aiperf plot --dashboard{(ShellHost.Current.IsWsl ? " in WSL" : "")}; Stop ends it, and so does closing the app.");
        _stop = Ui.Btn("Stop", () => _ = _dash.StopAsync());
        _stop.Name = "AiperfDashboardStop";
        _what = Ui.Btn("What it runs", () => { _showCommand = !_showCommand; Update(); });
        _status = Ui.T("", 13.5, Skin.Soft);
        _command = new SelectableTextBlock
        {
            FontFamily = Skin.Mono,
            FontSize = 12,
            Foreground = Skin.CodeInk,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
            Margin = new Thickness(0, 6, 0, 0),
        };
        var buttons = Ui.H(8, _open, _stop, _what);
        Child = Ui.V(6, buttons, _status, _command);
        Margin = new Thickness(0, 4, 0, 0);
        Update();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _dash.Changed += OnChanged;
        Update();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _dash.Changed -= OnChanged;
        base.OnDetachedFromVisualTree(e);
    }

    void OnChanged() => Dispatcher.UIThread.Post(Update);

    void OnOpen()
    {
        if (_dash.Switching) return;
        var runs = _runs();
        // Running over the same runs: just show it. A run finished since it started: start it again over all of them.
        if (_dash.IsRunningFor(_labId) && !_dash.IsStale(runs)) { _dash.OpenBrowser(_dash.Url); return; }
        _ = _dash.StartAsync(_labId, runs);
    }

    void Update()
    {
        bool mine = _dash.LabId == _labId;
        var state = mine ? _dash.State : DashboardState.Off;
        int n = _runs().Count;
        _stop.IsVisible = state is DashboardState.Starting or DashboardState.Running;
        _open.IsEnabled = state != DashboardState.Starting && !_dash.Switching && n > 0;
        _open.Content = _dash.Switching ? "Restarting AIPerf's dashboard…" : state switch
        {
            DashboardState.Starting => "Starting AIPerf's dashboard…",
            DashboardState.Running => "Open AIPerf's dashboard ▸",
            DashboardState.Failed => "Try AIPerf's dashboard again",
            _ => "Open in AIPerf's dashboard ▸",
        };
        _status.Foreground = state == DashboardState.Failed ? Skin.Warn : Skin.Soft;
        string Runs(int c) => c == 1 ? "1 run" : $"{c} runs";
        _status.Text = state switch
        {
            DashboardState.Starting => $"Starting aiperf plot{(ShellHost.Current.IsWsl ? " in WSL" : "")} over {Runs(_dash.RunCount)} of this lab. It opens in your browser when it answers, usually in 10–20 seconds.",
            DashboardState.Running when _dash.IsStale(_runs()) => $"Running at {_dash.Url} over {Runs(_dash.RunCount)}, from before your latest run: Open starts it again over all {Runs(n)}.",
            DashboardState.Running => $"Running at {_dash.Url} over {Runs(_dash.RunCount)}. Compare runs on the first page; pick one run for its timelines.",
            DashboardState.Failed => "Couldn't start AIPerf's dashboard: " + _dash.Detail,
            _ when n == 0 => "AIPerf's own dashboard opens here once this lab has a benchmark run.",
            _ when !mine && _dash.State is DashboardState.Running or DashboardState.Starting =>
                $"AIPerf's dashboard is open for another lab; opening it here switches it to this lab's {Runs(n)}.",
            _ => $"AIPerf's own charts over this lab's {Runs(n)}, in your browser: the runs compared, and each request of one run over time.",
        };
        _command.IsVisible = _showCommand;
        if (_showCommand)
        {
            var lines = mine ? _dash.RecentLines : Array.Empty<string>();
            _command.Text = (mine && _dash.Command.Length > 0 ? _dash.Command : PreviewCommand())
                + (lines.Count > 0 ? "\n# Its output:\n" + string.Join("\n", lines.TakeLast(12)) : "");
        }
    }

    string PreviewCommand()
    {
        var runs = _runs();
        if (runs.Count == 0) return "# No runs yet.";
        try { return AiperfDashboard.BuildCommand(runs, "# (Tokenpath's plot configuration, content/aiperf/plot_config.yaml)\n"); }
        catch (Exception e) { return "# " + e.Message; }
    }
}
