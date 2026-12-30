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

    /// <summary>
    /// Records the story "One long prompt on a real RTX 3070": opt in with OBSERVE_LIVE and OBSERVE_STORY_TO (the session
    /// file to write). Another client sends one prompt of OBSERVE_LONG random tokens (default 12,000), and 4 agents start
    /// 0.3 s later, while it is prefilled. The server needs a max model length above it (Lab 5's vllm step with max_len
    /// 16384). The agents run once and one long prompt goes first, so the recording starts on a warm cache and a busy GPU.
    /// </summary>
    [Fact]
    public async Task RecordTheLongPromptStory()
    {
        if (Endpoint is not { } endpoint || Environment.GetEnvironmentVariable("OBSERVE_STORY_TO") is not { Length: > 0 } to)
        {
            Assert.Skip("set OBSERVE_LIVE to a running vLLM and OBSERVE_STORY_TO to the session file to write");
            return;
        }
        int longTokens = int.TryParse(Environment.GetEnvironmentVariable("OBSERVE_LONG"), out var n) ? n : 12_000;
        var ct = TestContext.Current.CancellationToken;
        string sessions = Path.Combine(Path.GetTempPath(), "observe-tests", "story-" + Guid.NewGuid().ToString("N"));
        using var rig = new ShotRig(new ObservatoryOptions
        {
            Endpoint = endpoint, Mode = ObservatoryMode.Live, UseNvidiaSmi = true, SessionsFolder = sessions,
        });
        await rig.Controller.ConnectAsync(mode: ObservatoryMode.Live, ct: ct);
        Assert.True(rig.Hub.Server.Connected);
        string model = rig.Hub.Server.Model is { Length: > 0 } m ? m : throw new InvalidOperationException("the server named no model");

        // The other client: random token ids, new each prompt, so nothing is in the prefix cache; and a short answer.
        var rnd = new Random();
        using var http = new HttpClient { BaseAddress = new Uri(endpoint), Timeout = TimeSpan.FromMinutes(2) };
        StringContent LongPrompt() => new(System.Text.Json.JsonSerializer.Serialize(new
        {
            model, prompt = Enumerable.Range(0, longTokens).Select(_ => rnd.Next(1_000, 100_000)).ToArray(), max_tokens = 32, ignore_eos = true,
        }), System.Text.Encoding.UTF8, "application/json");

        // Warm up, and keep the GPU busy up to the recording. The agents run once, so their prompts are in the prefix
        // cache as on a server that served them before. Then one long prompt, whose answer comes just before the
        // recorded one is sent: an idle RTX 3070 drops its clocks within a second or two, and a prefill that starts
        // from idle runs slower while they come back up (about 0.25 s slower over this one).
        var warm = rig.Controller.RunAgentsAsync(4);
        Assert.True(rig.RunUntil(() => warm.IsCompleted, 180), "the warm-up agents never finished");
        await warm;
        using (var w = await http.PostAsync("/v1/completions", LongPrompt(), ct)) Assert.True(w.IsSuccessStatusCode, "the warm-up long prompt was refused");

        rig.Controller.StartRecording();
        var sent = System.Diagnostics.Stopwatch.StartNew();
        var other = http.PostAsync("/v1/completions", LongPrompt(), ct);
        var otherMs = other.ContinueWith(_ => sent.Elapsed.TotalMilliseconds, TaskScheduler.Default);
        rig.RunFor(0.3);                                            // it is in the server, prefilling, before the agents start
        var run = rig.Controller.RunAgentsAsync(4);
        Assert.True(rig.RunUntil(() => run.IsCompleted && other.IsCompleted, 180), "the agents or the long prompt never finished");
        await run;
        using (var reply = await other) Assert.True(reply.IsSuccessStatusCode, $"the long prompt was refused: {(int)reply.StatusCode} {await reply.Content.ReadAsStringAsync(ct)}");
        TestContext.Current.TestOutputHelper?.WriteLine($"the other client: {longTokens} tokens in, 32 out, answered after {await otherMs:0} ms");
        rig.RunFor(1.2);                                            // two more polls, so the counters include the last answers

        string saved = rig.Controller.StopRecording() ?? throw new InvalidOperationException("nothing was recorded");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(to))!);
        File.Copy(saved, to, overwrite: true);
        Assert.All(rig.Hub.Lanes, l => Assert.Equal(LaneStatus.Done, l.Status));
    }
}
