using InferenceLabs.Observatory.Model;

namespace InferenceLabs.Observatory.Tests;

/// <summary>
/// Against a real vLLM or NIM, opt in: set OBSERVE_LIVE to its endpoint (for example http://localhost:8000, with
/// Lab 5's vLLM step running) and run these tests. Skipped otherwise, so the suite never needs a GPU.
/// Frames go to OBSERVE_SHOTS (or the temp folder) as live-*.png.
/// </summary>
public class RealServerTests
{
    static string? Endpoint => Environment.GetEnvironmentVariable("OBSERVE_LIVE") is { Length: > 0 } e ? e : null;

    [Fact]
    public async Task SixteenAgentsAgainstARealServer()
    {
        if (Endpoint is not { } endpoint) { Assert.Skip("set OBSERVE_LIVE to a running vLLM or NIM endpoint"); return; }
        var ct = TestContext.Current.CancellationToken;
        using var rig = new ShotRig(new ObservatoryOptions
        {
            Endpoint = endpoint,
            Mode = ObservatoryMode.Live,
            UseNvidiaSmi = true,
            TraceFolder = Path.Combine(Path.GetTempPath(), "observe-tests", "real"),
        });
        await rig.Controller.ConnectAsync(mode: ObservatoryMode.Live, ct: ct);
        Assert.Equal(ObservatoryMode.Live, rig.Controller.Mode);
        Assert.True(rig.Hub.Server.Connected);

        double maxRunning = 0, maxKv = 0;
        var run = rig.Controller.RunAgentsAsync(16);
        bool midShot = false;
        rig.RunUntil(() =>
        {
            if (rig.Hub.Metrics is { } m)
            {
                maxRunning = Math.Max(maxRunning, m.Running ?? 0);
                maxKv = Math.Max(maxKv, m.KvUsage ?? 0);
                if (!midShot && (m.Running ?? 0) >= 4) { rig.Save("live-16-agents-mid"); midShot = true; }
            }
            return run.IsCompleted;
        }, 180);
        await run.WaitAsync(TimeSpan.FromSeconds(5), ct);
        rig.RunFor(1.2); // two more polls, so the counters include the last answers
        rig.Save("live-16-agents-done");

        Assert.All(rig.Hub.Lanes, l => Assert.Equal(LaneStatus.Done, l.Status));
        var after = rig.Hub.Metrics;
        Assert.NotNull(after);
        Assert.True(after!.GenerationTokens > 0, "generation_tokens_total was not read: is the model_name filter dropping every series?");
        Assert.True(maxRunning >= 2, $"the server never reported more than {maxRunning} running requests");
        Assert.InRange(maxKv, 0, 1);              // a fraction, not a percent
        Assert.True(after.PrefixHits > 0, "the shared system prompt should hit the prefix cache");
        Assert.True(after.KvCapacityTokens > 0, "cache_config_info should give the KV capacity");
    }
}
