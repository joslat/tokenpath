using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;

namespace InferenceLabs;

/// <summary>
/// Live console. Text arrives in chunks from background threads; a timer turns it into lines on the
/// UI thread. Handles carriage returns (progress bars redraw one line), strips ANSI colour codes,
/// keeps stdout and stderr lines apart, and lets bubbles mark the line that triggered them.
/// </summary>
public sealed class ConsoleView : Border
{
    public sealed class LineItem
    {
        public required Border Border { get; init; }
        public required TextBlock Tb { get; init; }
        public string Text { get; set; } = "";
    }

    sealed class StreamState
    {
        public readonly StringBuilder Sb = new();
        public LineItem? Live;
        public bool Overwrite;
    }

    static readonly Regex Ansi = new(@"\x1B(?:\[[0-?]*[ -/]*[@-~]|\][^\x07\x1B]*(?:\x07|\x1B\\)|[@-Z\\-_])", RegexOptions.Compiled);
    static readonly Regex InfoLine = new(@"^\d\d:\d\d:\d\d\.\d+\s+(INFO|DEBUG)\b", RegexOptions.Compiled);
    const int MaxLines = 4000;

    readonly StackPanel _panel = new();
    readonly ScrollViewer _sv;
    readonly ConcurrentQueue<(string text, bool err)> _q = new();
    readonly StreamState _out = new(), _err = new();
    readonly List<LineItem> _items = new();

    /// <summary>A line changed: (line, committed). Committed = it ended with a newline.</summary>
    public event Action<LineItem, bool>? LineChanged;

    public ConsoleView()
    {
        Background = Skin.Code;
        BorderBrush = Skin.Line;
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(10);
        _sv = new ScrollViewer
        {
            Content = _panel,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(10, 8, 10, 8),
        };
        Child = _sv;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
        timer.Tick += (_, _) => Drain();
        timer.Start();
    }

    public int LineCount => _items.Count;

    public void Enqueue(string chunk, bool isErr) => _q.Enqueue((chunk, isErr));

    public void Clear()
    {
        while (_q.TryDequeue(out _)) { }
        _panel.Children.Clear();
        _items.Clear();
        foreach (var s in new[] { _out, _err }) { s.Sb.Clear(); s.Live = null; s.Overwrite = false; }
    }

    /// <summary>A line written by the app itself (the command, the exit code).</summary>
    public LineItem AppLine(string text, IBrush brush, bool bold = false)
    {
        var item = NewItem();
        item.Text = text;
        item.Tb.Text = text;
        item.Tb.Foreground = brush;
        if (bold) item.Tb.FontWeight = FontWeight.SemiBold;
        ScrollEnd();
        return item;
    }

    public void Drain()
    {
        if (_q.IsEmpty) return;
        bool stick = AtBottom();
        int budget = 400;
        while (budget-- > 0 && _q.TryDequeue(out var it))
            Process(it.text, it.err ? _err : _out);
        Trim();
        if (stick) ScrollEnd();
    }

    /// <summary>Flush everything still queued and close half-written lines (at the end of a run).</summary>
    public void Finish()
    {
        while (!_q.IsEmpty) Drain();
        foreach (var s in new[] { _out, _err })
            if (s.Sb.Length > 0 || s.Live != null) Commit(s);
    }

    void Process(string chunk, StreamState st)
    {
        chunk = Ansi.Replace(chunk, "");
        foreach (char ch in chunk)
        {
            if (ch == '\r') { st.Overwrite = true; continue; }
            if (ch == '\n') { Commit(st); continue; }
            if (st.Overwrite) { st.Sb.Clear(); st.Overwrite = false; }
            if (ch == '\t') st.Sb.Append("    ");
            else if (ch >= ' ' || ch > 127) st.Sb.Append(ch);
        }
        UpdateLive(st);
    }

    void UpdateLive(StreamState st)
    {
        if (st.Sb.Length == 0 && st.Live == null) return;
        var text = st.Sb.ToString();
        if (st.Live == null) st.Live = NewItem();
        if (st.Live.Text == text) return;
        SetText(st.Live, text);
        LineChanged?.Invoke(st.Live, false);
    }

    void Commit(StreamState st)
    {
        var item = st.Live ?? NewItem();
        SetText(item, st.Sb.ToString());
        st.Live = null;
        st.Sb.Clear();
        st.Overwrite = false;
        if (item.Text.Length > 0) LineChanged?.Invoke(item, true);
    }

    static void SetText(LineItem item, string text)
    {
        item.Text = text;
        item.Tb.Text = text.Length == 0 ? " " : text;
        item.Tb.Foreground = Classify(text);
    }

    static IBrush Classify(string t)
    {
        if (t.Contains(" ERROR ") || t.StartsWith("Traceback") || t.Contains("Error:") || t.StartsWith("error:")) return Skin.CriticalText;
        if (t.Contains(" WARNING ") || t.StartsWith("warning:") || t.StartsWith("WARNING")) return Skin.Warn;
        if (InfoLine.IsMatch(t)) return Skin.Dim;
        return Skin.CodeInk;
    }

    LineItem NewItem()
    {
        var tb = new TextBlock { FontFamily = Skin.Mono, FontSize = 12.5, Foreground = Skin.CodeInk, TextWrapping = TextWrapping.NoWrap };
        var border = new Border { Child = tb, BorderThickness = new Thickness(3, 0, 0, 0), BorderBrush = Brushes.Transparent, Padding = new Thickness(6, 0, 0, 0) };
        var item = new LineItem { Border = border, Tb = tb };
        _items.Add(item);
        _panel.Children.Add(border);
        return item;
    }

    public static void Mark(LineItem item, IBrush brush)
    {
        item.Border.BorderBrush = brush;
        item.Border.Background = Skin.CardHi;
    }

    public void Reveal(LineItem item)
    {
        if (!_items.Contains(item)) return;
        item.Border.BringIntoView();
    }

    public string AllText() => string.Join("\n", _items.Select(i => i.Text));

    void Trim()
    {
        if (_items.Count <= MaxLines) return;
        int drop = _items.Count - MaxLines + 500;
        for (int i = 0; i < drop; i++) _panel.Children.RemoveAt(0);
        _items.RemoveRange(0, drop);
    }

    bool AtBottom() => _sv.Offset.Y >= _sv.Extent.Height - _sv.Viewport.Height - 30;

    void ScrollEnd() => Dispatcher.UIThread.Post(() => _sv.ScrollToEnd(), DispatcherPriority.Background);
}
