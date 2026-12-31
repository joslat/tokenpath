using InferenceLabs.Observatory.Simulation;
using InferenceLabs.Observatory.Sources;

namespace InferenceLabs.Observatory.Tests;

public class SimulatorTests
{
    sealed class CountingSink : ISimSink
    {
        public int Tokens;
        public readonly Dictionary<long, string> Finished = [];
        public void OnToken(SimRequest request, string text, double at) => Tokens++;
        public void OnFinished(SimRequest request, string reason, double at) => Finished[request.Id] = reason;
    }

    static readonly Func<int, string?> Forever = _ => " x";

    /// <summary>Unique block hashes, so nothing is shared (no prefix hits).</summary>
    static ulong[] Unique(int tokens, ulong salt) => Enumerable.Range(0, tokens / 16).Select(i => salt * 1_000_003UL + (ulong)i + 1).ToArray();

    static void RunToEnd(SimEngine e, Action? everyStep = null, double limit = 120)
    {
        double t = e.Now;
        while (e.HasWork && t < limit)
        {
            t += 0.005;
            e.AdvanceTo(t);
            everyStep?.Invoke();
        }
        Assert.False(e.HasWork, "the simulator never drained its work");
    }

    /// <summary>
    /// Lab 11's optional step: Qwen3-0.6B on the RTX 3070, one random prompt at a time, the median of three tries,
    /// measured at the client: the simulator's time outside the engine (the HTTP request, the API server) is in it.
    /// </summary>
    [Theory]
    [InlineData(512, 26.7)]
    [InlineData(2048, 87.5)]
    [InlineData(8192, 477.3)]
    [InlineData(15000, 1182.6)]
    public void One_prompt_alone_takes_what_Lab_11_measured_on_the_3070(int tokens, double measuredMs)
    {
        var e = new SimEngine();
        var r = e.Submit(tokens, Unique(tokens, 3), 1, Forever, new CountingSink(), 0);
        RunToEnd(e);
        double ms = (r.FirstTokenAt!.Value - r.ArrivedAt) * 1000;
        Assert.InRange(ms, measuredMs * 0.9, measuredMs * 1.1);
    }

    /// <summary>
    /// The same cached prompt sent as chat messages and as token ids, on the RTX 3070 with vLLM 0.19.1: the chat path
    /// added 3.4 ms at 206 tokens and 11.7 ms at 5,426 (the median of twelve pairs each). The simulator adds its fit.
    /// </summary>
    [Theory]
    [InlineData(206, 3.4)]
    [InlineData(1676, 5.5)]
    [InlineData(5426, 11.7)]
    public void A_chat_request_spends_what_the_chat_template_and_tokenizing_cost_on_top(int tokens, double measuredMs)
    {
        double First(bool chat)
        {
            var e = new SimEngine();
            var hashes = Unique(tokens, 9);
            var warm = e.Submit(tokens, hashes, 1, Forever, new CountingSink(), 0);   // fills the prefix cache
            RunToEnd(e);
            double at = e.Now + 1;
            var r = e.Submit(tokens, hashes, 1, Forever, new CountingSink(), at, chat: chat);
            RunToEnd(e);
            Assert.True(r.CachedTokens > 0);
            return r.FirstTokenAt!.Value - at;
        }
        double gapMs = (First(chat: true) - First(chat: false)) * 1000;
        Assert.InRange(gapMs, measuredMs * 0.8, measuredMs * 1.25);
    }

    [Fact]
    public void Time_in_the_API_server_is_not_counted_as_waiting_for_a_chat_request_either()
    {
        var e = new SimEngine();
        var sink = new CountingSink();
        e.Submit(12_000, Unique(12_000, 5), 1, Forever, sink, 0);
        e.AdvanceTo(0.05);
        var r = e.Submit(4000, Unique(4000, 6), 1, Forever, sink, 0.1, chat: true);
        double api = e.Spec.ApiSeconds(4000, chat: true);
        Assert.Equal(0.008 + 0.00295 + 4000 * 1.55e-6, api, 9);
        e.AdvanceTo(0.1 + api - 0.0005);
        Assert.Equal(0, e.WaitingCount);
        e.AdvanceTo(0.1 + api + 0.0005);
        Assert.Equal(1, e.WaitingCount);
        Assert.True(r.Chat);
    }

    [Fact]
    public void A_request_counts_as_waiting_once_past_the_API_server_even_while_a_long_step_runs()
    {
        var e = new SimEngine();
        var sink = new CountingSink();
        e.Submit(12_000, Unique(12_000, 5), 1, Forever, sink, 0);
        e.AdvanceTo(0.05);                                    // the long prompt's first chunk is running
        e.Submit(500, Unique(500, 6), 1, Forever, sink, 0.1);
        e.AdvanceTo(0.105);
        Assert.Equal(0, e.WaitingCount);                      // still in the HTTP request and the API server
        e.AdvanceTo(0.110);
        Assert.Equal(1, e.WaitingCount);                      // in vLLM's queue now, though a step is still running
        RunToEnd(e);
        Assert.Equal(2, sink.Finished.Count);
    }

    [Fact]
    public void A_cached_prefix_saves_its_compute_but_still_counts_in_attention()
    {
        var s = new SimSpec();
        // 1,000 new tokens after 9,000 of context cost more than the same 1,000 at the start of a prompt.
        Assert.True(s.PrefillSeconds(9_000, 1_000) > s.PrefillSeconds(0, 1_000) * 1.5);
        // Chunks add up to the whole: attention is (o + n)² − o² per chunk.
        Assert.Equal(s.PrefillSeconds(0, 6_000), s.PrefillSeconds(0, 2_048) + s.PrefillSeconds(2_048, 2_048) + s.PrefillSeconds(4_096, 1_904), 12);
    }

    [Fact]
    public void TokensAreConserved()
    {
        var e = new SimEngine();
        var sink = new CountingSink();
        var reqs = Enumerable.Range(0, 12).Select(i => e.Submit(300 + 50 * i, Unique(300 + 50 * i, (ulong)i), 20 + 7 * i, Forever, sink, 0)).ToList();
        RunToEnd(e);
        int expected = reqs.Sum(r => r.MaxTokens);
        Assert.Equal(expected, reqs.Sum(r => r.Generated));
        Assert.Equal(expected, sink.Tokens);
        Assert.Equal(expected, e.GenerationTokens);
        Assert.All(reqs, r => Assert.Equal("length", sink.Finished[r.Id]));
        Assert.Equal(0, e.UsedBlocks);                           // finished: cached blocks stay, but unreferenced (free)
        // The Prometheus text says the same as the engine.
        var m = VllmMetrics.Read(PrometheusText.Parse(e.RenderPrometheus()), 0);
        Assert.Equal(expected, m.GenerationTokens);
        Assert.Equal(12, m.RequestSuccess);
        Assert.Equal(0, m.Running);
        Assert.Equal(0, m.Waiting);
        Assert.Equal(e.Spec.KvBlocks, m.NumGpuBlocks);
    }

    [Fact]
    public void AStopTextEndsEarlyWithStop()
    {
        var e = new SimEngine();
        var sink = new CountingSink();
        var r = e.Submit(100, Unique(100, 1), 50, i => i < 5 ? " y" : null, sink, 0);
        RunToEnd(e);
        Assert.Equal(5, r.Generated);
        Assert.Equal("stop", sink.Finished[r.Id]);
    }

    [Fact]
    public void AQueueAppearsWhenTheKvCacheIsFull()
    {
        var spec = new SimSpec { KvCapacityTokens = 2_000 };     // 125 blocks
        var e = new SimEngine(spec);
        var sink = new CountingSink();
        var reqs = Enumerable.Range(0, 8).Select(i => e.Submit(600, Unique(600, (ulong)i + 10), 100, Forever, sink, 0)).ToList();
        int maxWaiting = 0, maxRunning = 0;
        RunToEnd(e, () =>
        {
            maxWaiting = Math.Max(maxWaiting, e.WaitingCount);
            maxRunning = Math.Max(maxRunning, e.RunningCount);
            Assert.InRange(e.UsedBlocks, 0, e.TotalBlocks);
            Assert.True(e.KvUsage <= 1.0 + 1e-9);
        });
        Assert.True(maxWaiting >= 4, $"expected a queue, saw at most {maxWaiting} waiting");
        Assert.InRange(maxRunning, 1, 3);                          // 3 × 700 tokens do not fit in 2,000
        Assert.Equal(8 * 100, (int)e.GenerationTokens);
        Assert.All(reqs, r => Assert.Equal(100, r.Generated));
        // Later requests waited for room: their TTFT is far above the first one's.
        Assert.True(reqs[^1].FirstTokenAt - reqs[^1].ArrivedAt > 5 * (reqs[0].FirstTokenAt - reqs[0].ArrivedAt));
    }

    [Fact]
    public void DecodeStepAndItlGrowWithTheBatch()
    {
        var e0 = new SimEngine();
        double one = e0.DecodeStepSeconds([1000]);
        double sixteen = e0.DecodeStepSeconds(Enumerable.Repeat(1000, 16));
        Assert.True(sixteen > one);
        // The floor: one step reads all the weights once (1.2 GB at 448 GB/s ≈ 2.7 ms) plus a fixed cost.
        Assert.InRange(one, e0.Spec.WeightsReadSeconds, e0.Spec.WeightsReadSeconds + 0.002);

        static double MeanItl(int batch)
        {
            var e = new SimEngine();
            var sink = new CountingSink();
            var reqs = Enumerable.Range(0, batch).Select(i => e.Submit(400, Unique(400, (ulong)i + 100), 120, Forever, sink, 0)).ToList();
            RunToEnd(e);
            return reqs.Average(r => (r.LastTokenAt!.Value - r.FirstTokenAt!.Value) / (r.Generated - 1));
        }
        double itl1 = MeanItl(1), itl16 = MeanItl(16);
        Assert.True(itl16 > itl1 * 1.1, $"ITL {itl1 * 1000:0.00} ms alone vs {itl16 * 1000:0.00} ms in a batch of 16");
        Assert.InRange(itl1, 0.003, 0.006);                      // about the measured 4.5 ms of Qwen3-0.6B on a 3070
    }

    [Fact]
    public void ASharedPrefixHitsTheCacheFromTheSecondRequest()
    {
        var e = new SimEngine();
        var sink = new CountingSink();
        string system = string.Concat(Enumerable.Repeat("You are a careful lab coach for LLM inference on one GPU. ", 40));
        var (t1, h1) = PseudoTokenizer.Blocks(system + "First question about decode.", 16);
        var a = e.Submit(t1, h1, 10, Forever, sink, 0);
        RunToEnd(e);
        Assert.Equal(0, a.CachedTokens);
        var (t2, h2) = PseudoTokenizer.Blocks(system + "A different second question about the KV cache.", 16);
        var b = e.Submit(t2, h2, 10, Forever, sink, e.Now);
        RunToEnd(e);
        Assert.True(b.CachedTokens >= t1 / 2, $"cached {b.CachedTokens} of {t2}");
        Assert.True(b.CachedTokens < t2);
        Assert.True(e.PrefixHits >= b.CachedTokens);
        Assert.Equal(t1 + t2, e.PrefixQueries);
        // Prefill only computed the new part, so the second TTFT is shorter.
        Assert.True(b.FirstTokenAt - b.ArrivedAt < a.FirstTokenAt - a.ArrivedAt);
    }

    [Fact]
    public void AbortFreesTheBlocks()
    {
        var e = new SimEngine(new SimSpec { PrefixCaching = false });
        var sink = new CountingSink();
        var r = e.Submit(800, Unique(800, 7), 500, Forever, sink, 0);
        e.AdvanceTo(0.3);
        Assert.True(e.UsedBlocks > 0);
        e.Abort(r.Id);
        Assert.Equal("abort", sink.Finished[r.Id]);
        Assert.Equal(0, e.UsedBlocks);
        Assert.False(e.HasWork);
    }
}
