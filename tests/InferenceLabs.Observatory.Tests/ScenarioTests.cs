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
        Assert.Equal(["kv-pressure", "no-prefix-cache", "long-prompt", "burst", "two-replicas-round-robin", "two-replicas-kv-aware"], c.Scenarios.Select(s => s.Id));
        Assert.All(c.Scenarios, s => Assert.Contains(s.Target, ObserveRegions.All));
    }

    [Theory]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s", "watch": "w", "agents": 0 } ] }""", "\"agents\" must be a whole number from 1 to 64")]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s", "watch": "w", "agent": 4 } ] }""", "unknown field \"agent\"")]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s" } ] }""", "\"watch\" is missing")]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s", "watch": "w", "target": "Nowhere" } ] }""", "not a region")]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s", "watch": "w" }, { "id": "a", "title": "t", "setup": "s", "watch": "w" } ] }""", "used twice")]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s", "watch": "w", "prefixCaching": "no" } ] }""", "true or false")]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s", "watch": "w", "replicas": 3 } ] }""", "\"replicas\" must be a whole number from 1 to 2")]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s", "watch": "w", "replicas": 2, "routing": "random" } ] }""", "\"routing\" must be \"round-robin\" or \"kv-aware\"")]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s", "watch": "w", "replicas": 2, "routing": 1 } ] }""", "\"routing\" must be")]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s", "watch": "w", "routing": "kv-aware" } ] }""", "\"routing\" needs \"replicas\": 2")]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s", "watch": "w", "rounds": 0 } ] }""", "\"rounds\" must be a whole number from 1 to 10")]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s", "watch": "w", "otherClientAnswerTokens": 0 } ] }""", "\"otherClientAnswerTokens\" must be a whole number from 1 to 8192")]
    [InlineData("""{ "scenarios": [ { "id": "a", "title": "t", "setup": "s", "watch": "w", "otherClientPromptTokens": 1.5 } ] }""", "\"otherClientPromptTokens\" must be a whole number from 1 to 100000")]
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

    [Fact]
    public void Replicas_routing_and_rounds_are_read_and_unset_ones_stay_null_and_one_run()
    {
        var all = ScenarioFile.Parse("""
            { "scenarios": [
              { "id": "a", "title": "t", "setup": "s", "watch": "w", "replicas": 2, "routing": "kv-aware", "rounds": 3 },
              { "id": "b", "title": "t", "setup": "s", "watch": "w", "replicas": 2 },
              { "id": "c", "title": "t", "setup": "s", "watch": "w" }
            ] }
            """);
        Assert.Equal((2, SimRouting.KvAware, 3), (all[0].Replicas, all[0].Routing, all[0].Rounds));
        Assert.Equal((2, (SimRouting?)null, 1), (all[1].Replicas, all[1].Routing, all[1].Rounds));   // the page's routing then
        Assert.Equal((null, (SimRouting?)null, 1), (all[2].Replicas, all[2].Routing, all[2].Rounds));   // one engine when run
        Assert.Equal((600, 150), (all[2].OtherClientPromptTokens, all[2].OtherClientAnswerTokens));     // AIPerf-like, unless set
        // Replicas aren't a card setting: the spec is the card's either way.
        Assert.Equal(new SimSpec(), all[0].Apply(new SimSpec()));
    }

    [Fact]
    public async Task The_other_client_sends_the_prompts_and_answers_the_scenario_names()
    {
        using var c = new ObservatoryController(Options());
        var ct = TestContext.Current.CancellationToken;
        var s = c.Scenarios.Single(x => x.Id == "kv-pressure");
        Assert.Equal((4, 300, 600), (s.OtherClient, s.OtherClientPromptTokens, s.OtherClientAnswerTokens));
        var run = c.RunScenarioAsync(s, ct);
        var seen = new List<(int Prompt, int Max)>();
        var until = DateTime.UtcNow.AddSeconds(60);
        while (!run.IsCompleted && DateTime.UtcNow < until)
        {
            if (c.Simulator is { } sim)
                seen.AddRange(sim.Inspect(e => e.Running.Concat(e.WaitingRequests).Where(r => r.External).Select(r => (r.PromptTokens, r.MaxTokens)).ToList()));
            await Task.Delay(10, ct);
        }
        await run;
        Assert.NotEmpty(seen);
        // 300 tokens in, give or take the 10% the client varies them by; 600 out.
        Assert.All(seen, r => { Assert.InRange(r.Prompt, 270, 330); Assert.Equal(600, r.Max); });
        Assert.Equal(0, c.Simulator!.ExternalUsers);           // the other client stops with the scenario, as it was before
    }

    [Fact]
    public void The_two_router_scenarios_differ_in_the_routing_alone()
    {
        using var c = new ObservatoryController(Options());
        var rr = c.Scenarios.Single(s => s.Id == "two-replicas-round-robin");
        var kv = c.Scenarios.Single(s => s.Id == "two-replicas-kv-aware");
        Assert.Equal((2, SimRouting.RoundRobin), (rr.Replicas, rr.Routing));
        Assert.Equal((2, SimRouting.KvAware), (kv.Replicas, kv.Routing));
        Assert.Equal(rr with { Id = "", Title = "", Setup = "", Watch = "", Routing = null }, kv with { Id = "", Title = "", Setup = "", Watch = "", Routing = null });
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

    /// <summary>
    /// The two router scenarios run for real, through the controller, the agents and the simulated server's metrics:
    /// two replicas, every call routed, a series per engine, and KV-aware routing's hit rate clearly higher.
    /// </summary>
    [Fact]
    public async Task Two_replicas_with_KV_aware_routing_hit_the_cache_more_than_with_round_robin()
    {
        var rates = new Dictionary<string, (double[] Replica, double All, int Split)>();
        foreach (var id in new[] { "two-replicas-round-robin", "two-replicas-kv-aware" })
        {
            var (c, _, preemptions, _, _) = await Run(id);
            using (c)
            {
                var sim = c.Simulator!;
                Assert.Equal(2, sim.Replicas);
                Assert.Equal(12_000, sim.Spec.KvCapacityTokens);
                Assert.Equal(2, c.Hub.Server.Replicas);
                Assert.Equal(id.EndsWith("kv-aware", StringComparison.Ordinal) ? "kv-aware" : "round-robin", c.Hub.Server.Routing);
                var counters = sim.InspectReplicas(es => es.Select(e => (e.PrefixHits, e.PrefixQueries, e.PromptTokensTotal)).ToArray());
                Assert.All(counters, x => Assert.True(x.PromptTokensTotal > 0));          // both replicas served agents
                int split;
                lock (c.Hub.Sync)
                {
                    Assert.All(c.Hub.Lanes, l => Assert.NotNull(l.Replica));
                    split = c.Hub.Lanes.Count(l => l.ReplicasUsed == 3);
                }
                Assert.True(PumpMetrics(c), "the metrics never showed both engines");
                rates[id] = (counters.Select(x => x.PrefixHits / x.PrefixQueries).ToArray(), counters.Sum(x => x.PrefixHits) / counters.Sum(x => x.PrefixQueries), split);
            }
        }
        var rr = rates["two-replicas-round-robin"];
        var kv = rates["two-replicas-kv-aware"];
        string all = $"round-robin {rr.All:P1} ({rr.Replica[0]:P0} / {rr.Replica[1]:P0}, {rr.Split} split), KV-aware {kv.All:P1} ({kv.Replica[0]:P0} / {kv.Replica[1]:P0}, {kv.Split} split)";
        Assert.True(kv.All >= rr.All + 0.10, all);
        Assert.True(kv.Split < rr.Split, all);

        // The page's metrics carry each engine: what the KV meters' captions and the narration read.
        static bool PumpMetrics(ObservatoryController c)
        {
            for (int i = 0; i < 50; i++)
            {
                if (c.Hub.Metrics?.Engines is { Count: 2 } e && e.All(x => x.PrefixHitRate is > 0)) return true;
                Thread.Sleep(20);
            }
            return false;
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

        // A router scenario's replicas end with it too: the page's own choice (one engine) comes back.
        Assert.True(await c.PrepareScenarioAsync(c.Scenarios.Single(s => s.Id == "two-replicas-kv-aware"), ct));
        Assert.Equal(2, c.Simulator!.Replicas);
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        Assert.Equal(1, c.Simulator!.Replicas);
        Assert.Equal(1, c.Hub.Server.Replicas);
        Assert.Null(c.Hub.Server.Routing);
    }

    [Fact]
    public async Task The_page_can_pick_two_replicas_and_a_routing_policy_for_Simulated()
    {
        using var c = new ObservatoryController(Options());
        var ct = TestContext.Current.CancellationToken;
        c.SelectSimulatedReplicas(2, SimRouting.KvAware);
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        Assert.Equal((2, SimRouting.KvAware), (c.Simulator!.Replicas, c.Simulator.Routing));
        Assert.Equal((2, "kv-aware"), (c.Hub.Server.Replicas, c.Hub.Server.Routing));
        Assert.Contains("2 RTX 3070 replicas behind a KV-aware router", c.Hub.Server.Message);
        // A scenario that names no replicas runs one engine: its texts are written for one. The page's choice comes back after it.
        Assert.True(await c.PrepareScenarioAsync(c.Scenarios.Single(s => s.Id == "kv-pressure"), ct));
        Assert.Equal(1, c.Simulator!.Replicas);
        Assert.Equal(1, c.Hub.Server.Replicas);
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        Assert.Equal((2, SimRouting.KvAware), (c.Simulator!.Replicas, c.Simulator.Routing));
        c.SelectSimulatedReplicas(1, SimRouting.RoundRobin);
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        Assert.Equal(1, c.Simulator!.Replicas);
        Assert.Contains("one RTX 3070 replica", c.Hub.Server.Message);
    }
}
