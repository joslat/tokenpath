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
            for (int i = 0; i < 800 && view.IsRecording; i++) await ViewTests.Pump(w, 0.05);
            Assert.False(view.IsRecording);
            string saved = Assert.Single(Directory.GetFiles(sessions, "*.jsonl"));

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
