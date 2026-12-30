using InferenceLabs.Calculator.Guide;
using InferenceSizer.Core;
using Xunit;

namespace InferenceSizer.Tests;

/// <summary>
/// The small models the labs run on the RTX 3070, against their config.json in the Hugging Face cache:
/// Qwen3-0.6B and 1.7B have 28 layers, 8 KV heads of 128; Qwen3-4B has 36 layers, 8 KV heads of 128.
/// </summary>
public class CatalogTests
{
    static readonly Catalog C = Catalog.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "catalog.json")));
    static ModelSpec M(string n) => C.Models.Single(m => m.Name == n);
    static readonly GpuSpec Rtx3070 = C.Gpus.Single(g => g.Name == "RTX 3070");
    static Sizing On3070(string model) => new(new Workload { Model = M(model), Gpu = Rtx3070, Weights = Precision.Bf16, Kv = Precision.Bf16, Tp = 1 });

    [Theory]
    [InlineData("Qwen3 0.6B", 28, 8, 128, 1024)]
    [InlineData("Qwen3 1.7B", 28, 8, 128, 2048)]
    [InlineData("Qwen3 4B", 36, 8, 128, 2560)]
    public void SmallQwen3ModelsMatchTheirConfig(string name, int layers, int kvHeads, int headDim, int hidden)
    {
        var m = M(name);
        Assert.Equal((layers, kvHeads, headDim, hidden), (m.Layers, m.KvHeads, m.HeadDim, m.Hidden));
        Assert.Equal(m.TotalB, m.ActiveB);
    }

    [Theory]
    // 2 (K and V) × layers × KV heads × head size × 2 bytes (BF16)
    [InlineData("Qwen3 0.6B", 2 * 28 * 8 * 128 * 2)] // 114,688 bytes = 112 KiB, as Lab 2 says
    [InlineData("Qwen3 1.7B", 2 * 28 * 8 * 128 * 2)]
    [InlineData("Qwen3 4B", 2 * 36 * 8 * 128 * 2)]   // 147,456 bytes = 144 KiB
    public void KvBytesPerTokenInBf16(string name, int bytes) => Assert.Equal(bytes, On3070(name).KvBytesPerToken);

    [Fact]
    public void Lab2ModelsInBf16()
    {
        // Lab 2: "0.6B parameters, about 1.2 GB in BF16" and "1.7B parameters, about 3.4 GB in BF16".
        Assert.Equal(1.2, On3070("Qwen3 0.6B").WeightsGb, 6);
        Assert.Equal(3.4, On3070("Qwen3 1.7B").WeightsGb, 6);
        // Lab 2's floor: 1.2 GB ÷ 448 GB/s ≈ 2.7 ms.
        Assert.Equal(2.68, On3070("Qwen3 0.6B").DecodeFloorMs, .01);
        Assert.Equal("112 KiB", Fmt.Bytes(On3070("Qwen3 0.6B").KvBytesPerToken));
    }

    [Fact]
    public void A_mixture_of_experts_reads_the_experts_its_whole_batch_picks()
    {
        var moe = M("Qwen3 235B MoE (22B active)");
        Assert.Equal((128, 8), (moe.Experts, moe.ExpertsPerToken));   // config.json: num_experts, num_experts_per_tok
        Assert.Equal(213 / (1 - 8 / 128.0), moe.ExpertB, 6);              // 227.2B in the experts, 7.8B shared

        var w = Presets.All.Single(p => p.Name == "Agents on a MoE, 235B").Create(C)!;
        var s = new Sizing(w);
        Assert.Equal(22, s.ReadGb, 6);                                    // one user: the active parameters in FP8
        Assert.Equal(1 - Math.Pow(1 - 8 / 128.0, s.InFlightPerCopy), s.ExpertShareAtPeak, 9);
        Assert.InRange(s.ExpertShareAtPeak, .9, .95);                     // about 42 tokens a step touch 93% of the experts
        Assert.Equal(235 - moe.ExpertB + moe.ExpertB * s.ExpertShareAtPeak, s.OperatingReadGb, 6);
        Assert.InRange(s.OperatingItlMs, 11, 15);                         // about 220 GB a step over 4 × 4.8 TB/s, not 2.9 ms

        // One request in flight reads only the active parameters again.
        var one = new Sizing(w with { AverageLoad = .01 });
        Assert.Equal(one.ReadGb, one.OperatingReadGb, 6);
        // A dense model reads the same at any batch.
        var dense = new Sizing(Presets.Default(C));
        Assert.Equal(dense.ReadGb, dense.OperatingReadGb);
    }

    [Fact]
    public void With_more_GPUs_than_KV_heads_each_head_is_stored_more_than_once()
    {
        var w = new Workload { Model = M("Qwen3 235B MoE (22B active)"), Gpu = C.Gpus.Single(g => g.Name == "H200"), Tp = 8 };
        var s = new Sizing(w);
        Assert.Equal(2, s.KvHeadCopies);                                  // 4 KV heads over 8 GPUs: each GPU keeps a whole one
        Assert.Equal(2 * s.KvBytesPerToken, s.KvBytesPerTokenInCopy);
        Assert.Equal(1, new Sizing(w with { Tp = 4 }).KvHeadCopies);
    }

    [Fact]
    public void A_model_needs_both_expert_counts_or_neither()
    {
        static string Cat(string extra) => $$"""{"models":[{"name":"M","totalB":30,"activeB":3,"layers":48,"kvHeads":4,"headDim":128,"hidden":2048{{extra}}}],"gpus":[{"name":"G","memoryGb":80,"bandwidthGbs":3350,"bf16Tflops":989}]}""";
        Assert.True(Catalog.Parse(Cat(",\"experts\":128,\"expertsPerToken\":8")).Models[0].IsMoe);
        Assert.False(Catalog.Parse(Cat("")).Models[0].IsMoe);              // no counts: treated as dense, as before
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(Cat(",\"experts\":128")));
        Assert.Throws<InvalidDataException>(() => Catalog.Parse(Cat(",\"experts\":8,\"expertsPerToken\":16")));
    }

    [Fact]
    public void ThePrefixQwen3StillFindsTheMixtureOfExperts() =>
        Assert.Equal("Qwen3 235B MoE (22B active)", C.Models.First(m => m.Name.StartsWith("Qwen3")).Name);

    [Fact]
    public void TheRtx3070PresetIsLab2()
    {
        var w = Presets.All.Single(p => p.Name == Presets.Rtx3070).Create(C)!;
        Assert.Equal(("Qwen3 0.6B", "RTX 3070", 1), (w.Model.Name, w.Gpu.Name, w.Tp));
        Assert.Equal((Precision.Bf16, Precision.Bf16), (w.Weights, w.Kv));
        Assert.Equal((512.0, 256.0, 25.0, .5), (w.InputTokens, w.OutputTokens, w.ItlTargetMs, w.TtftTarget));
        var s = new Sizing(w);
        // A desktop card: 8 GB × 0.9 − 3 GB for the desktop − 1.2 GB = 3 GB of KV cache (Lab 5's server had 2.7 GiB, 2.9 GB),
        // 112 KiB × 768 tokens per request.
        Assert.True(s.Desktop);
        Assert.Equal(3, s.FreeGb, 6);
        Assert.Equal(34, s.RequestsThatFit);
        Assert.Equal((1, 1, 1), (s.Copies, s.Gpus, s.Servers));   // one PC, not an 8-GPU server
        Assert.True(s.InFlightPerCopy < s.RequestsThatFit);
        Assert.True(s.OperatingItlMs < w.ItlTargetMs);
    }

    [Fact]
    public void DecodeAtTheOperatingBatchReadsTheKvCacheToo()
    {
        var s = new Sizing(new Workload { Model = C.Models.First(m => m.Name == "Llama 3.1 70B"), Gpu = C.Gpus.First(g => g.Name == "H100") });
        // At peak: 534 in flight over 12 copies, about 44.5 per copy, each read halfway through its answer.
        Assert.Equal(44.5, s.InFlightPerCopy, .05);
        Assert.Equal(44.519 * 1200 * 327_680 / 1e9, s.KvReadGb, .01);        // ≈ 17.5 GB on top of 70 GB of weights
        Assert.Equal(10.45, s.DecodeFloorMs, .01);
        Assert.Equal((70 + 17.505) / 6700 * 1000, s.OperatingItlMs, .01);  // ≈ 13.1 ms
        var verdict = Steps.Get(StepId.Decode).Verdict(s);
        Assert.Contains("At peak, each step also reads 17.5 GB of KV cache", verdict.Text);
        Assert.Contains("so expect about 13.1 ms, against the 25 ms target", verdict.Text);
        Assert.False(verdict.Bad);
        // A tight target that the floor meets but the operating batch does not.
        var tight = new Sizing(s.W with { ItlTargetMs = 11 }); // floor 10.45 ms, about 11.7 ms at peak
        Assert.True(Steps.Get(StepId.Decode).Verdict(tight).Bad);
    }
}
