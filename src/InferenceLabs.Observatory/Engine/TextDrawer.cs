using System.Collections.Concurrent;
using System.Text;
using SkiaSharp;

namespace InferenceLabs.Observatory.Engine;

/// <summary>
/// Text for the painters: measure, draw a line, shorten it to a width with an ellipsis, and word-wrap.
/// Characters the font lacks (symbols, emoji, other scripts in a model's output) are drawn with a system
/// font that has them, matched per character and remembered.
/// </summary>
internal sealed class TextDrawer : IDisposable
{
    const string Ellipsis = "…";

    static readonly ConcurrentDictionary<(IntPtr Typeface, int CodePoint), SKTypeface?> Fallbacks = new();

    readonly SKPaint _paint = new() { IsAntialias = true };

    /// <summary>Advance width of <paramref name="text"/> in DIPs.</summary>
    public float Measure(string text, SKFont font) => Width(text, font);

    /// <summary>Draws <paramref name="text"/> on the baseline <paramref name="y"/>, aligned to <paramref name="x"/>; returns its width.</summary>
    public float Draw(SKCanvas canvas, string text, float x, float y, SKFont font, SKColor color, SKTextAlign align = SKTextAlign.Left)
    {
        if (string.IsNullOrEmpty(text)) return 0f;
        _paint.Color = color;
        if (font.ContainsGlyphs(text))
        {
            canvas.DrawText(text, x, y, align, font, _paint);
            return font.MeasureText(text);
        }
        float width = Width(text, font);
        float left = align switch { SKTextAlign.Center => x - width / 2f, SKTextAlign.Right => x - width, _ => x };
        Runs(text, font, canvas, _paint, left, y);
        return width;
    }

    /// <summary>Like <see cref="Draw"/>, but text wider than <paramref name="maxWidth"/> is cut at the end and marked with "…".</summary>
    public void DrawFit(SKCanvas canvas, string text, float x, float y, float maxWidth, SKFont font, SKColor color, SKTextAlign align = SKTextAlign.Left)
    {
        if (string.IsNullOrEmpty(text) || maxWidth <= 0f) return;
        if (Width(text, font) <= maxWidth)
        {
            Draw(canvas, text, x, y, font, color, align);
            return;
        }
        float room = maxWidth - Width(Ellipsis, font);
        if (room <= 0f) return;
        int keep = FitCount(text, font, room, atLeastOne: false);
        var head = text.AsSpan(0, keep).TrimEnd();
        if (head.IsEmpty) return;
        Draw(canvas, string.Concat(head, Ellipsis), x, y, font, color, align);
    }

    /// <summary>
    /// Splits <paramref name="text"/> into lines no wider than <paramref name="maxWidth"/>: at newlines, then at
    /// spaces, and inside a word only when the word alone is too wide. Spacing within a line is kept.
    /// </summary>
    public static List<string> Wrap(string text, SKFont font, float maxWidth)
    {
        var lines = new List<string>();
        if (string.IsNullOrEmpty(text)) return lines;
        int start = 0;
        while (start < text.Length)
        {
            int nl = text.IndexOf('\n', start);
            int end = nl < 0 ? text.Length : nl;
            WrapParagraph(text.AsSpan(start, end - start), font, maxWidth, lines);
            if (nl < 0) break;
            start = nl + 1;                         // a final newline adds no empty line
        }
        return lines;
    }

    public void Dispose() => _paint.Dispose();

    // ---- layout --------------------------------------------------------------------------------

    static void WrapParagraph(ReadOnlySpan<char> line, SKFont font, float maxWidth, List<string> lines)
    {
        line = line.TrimEnd();                      // also drops the '\r' of CRLF text
        if (line.IsEmpty) { lines.Add(""); return; }
        while (!line.IsEmpty)
        {
            int fit = maxWidth > 0f ? FitCount(line, font, maxWidth, atLeastOne: true) : line.Length;
            if (fit >= line.Length) { lines.Add(line.ToString()); return; }
            // Break at the space just after the part that fits, else at the last space inside it.
            int brk = line[fit] == ' ' ? fit : line[..fit].LastIndexOf(' ');
            var head = brk > 0 ? line[..brk].TrimEnd(' ') : default;
            if (head.IsEmpty)
            {
                lines.Add(line[..fit].ToString());  // one word wider than the line: cut inside it
                line = line[fit..];
            }
            else
            {
                lines.Add(head.ToString());
                line = line[(brk + 1)..].TrimStart(' ');
            }
        }
    }

    // How many leading chars of the text fit in maxWidth, never splitting a surrogate pair.
    static int FitCount(ReadOnlySpan<char> text, SKFont font, float maxWidth, bool atLeastOne)
    {
        int n;
        if (font.ContainsGlyphs(text)) n = font.BreakText(text, maxWidth, out _);
        else
        {
            int lo = 0, hi = text.Length;           // binary search: widths grow with length
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (Width(text[..mid], font) <= maxWidth) lo = mid; else hi = mid - 1;
            }
            n = lo;
        }
        n = Math.Clamp(n, 0, text.Length);
        if (n > 0 && n < text.Length && char.IsHighSurrogate(text[n - 1])) n--;
        if (n == 0 && atLeastOne && text.Length > 0) n = char.IsHighSurrogate(text[0]) && text.Length > 1 ? 2 : 1;
        return n;
    }

    static float Width(ReadOnlySpan<char> text, SKFont font)
    {
        if (text.IsEmpty) return 0f;
        return font.ContainsGlyphs(text) ? font.MeasureText(text) : Runs(text, font, null, null, 0f, 0f);
    }

    // Walks the text in runs of characters that share a typeface (the font's own, or a fallback), measuring
    // each run and drawing it when a canvas is given. Returns the total advance.
    static float Runs(ReadOnlySpan<char> text, SKFont font, SKCanvas? canvas, SKPaint? paint, float x, float y)
    {
        var primary = font.Typeface ?? SKTypeface.Default;
        float pen = x;
        int runStart = 0;
        SKTypeface current = primary;
        for (int i = 0; i < text.Length;)
        {
            Rune.DecodeFromUtf16(text[i..], out var rune, out int used);
            var face = TypefaceFor(primary, rune.Value);
            if (!ReferenceEquals(face, current))
            {
                pen += Run(text[runStart..i], font, current, primary, canvas, paint, pen, y);
                runStart = i;
                current = face;
            }
            i += used;
        }
        pen += Run(text[runStart..], font, current, primary, canvas, paint, pen, y);
        return pen - x;
    }

    static float Run(ReadOnlySpan<char> run, SKFont font, SKTypeface face, SKTypeface primary, SKCanvas? canvas, SKPaint? paint, float x, float y)
    {
        if (run.IsEmpty) return 0f;
        if (ReferenceEquals(face, primary)) return Emit(run, font, canvas, paint, x, y);
        using var other = new SKFont(face, font.Size, font.ScaleX, font.SkewX)
        {
            Edging = font.Edging,
            Hinting = font.Hinting,
            Subpixel = font.Subpixel,
        };
        return Emit(run, other, canvas, paint, x, y);
    }

    static float Emit(ReadOnlySpan<char> run, SKFont font, SKCanvas? canvas, SKPaint? paint, float x, float y)
    {
        if (canvas is not null && paint is not null) canvas.DrawText(run.ToString(), x, y, SKTextAlign.Left, font, paint);
        return font.MeasureText(run);
    }

    static SKTypeface TypefaceFor(SKTypeface primary, int codePoint)
    {
        if (codePoint < 0x20 || primary.ContainsGlyph(codePoint)) return primary;
        var found = Fallbacks.GetOrAdd((primary.Handle, codePoint), static (key, face) =>
            SKFontManager.Default.MatchCharacter(face.FamilyName, face.FontStyle, [], key.CodePoint), primary);
        return found ?? primary;
    }
}
