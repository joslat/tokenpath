using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using InferenceLabs.Calculator;
using InferenceSizer.Tests;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(TestApp))]

namespace InferenceSizer.Tests;

/// <summary>An application set up like Tokenpath: Fluent, dark, NVIDIA green accent, Inter.</summary>
public class HostLikeApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        var fluent = new FluentTheme();
        fluent.Palettes[ThemeVariant.Dark] = new ColorPaletteResources { Accent = Color.Parse("#76b900"), RegionColor = Color.Parse("#0b0e0a"), ErrorText = Color.Parse("#dc3c3d") };
        Styles.Add(fluent);
        // The host's tooltip, so the formula chips' help reads the same here as in the app.
        Styles.Add(new Style(x => x.OfType<ToolTip>())
        {
            Setters =
            {
                new Setter(Layoutable.MaxWidthProperty, 440.0),
                new Setter(TemplatedControl.BackgroundProperty, Brush.Parse("#141c0e")),
                new Setter(TemplatedControl.BorderBrushProperty, Brush.Parse("#76b900")),
                new Setter(TemplatedControl.ForegroundProperty, Brush.Parse("#edf3e6")),
            },
        });
    }
}

public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<HostLikeApp>()
        .UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>Opens the calculator the way the host shows it, and keeps pictures of it.</summary>
public static class Host
{
    public static readonly string CatalogPath = Path.Combine(AppContext.BaseDirectory, "catalog.json");
    /// <summary>Set SIZER_SHOTS to a folder to keep a picture of every screen.</summary>
    public static readonly string? Shots = Environment.GetEnvironmentVariable("SIZER_SHOTS");

    /// <summary>The page the host gives the calculator: a 1600 × 916 window less a 270 px sidebar and the header.</summary>
    public const int Width = 1330, Height = 860;

    public static (Window Window, CalculatorView View) Open(string? store = null)
    {
        var view = new CalculatorView(new CalculatorOptions(CatalogPath, store));
        var window = new Window
        {
            Width = Width, Height = Height, Content = view,
            Background = Brush.Parse("#0b0e0a"), FontFamily = new FontFamily("fonts:Inter#Inter, Segoe UI"),
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, view);
    }

    public static void Shoot(Window w, string name)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = w.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Shots is null) return;
        Directory.CreateDirectory(Shots);
        using var file = File.Create(Path.Combine(Shots, name + ".png"));
        frame.Save(file, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
    }
}
