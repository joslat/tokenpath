using InferenceLabs.Observatory;
using InferenceLabs.Observatory.Agent;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Simulation;

namespace InferenceLabs.Observatory.Tests;

/// <summary>Observe's scenarios: the shipped file, its checks, and that each one shows what its card says it shows.</summary>
public class ScenarioTests
{
    static ObservatoryOptions Options() => new()
    {
        UseNvidiaSmi = false,
        ContentFolder = NarrationTests.ContentFolder(),
        ScenarioLead = TimeSpan.Zero,
        MetricsInterval = TimeSpan.FromMilliseconds(100),
        Agent = new DemoAgentOptions { ToolDelay = TimeSpan.FromMilliseconds(60) },
    };

    [Fact]
    public void The_shipped_scenarios_parse_and_point_at_regions_of_the_page()
    {
        using var c = new ObservatoryController(Options());
        Assert.Null(c.ScenarioError);
        Assert.Equal(["kv-pressure", "no-prefix-cache", "long-prompt", "burst"], c.Scenarios.Select(s => s.Id));
        Assert.All(c.Scenarios, s => Assert.Contains(s.Target, ObserveRegions.All));
    }

    [Theory]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s", "watch": "w", "agents": 0 } ] }""", "\"agents\" must be a whole number from 1 to 64")]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s", "watch": "w", "agent": 4 } ] }""", "unknown field \"agent\"")]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s" } ] }""", "\"watch\" is missing")]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s", "watch": "w", "target": "Nowhere" } ] }""", "not a region")]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s", "watch": "w" }, { "id": "a", "title": "t", "setup": "s", "watch": "w" } ] }""", "used twice")]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s", "watch": "w", "prefixCaching": "no" } ] }""", "true or false")]
    public void A_mistake_in_the_file_names_the_scenario_and_the_field(string json, string message)
    {
        var e = Assert.Throws<ScenarioException>(() => ScenarioFile.Parse(json));
        Assert.Contains(message, e.Message);
    }

    [Fact]
    public void A_scenario_changes_only_what_it_names()
    {
        var s = new ObserveScenario { KvCapacityTokens = 6000, PrefixCaching = false };
        var card = SimSpec.ForCard("H100 SXM", 3350, 80, 700, 989);
        var applied = s.Apply(card);
        Assert.Equal(6000, applied.KvCapacityTokens);
        Assert.False(applied.PrefixCaching);
        Assert.Equal(card with { KvCapacityTokens = 6000, PrefixCaching = false }, applied);
    }

    /// <summary>Runs a scenario to its end, sampling the engine; returns the peaks.</summary>
    static async Task<(ObservatoryController C, int PeakWaiting, double Preemptions, double MaxTtft, double PeakKv)> Run(string id)
    {
        var c = new ObservatoryController(Options());
        var ct = TestContext.Current.CancellationToken;
        var s = c.Scenarios.Single(x => x.Id == id);
        var run = c.RunScenarioAsync(s, ct);
        int peakWaiting = 0; double maxTtft = 0, peakKv = 0;
        var until = DateTime.UtcNow.AddSeconds(60);
        while (!run.IsCompleted && DateTime.UtcNow < until)
        {
            if (c.Simulator is { } sim)
            {
                var (w, kv) = sim.Inspect(e => (e.WaitingCount, e.KvUsage));
                peakWaiting = Math.Max(peakWaiting, w);
                peakKv = Math.Max(peakKv, kv);
            }
            if (c.Hub.LastClientTtft is double t) maxTtft = Math.Max(maxTtft, t);
            await Task.Delay(10, ct);
        }
        await run;
        Assert.Same(s, c.ActiveScenario);
        Assert.Contains("Scenario · " + s.Title, c.Hub.Server.Message);
        return (c, peakWaiting, c.Simulator!.Inspect(e => e.Preemptions), maxTtft, peakKv);
    }

    [Fact]
    public async Task KV_cache_pressure_fills_the_cache_and_preempts()
    {
        var (c, waiting, preemptions, _, kv) = await Run("kv-pressure");
        using (c)
        {
            Assert.Equal(6000, c.Simulator!.Spec.KvCapacityTokens);
            Assert.True(kv > 0.95, $"peak KV {kv:P0}");
            Assert.True(preemptions > 0, $"no preemption (peak waiting {waiting})");
            Assert.True(c.Narrate);                        // a scenario turns narration on
        }
    }

    [Fact]
    public async Task With_prefix_caching_off_nothing_hits_the_cache()
    {
        var (c, _, _, _, _) = await Run("no-prefix-cache");
        using (c)
        {
            Assert.False(c.Simulator!.Spec.PrefixCaching);
            Assert.Equal(0, c.Simulator.Inspect(e => e.PrefixHits));
            Assert.Equal(0, c.Simulator.Inspect(e => e.PrefixQueries));   // as vLLM: no cache, no lookups, so a replay reads "off"
            Assert.True(c.Simulator.Inspect(e => e.PromptTokensTotal) > 16 * 1000);
        }
    }

    [Fact]
    public async Task One_long_prompt_delays_everyone_elses_first_token()
    {
        var (c, _, _, ttft, _) = await Run("long-prompt");
        using (c)
        {
            // 12,000 tokens in 2,048-token chunks: 0.36 s through the weights and 0.45 s of attention, as Lab 11 measured
            // Qwen3-0.6B, so about 0.8 s before the agents' prompts get a turn.
            Assert.True(ttft > 0.5, $"max TTFT {ttft * 1000:0} ms");
            Assert.Equal(0, c.Simulator!.ExternalUsers);
        }
    }

    [Fact]
    public async Task A_burst_is_48_one_shot_requests_that_queue_and_do_not_come_back()
    {
        var (c, waiting, _, _, _) = await Run("burst");
        using (c)
        {
            Assert.True(waiting >= 10, $"peak waiting {waiting}");
            Assert.Equal(0, c.Simulator!.ExternalUsers);
            Assert.Equal(48, c.Simulator.ExternalSubmitted);   // a burst, not a closed loop that keeps sending
        }
    }

    [Fact]
    public async Task A_scenario_leaves_the_users_own_other_client_as_it_was()
    {
        using var c = new ObservatoryController(Options());
        var ct = TestContext.Current.CancellationToken;
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        var s = c.Scenarios.Single(x => x.Id == "long-prompt");
        Assert.True(await c.PrepareScenarioAsync(s, ct));
        c.Simulator!.SetExternalLoad(8);                     // the user's "8 in flight"
        Assert.True(await c.StartScenarioTrafficAsync(s));
        Assert.Equal(8, c.Simulator.ExternalUsers);
        Assert.False(await c.StartScenarioTrafficAsync(c.Scenarios.Single(x => x.Id == "burst")));   // not the one running
    }

    [Fact]
    public async Task Any_other_connect_ends_the_scenario()
    {
        using var c = new ObservatoryController(Options());
        var ct = TestContext.Current.CancellationToken;
        Assert.True(await c.PrepareScenarioAsync(c.Scenarios.Single(s => s.Id == "kv-pressure"), ct));
        Assert.Equal(6000, c.Simulator!.Spec.KvCapacityTokens);
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        Assert.Null(c.ActiveScenario);
        Assert.Equal(new SimSpec().KvCapacityTokens, c.Simulator!.Spec.KvCapacityTokens);
        Assert.DoesNotContain("Scenario", c.Hub.Server.Message);
    }
}
