using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using InferenceLabs.Observatory.Controls;
using InferenceLabs.Observatory.Model;
using SkiaSharp;

namespace InferenceLabs.Observatory.Tests;

/// <summary>The page's record and replay controls, in a headless window.</summary>
public class ReplayViewTests
{
    static Button ButtonNamed(Control root, string startsWith) =>
        root.GetLogicalDescendants().OfType<Button>().First(b => b.Content is string s && s.StartsWith(startsWith, StringComparison.Ordinal));

    [Fact]
    public async Task RunAgentsLightsTheButtonOfTheCountItRuns()
    {
        await ViewTests.Session.Value.Dispatch(async () =>
        {
            var view = new ObservatoryView(ReplayTests.Sim(ReplayTests.TempFolder()) with { Agents = 4 });
            var w = new Window { Width = 1400, Height = 900, Content = view };
            w.Show();
            for (int i = 0; i < 400 && !view.Hub.Server.Connected; i++) await ViewTests.Pump(w, 0.05);
            Assert.Equal(4, view.AgentCount);
            Assert.Contains("nv", ButtonNamed(view, "4").Classes);
            view.RunAgents(16);
            await ViewTests.Pump(w, 0.2);
            Assert.Equal(16, view.AgentCount);
            Assert.Contains("nv", ButtonNamed(view, "16").Classes);
            Assert.DoesNotContain("nv", ButtonNamed(view, "4").Classes);
            Assert.True(view.Controller.AgentsRunning);
            lock (view.Hub.Sync) Assert.Equal(16, view.Hub.Lanes.Count);
            w.Close();
            view.Dispose();
            return true;
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task While_a_scenarios_card_is_read_Run_and_Other_client_wait_and_then_its_traffic_starts()
    {
        await ViewTests.Session.Value.Dispatch(async () =>
        {
            var opts = ReplayTests.Sim(ReplayTests.TempFolder(), content: NarrationTests.ContentFolder()) with { ScenarioLead = TimeSpan.FromSeconds(1.5) };
            var view = new ObservatoryView(opts);
            var w = new Window { Width = 1400, Height = 900, Content = view };
            w.Show();
            for (int i = 0; i < 400 && !view.Hub.Server.Connected; i++) await ViewTests.Pump(w, 0.05);
            var burst = view.Controller.Scenarios.Single(s => s.Id == "burst");
            view.RunScenario(burst);
            for (int i = 0; i < 100 && view.Controller.ActiveScenario is null; i++) await ViewTests.Pump(w, 0.02);
            await ViewTests.Pump(w, 0.2);
            Assert.False(ButtonNamed(view, "Run agents").IsEnabled);          // the lead: the card is being read
            Assert.False(ButtonNamed(view, "Other client").IsEnabled);
            for (int i = 0; i < 150 && !view.Controller.AgentsRunning; i++) await ViewTests.Pump(w, 0.02);
            Assert.True(view.Controller.AgentsRunning);                       // the scenario's own 16 agents
            Assert.Equal(16, view.AgentCount);
            Assert.Equal(48, view.Controller.Simulator!.ExternalSubmitted);
            view.Controller.StopAgents();
            w.Close();
            view.Dispose();
            return true;
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Two_runs_open_side_by_side_with_what_differs()
    {
        string sessions = ReplayTests.TempFolder();
        await ViewTests.Session.Value.Dispatch(async () =>
        {
            var view = new ObservatoryView(ReplayTests.Sim(sessions, content: NarrationTests.ContentFolder()));
            var w = new Window { Width = 1300, Height = 850, Content = view };
            w.Show();
            for (int i = 0; i < 400 && !view.Hub.Server.Connected; i++) await ViewTests.Pump(w, 0.05);
            // One recording beside the bundled sample (16 agents on a real 3070).
            ButtonNamed(view, "● Record").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            view.RunAgents(1);
            for (int i = 0; i < 800 && view.IsRecording; i++) await ViewTests.Pump(w, 0.05);
            Assert.Contains("Compare two runs…", view.ReplayChoices());

            var compare = view.OpenCompare()!;
            for (int i = 0; i < 200 && !compare.Comparing.IsCompleted; i++) await ViewTests.Pump(w, 0.05);
            await compare.Comparing;
            await ViewTests.Pump(w, 0.3);
            var said = compare.Said;
            Assert.Contains(said, l => l.StartsWith("Time to first token, plan calls (p50):", StringComparison.Ordinal) && l.Contains("A (16 agents)") && l.Contains("B (1 agent)"));
            Assert.Contains(said, l => l.StartsWith("Time to first token, answer calls (p50):", StringComparison.Ordinal));
            Assert.Contains(said, l => l.StartsWith("Output tokens per second while agents ran:", StringComparison.Ordinal));
            if (Environment.GetEnvironmentVariable("TOKENPATH_SHOTS") is { Length: > 0 } shots)
            {
                var cw = (Window)TopLevel.GetTopLevel(compare)!;
                await ViewTests.Pump(cw, 0.3);
                cw.CaptureRenderedFrame()!.Save(Path.Combine(shots, "observe-compare.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            ((Window)TopLevel.GetTopLevel(compare)!).Close();
            w.Close();
            view.Dispose();
            return true;
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_replay_is_recorded_as_a_GIF_that_stops_at_its_end()
    {
        string sessions = ReplayTests.TempFolder();
        string? gifPath = null;
        await ViewTests.Session.Value.Dispatch(async () =>
        {
            var view = new ObservatoryView(ReplayTests.Sim(sessions, content: NarrationTests.ContentFolder()));
            var w = new Window { Width = 1300, Height = 850, Content = view };
            w.Show();
            for (int i = 0; i < 400 && !view.Hub.Server.Connected; i++) await ViewTests.Pump(w, 0.05);
            var gif = ButtonNamed(view, "● GIF");
            Assert.False(gif.IsVisible);                                // only for a replay

            // Record one agent's run, then replay it with narration off at 2×.
            ButtonNamed(view, "● Record").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            view.RunAgents(1);
            for (int i = 0; i < 800 && view.IsRecording; i++) await ViewTests.Pump(w, 0.05);
            string saved = Assert.Single(Directory.GetFiles(sessions, "*.jsonl"));
            await view.StartReplayAsync(saved, 2);
            view.Narrate = false;                                       // no card holds the replay
            await ViewTests.Pump(w, 0.2);
            Assert.True(gif.IsVisible);

            await view.ToggleGifAsync();
            Assert.True(view.GifRecording?.Running);
            gifPath = view.GifRecording!.Path;
            for (int i = 0; i < 800 && view.GifRecording is not null; i++) await ViewTests.Pump(w, 0.05);
            Assert.Null(view.GifRecording);                             // stopped by itself at the replay's end
            for (int i = 0; i < 400 && !view.GifSaving.IsCompleted; i++) await ViewTests.Pump(w, 0.05);
            Assert.True(view.GifSaving.IsCompleted, "the GIF is still being saved after 20 s");
            await ViewTests.Pump(w, 0.1);
            Assert.Contains("GIF saved to", string.Join(" ", view.GetLogicalDescendants().OfType<TextBlock>().Select(t => t.Text)));

            // Pressed again after the end: the replay plays again from the start, and the second GIF gets its own name.
            await view.ToggleGifAsync();
            Assert.True(view.GifRecording?.Running);
            Assert.False(view.IsReplayEnded);
            Assert.NotEqual(gifPath, view.GifRecording!.Path);
            await view.ToggleGifAsync();                                // stop: waits for the file
            Assert.True(view.GifSaving.IsCompleted);
            w.Close();
            view.Dispose();
            return true;
        }, TestContext.Current.CancellationToken);

        Assert.NotNull(gifPath);
        Assert.StartsWith(Path.Combine(sessions, "gifs"), gifPath);
        var d = GifWriterTests.Decode(File.ReadAllBytes(gifPath!));
        Assert.Equal(1200, d.Width);                               // the scene, scaled to 1,200 wide
        Assert.InRange(d.Height, 500, 784);                         // without the toolbar
        if (Environment.GetEnvironmentVariable("TOKENPATH_SHOTS") is { Length: > 0 } shots) File.Copy(gifPath!, Path.Combine(shots, "observe-replay.gif"), true);
        Assert.True(d.Loops);
        Assert.True(d.Frames.Count >= 4, $"only {d.Frames.Count} frames");
        Assert.All(d.Frames, f => Assert.InRange(f.Delay, 2, 300));
    }

    [Fact]
    public async Task A_GIF_keeps_its_size_when_the_page_is_resized_and_stops_on_another_replay()
    {
        string sessions = ReplayTests.TempFolder();
        string content = NarrationTests.ContentFolder();
        string sample = Path.Combine(content, "sample-session.jsonl");
        string? gifPath = null;
        await ViewTests.Session.Value.Dispatch(async () =>
        {
            var view = new ObservatoryView(ReplayTests.Sim(sessions, content: content));
            var w = new Window { Width = 1300, Height = 850, Content = view };
            w.Show();
            for (int i = 0; i < 400 && !view.Hub.Server.Connected; i++) await ViewTests.Pump(w, 0.05);
            await view.StartReplayAsync(sample, 1);
            view.Narrate = false;
            await ViewTests.Pump(w, 0.3);
            await view.ToggleGifAsync();
            gifPath = view.GifRecording!.Path;
            await ViewTests.Pump(w, 0.6);
            w.Height = 650;                                             // the scene loses about 200 px of height
            await ViewTests.Pump(w, 0.8);
            Assert.True(view.GifRecording?.Running, "a resize doesn't stop the GIF");

            await view.StartReplayAsync(sample, 1);                     // another replay: this GIF ends here
            await ViewTests.Pump(w, 0.2);
            Assert.Null(view.GifRecording);
            for (int i = 0; i < 400 && !view.GifSaving.IsCompleted; i++) await ViewTests.Pump(w, 0.05);
            Assert.True(view.GifSaving.IsCompleted);
            w.Close();
            view.Dispose();
            return true;
        }, TestContext.Current.CancellationToken);

        var d = GifWriterTests.Decode(File.ReadAllBytes(gifPath!));
        Assert.Equal(1200, d.Width);
        var first = d.Composite(0);
        var last = d.Composite(d.Frames.Count - 1);
        // After the resize the scene is drawn top left at the same scale, and the band below it is the background.
        byte[] bg = [Rendering.Palette.Bg.Red, Rendering.Palette.Bg.Green, Rendering.Palette.Bg.Blue];
        bool Background(byte index) => d.Palette.AsSpan(index * 3, 3).SequenceEqual(bg);
        var bottom = Enumerable.Range((d.Height - 60) * d.Width, 60 * d.Width).ToList();
        Assert.True(bottom.All(i => Background(last[i])), "the band below the resized scene isn't the background");
        Assert.False(bottom.All(i => Background(first[i])), "the first frame's bottom rows were already all background");
    }

    [Fact]
    public async Task A_GIF_that_cannot_be_written_fails_at_once_and_leaves_no_file()
    {
        string folder = ReplayTests.TempFolder();
        string blocked = Path.Combine(folder, "taken.gif");
        Directory.CreateDirectory(blocked);                             // a folder where the file should go
        await ViewTests.Session.Value.Dispatch(async () =>
        {
            var target = new Border { Background = Avalonia.Media.Brushes.DarkGreen };
            var w = new Window { Width = 300, Height = 200, Content = target };
            w.Show();
            await ViewTests.Pump(w, 0.2);
            var gif = new InferenceLabs.Observatory.Controls.GifCapture(target, blocked);
            bool failed = false;
            gif.Failed += () => failed = true;
            gif.Start();
            for (int i = 0; i < 40 && !failed; i++) await ViewTests.Pump(w, 0.05);
            Assert.True(failed, "the capture didn't notice the encoder failed");
            await Assert.ThrowsAnyAsync<Exception>(() => gif.StopAsync());
            w.Close();
            return true;
        }, TestContext.Current.CancellationToken);
        Assert.True(Directory.Exists(blocked));                         // the folder is untouched, no file beside it
        Assert.Empty(Directory.GetFiles(folder, "*.gif"));
    }

    [Fact]
    public async Task RecordWithTheButtonThenReplayFromThePage()
    {
        string png = Path.Combine(ShotRig.ShotFolder, "8-replay-in-window.png");
        string sessions = ReplayTests.TempFolder();
        await ViewTests.Session.Value.Dispatch(async () =>
        {
            var view = new ObservatoryView(ReplayTests.Sim(sessions, content: NarrationTests.ContentFolder()));
            var w = new Window { Width = 1500, Height = 950, Content = view };
            w.Show();
            for (int i = 0; i < 400 && !view.Hub.Server.Connected; i++) await ViewTests.Pump(w, 0.05);
            var record = ButtonNamed(view, "● Record");
            Assert.True(record.IsEnabled);
            Assert.True(ButtonNamed(view, "¼×").IsVisible);           // slow time for the simulator, too
            Assert.Contains("nv", ButtonNamed(view, "1×").Classes);    // which runs in real time until asked

            // ● Record, then Run agents: the recording saves itself about 2 s after the run.
            record.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.True(view.IsRecording);
            view.RunAgents(1);
            var started = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 800 && view.IsRecording; i++) await ViewTests.Pump(w, 0.05);
            // When this fails, say why: how long it waited, what was written, and how much room the disk had.
            string Why() => $"after {started.Elapsed.TotalSeconds:0.0} s; files: [{string.Join(", ", Directory.GetFiles(sessions).Select(Path.GetFileName))}]; " +
                            $"free on the temp drive: {new DriveInfo(Path.GetPathRoot(sessions)!).AvailableFreeSpace / 1e9:0.0} GB";
            Assert.False(view.IsRecording, "still recording " + Why());
            var files = Directory.GetFiles(sessions, "*.jsonl");
            Assert.True(files.Length == 1, "expected one saved session " + Why());
            string saved = files[0];

            var cues = new List<ObserveCue?>();
            view.CueChanged += cues.Add;
            await view.StartReplayAsync(saved, 0.5);
            Assert.True(view.IsReplaying);
            Assert.True(view.ShowsReplay);
            Assert.Equal(ObservatoryMode.Replay, view.Hub.Server.Mode);
            Assert.True(ButtonNamed(view, "½×").IsVisible);
            Assert.Contains("nv", ButtonNamed(view, "½×").Classes);
            Assert.False(record.IsVisible);
            Assert.False(ButtonNamed(view, "Run agents").IsEnabled);
            // Narrated: the first card ("start") holds the replay until Continue.
            for (int i = 0; i < 400 && view.CurrentCue is null; i++) await ViewTests.Pump(w, 0.05);
            Assert.True(view.CurrentCue?.Id == "start", $"the first card was {view.CurrentCue?.Id ?? "none"}, cues: {string.Join(", ", cues.Select(c => c?.Id ?? "-"))}");
            Assert.Contains(cues, c => c?.Id == "start");
            Assert.True(view.Hub.Clock.Paused);
            Assert.Equal("Continue ▸", ButtonNamed(view, "Continue").Content);
            await ViewTests.Pump(w, 0.3);
            w.CaptureRenderedFrame()!.Save(png, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);

            // Narration off: the replay plays through to its end and holds the last frame.
            view.Narrate = false;
            Assert.Null(view.CurrentCue);
            await ViewTests.Pump(w, 0.1);
            Assert.Null(cues[^1]);                                   // the page heard "hide the card"
            view.SetReplaySpeed(4);
            for (int i = 0; i < 800 && view.IsReplaying; i++) await ViewTests.Pump(w, 0.05);
            Assert.False(view.IsReplaying);
            Assert.True(view.ShowsReplay);
            await ViewTests.Pump(w, 0.3);
            Assert.Equal("↻ Replay again", ButtonNamed(view, "↻").Content);
            lock (view.Hub.Sync) Assert.Equal(LaneStatus.Done, Assert.Single(view.Hub.Lanes).Status);

            // Simulated leaves the replay.
            ButtonNamed(view, "Simulated").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 400 && (view.ShowsReplay || !view.Hub.Server.Connected); i++) await ViewTests.Pump(w, 0.05);
            Assert.False(view.ShowsReplay);
            Assert.Equal(ObservatoryMode.Simulated, view.Hub.Server.Mode);
            Assert.True(record.IsVisible);
            w.Close();
            view.Dispose();
            return true;
        }, TestContext.Current.CancellationToken);

        // The REPLAY badge is drawn in the info blue at the top left.
        using var bmp = SKBitmap.Decode(png);
        bool blue = false;
        for (int y = 40; y < 160 && !blue; y += 2)
            for (int x = 10; x < 160 && !blue; x += 2)
            {
                var p = bmp.GetPixel(x, y);
                blue = p.Blue > 220 && p.Red > 120 && p.Red < 160 && p.Green > 160 && p.Green < 200;
            }
        Assert.True(blue, "the REPLAY badge was not drawn");
    }
}
