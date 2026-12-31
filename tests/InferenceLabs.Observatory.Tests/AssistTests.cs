using InferenceLabs.Observatory;
using InferenceLabs.Observatory.Agent;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Narration;
using InferenceLabs.Observatory.Simulation;

namespace InferenceLabs.Observatory.Tests;

/// <summary>Assist mode: slow time for the simulator, and a "Now:" line that explains every moment.</summary>
public class AssistTests
{
    static Dictionary<string, double> V(params (string, double)[] kv) => kv.ToDictionary(p => p.Item1, p => p.Item2);

    [Fact]
    public void The_line_names_the_situation_and_its_reason()
    {
        var a = new AssistNarrator();
        Assert.StartsWith("Idle", a.Describe(V(), 0, 0));
        a.Reset();
        Assert.Contains("waiting for room in the KV cache (96% full)", a.Describe(V(("waiting", 3), ("kv", 96), ("running", 8)), 1, 10));
        // The simulator says why the next request waits; a real server doesn't, so the line names both causes.
        a.Reset();
        Assert.Contains("token budget is spent", a.Describe(V(("waiting", 5), ("kv", 40), ("running", 4), ("wait_reason", 1)), 1, 20));
        a.Reset();
        Assert.Contains("doesn't fit in the free blocks", a.Describe(V(("waiting", 5), ("kv", 75), ("running", 4), ("wait_reason", 2)), 1, 22));
        a.Reset();
        Assert.Contains("maximum number of sequences", a.Describe(V(("waiting", 5), ("kv", 30), ("running", 256), ("wait_reason", 3)), 1, 24));
        a.Reset();
        string either = a.Describe(V(("waiting", 5), ("kv", 75), ("running", 4), ("tokps", 300), ("prefill_tokps", 9000)), 1, 25);
        Assert.Contains("either each step's token budget", either);
        Assert.Contains("metrics don't say which", either);
        a.Reset();   // a replay of a simulated session: the recording, not the server, is what doesn't say
        Assert.Contains("This recording didn't keep which", a.Describe(V(("waiting", 5), ("kv", 75), ("running", 4), ("simulated", 1)), 1, 26));
        a.Reset();
        Assert.Contains("just arrived", a.Describe(V(("waiting", 1), ("kv", 30), ("running", 4), ("wait_reason", 5)), 1, 26.5));
        a.Reset();   // a prefill under way, before the counter credits it
        Assert.StartsWith("Prefill: the engine is computing a prompt", a.Describe(V(("running", 4), ("prefill_now", 1), ("tokps", 300)), 1, 27));
        a.Reset();
        string prefill = a.Describe(V(("running", 4), ("prefill_tokps", 12000), ("hit", 75), ("tokps", 300)), 1, 30);
        Assert.StartsWith("Prefill", prefill);
        Assert.Contains("3,000 new prompt tokens/s", prefill);   // the cached three quarters aren't computed
        a.Reset();
        string decode = a.Describe(V(("running", 4), ("tokps", 900), ("itl_ms", 4.4), ("floor_ms", 2.68), ("bandwidth_gbs", 448), ("fixed_ms", 1.05)), 1, 40);
        Assert.Contains("4 sequences share each step", decode);
        Assert.Contains("2.68 ms at 448 GB/s", decode);
        Assert.Contains("1.1 ms of fixed cost", decode);
        a.Reset();
        // A model Observe can't size (NaN floor): what a step reads, with no number made up for it.
        string unsized = a.Describe(V(("running", 4), ("tokps", 900), ("itl_ms", 9.9), ("floor_ms", double.NaN), ("bandwidth_gbs", 448), ("fixed_ms", 1.05)), 1, 45);
        Assert.Contains("all the weights plus about 1.1 ms of fixed cost", unsized);
        Assert.DoesNotContain("0.00 ms", unsized);
        a.Reset();
        Assert.Contains("3 agents are running a tool", a.Describe(V(("lanes_tool", 3), ("agents", 4)), 1, 50));
        a.Reset();
        Assert.StartsWith("The run is over", a.Describe(V(("agents", 4), ("lanes_done", 4)), 1, 60));
    }

    /// <summary>Two replicas: each steps on its own GPU, and the queue's reason is the longer queue's, never "one step
    /// serves all of them".</summary>
    [Fact]
    public void With_two_replicas_the_line_speaks_of_each_replicas_own_step_and_queue()
    {
        var a = new AssistNarrator();
        (string, double)[] two = [("replicas", 2), ("tokps", 900), ("itl_ms", 4.4), ("floor_ms", 2.68), ("bandwidth_gbs", 448), ("fixed_ms", 1.05)];
        string decode = a.Describe(V([.. two, ("running", 7), ("replica_one_running", 4), ("replica_two_running", 3)]), 1, 0);
        Assert.StartsWith("Decode on two replicas, 4 and 3 sequences: each replica's step reads", decode);
        Assert.DoesNotContain("share each step", decode);
        a.Reset();
        string idle = a.Describe(V([.. two, ("running", 3), ("replica_one_running", 0), ("replica_two_running", 3)]), 1, 0);
        Assert.StartsWith("Decode: all 3 sequences on replica 2, the other idle.", idle);
        a.Reset();
        // A replay may carry no per-replica counts: the total, still per replica's own step.
        Assert.StartsWith("Decode on two replicas, 7 sequences in all:", a.Describe(V([.. two, ("running", 7)]), 1, 0));
        a.Reset();
        string kv = a.Describe(V([.. two, ("running", 8), ("waiting", 5), ("kv", 96), ("wait_reason", 2)]), 1, 0);
        Assert.StartsWith("5 requests waiting on the two replicas. The longer queue's next request waits for room in its replica's KV cache", kv);
        a.Reset();
        Assert.StartsWith("Preemption: a replica's KV cache ran out of blocks", a.Describe(V([.. two, ("running", 8), ("waiting", 2), ("wait_reason", 4)]), 1, 0));
        a.Reset();
        // One replica (the default when nothing says otherwise): the one-engine line.
        Assert.Contains("4 sequences share each step", a.Describe(V(("running", 4), ("tokps", 900), ("itl_ms", 4.4)), 1, 0));
    }

    [Fact]
    public void A_preemption_is_explained_for_a_few_seconds_then_the_line_moves_on()
    {
        var a = new AssistNarrator();
        a.Describe(V(("preemptions", 0), ("running", 4), ("waiting", 2), ("kv", 100)), hubNow: 10, wall: 0);
        Assert.StartsWith("Preemption", a.Describe(V(("preemptions", 1), ("running", 4), ("waiting", 2), ("kv", 100)), hubNow: 10.1, wall: 0.5));
        Assert.StartsWith("Preemption", a.Describe(V(("preemptions", 1), ("running", 4), ("waiting", 2), ("kv", 100)), hubNow: 10.5, wall: 1.5));   // held to be read
        Assert.Contains("waiting for room", a.Describe(V(("preemptions", 1), ("running", 4), ("waiting", 2), ("kv", 100)), hubNow: 11, wall: 4));
    }

    [Fact]
    public void The_line_holds_its_numbers_for_a_moment_unless_the_situation_changes()
    {
        var a = new AssistNarrator();
        string first = a.Describe(V(("running", 4), ("itl_ms", 4.4), ("floor_ms", 2.68), ("bandwidth_gbs", 448)), 1, 0);
        Assert.Equal(first, a.Describe(V(("running", 5), ("itl_ms", 4.9), ("floor_ms", 2.68), ("bandwidth_gbs", 448)), 1.1, 1));
        Assert.NotEqual(first, a.Describe(V(("running", 5), ("itl_ms", 4.9), ("floor_ms", 2.68), ("bandwidth_gbs", 448)), 1.2, AssistNarrator.HoldSeconds + 0.1));
        Assert.StartsWith("Idle", a.Describe(V(), 1.3, AssistNarrator.HoldSeconds + 0.2));    // a new situation shows at once
    }

    [Fact]
    public async Task Slow_time_slows_the_simulator_and_the_tool_and_Live_runs_in_real_time()
    {
        using var c = new ObservatoryController(new ObservatoryOptions
        {
            UseNvidiaSmi = false, Endpoint = "http://127.0.0.1:1", ContentFolder = NarrationTests.ContentFolder(),
            Agent = new DemoAgentOptions { ToolDelay = TimeSpan.FromMilliseconds(200) },
        });
        var ct = TestContext.Current.CancellationToken;
        c.SetSimulatedSpeed(0.1);
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        Assert.Equal(0.1, c.Hub.Clock.Speed, 6);
        double hub0 = c.Hub.Now;
        await Task.Delay(500, ct);
        Assert.InRange(c.Hub.Now - hub0, 0.02, 0.1);              // half a second of wall time is about 0.05 s simulated
        c.SetSimulatedSpeed(1);
        Assert.Equal(1, c.Hub.Clock.Speed, 6);
        c.SetSimulatedSpeed(0.25);
        // Live falls back to the simulator here (nothing answers), which keeps the chosen slow time.
        await c.ConnectAsync(ct: ct);
        Assert.Equal(0.25, c.Hub.Clock.Speed, 6);
    }

    [Fact]
    public void A_failed_poll_is_not_taken_for_a_preemption()
    {
        var a = new AssistNarrator();
        Assert.DoesNotContain("Preemption", a.Describe(V(("running", 4), ("kv", 90), ("preemptions", 3)), 1.0, 0));
        Assert.DoesNotContain("Preemption", a.Describe(V(("running", 4), ("kv", 90), ("preemptions", double.NaN)), 1.1, 10));
        Assert.DoesNotContain("Preemption", a.Describe(V(("running", 4), ("kv", 90), ("preemptions", 3)), 1.2, 20));   // the same 3
        Assert.StartsWith("Preemption", a.Describe(V(("running", 4), ("kv", 90), ("preemptions", 4)), 1.3, 30));         // a new one
    }

    [Fact]
    public async Task Assist_turns_narration_on_and_fills_the_line_during_a_run()
    {
        using var c = new ObservatoryController(new ObservatoryOptions
        {
            UseNvidiaSmi = false, Mode = ObservatoryMode.Simulated, ContentFolder = NarrationTests.ContentFolder(),
            MetricsInterval = TimeSpan.FromMilliseconds(100),
            Agent = new DemoAgentOptions { ToolDelay = TimeSpan.FromMilliseconds(60) },
        });
        var ct = TestContext.Current.CancellationToken;
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        Assert.Null(c.AssistText);
        c.Assist = true;
        Assert.True(c.Narrate);
        var seen = new HashSet<string>();
        var run = c.RunAgentsAsync(4);
        while (!run.IsCompleted) { if (c.AssistText is { } t) seen.Add(t.Split(':')[0].Split(' ')[0]); await Task.Delay(20, ct); }
        await Task.Delay(400, ct);
        if (c.AssistText is { } last) seen.Add(last.Split(':')[0].Split(' ')[0]);
        Assert.True(seen.Count >= 2, "lines seen: " + string.Join(" | ", seen));
        c.Assist = false;
        Assert.Null(c.AssistText);
    }

    [Fact]
    public void A_big_card_running_a_small_model_draws_less_of_its_power_and_desktop_cards_start_from_the_3070s_cache()
    {
        var h100 = SimSpec.ForCard("H100 SXM", 3350, 80, 700, 989);
        Assert.InRange(h100.WeightsShare, 0.24, 0.27);
        Assert.InRange(new SimSpec().WeightsShare, 0.71, 0.73);
        // An imaginary desktop card with 24 GB: the 3070's 20,000 tokens plus 90% of the extra 16 GiB.
        var desk = SimSpec.ForCard("Desk 24", 1008, 24, 450, 165, desktop: true);
        double expected = (new SimSpec().KvReservedBytes + 16.0 * 1024 * 1024 * 1024 * 0.9) / new SimSpec().KvBytesPerToken;
        Assert.InRange(desk.KvCapacityTokens, expected - 16, expected);
        var desk8 = SimSpec.ForCard("Desk 8", 448, 8, 220, 40.6, desktop: true);
        Assert.Equal(new SimSpec().KvCapacityTokens, desk8.KvCapacityTokens);
    }

    [Fact]
    public async Task Power_at_full_load_follows_the_share_of_the_step_that_reads_memory()
    {
        double t = 0;
        double Power(SimSpec s)
        {
            using var b = new SimulatedBackend(s, () => t, startDriver: false);
            t = 0; b.SampleGpu(0);
            var hashes = Enumerable.Range(1, 25).Select(i => (ulong)i * 7919UL).ToArray();
            b.Inspect(e => e.Submit(400, hashes, 4000, _ => " x", new NullSink(), 0));
            t = 1; b.AdvanceTo(1);
            return b.SampleGpu(1).PowerW ?? 0;
        }
        double p3070 = Power(new SimSpec()), pH100 = Power(SimSpec.ForCard("H100 SXM", 3350, 80, 700, 989));
        Assert.InRange(p3070, 150, 200);                           // the curve the 3070 was fitted on
        Assert.InRange(pH100, 150, 330);                           // not the 595 W of 0.85 × 700 W
        await Task.CompletedTask;
    }

    [Fact]
    public async Task The_simulator_says_why_requests_wait_and_Assist_never_guesses_there()
    {
        // KV pressure: the next prompt doesn't fit in the free blocks. One long prompt: it holds the token budget.
        foreach (var (id, expected) in new[] { ("kv-pressure", WaitReason.Blocks), ("long-prompt", WaitReason.Budget) })
        {
            using var c = new ObservatoryController(new ObservatoryOptions
            {
                UseNvidiaSmi = false, ContentFolder = NarrationTests.ContentFolder(), ScenarioLead = TimeSpan.Zero,
                MetricsInterval = TimeSpan.FromMilliseconds(100),
                Agent = new DemoAgentOptions { ToolDelay = TimeSpan.FromMilliseconds(60) },
            });
            var ct = TestContext.Current.CancellationToken;
            c.Assist = true;
            var seen = new HashSet<WaitReason>();
            var lines = new HashSet<string>();
            var run = c.RunScenarioAsync(c.Scenarios.Single(s => s.Id == id), ct);
            var until = DateTime.UtcNow.AddSeconds(60);
            while (!run.IsCompleted && DateTime.UtcNow < until)
            {
                if (c.Simulator is { } sim) seen.Add(sim.Inspect(e => e.HeadWaitReason));
                if (c.AssistText is { } t) lines.Add(t);
                await Task.Delay(5, ct);
            }
            await run;
            Assert.Contains(expected, seen);
            Assert.DoesNotContain(lines, l => l.Contains("don't say which"));   // the simulator knows
            Assert.NotNull(c.Hub.SimWaitReason);
        }
    }

    sealed class NullSink : ISimSink
    {
        public void OnToken(SimRequest request, string text, double at) { }
        public void OnFinished(SimRequest request, string reason, double at) { }
    }
}
