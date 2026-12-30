using InferenceLabs.Observatory.Simulation;
using Xunit;

namespace InferenceLabs.Observatory.Tests;

public class ImaginaryCardTests
{
    [Fact]
    public void A_card_like_the_3070_predicts_the_3070s_step_and_more_bandwidth_meets_the_fixed_cost()
    {
        var baseline = new SimSpec();
        var like = ImaginaryCard.Make(448, 8, SimSpec.BaselineBf16Tflops);
        Assert.Equal(ImaginaryCard.Id, like.Id);
        Assert.True(like.Spec.Imaginary);
        var lines = ImaginaryCard.Explain(like.Spec, baseline);
        // 1.2 GB ÷ 448 GB/s = 2.68 ms; 2,400 tokens × 112 KiB ÷ 448 GB/s + 0.03 ms = 0.64 ms; + 1.05 ms fixed = 4.37 ms.
        Assert.Contains("2.68 ms reading 1.2 GB of weights + 0.64 ms its KV cache + 1.05 ms fixed = 4.37 ms per token", lines[0]);
        Assert.Equal(4.373, new SimEngine(like.Spec).DecodeStepSeconds([ImaginaryCard.AgentContext]) * 1000, 2);
        Assert.Contains("1.0× the RTX 3070 at one user, for 1.0× its bandwidth", lines[1]);
        Assert.Contains("memory still sets the pace", lines[2]);

        // 20 TB/s: 0.06 ms of reading against 1.05 ms fixed, 3.4× faster for 45× the bandwidth.
        var fast = ImaginaryCard.Explain(ImaginaryCard.Make(20_000, 80, 1_000).Spec, baseline);
        Assert.Contains("the fixed cost dominates", fast[2]);
        Assert.Contains("for 44.6× its bandwidth", fast[1]);
        // 80 GB: vLLM's budget is 8,192 tokens a step, so 4,000 prompt tokens are one chunk.
        Assert.Contains("takes 1 chunk of up to 8,192", fast[4]);
        // 48 GB keeps 2,048: two chunks, each a step with its fixed cost, then the compute.
        Assert.Contains("takes 2 chunks of up to 2,048", ImaginaryCard.Explain(ImaginaryCard.Make(864, 48, 362).Spec, baseline)[4]);
        Assert.Contains("kept from the card you started from", fast[5]);
    }

    [Fact]
    public void A_huge_KV_cache_says_the_batch_limit_binds_first()
    {
        var lines = ImaginaryCard.Explain(ImaginaryCard.Make(8_000, 512, 2_000).Spec, new SimSpec());
        Assert.Contains("vLLM runs at most 1,024 sequences at once: the batch limit binds first", lines[3]);
        var small = ImaginaryCard.Explain(ImaginaryCard.Make(448, 8, 40.6).Spec, new SimSpec());
        Assert.Contains("the measured 3070 keeps 20,000", small[3]);
    }

    [Fact]
    public void A_simulated_session_on_another_card_names_it_in_the_list()
    {
        var h = new InferenceLabs.Observatory.Replay.SessionHeader
        {
            Mode = InferenceLabs.Observatory.Model.ObservatoryMode.Simulated, Model = "Qwen/Qwen3-0.6B", Agents = 4,
            DurationSeconds = 12, Gpu = "Imaginary card: 4,480 GB/s · 48 GB · 400 TFLOPS", BandwidthGbs = 4_480,
        };
        Assert.Contains("simulated on an imaginary card (4.5 TB/s) · 4 agents · Qwen3-0.6B", h.Describe());
        Assert.Contains("simulated on an imaginary card (16 TB/s)", (h with { Gpu = "Imaginary card: a B200 at 16 TB/s", BandwidthGbs = 16_000 }).Describe());
        Assert.Contains("simulated on H100 SXM", (h with { Gpu = "H100 SXM" }).Describe());
        Assert.Contains("simulated on RTX 3070", (h with { Gpu = "NVIDIA GeForce RTX 3070" }).Describe());
    }

    [Fact]
    public void Numbers_outside_the_ranges_are_clamped_and_memory_sets_the_KV_room()
    {
        var tiny = ImaginaryCard.Make(1, 1, 1);
        Assert.Equal(ImaginaryCard.MinBandwidthGbs * 1e9, tiny.Spec.BandwidthBytesPerSecond, 3);
        Assert.Equal(ImaginaryCard.MinMemoryGb * 1024 * 1024 * 1024, tiny.Spec.GpuMemoryBytes, 3);
        var big = ImaginaryCard.Make(3_000, 192, 2_000);
        Assert.True(big.Spec.KvCapacityTokens > 10 * tiny.Spec.KvCapacityTokens);
        Assert.Contains("192 GB", big.Label);
        // Memory is whole GB, as labelled, so two cards that both read "70 GB" get the same scheduler limits.
        Assert.Equal(ImaginaryCard.Make(3_000, 69.6, 1_000).Spec.MaxNumSeqs, ImaginaryCard.Make(3_000, 70.4, 1_000).Spec.MaxNumSeqs);
        Assert.Equal(1024, ImaginaryCard.Make(3_000, 69.6, 1_000).Spec.MaxNumSeqs);
    }
}
