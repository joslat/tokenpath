using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using InferenceLabs.Observatory.Rendering;
using SkiaSharp;

namespace InferenceLabs.Observatory.Controls;

/// <summary>
/// The road from nothing to a live server, as a row of steps (WSL, Ubuntu's start-up, the GPU, uv, vLLM, the model,
/// the server, Live), each coloured by where it stands, with a card under it for the step that needs attention:
/// what was found, a button that does it here, a command for the user to run when it changes their system, and the
/// running step's last output lines. Click any step to see its card. Once everything is live, the card folds away.
/// </summary>
public sealed class SetupStrip : Border
{
    readonly ILocalServer _server;
    readonly Func<SetupStep> _live;
    readonly WrapPanel _chips = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _name = new() { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Border _card = new() { CornerRadius = new CornerRadius(6), Padding = new Thickness(12, 10), Margin = new Thickness(0, 8, 0, 0) };
    readonly TextBlock _cardTitle = new() { FontSize = 12.5, FontWeight = FontWeight.SemiBold };
    readonly TextBlock _cardDetail = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
    readonly StackPanel _buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
    readonly StackPanel _fix = new() { Spacing = 4, Margin = new Thickness(0, 8, 0, 0) };
    readonly TextBlock _fixWhere = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
    readonly SelectableTextBlock _fixText = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    readonly Button _copy = new() { Content = "Copy", VerticalAlignment = VerticalAlignment.Center };
    readonly Border _console = new() { CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 6), Margin = new Thickness(0, 8, 0, 0) };
    readonly SelectableTextBlock _consoleText = new() { FontSize = 11, TextWrapping = TextWrapping.NoWrap };
    string? _pinned;        // a step the user clicked; cleared when it changes state
    SetupState _pinnedState;
    string _shown = "";     // what the chips show now, to rebuild only on change
    int _tick;

    /// <summary>The user pressed a step's button: Observe connects on "live", the server does the rest.</summary>
    public event Action<string>? Acted;

    /// <param name="server">The host's local server: its steps, actions and output.</param>
    /// <param name="live">The last step, which only the page knows: is it watching the server live?</param>
    public SetupStrip(ILocalServer server, Func<SetupStep> live)
    {
        _server = server;
        _live = live;
        Background = Brush(Palette.Card);
        BorderBrush = Brush(Palette.Line);
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(6);
        Padding = new Thickness(10, 8);
        Margin = new Thickness(0, 8, 0, 0);

        var mono = new FontFamily("Cascadia Mono, Consolas, DejaVu Sans Mono, monospace");
        _fixText.FontFamily = mono;
        _consoleText.FontFamily = mono;
        _name.Foreground = Brush(Palette.Soft);
        _cardTitle.Foreground = Brush(Palette.Ink);
        _cardDetail.Foreground = Brush(Palette.Soft);
        _fixWhere.Foreground = Brush(Palette.Soft);
        _fixText.Foreground = Brush(Palette.CodeInk);
        _consoleText.Foreground = Brush(Palette.Soft);
        _card.Background = Brush(Palette.Bg);
        _card.BorderThickness = new Thickness(1);
        _console.Background = Brush(Palette.Code);
        _console.Child = _consoleText;
        _copy.Classes.Add("ghost");
        ToolTip.SetTip(_copy, "Copy the command, to paste it into the terminal");
        _copy.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } cb && _fixText.Text is { Length: > 0 } t)
            {
                try { await cb.SetTextAsync(t); _copy.Content = "Copied"; }
                catch (Exception) { _copy.Content = "Couldn't copy"; }
            }
        };

        var fixRow = new DockPanel();
        DockPanel.SetDock(_copy, Dock.Right);
        fixRow.Children.Add(_copy);
        fixRow.Children.Add(new Border
        {
            Background = Brush(Palette.Code),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(8, 5),
            Margin = new Thickness(0, 0, 8, 0),
            Child = _fixText,
        });
        _fix.Children.Add(_fixWhere);
        _fix.Children.Add(fixRow);

        var cardBody = new StackPanel();
        var titleRow = new DockPanel();
        DockPanel.SetDock(_name, Dock.Right);
        _name.Margin = new Thickness(12, 0, 0, 0);
        titleRow.Children.Add(_name);
        titleRow.Children.Add(_cardTitle);
        cardBody.Children.Add(titleRow);
        cardBody.Children.Add(_cardDetail);
        cardBody.Children.Add(_fix);
        cardBody.Children.Add(_buttons);
        cardBody.Children.Add(_console);
        _card.Child = cardBody;

        var top = new DockPanel();
        var road = new TextBlock
        {
            Text = "Road to Live",
            FontSize = 12.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush(Palette.Ink),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0),
        };
        DockPanel.SetDock(road, Dock.Left);
        top.Children.Add(road);
        top.Children.Add(_chips);

        var all = new StackPanel();
        all.Children.Add(top);
        all.Children.Add(_card);
        Child = all;
    }

    /// <summary>Every step, the page's Live step last.</summary>
    public IReadOnlyList<SetupStep> Steps => _server.Steps.Append(_live()).ToList();

    /// <summary>The step whose card shows: the one the user clicked, else the first that needs attention.</summary>
    public static SetupStep Focus(IReadOnlyList<SetupStep> steps, string? pinned)
    {
        if (pinned is not null && steps.FirstOrDefault(s => s.Id == pinned) is { } p) return p;
        foreach (var want in new[] { SetupState.Problem, SetupState.Running, SetupState.ToDo, SetupState.Checking })
            if (steps.FirstOrDefault(s => s.State == want) is { } s) return s;
        // Live with a warning left (a slow start-up, say): the chip shows it, the card stays folded.
        if (steps[^1].State != SetupState.Done && steps.FirstOrDefault(s => s.State == SetupState.Warning) is { } w) return w;
        return steps[^1];
    }

    /// <summary>Show this step's card, as a click on it does (null: back to the step that needs attention).</summary>
    public void Select(string? id)
    {
        _pinned = id;
        _pinnedState = id is null ? default : Steps.FirstOrDefault(s => s.Id == id)?.State ?? default;
        _shown = "";
        Refresh();
    }

    /// <summary>Call a few times a second: cheap when nothing changed.</summary>
    public void Refresh()
    {
        var steps = Steps;
        _tick++;
        if (_pinned is not null && steps.FirstOrDefault(s => s.Id == _pinned) is { } ps && ps.State != _pinnedState) _pinned = null;
        var focus = Focus(steps, _pinned);
        bool allLive = steps.All(s => s.State is SetupState.Done or SetupState.Warning) && steps[^1].State == SetupState.Done;

        string sig = string.Join("|", steps.Select(s => $"{s.Id}:{s.State}")) + "#" + focus.Id + (steps.Any(s => s.State == SetupState.Running) ? "#" + (_tick / 3 % 4) : "");
        if (sig != _shown)
        {
            _shown = sig;
            BuildChips(steps, focus);
        }
        _name.Text = _server.Name;

        // The card: folded away once live, unless the user clicked a step to read it.
        _card.IsVisible = !allLive || _pinned is not null;
        if (!_card.IsVisible) return;
        var (color, word) = Look(focus.State);
        _card.BorderBrush = Brush(color.WithAlpha(150));
        _cardTitle.Text = $"{focus.Title} · {word}";
        _cardDetail.Text = focus.Detail;

        _fix.IsVisible = focus.Fix is { Length: > 0 };
        if (_fix.IsVisible)
        {
            _fixWhere.Text = $"This changes your system, so it's yours to run, in {focus.FixWhere ?? "a terminal"}:";
            if (_fixText.Text != focus.Fix) { _fixText.Text = focus.Fix; _copy.Content = "Copy"; }
        }

        BuildButtons(focus);

        var lines = focus.Id is "uv" or "vllm" or "model" or "server" && focus.State is SetupState.Running or SetupState.Problem
            ? _server.RecentLines : Array.Empty<string>();
        _console.IsVisible = lines.Count > 0;
        if (_console.IsVisible) _consoleText.Text = string.Join("\n", lines.Select(l => l.Length > 160 ? l[..157] + "…" : l));
    }

    string _buttonsFor = "";

    void BuildButtons(SetupStep focus)
    {
        var st = _server.State;
        bool serving = st is LocalServerState.Starting or LocalServerState.Ready;
        bool hasOutput = focus.Id is "uv" or "vllm" or "model" or "server";
        string key = $"{focus.Id}:{focus.State}:{focus.Action}:{serving}:{hasOutput}";
        if (key == _buttonsFor) return;
        _buttonsFor = key;
        _buttons.Children.Clear();
        if (focus.Action is { } a && focus.State != SetupState.Running)
        {
            var b = new Button { Content = a };
            b.Classes.Add(focus.State is SetupState.Problem or SetupState.Warning && a == "Check again" ? "ghost" : "nv");
            string id = focus.Id;
            b.Click += (_, _) => { _pinned = null; Acted?.Invoke(id); };
            _buttons.Children.Add(b);
        }
        if (serving && focus.Id is "server" or "live" or "gpu")
        {
            var stop = new Button { Content = "Stop server" };
            stop.Classes.Add("stop");
            ToolTip.SetTip(stop, "Stops the vLLM server and frees the GPU");
            stop.Click += (_, _) => Acted?.Invoke("stop");
            _buttons.Children.Add(stop);
        }
        if (hasOutput)
        {
            var o = new Button { Content = "Full output ↗" };
            o.Classes.Add("ghost");
            ToolTip.SetTip(o, "Opens the lab step this runs, with its whole output");
            o.Click += (_, _) => _server.ShowOutput();
            _buttons.Children.Add(o);
        }
        if (focus.Action != "Check again" && focus.State != SetupState.Running)
        {
            var c = new Button { Content = "Check again" };
            c.Classes.Add("ghost");
            ToolTip.SetTip(c, "Looks again at WSL, the GPU, vLLM and the model");
            c.Click += (_, _) => Acted?.Invoke("check");
            _buttons.Children.Add(c);
        }
        _buttons.IsVisible = _buttons.Children.Count > 0;
    }

    void BuildChips(IReadOnlyList<SetupStep> steps, SetupStep focus)
    {
        _chips.Children.Clear();
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            if (i > 0)
            {
                bool lit = steps[i - 1].State is SetupState.Done or SetupState.Warning;
                _chips.Children.Add(new Border
                {
                    Width = 12,
                    Height = 2,
                    Margin = new Thickness(2, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = Brush(lit ? Palette.Good.WithAlpha(200) : Palette.Line),
                });
            }
            _chips.Children.Add(Chip(s, ReferenceEquals(s, focus) || s.Id == focus.Id));
        }
    }

    Control Chip(SetupStep s, bool focused)
    {
        var (color, word) = Look(s.State);
        string icon = s.State switch
        {
            SetupState.Done => "✓",
            SetupState.Warning => "!",
            SetupState.Problem => "✕",
            SetupState.Running => new[] { "◐", "◓", "◑", "◒" }[_tick / 3 % 4],
            SetupState.ToDo => "○",
            SetupState.Checking => "…",
            _ => "·",
        };
        bool faded = s.State is SetupState.Waiting;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        row.Children.Add(new TextBlock { Text = icon, FontSize = 12, FontWeight = FontWeight.Bold, Foreground = Brush(color), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock
        {
            Text = s.Title,
            FontSize = 12,
            FontWeight = focused ? FontWeight.SemiBold : FontWeight.Normal,
            Foreground = Brush(faded ? Palette.Soft.WithAlpha(150) : Palette.Ink),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var chip = new Border
        {
            Child = row,
            Padding = new Thickness(8, 3),
            CornerRadius = new CornerRadius(11),
            BorderThickness = new Thickness(focused ? 1.5 : 1),
            BorderBrush = Brush(focused ? color : color.WithAlpha((byte)(faded ? 60 : 120))),
            Background = Brush(focused ? color.WithAlpha(40) : Palette.Bg),
            Cursor = new Cursor(StandardCursorType.Hand),
            Focusable = true,
            Margin = new Thickness(0, 2),
        };
        string tip = $"{s.Title}: {word}. {s.Detail}";
        ToolTip.SetTip(chip, tip);
        AutomationProperties.SetName(chip, tip);
        void Pick() => Select(s.Id);
        chip.PointerPressed += (_, e) => { Pick(); e.Handled = true; };
        chip.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { Pick(); e.Handled = true; } };
        return chip;
    }

    static (SKColor color, string word) Look(SetupState s) => s switch
    {
        SetupState.Done => (Palette.GoodText, "done"),
        SetupState.Warning => (Palette.Warn, "works, with a warning"),
        SetupState.Problem => (Palette.CriticalText, "needs fixing"),
        SetupState.Running => (Palette.Info, "running"),
        SetupState.ToDo => (Palette.Nv, "your next step"),
        SetupState.Checking => (Palette.Soft, "checking"),
        _ => (Palette.Soft, "waiting"),
    };

    static IBrush Brush(SKColor c) => new SolidColorBrush(Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue));
}
