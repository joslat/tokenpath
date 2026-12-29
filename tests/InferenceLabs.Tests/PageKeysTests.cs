using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>Home and End scroll the page; the sidebar leaves Left and Right to a tour; Setup's rows fit a narrow
/// window (review leftovers).</summary>
public class PageKeysTests
{
    static MainWindow Open(TempRuns tmp, string page, int width = 1400, int height = 900)
    {
        var w = new MainWindow(new CliOptions { SnapshotPath = "unused.png", Lab = page, Width = width, Height = height }) { Width = width, Height = height };
        w.Show();
        Pump(400);
        return w;
    }

    static void Pump(int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(10);
        }
    }

    static void Press(MainWindow w, PhysicalKey k)
    {
        w.KeyPressQwerty(k, RawInputModifiers.None);
        w.KeyReleaseQwerty(k, RawInputModifiers.None);
        Pump(150);
    }

    /// <summary>The page's own scroller, not the sidebar's.</summary>
    static ScrollViewer Page(MainWindow w) =>
        w.GetVisualDescendants().OfType<LabView>().First().GetVisualDescendants().OfType<ScrollViewer>()
            .Where(v => v.IsEffectivelyVisible && v.Extent.Height > v.Viewport.Height + 1)
            .OrderByDescending(v => v.Viewport.Height).First();

    [AvaloniaFact]
    public void Home_and_End_scroll_the_page_but_a_text_box_keeps_them()
    {
        using var tmp = new TempRuns();
        Notebook.ReadOnly = true;
        var w = Open(tmp, "lab1");
        var sv = Page(w);
        Assert.Equal(0, sv.Offset.Y);
        Press(w, PhysicalKey.End);
        Assert.True(sv.Offset.Y >= sv.Extent.Height - sv.Viewport.Height - 1, $"End: offset {sv.Offset.Y} of {sv.Extent.Height - sv.Viewport.Height}");
        Press(w, PhysicalKey.Home);
        Assert.Equal(0, sv.Offset.Y);

        var box = w.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible && t.IsEnabled);
        box.Focus();
        Pump(100);
        double y = sv.Offset.Y;
        Press(w, PhysicalKey.End);
        Assert.Equal(y, sv.Offset.Y);
        w.Close();
    }

    [AvaloniaFact]
    public void With_the_sidebar_focused_Right_still_moves_the_tour()
    {
        using var tmp = new TempRuns();
        Notebook.ReadOnly = true;
        var w = Open(tmp, "setup");
        var coach = w.GetVisualDescendants().OfType<CoachOverlay>().Single();
        Assert.True(w.StartTour(0));
        Pump(600);
        var nav = w.GetVisualDescendants().OfType<ListBox>().First();
        var item = nav.GetVisualDescendants().OfType<ListBoxItem>().First(i => i.IsEnabled && i.Focusable);
        item.Focus();
        Pump(100);
        Assert.Equal(0, coach.Index);
        Press(w, PhysicalKey.ArrowRight);
        Pump(400);
        Assert.Equal(1, coach.Index);
        w.Close();
    }

    [AvaloniaFact]
    public void Observe_snapshot_refuses_card_zero_at_once()
    {
        using var tmp = new TempRuns();
        Notebook.ReadOnly = true;
        var w = Open(tmp, "observe");
        var t = w.ObserveForSnapshot("replay:0");
        var until = DateTime.UtcNow.AddSeconds(3);
        while (!t.IsCompleted && DateTime.UtcNow < until) Pump(50);
        Assert.True(t.IsCompleted, "replay:0 started a replay instead of being refused");
        Assert.False(t.Result);
        w.Close();
    }

    [AvaloniaFact]
    public void Setups_rows_fit_a_narrow_window()
    {
        using var tmp = new TempRuns();
        var row = new ReadyCheck("hf-tokenizer", "Online services", "Hugging Face tokenizer for Lab 1", Level.Warn,
            "HTTP 403: you haven't been granted access to this gated repository yet, so the tokenizer can't be downloaded",
            "Request access on the model's page.");
        File.WriteAllText(Path.Combine(tmp.Dir, "setup.json"), System.Text.Json.JsonSerializer.Serialize(new ReadyReport { LocalAt = DateTime.UtcNow, OnlineAt = DateTime.UtcNow, Rows = { row } }));
        Notebook.ReadOnly = true;
        var w = Open(tmp, "setup", width: 900, height: 900);
        var summary = w.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text?.StartsWith("HTTP 403") == true);
        var page = w.GetVisualDescendants().OfType<SetupView>().First();
        var right = summary.TranslatePoint(new Point(summary.Bounds.Width, 0), page)!.Value.X;
        Assert.True(right <= page.Bounds.Width, $"the summary ends at {right:0}, past the page's {page.Bounds.Width:0}");
        w.Close();
    }
}
