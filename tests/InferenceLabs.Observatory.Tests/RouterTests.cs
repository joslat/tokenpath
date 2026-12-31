using InferenceLabs.Observatory.Agent;
using InferenceLabs.Observatory.Simulation;
using InferenceLabs.Observatory.Sources;

namespace InferenceLabs.Observatory.Tests;

/// <summary>
/// The router in front of two simulated replicas (Lab 7's KV-aware routing): the demo agents' real prompts go through
/// <see cref="SimRouter"/> to real <see cref="SimEngine"/>s, so the hit rates come from what each replica's cache holds.
/// </summary>
public class RouterTests
{
    /// <summary>
    /// What a run of the agents left behind: the engines, each replica's prefix-cache counters, where each agent's
    /// calls went, and how many calls found their agent's own prompt (the plan prompt) cached on the replica they were
    /// sent to, at the moment they were routed.
    /// </summary>
    public sealed record FleetRun(SimEngine[] Engines, double[] Hits, double[] Queries, HashSet<int>[] AgentReplicas, double[] Preemptions, int Calls, int FoundPrompt)
    {
        public double HitRate => Hits.Sum() / Queries.Sum();
        public double ReplicaHitRate(int r) => Hits[r] / Queries[r];
        /// <summary>Agents whose calls landed on more than one replica.</summary>
        public int SplitAgents => AgentReplicas.Count(s => s.Count > 1);
    }

    sealed class Sink : ISimSink
    {
        public readonly Dictionary<SimRequest, double> Finished = [];
        public void OnToken(SimRequest request, string text, double at) { }
        public void OnFinished(SimRequest request, string reason, double at) => Finished[request] = at;
    }

    /// <summary>
    /// The demo agents' traffic on the simulator's own clock, deterministic: every agent sends its plan at once, waits
    /// for it to finish, pauses <paramref name="toolSeconds"/> for the tool, sends its answer (which starts with the plan
    /// prompt), and does it all again <paramref name="rounds"/> times. The prompts and outputs are the ones Simulated
    /// mode serves, so each agent's prompts are the same every round.
    /// </summary>
    public static FleetRun Run(SimSpec spec, int replicas, SimRouting routing, int agents, int rounds, double toolSeconds = 0.06)
    {
        var engines = Enumerable.Range(0, replicas).Select(_ => new SimEngine(spec)).ToArray();
        var router = new SimRouter(routing);
        var sink = new Sink();
        var used = Enumerable.Range(0, agents).Select(_ => new HashSet<int>()).ToArray();
        var system = new ChatMessage("system", AgentScript.SystemPrompt);
        int calls = 0, found = 0;

        SimRequest Send(int agent, List<ChatMessage> messages, int maxTokens, double at)
        {
            var request = new ChatRequest(spec.Model, messages, maxTokens);
            var (tokens, hashes) = PseudoTokenizer.Blocks(PseudoTokenizer.Render(messages), spec.BlockSize);
            var pieces = SimulatedBackend.Writer.For(request);
            int r = router.Pick(engines, hashes);
            used[agent].Add(r);
            calls++;
            var own = PlanBlocks(agent, spec.BlockSize);
            if (engines[r].CachedPrefixBlocks(own) == own.Length) found++;
            return engines[r].Submit(tokens, hashes, maxTokens, i => i < pieces.Count ? pieces[i] : null, sink, at);
        }

        double t = 0;
        for (int round = 0; round < rounds; round++)
        {
            // Plan → tool → answer, per agent, as a small state machine on the shared clock.
            var plan = new SimRequest?[agents];
            var answer = new SimRequest?[agents];
            var toolUntil = new double?[agents];
            var task = Enumerable.Range(0, agents).Select(a => new ChatMessage("user", AgentScript.PlanUserMessage(a))).ToArray();
            for (int a = 0; a < agents; a++) plan[a] = Send(a, [system, task[a]], AgentScript.PlanMaxTokens, t);
            while (answer.Any(x => x is null || !sink.Finished.ContainsKey(x)))
            {
                t += 0.002;
                foreach (var e in engines) e.AdvanceTo(t);
                for (int a = 0; a < agents; a++)
                {
                    if (answer[a] is not null) continue;
                    if (toolUntil[a] is null && sink.Finished.ContainsKey(plan[a]!)) toolUntil[a] = t + toolSeconds;
                    if (toolUntil[a] is double until && t >= until)
                    {
                        string planText = string.Concat(SimulatedBackend.Writer.For(new ChatRequest(spec.Model, [system, task[a]], AgentScript.PlanMaxTokens)).Take(plan[a]!.Generated));
                        var result = AgentScript.Analyse(AgentScript.CaseLog(a));
                        answer[a] = Send(a, [system, task[a], new ChatMessage("assistant", planText), new ChatMessage("user", AgentScript.AnswerUserMessage(result.ToString()))],
                            AgentScript.AnswerMaxTokens, t);
                    }
                }
                Assert.True(t < 600, "the agents never finished");
            }
        }
        return new FleetRun(engines, engines.Select(e => e.PrefixHits).ToArray(), engines.Select(e => e.PrefixQueries).ToArray(), used,
            engines.Select(e => e.Preemptions).ToArray(), calls, found);
    }

    /// <summary>The plan prompt's blocks for an agent: what its answer and its next turn start with.</summary>
    static ulong[] PlanBlocks(int agent, int blockSize) =>
        PseudoTokenizer.Blocks(PseudoTokenizer.Render([new ChatMessage("system", AgentScript.SystemPrompt), new ChatMessage("user", AgentScript.PlanUserMessage(agent))]), blockSize).BlockHashes;

    static SimEngine Engine(int kvTokens = 20_000) => new(new SimSpec() with { KvCapacityTokens = kvTokens });

    static readonly Func<int, string?> Forever = _ => " x";

    sealed class NoSink : ISimSink
    {
        public void OnToken(SimRequest request, string text, double at) { }
        public void OnFinished(SimRequest request, string reason, double at) { }
    }

    /// <summary>Prefill a prompt on an engine to the end, so its blocks are in the prefix cache.</summary>
    static void Cache(SimEngine e, ulong[] hashes)
    {
        double t = e.Now;
        e.Submit(hashes.Length * 16, hashes, 1, Forever, new NoSink(), t);
        for (int i = 0; i < 2000 && e.HasWork; i++) e.AdvanceTo(t += 0.005);
        Assert.False(e.HasWork);
    }

    [Fact]
    public void Round_robin_takes_the_replicas_in_turn_whatever_their_caches_hold()
    {
        var engines = new[] { Engine(), Engine() };
        var plan = PlanBlocks(0, 16);
        Cache(engines[1], plan);                           // replica 2 holds agent 1's prompt
        var router = new SimRouter(SimRouting.RoundRobin);
        Assert.Equal([0, 1, 0, 1, 0], Enumerable.Range(0, 5).Select(_ => router.Pick(engines, plan)));
        Assert.Equal(0, new SimRouter(SimRouting.KvAware).Pick([engines[0]], plan));   // one replica: nothing to pick
    }

    [Fact]
    public void KV_aware_routing_picks_the_longest_cached_prefix_then_the_less_busy_replica_and_guards_the_load()
    {
        var engines = new[] { Engine(), Engine() };
        var router = new SimRouter(SimRouting.KvAware);
        var a = PlanBlocks(0, 16);
        var b = PlanBlocks(1, 16);
        // Nothing cached anywhere: a tie, so the less busy replica; with equal load, the first.
        Assert.Equal(0, router.Pick(engines, a));
        engines[0].Submit(16, [123UL], 50, Forever, new NoSink(), 0);
        Assert.Equal(1, router.Pick(engines, a));

        // Replica 2 caches agent 1's prompt: agent 1 goes there even though it is now the busier one.
        var fresh = new[] { Engine(), Engine() };
        Cache(fresh[1], a);
        Assert.Equal(a.Length, fresh[1].CachedPrefixBlocks(a));
        Assert.True(fresh[0].CachedPrefixBlocks(b) == 0 && fresh[1].CachedPrefixBlocks(b) > 0, "agent 2 shares only the system prompt with agent 1");
        for (int i = 0; i < SimRouter.MaxImbalance; i++) fresh[1].Submit(16, [(ulong)(900 + i)], 50, Forever, new NoSink(), fresh[1].Now);
        Assert.Equal(1, router.Pick(fresh, a));
        // Agent 2's prompt shares the system prompt with what replica 2 holds: still the longer match there.
        Assert.Equal(1, router.Pick(fresh, b));
        // One more request on replica 2 and it holds more than MaxImbalance beyond replica 1: the guard sends it to replica 1.
        fresh[1].Submit(16, [999UL], 50, Forever, new NoSink(), fresh[1].Now);
        Assert.Equal(0, router.Pick(fresh, a));

        // With prefix caching off nothing is cached, so KV-aware routing is load balancing: a replica that has just
        // served agent 1's prompt holds nothing to match, and the less busy replica wins.
        var spec = new SimSpec() with { PrefixCaching = false };
        var off = new[] { new SimEngine(spec), new SimEngine(spec) };
        Cache(off[0], a);
        Assert.Equal(0, off[0].CachedPrefixBlocks(a));
        off[0].Submit(16, [777UL], 50, Forever, new NoSink(), off[0].Now);
        Assert.Equal(1, router.Pick(off, a));
    }

    static ObserveScenario Scenario(string id) =>
        ScenarioFile.Load(Path.Combine(NarrationTests.ContentFolder(), "scenarios.json")).Single(s => s.Id == id);

    /// <summary>
    /// The shipped scenarios' settings (12,000 KV tokens per replica, 16 agents, three rounds), driven deterministically.
    /// Round-robin spreads the agents: most have calls on both replicas, so about half the calls land where the agent's
    /// prompt isn't cached and prefill it again, and the copy pushes other prompts out (12,000 tokens can't hold every
    /// agent twice). KV-aware routing keeps each agent on one replica, that half of the agents fits, and the hit rate is
    /// far higher on both replicas. The numbers come from the engines' own prefix-cache counters.
    /// </summary>
    [Fact]
    public void In_the_tight_cache_scenario_KV_aware_routing_keeps_agents_together_and_hits_far_more()
    {
        var rrScenario = Scenario("two-replicas-round-robin");
        var kvScenario = Scenario("two-replicas-kv-aware");
        var spec = rrScenario.Apply(new SimSpec());
        Assert.Equal(spec, kvScenario.Apply(new SimSpec()));
        int agents = rrScenario.Agents, rounds = rrScenario.Rounds;
        var rr = Run(spec, 2, rrScenario.Routing!.Value, agents, rounds);
        var kv = Run(spec, 2, kvScenario.Routing!.Value, agents, rounds);

        // Where the calls went.
        Assert.True(rr.SplitAgents >= agents / 2, $"round-robin: only {rr.SplitAgents} of {agents} agents had calls on both replicas");
        Assert.True(kv.SplitAgents <= 1, $"KV-aware: {kv.SplitAgents} agents had calls on both replicas");
        Assert.All(Enumerable.Range(0, 2), r => Assert.Contains(kv.AgentReplicas, s => s.Contains(r)));   // both replicas get agents

        // Whether a call found its agent's prompt where it was sent: KV-aware routing finds it on every call but each
        // agent's first; round-robin finds it far less often. And what the caches hold at the end: under KV-aware
        // routing each prompt on exactly the replica its agent stayed on.
        Assert.True(kv.FoundPrompt >= kv.Calls - agents, $"KV-aware: {kv.FoundPrompt} of {kv.Calls} calls found their prompt");
        Assert.True(rr.FoundPrompt <= kv.FoundPrompt * 0.75, $"round-robin: {rr.FoundPrompt} of {rr.Calls} calls found their prompt, KV-aware {kv.FoundPrompt}");
        Assert.All(Enumerable.Range(0, agents), a => Assert.Equal(1, Holding(kv, a, spec)));

        // The hit rate: clearly higher with KV-aware routing, on each replica.
        Assert.True(kv.HitRate >= rr.HitRate + 0.15, $"hit rate KV-aware {kv.HitRate:P1}, round-robin {rr.HitRate:P1}");
        for (int r = 0; r < 2; r++)
            Assert.True(kv.ReplicaHitRate(r) > rr.ReplicaHitRate(0) && kv.ReplicaHitRate(r) > rr.ReplicaHitRate(1),
                $"replica {r + 1}: KV-aware {kv.ReplicaHitRate(r):P1}, round-robin {rr.ReplicaHitRate(0):P1} / {rr.ReplicaHitRate(1):P1}");
        Assert.Equal(0, kv.Preemptions.Sum());
    }

    /// <summary>Replicas whose cache holds an agent's whole plan prompt now.</summary>
    static int Holding(FleetRun run, int agent, SimSpec spec)
    {
        var own = PlanBlocks(agent, spec.BlockSize);
        return run.Engines.Count(e => e.CachedPrefixBlocks(own) == own.Length);
    }

    /// <summary>
    /// With room for every prompt on each replica (20,000 tokens each), round-robin leaves the prompt of every agent it
    /// split on both replicas: each cache holds what the other does. It costs memory, not hits, so the policies come
    /// close: the difference in the tight scenario is the cache's size.
    /// </summary>
    [Fact]
    public void With_room_for_every_prompt_round_robin_caches_split_agents_twice_and_the_policies_come_close()
    {
        var spec = new SimSpec();
        var rr = Run(spec, 2, SimRouting.RoundRobin, 16, 3);
        var kv = Run(spec, 2, SimRouting.KvAware, 16, 3);
        Assert.True(rr.SplitAgents > 0);
        Assert.All(Enumerable.Range(0, 16).Where(a => rr.AgentReplicas[a].Count == 2), a => Assert.Equal(2, Holding(rr, a, spec)));
        Assert.All(Enumerable.Range(0, 16), a => Assert.Equal(1, Holding(kv, a, spec)));
        Assert.True(kv.HitRate >= rr.HitRate, $"KV-aware {kv.HitRate:P1}, round-robin {rr.HitRate:P1}");
        Assert.True(kv.HitRate - rr.HitRate < 0.08, $"KV-aware {kv.HitRate:P1}, round-robin {rr.HitRate:P1}");
    }

    [Fact]
    public async Task The_metrics_carry_a_series_per_replica_and_the_reader_keeps_them()
    {
        var ct = TestContext.Current.CancellationToken;
        using var backend = new SimulatedBackend(null, () => 0, startDriver: false, replicas: 2, routing: SimRouting.KvAware);
        Assert.Equal(2, backend.Replicas);
        // Two random prompts: no cache to prefer, so the less busy replica takes the second.
        backend.SubmitExternalOnce(800, 4);
        backend.SubmitExternalOnce(800, 4);
        Assert.Equal([1, 1], backend.InspectReplicas(es => es.Select(e => e.Load).ToArray()));
        var (text, path) = (await backend.FetchAsync(ct))!.Value;
        var snapshot = VllmMetrics.Read(PrometheusText.Parse(text), 1, path, "Qwen/Qwen3-0.6B");
        Assert.NotNull(snapshot.Engines);
        Assert.Equal(["0", "1"], snapshot.Engines!.Select(e => e.Engine));
        // The server's total is the engines' sum; the KV blocks too, while each engine keeps its own.
        int blocks = new SimSpec().KvCapacityTokens / 16;
        Assert.Equal(2 * blocks, snapshot.NumGpuBlocks);
        Assert.All(snapshot.Engines, e => Assert.Equal(blocks, e.NumGpuBlocks));
        // Each family is announced once, with a series per engine.
        Assert.Single(text.Split('\n'), l => l == "# TYPE vllm:num_requests_running gauge");
        Assert.Contains("vllm:num_requests_running{engine=\"1\",model_name=\"Qwen/Qwen3-0.6B\"} 0.0", text);

        // One engine: no per-engine list, as before.
        using var one = new SimulatedBackend(null, () => 0, startDriver: false);
        var (t1, p1) = (await one.FetchAsync(ct))!.Value;
        Assert.Null(VllmMetrics.Read(PrometheusText.Parse(t1), 1, p1, "Qwen/Qwen3-0.6B").Engines);
        Assert.DoesNotContain("engine=\"1\"", t1);
    }
}
