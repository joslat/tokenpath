using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using InferenceLabs.Tests;

[assembly: AvaloniaTestApplication(typeof(TestApp))]
// The tests point the app's runs folder (a static) at their own temporary folders, one test at a time.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace InferenceLabs.Tests;

public class HostLikeApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        var fluent = new FluentTheme();
        fluent.Palettes[ThemeVariant.Dark] = new ColorPaletteResources { Accent = Color.Parse("#76b900"), RegionColor = Color.Parse("#0b0e0a") };
        Styles.Add(fluent);
    }
}

public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<HostLikeApp>()
        .UseSkia().WithInterFont().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>A throwaway runs folder, so a test never reads or writes your real notebooks.</summary>
public sealed class TempRuns : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "tokenpath-tests-" + Guid.NewGuid().ToString("N")[..8]);

    public TempRuns()
    {
        Directory.CreateDirectory(Dir);
        Notebook.ReadOnly = false;
        Paths.SetRuns(Dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(Dir, recursive: true); } catch { }
    }
}
