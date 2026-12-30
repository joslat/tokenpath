using InferenceLabs.Observatory;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Narration;
using InferenceLabs.Observatory.Replay;
using InferenceLabs.Observatory.Simulation;

namespace InferenceLabs.Observatory.Tests;

/// <summary>Simulated mode on another card: only the card changes, and everything that quotes it follows.</summary>
public class SimulatedCardTests
{
    static readonly SimSpec H100 = SimSpec.ForCard("H100 SXM", 3350, 80, powerW: 700, bf16Tflops: 989);

    [Fact]
    public void A_card_brings_its_bandwidth_memory_power_and_compute_and_nothing_else()
    {
        var b = new SimSpec();
        Assert.Equal("H100 SXM", H100.GpuName);
        Assert.Equal(3350e9, H100.BandwidthBytesPerSecond);
        Assert.Equal(80.0 * 1024 * 1024 * 1024, H100.GpuMemoryBytes);
        Assert.Equal(700, H100.PowerLimitW);
        Assert.Equal(70, H100.IdlePowerW);                                   // the 3070's 10% at idle
        // The KV cache gets vLLM's default 90% of memory, less the weights, activations and CUDA context.
        double kvBytes = 80.0 * 1024 * 1024 * 1024 * 0.9 - 0.5e9 - b.WeightsBytes - b.ActivationBytes;
        Assert.InRange(H100.KvCapacityTokens, kvBytes / b.KvBytesPerToken - b.BlockSize, kvBytes / b.KvBytesPerToken);
        Assert.Equal(0, H100.KvCapacityTokens % b.BlockSize);
        // Prefill scales with dense BF16: 989 ÷ 40.6 TFLOPS.
        Assert.Equal(b.PrefillTokensPerSecond * 989 / 40.6, H100.PrefillTokensPerSecond, 6);
        Assert.Equal(b.AttentionSecondsPerTokenSquared * 40.6 / 989 * 1e12, H100.AttentionSecondsPerTokenSquared * 1e12, 6);   // attention too
        // The model and the fixed cost per step stay the 3070's.
        Assert.Equal(b.Model, H100.Model);
        Assert.Equal(b.WeightsBytes, H100.WeightsBytes);
        Assert.Equal(b.FixedStepSeconds, H100.FixedStepSeconds);
        // vLLM raises its scheduler limits on a GPU of 70 GiB or more: 1,024 sequences, 8,192 tokens a step.
        Assert.Equal(1024, H100.MaxNumSeqs);
        Assert.Equal(8192, H100.MaxBatchedTokens);
        Assert.False(H100.Imaginary);
    }

    [Fact]
    public void The_scheduler_limits_follow_vLLMs_rule_by_memory_except_on_the_A100()
    {
        Assert.Equal((256, 2048), SimSpec.VllmSchedulerDefaults("NVIDIA GeForce RTX 3070", 8));
        Assert.Equal((256, 2048), SimSpec.VllmSchedulerDefaults("L40S", 48));
        Assert.Equal((256, 2048), SimSpec.VllmSchedulerDefaults("A100 SXM 80GB", 80));   // a bigger budget slowed the A100
        Assert.Equal((1024, 8192), SimSpec.VllmSchedulerDefaults("H100 SXM", 80));
        Assert.Equal((1024, 8192), SimSpec.VllmSchedulerDefaults("B200", 180));
        // The 3070 itself keeps the measured spec's limits.
        Assert.Equal(256, new SimSpec().MaxNumSeqs);
        Assert.Equal(2048, SimSpec.ForCard("NVIDIA GeForce RTX 3070", 448, 8, desktop: true).MaxBatchedTokens);
    }

    [Fact]
    public void Without_a_BF16_rate_compute_scales_with_bandwidth()
    {
        var s = SimSpec.ForCard("Some card", 896, 16);
        Assert.Equal(new SimSpec().PrefillTokensPerSecond * 2, s.PrefillTokensPerSecond, 6);
        Assert.Equal(new SimSpec().PowerLimitW, s.PowerLimitW);              // no power given: the 3070's
    }

    [Fact]
    public void On_an_H100_a_small_model_is_bound_by_the_fixed_cost_not_the_bandwidth()
    {
        var on3070 = new SimEngine();
        var onH100 = new SimEngine(H100);
        double step3070 = on3070.DecodeStepSeconds([1000]), stepH100 = onH100.DecodeStepSeconds([1000]);
        Assert.True(stepH100 < step3070 / 2, $"{stepH100 * 1000:0.00} ms vs {step3070 * 1000:0.00} ms");
        // Reading the weights takes 0.36 ms on the H100; the fixed 1.05 ms is most of the step.
        Assert.InRange(H100.WeightsReadSeconds, 0.00035, 0.00037);
        Assert.True(H100.FixedStepSeconds > stepH100 / 2);
    }

    static ObservatoryOptions Options(params SimCard[] cards) => new()
    {
        UseNvidiaSmi = false,
        SimulatedCards = cards,
        MetricsInterval = TimeSpan.FromMilliseconds(100),
    };

    [Fact]
    public async Task Picking_a_card_starts_Simulated_on_it_and_narration_quotes_its_floor()
    {
        var baseline = new SimCard("rtx-3070", "RTX 3070", new SimSpec(), "");
        var h100 = new SimCard("h100-sxm", "H100 SXM", H100, "");
        using var c = new ObservatoryController(Options(baseline, h100));
        var ct = TestContext.Current.CancellationToken;
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        Assert.Same(baseline, c.SimulatedCard);
        Assert.Equal(448e9, c.Hub.ServingBandwidth);
        Assert.Contains("RTX 3070 replica", c.Hub.Server.Message);

        c.SelectSimulatedCard(h100);
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        Assert.Equal("H100 SXM", c.Simulator!.Spec.GpuName);
        Assert.Equal(3350e9, c.Hub.ServingBandwidth);
        Assert.Contains("H100 SXM replica", c.Hub.Server.Message);
        // The simulated GPU samples carry the card's name and memory.
        for (int i = 0; i < 50 && c.Hub.Gpu?.Name != "H100 SXM"; i++) await Task.Delay(50, ct);
        Assert.Equal("H100 SXM", c.Hub.Gpu?.Name);
        Assert.Equal(80 * 1024.0, c.Hub.Gpu!.MemoryTotalMiB);

        var n = new Narrator(NarrationScript.Parse("""{ "cues": [ { "id": "x", "when": "first_token", "target": "TourGpu", "title": "t", "text": "t" } ] }"""));
        n.Evaluate(c.Hub);
        Assert.Equal(3350, n.Values["bandwidth_gbs"]);
        Assert.Equal(1.2e9 / 3350e9 * 1000, n.Values["floor_ms"], 6);
        var t = NarrationTemplate.Parse("1.2 GB at {bandwidth_gbs:#,0} GB/s is {floor_ms:0.00} ms");
        Assert.Equal("1.2 GB at 3,350 GB/s is 0.36 ms", t.Fill(n.Values));
    }

    [Fact]
    public async Task Live_uses_the_bandwidth_of_the_card_in_this_PC_and_asks_again_when_Setup_finds_it()
    {
        using var server = LiveHttpTests.FakeServer.Start("--itl-ms", "3");
        double? card = null;                                  // Setup hasn't found the card yet
        using var c = new ObservatoryController(new ObservatoryOptions
        {
            Endpoint = server.Endpoint, UseNvidiaSmi = false, Narrate = true, LiveBandwidth = () => card,
            ContentFolder = NarrationTests.ContentFolder(),
        });
        var ct = TestContext.Current.CancellationToken;
        await c.ConnectAsync(mode: ObservatoryMode.Live, ct: ct);
        Assert.Equal(ObservatoryMode.Live, c.Mode);
        Assert.Equal(448e9, c.Hub.ServingBandwidth);          // the 3070's, until a card is known
        Assert.Equal(1.0, c.Hub.Clock.Speed);
        card = 272e9;                                         // Setup finds an RTX 4060
        for (int i = 0; i < 40 && c.Hub.ServingBandwidth != 272e9; i++) await Task.Delay(50, ct);
        Assert.Equal(272e9, c.Hub.ServingBandwidth);
    }

    [Fact]
    public void A_session_keeps_the_bandwidth_it_was_recorded_at_and_older_ones_read_as_the_3070()
    {
        var h = new SessionHeader { Model = "Qwen/Qwen3-0.6B", Gpu = "H100 SXM", BandwidthGbs = 3350, Mode = ObservatoryMode.Simulated };
        var back = ObserveSession.Read(new StringReader(SessionJson.WriteHeader(h) + "\n")).Header;
        Assert.Equal(3350, back.BandwidthGbs);
        var old = ObserveSession.Read(new StringReader(SessionJson.WriteHeader(h with { BandwidthGbs = null }) + "\n")).Header;
        Assert.Null(old.BandwidthGbs);
    }

    [Theory]
    [InlineData(448, "memory")]       // RTX 3070: reading the weights is 72% of a step
    [InlineData(864, "memory")]       // L40S: 57%
    [InlineData(2039, "overhead")]    // A100: 36%
    [InlineData(3350, "overhead")]    // H100: 25%
    [InlineData(8000, "overhead")]    // B200: 13%
    public void Each_card_gets_the_card_that_says_what_sets_its_pace(double gbs, string expected)
    {
        var script = NarrationScript.Load(Path.Combine(NarrationTests.ContentFolder(), "narration.json"));
        double t = 0;
        var hub = new ObservatoryHub(new HubClock(() => t)) { ServingBandwidth = gbs * 1e9 };
        var n = new Narrator(script);
        n.Reset(hub);
        hub.BeginBatch(4);
        // Two snapshots a second apart: 500 tokens decoded, the KV cache nearly empty. On a fast card nothing is
        // running at the moment of a poll, though the window decoded plenty: the card must fire all the same.
        hub.OnMetrics(new MetricsSnapshot { At = hub.Now, Running = 0, Waiting = 0, KvUsage = 0.01, GenerationTokens = 0 });
        var ids = n.Evaluate(hub).Select(cue => cue.Id).ToList();
        t = 1;
        hub.OnMetrics(new MetricsSnapshot { At = hub.Now, Running = 0, Waiting = 0, KvUsage = 0.0, GenerationTokens = 500 });
        ids.AddRange(n.Evaluate(hub).Select(cue => cue.Id));
        Assert.Contains(expected, ids);
        Assert.DoesNotContain(expected == "memory" ? "overhead" : "memory", ids);
    }
}
