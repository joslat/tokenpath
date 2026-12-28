using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;

namespace InferenceLabs;

/// <summary>
/// Tiny markup for lab text: [[term]] or [[term|shown text]] becomes a hoverable glossary term,
/// **bold** is bold, `code` is monospace. Blank lines separate paragraphs.
/// </summary>
public static class RichText
{
    static readonly Regex Rx = new(@"\[\[([^\]|]+)(?:\|([^\]]+))?\]\]|\*\*(.+?)\*\*|`([^`]+)`", RegexOptions.Compiled);

    public static Control Build(string markup, Glossary g, double size = 15, IBrush? fg = null)
    {
        var panel = new StackPanel { Spacing = 8 };
        foreach (var para in markup.Replace("\r\n", "\n").Split("\n\n"))
            if (!string.IsNullOrWhiteSpace(para))
                panel.Children.Add(Paragraph(para.Trim(), g, size, fg));
        return panel;
    }

    sealed record TermSpan(int Start, int Length, TermDef Term, Run Run);

    public static TextBlock Paragraph(string text, Glossary g, double size = 15, IBrush? fg = null)
    {
        var tb = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            FontSize = size,
            Foreground = fg ?? Skin.Ink,
            LineHeight = Math.Round(size * 1.5),
        };
        // Terms are ordinary runs, so they sit on the baseline like the words around them.
        // Hover is found by hit-testing the character under the pointer.
        var inl = new InlineCollection();
        var spans = new List<TermSpan>();
        int pos = 0, chars = 0;
        void Add(Run r) { inl.Add(r); chars += r.Text?.Length ?? 0; }
        foreach (Match m in Rx.Matches(text))
        {
            if (m.Index > pos) Add(new Run(text[pos..m.Index]));
            if (m.Groups[1].Success)
            {
                var key = m.Groups[1].Value.Trim();
                var shown = m.Groups[2].Success ? m.Groups[2].Value : key;
                if (g.Term(key) is TermDef term)
                {
                    var run = new Run(shown) { Foreground = Skin.G, TextDecorations = Dotted() };
                    spans.Add(new TermSpan(chars, shown.Length, term, run));
                    Add(run);
                }
                else Add(new Run(shown));
            }
            else if (m.Groups[3].Success) Add(new Run(m.Groups[3].Value) { FontWeight = FontWeight.SemiBold });
            else Add(new Run(m.Groups[4].Value) { FontFamily = Skin.Mono, Foreground = Skin.CodeInk, FontSize = size - 1.5 });
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) Add(new Run(text[pos..]));
        tb.Inlines = inl;
        if (spans.Count > 0) WireHover(tb, spans);
        return tb;
    }

    static TextDecorationCollection Dotted() => new()
    {
        new TextDecoration
        {
            Location = TextDecorationLocation.Underline,
            Stroke = Skin.G,
            StrokeThickness = 1,
            StrokeDashArray = new AvaloniaList<double> { 1.5, 2 },
            StrokeOffset = 2,
            StrokeOffsetUnit = TextDecorationUnit.Pixel,
        },
    };

    static void WireHover(TextBlock tb, List<TermSpan> spans)
    {
        TermSpan? current = null;
        ToolTip.SetShowDelay(tb, 0);
        ToolTip.SetPlacement(tb, PlacementMode.Pointer);
        void Set(TermSpan? s)
        {
            if (s == current) return;
            if (current != null) current.Run.Foreground = Skin.G;
            current = s;
            if (s == null)
            {
                ToolTip.SetIsOpen(tb, false);
                ToolTip.SetTip(tb, null);
                tb.Cursor = Cursor.Default;
                return;
            }
            s.Run.Foreground = Skin.Ink;
            tb.Cursor = new Cursor(StandardCursorType.Help);
            ToolTip.SetIsOpen(tb, false);
            ToolTip.SetTip(tb, TermCard(s.Term));
            ToolTip.SetIsOpen(tb, true);
        }
        tb.PointerMoved += (_, e) =>
        {
            var hit = tb.TextLayout.HitTestPoint(e.GetPosition(tb) - new Point(tb.Padding.Left, tb.Padding.Top));
            int i = hit.TextPosition;
            Set(hit.IsInside ? spans.FirstOrDefault(s => i >= s.Start && i < s.Start + s.Length) : null);
        };
        tb.PointerExited += (_, _) => Set(null);
    }

    public static Control TermCard(TermDef t) => new StackPanel
    {
        Spacing = 6,
        MaxWidth = 400,
        Children =
        {
            Ui.T(t.Title, 14.5, Skin.G, FontWeight.SemiBold),
            Ui.T(t.Text, 14, Skin.Ink),
        },
    };
}
