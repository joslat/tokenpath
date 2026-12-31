using Avalonia;
using Avalonia.Input.Platform;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace InferenceLabs;

/// <summary>
/// A command shown as chips. Hover a chip and the strip underneath explains it; click to pin.
/// Edit lets you change the command for experiments (saved in the notebook); Reset brings back the lab's.
/// </summary>
public sealed class CommandView : StackPanel
{
    const string Hint = "Hover any part of the command to see what it does. Click a chip to pin its explanation.";

    readonly StepDef _s;
    readonly LabContext _ctx;
    readonly StackPanel _lines = new() { Spacing = 4 };
    readonly Border _box;
    readonly TextBlock _expTitle = new() { FontFamily = Skin.Mono, FontSize = 13.5, Foreground = Skin.FlagInk, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _expText = new() { FontSize = 14.5, Foreground = Skin.Ink, TextWrapping = TextWrapping.Wrap, LineHeight = 21 };
    readonly TextBox _editor;
    readonly Button _editBtn, _resetBtn;
    readonly TextBlock _editedNote = Ui.T("", 12.5, Skin.Amb);
    Border? _pinned;
    bool _editing;

    public CommandView(StepDef step, LabContext ctx)
    {
        _s = step;
        _ctx = ctx;
        Spacing = 0;

        _editor = new TextBox
        {
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            FontFamily = Skin.Mono,
            FontSize = 13.5,
            MinHeight = 80,
            IsVisible = false,
            Background = Skin.Code,
            Foreground = Skin.CodeInk,
        };

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var tools = Ui.H(6,
            Ui.Btn("Copy", Copy),
            _editBtn = Ui.Btn("Edit", ToggleEdit),
            _resetBtn = Ui.Btn("Reset", Reset));
        DockPanel.SetDock(tools, Dock.Right);
        header.Children.Add(tools);
        header.Children.Add(Ui.H(10,
            Ui.T("Command", 13, Skin.Soft, FontWeight.SemiBold, wrap: false),
            _editedNote));

        _box = new Border
        {
            Background = Skin.Code,
            BorderBrush = Skin.Line,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10, 10, 0, 0),
            Padding = new Thickness(12, 12, 6, 6),
            Child = new StackPanel { Children = { _lines, _editor } },
            Name = $"TourCommand_{step.Id}",
        };

        var explain = new Border
        {
            Background = Skin.CardHi,
            BorderBrush = Skin.Line,
            BorderThickness = new Thickness(1, 0, 1, 1),
            CornerRadius = new CornerRadius(0, 0, 10, 10),
            Padding = new Thickness(14, 10),
            MinHeight = 64,
            Child = new StackPanel { Spacing = 4, Children = { _expTitle, _expText } },
            Name = $"TourExplain_{step.Id}",
        };

        var adds = new Expander
        {
            Header = Ui.T("What the app runs around this command", 13, Skin.Soft),
            Margin = new Thickness(0, 6, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Content = Ui.V(6,
                Ui.T((ShellHost.Current.IsWsl ? "Every step runs in WSL as a small bash script" : "Every step runs as a small bash script") + ": these lines first, then your command. That's why aiperf and uv are found, your keys are loaded, and relative paths start at the repo root.", 13.5, Skin.Soft),
                Ui.Mono(ScriptBuilder.Preamble(Paths.ToShell(Paths.Root)).TrimEnd(), 12.5)),
        };

        Children.Add(header);
        Children.Add(_box);
        Children.Add(explain);
        Children.Add(adds);

        ShowHint();
        Rebuild();
        ctx.ParamsChanged += Rebuild;
    }

    void ShowHint()
    {
        _expTitle.Text = "";
        _expTitle.IsVisible = false;
        _expText.Text = Hint;
        _expText.Foreground = Skin.Soft;
    }

    readonly List<(Border b, Chip c)> _chipViews = new();

    /// <summary>Pins the first chip whose text is this (as a click would), so its explanation shows. Snapshot mode.</summary>
    public bool Pin(string raw)
    {
        foreach (var (b, c) in _chipViews)
            if (c.Raw == raw || Expand(c.Raw) == raw)
            {
                if (_pinned != null) Highlight(_pinned, false);
                _pinned = b;
                Highlight(b, true);
                Explain(c);
                return true;
            }
        return false;
    }

    public void Rebuild()
    {
        _lines.Children.Clear();
        _chipViews.Clear();
        _pinned = null;
        foreach (var line in CommandTokenizer.Tokenize(_ctx.CommandFor(_s)))
        {
            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var chip in line)
            {
                var view = ChipControl(chip);
                if (view is Border b) _chipViews.Add((b, chip));
                wrap.Children.Add(view);
            }
            _lines.Children.Add(wrap);
        }
        bool edited = _ctx.Notebook.Commands.ContainsKey(_s.Id);
        _editedNote.Text = edited ? "edited by you" : "";
        _resetBtn.IsVisible = edited;
    }

    string Expand(string s) => _ctx.Expand(s, _ctx.PlaceholderRunDir(_s.Id));

    Control ChipControl(Chip c)
    {
        var tb = new TextBlock { FontFamily = Skin.Mono, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, MaxWidth = 720 };
        var inl = new InlineCollection();
        IBrush main = c.Kind switch
        {
            TokKind.Command => Skin.CmdInk,
            TokKind.Flag => Skin.FlagInk,
            TokKind.Operator => Skin.OpInk,
            _ => c.Raw.Contains("{{") ? Skin.ParamInk : Skin.CodeInk,
        };
        inl.Add(new Run(Expand(c.Raw)) { Foreground = main, FontWeight = c.Kind == TokKind.Command ? FontWeight.Bold : FontWeight.Normal });
        if (c.ValueRaw != null)
        {
            inl.Add(new Run(" "));
            inl.Add(new Run(Expand(c.ValueRaw)) { Foreground = c.ValueRaw.Contains("{{") ? Skin.ParamInk : Skin.CodeInk });
        }
        tb.Inlines = inl;

        var b = new Border
        {
            Child = tb,
            Padding = new Thickness(7, 3),
            Margin = new Thickness(0, 0, 6, 6),
            CornerRadius = new CornerRadius(6),
            Background = c.Kind == TokKind.Operator ? Brushes.Transparent : Skin.Chip,
            BorderBrush = Skin.ChipBorder,
            BorderThickness = new Thickness(1),
            Cursor = new Cursor(StandardCursorType.Hand),
        };
        b.PointerEntered += (_, _) =>
        {
            Highlight(b, true);
            Explain(c);
        };
        b.PointerExited += (_, _) =>
        {
            if (_pinned != b) Highlight(b, false);
        };
        b.PointerPressed += (_, _) =>
        {
            if (_pinned != null && _pinned != b) Highlight(_pinned, false);
            _pinned = _pinned == b ? null : b;
            Highlight(b, true);
            Explain(c);
        };
        return b;
    }

    static void Highlight(Border b, bool on)
    {
        b.Background = on ? Skin.ChipHover : Skin.Chip;
        b.BorderBrush = on ? Skin.Nv : Skin.ChipBorder;
    }

    void Explain(Chip c)
    {
        var (title, text) = Explanation(_ctx, _s, c);
        _expTitle.IsVisible = true;
        _expTitle.Text = title.Length > 140 ? title[..137] + "…" : title;
        _expText.Text = text;
        _expText.Foreground = Skin.Ink;
    }

    /// <summary>What clicking a chip shows. Annotations and parameter help can quote values and model facts
    /// ({{model_big.weights_gb}}), so the text is filled in as the page's prose is.</summary>
    public static (string Title, string Text) Explanation(LabContext ctx, StepDef step, Chip chip)
    {
        var (title, text) = Explainer.Explain(chip, step, ctx.Glossary, s => ctx.Expand(s, ctx.PlaceholderRunDir(step.Id)), ctx.ParamDefs);
        return (title, ctx.Prose(text));
    }

    void Copy()
    {
        var text = Expand(_ctx.CommandFor(_s));
        _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(text);
    }

    void ToggleEdit()
    {
        _editing = !_editing;
        if (_editing)
        {
            _editor.Text = _ctx.CommandFor(_s);
            _editor.IsVisible = true;
            _lines.IsVisible = false;
            _editBtn.Content = "Done";
            _expTitle.IsVisible = false;
            _expText.Text = "Edit freely: {{model}}-style placeholders are filled in from the parameters, {{run_dir}} with this run's folder. Done saves it in your notebook; Reset brings back the lab's command.";
            _expText.Foreground = Skin.Soft;
        }
        else CloseEditor(save: true);
    }

    void CloseEditor(bool save)
    {
        _editing = false;
        if (save) _ctx.SetCommand(_s, _editor.Text);
        _editor.IsVisible = false;
        _lines.IsVisible = true;
        _editBtn.Content = "Edit";
        ShowHint();
        Rebuild();
    }

    /// <summary>Save an edit that's still open, as Done does. Run calls it, so a run uses what you see.</summary>
    public void CommitEdit()
    {
        if (_editing) CloseEditor(save: true);
    }

    void Reset()
    {
        // Leave the editor without saving what's in it: Reset means the lab's command.
        if (_editing) CloseEditor(save: false);
        _ctx.SetCommand(_s, null);
        Rebuild();
    }
}
