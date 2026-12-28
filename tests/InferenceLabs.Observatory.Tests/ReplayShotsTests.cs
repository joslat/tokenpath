using InferenceLabs.Observatory.Agent;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Replay;

namespace InferenceLabs.Observatory.Tests;

/// <summary>Frames of a replay, saved to OBSERVE_SHOTS (or %TEMP%/observe-shots) to look at.</summary>
public class ReplayShotsTests
{
    [Fact]
    public async Task SixteenAgentsReplayedSlowly()
    {
        var ct = TestContext.Current.CancellationToken;
        string sessions = ReplayTests.TempFolder();
        string path;
        using (var rec = new ShotRig(ReplayTests.Sim(sessions, toolMs: 600)))
        {
            await rec.Controller.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
            rec.RunFor(1.2);
            rec.Controller.StartRecording();
            rec.RunFor(0.3);
            Assert.True(File.Exists(rec.Save("12-recording")));       // the ● REC mark in the banner
            var run = rec.Controller.RunAgentsAsync(16);
            Assert.True(rec.RunUntil(() => run.IsCompleted, 60));
            rec.RunFor(1.0);
            path = rec.Controller.StopRecording()!;
        }
        var session = ObserveSession.Load(path);
        Assert.Empty(session.Skipped);

        using var rig = new ShotRig(ReplayTests.Sim(ReplayTests.TempFolder()));
        rig.Controller.NarrateReplay = false;
        await rig.Controller.StartReplayAsync(path, speed: 1, ct);
        // Mid-run, with a queue: then a quarter speed, as a viewer would watch it.
        Assert.True(rig.RunUntil(() => rig.Hub.Metrics?.Waiting > 0 && rig.Status(0) == LaneStatus.Streaming, 30), "no queue in the replay");
        rig.Controller.SetReplaySpeed(0.25);
        rig.RunFor(0.8);
        Assert.Equal(ObservatoryMode.Replay, rig.Hub.Server.Mode);
        Assert.True(rig.Scene.Pool.ActiveCount > 0, "tokens should be flying in the replay");
        rig.Save("13-replay-quarter-speed");
        rig.Controller.PauseReplay(true);
        rig.RunFor(0.2);
        double held = rig.Hub.Now;
        rig.RunFor(0.3);
        Assert.Equal(held, rig.Hub.Now);
        rig.Save("14-replay-paused");
        rig.Controller.PauseReplay(false);
        rig.Controller.SetReplaySpeed(8);
        Assert.True(rig.RunUntil(() => rig.Controller.Player!.Ended, 60));
        rig.RunFor(0.5);
        rig.Save("15-replay-ended");
        lock (rig.Hub.Sync) Assert.All(rig.Hub.Lanes, l => Assert.Equal(LaneStatus.Done, l.Status));

        // Narrated, from the start: the first card holds the replay.
        using var narrated = new ShotRig(ReplayTests.Sim(ReplayTests.TempFolder(), content: NarrationTests.ContentFolder()));
        await narrated.Controller.StartReplayAsync(path, speed: 0.5, ct);
        for (int i = 0; i < 6; i++)
        {
            Assert.True(narrated.RunUntil(() => narrated.Controller.CurrentCue is { Pause: true }, 60), $"card {i + 1} never came");
            var cue = narrated.Controller.CurrentCue!;
            narrated.RunFor(0.2);
            narrated.Save($"16-narrated-{i + 1}-{cue.Id}");
            File.WriteAllText(Path.Combine(ShotRig.ShotFolder, $"16-narrated-{i + 1}-{cue.Id}.txt"), $"{cue.Target}\n{cue.Title}\n{cue.Text}\n");
            narrated.Controller.ContinueAfterCue();
        }
    }
}
