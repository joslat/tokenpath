using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using InferenceLabs.Observatory.Controls;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>
/// The walkthrough in the real window: it ends with its page, it gives a narration card back, Back restores the page,
/// and keys stay with the control that uses them. (Review round 4, M1–M3 and L1.)
/// </summary>
public class TourBehaviourTests
{
    static MainWindow Open(TempRuns tmp, string page)
    {
        Notebook.ReadOnly = true; // nothing here should write to the runs
        // SnapshotPath set: the snapshot rules (Observe simulated, no automatic re-check), as the CLI renders.
        var w = new MainWindow(new CliOptions { SnapshotPath = "unused.png", Lab = page, Width = 1500, Height = 1000 })
        { Width = 1500, Height = 1000 };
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

    static bool PumpUntil(Func<bool> cond, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until)
        {
            if (cond()) return true;
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(10);
        }
        return cond();
    }

    static CoachOverlay Coach(Window w) => w.GetVisualDescendants().OfType<CoachOverlay>().Single();
    static Border Card(Window w) => w.GetVisualDescendants().OfType<Border>().Single(b => b.GetValue(Ui.TourProperty) == "TourCoachCard");
    static ListBox Nav(Window w) => w.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "TourNav");

    [AvaloniaFact]
    public void A_tour_ends_when_the_sidebar_opens_another_page()
    {
        using var tmp = new TempRuns();
        var w = Open(tmp, "calculator");
        Assert.True(w.StartTour(0));
        Assert.True(PumpUntil(() => Card(w).IsVisible, 5000), "tour card never showed");
        Nav(w).SelectedIndex = 0; // Start here, as a click in the sidebar would
        Pump(600);
        Assert.False(Coach(w).IsTourActive);
        Assert.False(Card(w).IsVisible);
        w.Close();
    }

    [AvaloniaFact]
    public void A_stop_that_does_not_exist_is_refused()
    {
        using var tmp = new TempRuns();
        var w = Open(tmp, "calculator");
        Assert.False(w.StartTour(99));
        Assert.False(w.StartTour(-1));
        Assert.False(Coach(w).IsTourActive);
        w.Close();
    }

    static (MainWindow w, ObservatoryView ov) ReplayToFirstPausingCard(TempRuns tmp)
    {
        var w = Open(tmp, "observe");
        var ov = w.GetVisualDescendants().OfType<ObservatoryView>().Single();
        var t = ov.StartReplayAsync(Path.Combine(Paths.Content, "observe", "sample-session.jsonl"), 1.0);
        Assert.True(PumpUntil(() => t.IsCompleted, 10000), "replay didn't start");
        Assert.True(PumpUntil(() => ov.CurrentCue is { Pause: true } && Coach(w).IsNarrating && Card(w).IsVisible, 20000), "no pausing card shown");
        return (w, ov);
    }

    [AvaloniaFact]
    public void A_narration_card_comes_back_when_a_tour_over_it_ends()
    {
        using var tmp = new TempRuns();
        var (w, ov) = ReplayToFirstPausingCard(tmp);
        var coach = Coach(w);
        Assert.True(w.StartTour(0));
        Assert.True(PumpUntil(() => coach.IsTourActive && Card(w).IsVisible, 5000));
        coach.Stop();
        Assert.True(PumpUntil(() => coach.IsNarrating && Card(w).IsVisible, 3000), "the card the replay waits on didn't come back");
        Assert.True(ov.Controller.Player!.CuePaused);
        w.Close();
    }

    [AvaloniaFact]
    public void A_narration_card_comes_back_with_its_page()
    {
        using var tmp = new TempRuns();
        var (w, ov) = ReplayToFirstPausingCard(tmp);
        var nav = Nav(w);
        int observe = nav.SelectedIndex;
        nav.SelectedIndex = 0;
        Pump(500);
        Assert.False(Card(w).IsVisible); // a card belongs to Observe's page
        nav.SelectedIndex = observe;
        Assert.True(PumpUntil(() => Coach(w).IsNarrating && Card(w).IsVisible, 3000), "the card didn't come back with Observe");
        Assert.True(ov.Controller.Player!.CuePaused);
        w.Close();
    }

    [AvaloniaFact]
    public void Back_from_the_report_stop_lands_on_the_run_tab_quickly()
    {
        using var tmp = new TempRuns();
        var w = Open(tmp, "lab2");
        var coach = Coach(w);
        int last = Walkthroughs.Load("lab")!.Steps.Count - 1;
        Assert.True(w.StartTour(last));
        Assert.True(PumpUntil(() => coach.Index == last && Card(w).IsVisible, 10000), "the report stop never showed");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        coach.Back();
        // Without runs, the console and bubbles stops have nothing to frame: Back lands on the run bar (stop 8),
        // skipping them quickly rather than waiting out each one.
        Assert.True(PumpUntil(() => coach.Index is >= 7 and < 10, 8000), $"Back went to stop {coach.Index + 1}");
        Assert.True(clock.ElapsedMilliseconds < 3000, $"Back took {clock.ElapsedMilliseconds} ms");
        Assert.True(coach.IsTourActive);
        w.Close();
    }

    [AvaloniaFact]
    public void Next_pressed_while_Back_is_still_moving_counts_from_where_Back_is_going()
    {
        using var tmp = new TempRuns();
        var w = Open(tmp, "lab2");
        var coach = Coach(w);
        int last = Walkthroughs.Load("lab")!.Steps.Count - 1;
        Assert.True(w.StartTour(last));
        Assert.True(PumpUntil(() => coach.Index == last && Card(w).IsVisible, 10000), "the report stop never showed");
        coach.Back();
        Pump(150);
        coach.Next(); // before Back has landed: from the old stop this would close the tour
        Pump(3000);
        Assert.True(coach.IsTourActive, "Next during Back's move closed the tour");
        w.Close();
    }

    [AvaloniaFact]
    public void A_tour_stopped_and_restarted_mid_move_starts_clean()
    {
        // The card is still moving to stop 2 (a scroll and a fade) when the tour is stopped and started again:
        // the new tour shows stop 1, once, and the old move doesn't land afterwards.
        using var tmp = new TempRuns();
        var w = Open(tmp, "setup");
        Assert.True(w.StartTour(0));
        Assert.True(PumpUntil(() => Card(w).IsVisible, 5000), "tour card never showed");
        var coach = Coach(w);
        coach.Next();
        Dispatcher.UIThread.RunJobs();          // mid-move: no time for it to land
        coach.Stop();
        Assert.False(coach.IsTourActive);
        Assert.True(w.StartTour(0));
        Pump(1500);                             // long enough for the old move to have landed, had it survived
        Assert.True(coach.IsTourActive);
        Assert.Equal(0, coach.Index);
        Assert.True(Card(w).IsVisible);
        Assert.Contains("The verdict", string.Join(" | ", Card(w).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)));
        // And moving on works as usual.
        coach.Next();
        Assert.True(PumpUntil(() => coach.Index == 1, 5000), "Next after the restart didn't move");
        w.Close();
    }

    [AvaloniaFact]
    public void A_focused_text_box_keeps_Escape_during_a_tour()
    {
        using var tmp = new TempRuns();
        var w = Open(tmp, "observe");
        Assert.True(w.StartTour(0));
        Assert.True(PumpUntil(() => Card(w).IsVisible, 5000), "tour card never showed");
        var box = w.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible && t.IsEnabled);
        box.Focus();
        Pump(100);
        w.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        w.KeyReleaseQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Pump(200);
        Assert.True(Coach(w).IsTourActive);
        w.Close();
    }

    [AvaloniaFact]
    public void A_focused_slider_keeps_the_arrow_keys_during_a_tour()
    {
        using var tmp = new TempRuns();
        var w = Open(tmp, "calculator");
        Assert.True(w.StartTour(5)); // "Your numbers": a step with sliders is open
        Assert.True(PumpUntil(() => Card(w).IsVisible && Coach(w).Index == 5, 8000), "stop 6 never showed");
        var slider = w.GetVisualDescendants().OfType<Slider>().FirstOrDefault(s => s.IsEffectivelyVisible && s.IsEnabled);
        Assert.NotNull(slider);
        slider!.Focus();
        Pump(100);
        double before = slider.Value;
        w.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        w.KeyReleaseQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        Pump(300);
        Assert.NotEqual(before, slider.Value);
        Assert.Equal(5, Coach(w).Index);
        w.Close();
    }
}

/// <summary>Pages that are a ScrollViewer themselves must scroll (round 6: without the ScrollViewer theme they had no
/// template and never moved), and text that names a parameter follows it.</summary>
public class PageBehaviourTests
{
    static MainWindow Open(string page, int height)
    {
        Notebook.ReadOnly = true;
        var w = new MainWindow(new CliOptions { SnapshotPath = "unused.png", Lab = page, Width = 1300, Height = height }) { Width = 1300, Height = height };
        w.Show();
        Pump(500);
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

    [AvaloniaTheory]
    [InlineData("start")]
    [InlineData("setup")]
    public void A_page_that_is_a_ScrollViewer_has_its_template(string page)
    {
        using var tmp = new TempRuns();
        var w = Open(page, 520);
        ScrollViewer sv = page == "start" ? w.GetVisualDescendants().OfType<StartView>().Single() : w.GetVisualDescendants().OfType<SetupView>().Single();
        Assert.NotEmpty(sv.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ScrollContentPresenter>());
        w.Close();
    }

    [AvaloniaFact]
    public void The_start_page_scrolls_with_the_mouse_wheel()
    {
        using var tmp = new TempRuns();
        var w = Open("start", 520);
        ScrollViewer sv = w.GetVisualDescendants().OfType<StartView>().Single();
        Assert.True(sv.Extent.Height > sv.Viewport.Height && sv.Viewport.Height > 0, $"extent {sv.Extent.Height}, viewport {sv.Viewport.Height}");
        var c = sv.TranslatePoint(new Avalonia.Point(sv.Bounds.Width / 2, sv.Bounds.Height / 2), w)!.Value;
        w.MouseMove(c);
        w.MouseWheel(c, new Avalonia.Vector(0, -3));
        Pump(200);
        Assert.True(sv.Offset.Y > 0, "the wheel didn't move the page");
        w.Close();
    }

    [AvaloniaFact]
    public void A_hint_that_names_a_parameter_follows_it()
    {
        using var tmp = new TempRuns();
        var w = Open("lab2", 1000);
        var lab = w.GetVisualDescendants().OfType<LabView>().Single();
        string? Hint() => w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).FirstOrDefault(t => t != null && t.StartsWith("hint: floor 1.2 GB"));
        Assert.Contains("÷ 448 GB/s", Hint());
        lab.Ctx.SetParam("bandwidth", "272");
        Pump(100);
        Assert.Contains("÷ 272 GB/s", Hint());
        w.Close();
    }

    static string? TextOf(TextBlock t) =>
        t.Inlines is { Count: > 0 } i ? string.Concat(i.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text)) : t.Text;

    [AvaloniaFact]
    public void A_section_intro_that_names_a_parameter_follows_it()
    {
        using var tmp = new TempRuns();
        var w = Open("lab4", 1000);
        var lab = w.GetVisualDescendants().OfType<LabView>().Single();
        string? Intro() => w.GetVisualDescendants().OfType<TextBlock>().Select(TextOf).FirstOrDefault(t => t != null && t.Contains("draft tokens per step"));
        Assert.Contains("k = 3 draft tokens per step", Intro());
        lab.Ctx.SetParam("k", "1"); // the parameter's help suggests trying 1
        Pump(100);
        Assert.Contains("k = 1 draft tokens per step", Intro());
        Assert.Contains("at most k + 1 = 1 + 1", Intro());
        w.Close();
    }

    [AvaloniaFact]
    public void Lab_5s_report_compares_with_the_floor_station_1_worked_out_for_your_card()
    {
        using var tmp = new TempRuns();
        var run = Path.Combine(tmp.Dir, "gpu5-run");
        Directory.CreateDirectory(run);
        File.WriteAllText(Path.Combine(run, "console.log"),
            "memory bandwidth: 272 GB/s, from 8500 MHz x 2 transfers x 128-bit bus / 8\n" +
            "decode floor: 1.20 GB / 272 GB/s = 4.41 ms per token, at most 227 tokens/s for one user\n");
        var lab = ContentLoader.LoadLabs().First(l => l.Id == "lab5");
        var ctx = new LabContext(lab, new AppState(new Glossary()));
        ctx.Notebook.Runs.Add(new RunRecord { StepId = "gpu5", RunDir = run, StartedUtc = DateTime.UtcNow });
        var report = new ReportView(ctx);
        Assert.Equal(4.41, report.ValueOf("floor").n!.Value, 3);
    }
}

/// <summary>Which earlier actions put the page back where a stop expects it.</summary>
public class TourRestoringTests
{
    [Fact]
    public void The_last_action_of_each_kind_runs_in_order_and_demonstrations_are_left_out()
    {
        var tour = Walkthroughs.Parse("""
            { "page": "x", "title": "T", "steps": [
              { "target": "A", "title": "a", "text": "t", "do": "tab:run" },
              { "target": "B", "title": "b", "text": "t", "do": "observe:agents:16" },
              { "target": "C", "title": "c", "text": "t", "do": "scroll:one" },
              { "target": "D", "title": "d", "text": "t", "do": "tab:report" },
              { "target": "E", "title": "e", "text": "t", "do": "scroll:two" },
              { "target": "F", "title": "f", "text": "t" } ] }
            """)!;
        Assert.Equal(new[] { "tab:run", "scroll:one" }, CoachOverlay.Restoring(tour, 3));
        Assert.Equal(new[] { "tab:report", "scroll:two" }, CoachOverlay.Restoring(tour, 5));
        Assert.Empty(CoachOverlay.Restoring(tour, 0));
    }

    [Fact]
    public void Back_to_the_lab_tours_bubbles_stop_reopens_the_run_tab()
    {
        var tour = Walkthroughs.Load("lab")!;
        var acts = CoachOverlay.Restoring(tour, tour.Steps.Count - 2);
        Assert.Contains("tab:run", acts);
        Assert.DoesNotContain("tab:report", acts);
    }
}
