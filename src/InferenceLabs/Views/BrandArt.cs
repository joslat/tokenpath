using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace InferenceLabs;

/// <summary>
/// Developer mode (with --render-icon): the README's header image and the repository's social preview, drawn from
/// <see cref="AppIcon"/> and the app's own Inter font, so they always match the app.
/// </summary>
static class BrandArt
{
    public const string Name = "Tokenpath";
    public const string Subtitle = "LLM Inference Performance Lab";
    public const string Tagline = "Follow a token from prompt to GPU and back: learn, measure and size LLM inference on your own GPU, with NVIDIA's serving stack.";

    static readonly FontFamily Sans = new("fonts:Inter#Inter, Segoe UI");

    public static void Render(string dir)
    {
        Save(Lockup(), 780, 240, Path.Combine(dir, "tokenpath-logo.png"));
        Save(Social(), 1280, 640, Path.Combine(dir, "tokenpath-social.png"));
    }

    static TextBlock Wordmark(double size)
    {
        var t = new TextBlock { FontFamily = Sans, FontSize = size, FontWeight = FontWeight.Bold, LetterSpacing = -size * 0.02 };
        t.Inlines = new InlineCollection
        {
            new Run("Token") { Foreground = new SolidColorBrush(Color.Parse("#edf3e6")) },
            new Run("path") { Foreground = new SolidColorBrush(Color.Parse("#9be01c")) },
        };
        return t;
    }

    static TextBlock Line(string text, double size, string color, FontWeight weight = FontWeight.Normal, double maxWidth = double.PositiveInfinity) => new()
    {
        Text = text,
        FontFamily = Sans,
        FontSize = size,
        FontWeight = weight,
        Foreground = new SolidColorBrush(Color.Parse(color)),
        TextWrapping = TextWrapping.Wrap,
        MaxWidth = maxWidth,
    };

    static Border Card(Control child, double padding) => new()
    {
        Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Color.Parse("#111a0b"), 0), new GradientStop(Color.Parse("#080b06"), 1) },
        },
        BorderBrush = new SolidColorBrush(Color.Parse("#2a3622")),
        BorderThickness = new Thickness(2),
        CornerRadius = new CornerRadius(28),
        Padding = new Thickness(padding),
        Child = child,
    };

    /// <summary>The README's header: the mark, the name and what it is, on its own dark card (reads on light and dark pages).</summary>
    static Control Lockup()
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        text.Children.Add(Wordmark(84));
        text.Children.Add(Line(Subtitle, 30, "#a5b29d", FontWeight.SemiBold));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 34, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new AppIcon { Width = 172, Height = 172 });
        row.Children.Add(text);
        return Card(row, 26);
    }

    /// <summary>The social preview (GitHub's 1280 × 640): the mark, the name, the subtitle and the tagline.</summary>
    static Control Social()
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 10 };
        text.Children.Add(Wordmark(116));
        text.Children.Add(Line(Subtitle, 40, "#c9d4c1", FontWeight.SemiBold));
        text.Children.Add(Line(Tagline, 27, "#a5b29d", maxWidth: 760));
        var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 14, 0, 0) };
        foreach (var (word, color) in new[] { ("prefill", "#f07a2a"), ("decode", "#3d98f5"), ("KV cache", "#9be01c"), ("batching", "#9be01c"), ("NIM", "#9be01c"), ("Dynamo", "#9be01c") })
            chips.Children.Add(new Border
            {
                BorderBrush = new SolidColorBrush(Color.Parse(color)),
                BorderThickness = new Thickness(2),
                CornerRadius = new CornerRadius(18),
                Padding = new Thickness(16, 6),
                Child = Line(word, 22, "#edf3e6", FontWeight.SemiBold),
            });
        text.Children.Add(chips);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 56, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        row.Children.Add(new AppIcon { Width = 300, Height = 300, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(text);
        var card = Card(row, 40);
        card.CornerRadius = new CornerRadius(0);
        card.BorderThickness = new Thickness(0);
        return card;
    }

    static void Save(Control c, int width, int height, string path)
    {
        var root = new Border { Width = width, Height = height, Child = c };
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        using var rtb = new RenderTargetBitmap(new PixelSize(width * 2, height * 2), new Vector(192, 192));
        rtb.Render(root);
        rtb.Save(path, PngBitmapEncoderOptions.Default);
    }
}
