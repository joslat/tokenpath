using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace InferenceLabs;

/// <summary>Colours and fonts. NVIDIA green and black for the chrome; chart and status colours from a validated palette.</summary>
public static class Skin
{
    static IBrush B(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));

    // Chrome
    public static readonly IBrush Bg = B("#0b0e0a");
    public static readonly IBrush Panel = B("#0f140c");
    public static readonly IBrush Card = B("#121a0c");
    public static readonly IBrush CardHi = B("#17220f");
    public static readonly IBrush Line = B("#2a3622");
    public static readonly IBrush Ink = B("#edf3e6");
    public static readonly IBrush Soft = B("#a5b29d");
    public static readonly IBrush Dim = B("#6f7b69");
    public static readonly IBrush Nv = B("#76b900");
    public static readonly IBrush G = B("#8fd400");
    public static readonly IBrush OnNv = B("#0b0e0a");
    public static readonly IBrush Amb = B("#f0c050");

    // Code
    public static readonly IBrush Code = B("#070906");
    public static readonly IBrush CodeInk = B("#d7f0a8");
    public static readonly IBrush Chip = B("#151d0e");
    public static readonly IBrush ChipHover = B("#2c3d1a");
    public static readonly IBrush ChipBorder = B("#243019");
    public static readonly IBrush FlagInk = B("#9fe870");
    public static readonly IBrush ParamInk = B("#ffd27a");
    public static readonly IBrush OpInk = B("#8fb4ff");
    public static readonly IBrush CmdInk = B("#ffffff");

    // Status (always shown with an icon and a label, never colour alone)
    public static readonly IBrush Good = B("#0aac23");
    public static readonly IBrush GoodText = B("#53c556");
    public static readonly IBrush Warn = B("#fbb315");
    public static readonly IBrush Serious = B("#f18a59");
    public static readonly IBrush Critical = B("#dc3c3d");
    public static readonly IBrush CriticalText = B("#ff7b7b");
    public static readonly IBrush Info = B("#8fb4ff");
    public static readonly IBrush Insight = B("#c9a6ff");

    // Charts (dark-mode categorical slots 1-3, validated all-pairs; chart ink)
    public static readonly IBrush S1 = B("#338ced");
    public static readonly IBrush S2 = B("#e76624");
    public static readonly IBrush S3 = B("#00a888");
    public static readonly IBrush S1Hover = B("#5aa3f2");
    public static readonly IBrush GridLine = B("#2b3326");
    public static readonly IBrush Axis = B("#474747");
    public static readonly IBrush Ink2 = B("#9c9c9c");

    public static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Courier New");
    public static readonly FontFamily Sans = new("fonts:Inter#Inter, Segoe UI");

    public static (IBrush brush, string icon) Kind(string kind) => kind switch
    {
        "success" => (Good, "✓"),
        "warn" => (Warn, "⚠"),
        "error" => (Critical, "✕"),
        "insight" => (Insight, "✦"),
        "metric" => (S1, "◆"),
        "watch" => (Nv, "◎"),
        "after" => (Nv, "➜"),
        _ => (Info, "ⓘ"),
    };
}

/// <summary>Small helpers for building the UI in code.</summary>
public static class Ui
{
    /// <summary>A control's name for the docs' screenshots: snapshot mode's --layout writes where every named control
    /// sits (this name, else its Name), and tools/docshots draws its numbered marks there. No other effect, and unlike
    /// Name it can be set after the control is styled.</summary>
    public static readonly Avalonia.AttachedProperty<string?> TourProperty =
        Avalonia.AvaloniaProperty.RegisterAttached<Control, string?>("Tour", typeof(Ui));

    public static T Tour<T>(T c, string name) where T : Control { c.SetValue(TourProperty, name); return c; }

    public static TextBlock T(string text, double size = 15, IBrush? fg = null, FontWeight weight = FontWeight.Normal, bool wrap = true) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = fg ?? Skin.Ink,
        FontWeight = weight,
        TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
    };

    public static TextBlock Mono(string text, double size = 13, IBrush? fg = null) => new()
    {
        Text = text,
        FontSize = size,
        FontFamily = Skin.Mono,
        Foreground = fg ?? Skin.CodeInk,
        TextWrapping = TextWrapping.Wrap,
    };

    public static Border Card(Control child, double pad = 18, IBrush? bg = null) => new()
    {
        Background = bg ?? Skin.Card,
        BorderBrush = Skin.Line,
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(14),
        Padding = new Thickness(pad),
        Child = child,
    };

    public static Border Pill(string text, IBrush fg, IBrush? border = null, IBrush? bg = null, double size = 12.5) => new()
    {
        BorderBrush = border ?? fg,
        BorderThickness = new Thickness(1),
        Background = bg ?? Brushes.Transparent,
        CornerRadius = new CornerRadius(99),
        Padding = new Thickness(9, 2),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = size, Foreground = fg },
    };

    public static Button Btn(string text, Action onClick, string cls = "ghost")
    {
        var b = new Button { Content = text, Padding = new Thickness(14, 7), FontSize = 14, MinHeight = 36, VerticalAlignment = VerticalAlignment.Center };
        b.Classes.Add(cls);
        b.Click += (_, _) => onClick();
        return b;
    }

    public static StackPanel V(double spacing, params Control[] kids)
    {
        var s = new StackPanel { Spacing = spacing };
        foreach (var k in kids) s.Children.Add(k);
        return s;
    }

    /// <summary>A mark and a text beside it that wraps at the available width (a horizontal StackPanel never wraps).</summary>
    public static DockPanel Bullet(Control mark, Control text, double gap = 10)
    {
        mark.Margin = new Thickness(0, 0, gap, 0);
        DockPanel.SetDock(mark, Dock.Left);
        return new DockPanel { LastChildFill = true, Children = { mark, text } };
    }

    public static StackPanel H(double spacing, params Control[] kids)
    {
        var s = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing };
        foreach (var k in kids) s.Children.Add(k);
        return s;
    }

    public static string Fmt(double? v, string unit = "", int digits = -1)
    {
        if (v is not double d || double.IsNaN(d)) return "–";
        int dg = digits >= 0 ? digits : Math.Abs(d) >= 1000 ? 0 : Math.Abs(d) >= 100 ? 1 : Math.Abs(d) >= 10 ? 1 : 2;
        var s = d.ToString("N" + dg, System.Globalization.CultureInfo.InvariantCulture);
        return unit.Length > 0 ? $"{s} {unit}" : s;
    }
}
