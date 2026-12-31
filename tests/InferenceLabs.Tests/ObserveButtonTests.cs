using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using InferenceLabs.Observatory.Controls;
using InferenceLabs.Observatory.Model;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>
/// Observe's header buttons, pressed with the mouse in the real window: Replay ▾ lists the sessions, and a narration
/// card never sits on a button (it did on ● Record, Replay ▾ and Narrate in Live, so they couldn't be pressed).
/// </summary>
public class ObserveButtonTests
{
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
        while (DateTime.UtcNow < until) { if (cond()) return true; Pump(20); }
        return cond();
    }

    static (MainWindow w, ObservatoryView ov) OpenObserve(int width, int height)
    {
        var w = new MainWindow(new CliOptions { SnapshotPath = "unused.png", Lab = "observe", Width = width, Height = height }) { Width = width, Height = height };
        w.Show();
        Pump(400);
        var ov = w.GetVisualDescendants().OfType<ObservatoryView>().Single();
        Assert.True(PumpUntil(() => ov.Hub.Server.Connected, 20000), "the simulator didn't start");
        return (w, ov);
    }

    static Button ButtonNamed(Visual root, string startsWith) =>
        root.GetVisualDescendants().OfType<Button>().First(b => b.Content is string s && s.StartsWith(startsWith, StringComparison.Ordinal));

    /// <summary>A mouse click in the middle of the control, so whatever is drawn on top of it gets it instead.</summary>
    static void Click(Window w, Control c)
    {
        var p = c.TranslatePoint(new Point(c.Bounds.Width / 2, c.Bounds.Height / 2), w)!.Value;
        w.MouseMove(p);
        w.MouseDown(p, MouseButton.Left);
        w.MouseUp(p, MouseButton.Left);
        Pump(300);
    }

    [AvaloniaFact]
    public void Replay_lists_the_sample_and_the_recordings_and_plays_the_one_picked()
    {
        using var tmp = new TempRuns();
        string sessions = Path.Combine(tmp.Dir, "observe", "sessions");
        Directory.CreateDirectory(sessions);
        File.Copy(Path.Combine(Paths.Content, "observe", "sample-session.jsonl"), Path.Combine(sessions, "20261229-011437.jsonl"));
        var (w, ov) = OpenObserve(1500, 1000);

        Click(w, ButtonNamed(ov, "Replay"));
        var menu = w.GetVisualDescendants().OfType<MenuFlyoutPresenter>().SingleOrDefault();
        Assert.NotNull(menu);
        var items = menu.GetVisualDescendants().OfType<MenuItem>().Where(m => m.IsEffectivelyVisible).ToList();
        // The bundled sample, the bundled stories, the recording, then Compare.
        var stories = ov.Controller.ListSessions().Count(s => s.Story is not null);
        Assert.True(stories >= 1, "no bundled story is listed");
        Assert.Equal(3 + stories, items.Count);
        Assert.Equal("Compare two runs…", items[^1].Header as string);
        Assert.True(items[^1].IsEnabled);
        Assert.StartsWith("Sample · ", items[0].Header as string);
        Assert.All(items.Skip(1).Take(stories), i => Assert.StartsWith("Story · ", i.Header as string));
        Assert.Equal(ov.ReplayChoices(), items.Select(i => i.Header as string));
        Assert.True(menu.Bounds.Width > 200, $"the menu is {menu.Bounds.Width} px wide");

        Click(w, items[^2]);                                                 // the user's own recording
        Assert.True(PumpUntil(() => ov.IsReplaying, 10000), "picking the recording didn't start its replay");
        Assert.Equal(ObservatoryMode.Replay, ov.Hub.Server.Mode);

        // In a replay the menu offers the session again, first.
        Click(w, ButtonNamed(ov, "Replay"));
        menu = w.GetVisualDescendants().OfType<MenuFlyoutPresenter>().Single();
        Assert.StartsWith("↻ This session again", menu.GetVisualDescendants().OfType<MenuItem>().First().Header as string);
        w.Close();
    }

    [AvaloniaTheory]
    [InlineData(1280, 720)]
    [InlineData(1366, 768)]
    [InlineData(1500, 1000)]
    [InlineData(1920, 1040)]
    public void A_narration_card_never_covers_a_button_of_the_control_row_or_the_road_strip(int width, int height)
    {
        using var tmp = new TempRuns();
        var (w, ov) = OpenObserve(width, height);
        Click(w, ButtonNamed(ov, "Narrate"));
        Assert.True(ov.Narrate);
        Click(w, ButtonNamed(ov, "● Record"));
        Assert.True(ov.IsRecording);
        ov.RunAgents(4);

        var card = w.GetVisualDescendants().OfType<Border>().Single(b => b.GetValue(Ui.TourProperty) == "TourCoachCard");
        var bar = w.GetVisualDescendants().OfType<Control>().Single(c => c.Name == ObserveRegions.ObserveBar);
        var road = w.GetVisualDescendants().OfType<Control>().SingleOrDefault(c => c.Name == ObserveRegions.Road);
        var cards = new HashSet<string>();
        var covered = new List<string>();
        for (int i = 0; i < 80; i++)
        {
            Pump(150);
            if (!card.IsVisible || ov.CurrentCue is not { } cue) continue;
            cards.Add(cue.Id);
            string? Covering()
            {
                var cr = new Rect(card.TranslatePoint(default, w)!.Value, card.Bounds.Size);
                foreach (var b in new[] { bar, road }.OfType<Control>().SelectMany(p => p.GetVisualDescendants().OfType<Button>()).Where(b => b.IsEffectivelyVisible))
                    if (cr.Intersects(new Rect(b.TranslatePoint(default, w)!.Value, b.Bounds.Size)) && card.IsVisible) return $"{cue.Id} covers '{b.Content}'";
                return null;
            }
            // The row can grow while a card shows (the recording's timer widens ■ Stop recording): the card moves
            // off it on the next frame. Only a card that stays on a button keeps the click from it.
            if (Covering() is not null) { Pump(80); if (Covering() is { } still) covered.Add(still); }
        }
        Assert.True(cards.Count >= 3, "too few cards showed: " + string.Join(", ", cards));
        Assert.Empty(covered.Distinct());

        // ■ Stop recording still takes a click while a card shows (the run saved itself already, or this saves it).
        if (ov.IsRecording) Click(w, ButtonNamed(ov, "■ Stop recording"));
        Assert.False(ov.IsRecording);
        Assert.Single(Directory.GetFiles(Path.Combine(tmp.Dir, "observe", "sessions"), "*.jsonl"));
        w.Close();
    }
    [Fact]
    public void Observe_can_simulate_the_3070_as_measured_the_data_center_cards_and_one_imaginary_card()
    {
        var cards = SimulatedCards.From(InferenceSizer.Core.GpuRegistry.Load(Path.Combine(Paths.Content, "gpus")));
        Assert.Equal(["rtx-3070", "l40s", "a100-sxm-80gb", "h100-sxm", "h200-sxm", "b200", SimulatedCards.ImaginaryId], cards.Select(c => c.Id));
        Assert.Equal(new InferenceLabs.Observatory.Simulation.SimSpec(), cards[0].Spec);      // the labs' measured numbers
        var h200 = cards.Single(c => c.Id == "h200-sxm");
        Assert.Equal("H200 SXM · 141 GB · 4,800 GB/s", h200.Label);
        Assert.Equal(4800e9, h200.Spec.BandwidthBytesPerSecond);
        Assert.Equal(700, h200.Spec.PowerLimitW);
        // The imaginary card says so in its menu line and in the name the GPU layer shows.
        var what = cards[^1];
        Assert.True(what.Spec.Imaginary);
        Assert.StartsWith("Imaginary", what.Label);
        Assert.StartsWith("Imaginary", what.Spec.GpuName);
        Assert.Equal(16000e9, what.Spec.BandwidthBytesPerSecond);
        Assert.All(cards.Take(cards.Count - 1), c => Assert.False(c.Spec.Imaginary));
    }

    [Fact]
    public void Observe_can_simulate_your_own_GeForce_card_and_lists_no_other()
    {
        var registry = InferenceSizer.Core.GpuRegistry.Load(Path.Combine(Paths.Content, "gpus"));
        var mine = registry.ById("rtx-4090")!;
        var cards = SimulatedCards.From(registry, mine);
        Assert.Equal(["rtx-3070", "rtx-4090", "l40s"], cards.Take(3).Select(c => c.Id));
        Assert.True(cards[1].Yours);
        Assert.Equal("RTX 4090 · 24 GB · 1,008 GB/s (your card)", cards[1].MenuLabel);
        Assert.Contains("not measured on yours: the 3070's 20,000 KV tokens plus 90% of each GiB beyond its 8", cards[1].Note);
        Assert.Equal(1008e9, cards[1].Spec.BandwidthBytesPerSecond);
        Assert.Equal(450, cards[1].Spec.PowerLimitW);
        Assert.DoesNotContain(cards, c => c.Id.StartsWith("rtx-") && c.Id is not ("rtx-3070" or "rtx-4090"));
        // The 3070 is listed once, with its measured numbers, when it is the card in the PC.
        Assert.Single(SimulatedCards.From(registry, registry.ById("rtx-3070")), c => c.Id.StartsWith("rtx-"));
        // Every GeForce card file now gives what the simulator and the Calculator need.
        Assert.All(registry.All.Where(g => g.Kind == "consumer"), g => Assert.True(SimulatedCards.Simulatable(g) || g.Id == "rtx-3070", g.Id));
    }

    [AvaloniaFact]
    public void The_GPU_menu_lists_the_card_Setup_found_and_follows_a_card_you_pick()
    {
        using var tmp = new TempRuns();
        File.WriteAllText(Path.Combine(tmp.Dir, "setup.json"),
            System.Text.Json.JsonSerializer.Serialize(new ReadyReport { Gpu = "NVIDIA GeForce RTX 4090, 24564 MiB, 572.16, 8.9" }));
        var (w, ov) = OpenObserve(1500, 1000);
        Assert.Contains(ov.GpuChoices(), c => c.StartsWith("RTX 4090", StringComparison.Ordinal) && c.EndsWith("(your card)", StringComparison.Ordinal));
        Assert.StartsWith("✓ RTX 3070", ov.GpuChoices()[0]);
        w.State!.PickGpu("rtx-4060");                       // Observe stays open: its menu follows the card
        Pump(50);
        var choices = ov.GpuChoices();
        Assert.Contains(choices, c => c.StartsWith("RTX 4060", StringComparison.Ordinal) && c.EndsWith("(your card)", StringComparison.Ordinal));
        Assert.DoesNotContain(choices, c => c.Contains("RTX 4090", StringComparison.Ordinal));
        Assert.StartsWith("✓ RTX 3070", choices[0]);         // the card in use keeps its ✓ in the new list

        // Simulating your card, then the PC's card changes: the simulation stays on it, listed once, no longer "yours".
        ov.PickGpu(ov.Options.SimulatedCards.Single(c => c.Yours));
        Assert.True(PumpUntil(() => ov.Controller.Simulator?.Spec.GpuName == "RTX 4060" && ov.Hub.Server.Connected, 20000), "Simulated didn't start on the 4060");
        w.State.PickGpu("rtx-5090");
        Pump(50);
        choices = ov.GpuChoices();
        Assert.Single(choices, c => c.Contains("(your card)", StringComparison.Ordinal) && c.Contains("RTX 5090", StringComparison.Ordinal));
        Assert.Equal("✓ RTX 4060 · 8 GB · 272 GB/s", Assert.Single(choices, c => c.StartsWith("✓", StringComparison.Ordinal)));
        Assert.Equal("RTX 4060", ov.Controller.Simulator?.Spec.GpuName);

        w.State.PickGpu("rtx-3070");                        // the 3070 is listed once, as the labs measured it
        Pump(50);
        Assert.Single(ov.GpuChoices(), c => c.Contains("RTX 3070", StringComparison.Ordinal));
        w.Close();
    }

    [AvaloniaFact]
    public void The_GPU_menu_lists_the_cards_and_picking_one_simulates_it()
    {
        using var tmp = new TempRuns();
        var (w, ov) = OpenObserve(1500, 1000);
        var pick = ButtonNamed(ov, "on RTX 3070");
        Assert.True(pick.IsVisible);
        var choices = ov.GpuChoices();
        Assert.StartsWith("✓ RTX 3070", choices[0]);
        Assert.Contains(choices, c => c.StartsWith("H100 SXM", StringComparison.Ordinal));
        Assert.Contains(choices, c => c.StartsWith("Imaginary", StringComparison.Ordinal));

        Click(w, pick);
        ov.PickGpu(ov.Options.SimulatedCards.Single(c => c.Id == "h100-sxm"));
        Assert.True(PumpUntil(() => ov.Controller.Simulator?.Spec.GpuName == "H100 SXM" && ov.Hub.Server.Connected, 20000), "Simulated didn't start on the H100");
        Assert.True(PumpUntil(() => ov.Hub.Gpu?.Name == "H100 SXM", 5000));
        Assert.Equal(3350e9, ov.Hub.ServingBandwidth);
        Assert.Equal("on H100 SXM ▾", ButtonNamed(ov, "on ").Content);
        Assert.StartsWith("✓ H100 SXM", ov.GpuChoices().Single(c => c.Contains("H100", StringComparison.Ordinal)));
        w.Close();
    }

    [AvaloniaFact]
    public void An_imaginary_card_designed_with_the_sliders_is_predicted_and_simulated()
    {
        using var tmp = new TempRuns();
        var (w, ov) = OpenObserve(1500, 1000);
        Assert.Equal("Design an imaginary card…", ov.GpuChoices()[^1]);
        var panel = ov.OpenCardDesigner()!;
        Dispatcher.UIThread.RunJobs();
        // It starts from the card in use: the 3070's 448 GB/s and 8 GB.
        Assert.InRange(panel.Card.Spec.BandwidthBytesPerSecond / 1e9, 447, 449);
        // Ten times the bandwidth: the fixed cost per step now dominates for this small model.
        panel.Set(4_480, 48, 400);
        Dispatcher.UIThread.RunJobs();
        var lines = panel.Explanation;
        Assert.Contains(lines, l => l.Contains("the fixed cost dominates", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("× the RTX 3070 at one user, for 10.0× its bandwidth", StringComparison.Ordinal));
        if (Environment.GetEnvironmentVariable("TOKENPATH_SHOTS") is { Length: > 0 } shots)
        {
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            w.CaptureRenderedFrame()?.Save(Path.Combine(shots, "observe-imaginary-designer.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }

        var go = panel.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ImaginarySimulate");
        Click(w, go);
        Assert.True(PumpUntil(() => ov.Controller.Simulator?.Spec.Imaginary == true && ov.Hub.Server.Connected, 20000), "Simulated didn't start on the imaginary card");
        Assert.Equal(4_480, ov.Controller.Simulator!.Spec.BandwidthBytesPerSecond / 1e9, 3);
        // The menu now lists it, ticked, before the designer; the button names it briefly.
        var choices = ov.GpuChoices();
        Assert.StartsWith("✓ Imaginary: 4,480 GB/s · 48 GB · 400 TFLOPS", choices[^2]);
        Assert.True(PumpUntil(() => (ButtonNamed(ov, "on ").Content as string) == "on Imaginary ▾", 3000));

        // The keyboard moves a slider by a fiftieth of its range: from 448 GB/s, one arrow press is about ×1.11.
        var again = ov.OpenCardDesigner()!;
        Dispatcher.UIThread.RunJobs();
        var bw = again.GetVisualDescendants().OfType<Slider>().Single(x => x.Name == "ImaginaryBandwidth");
        Assert.Equal(Math.Log(20_000.0 / 100) / 50, bw.SmallChange, 6);

        // While agents run, the pick waits and the panel says why.
        _ = ov.Controller.RunAgentsAsync(1);
        Assert.True(PumpUntil(() => ov.Controller.AgentsRunning, 5000));
        var go2 = again.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ImaginarySimulate");
        go2.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Contains(again.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.StartsWith("Stop the agents first", StringComparison.Ordinal) == true);
        ov.Controller.StopAgents();
        w.Close();
    }
}
