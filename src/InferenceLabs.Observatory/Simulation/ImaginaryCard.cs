using System.Globalization;

namespace InferenceLabs.Observatory.Simulation;

/// <summary>
/// A card you design from three numbers (bandwidth, memory and dense BF16 compute) for Observe's simulator, and what
/// the simulator predicts for it before it runs. The model, the scheduler and the fixed cost per step stay the ones
/// measured on the RTX 3070, as for every simulated card.
/// </summary>
public static class ImaginaryCard
{
    public const string Id = "imaginary-custom";
    public const double MinBandwidthGbs = 100, MaxBandwidthGbs = 20_000;
    public const double MinMemoryGb = 8, MaxMemoryGb = 512;
    public const double MinTflops = 10, MaxTflops = 5_000;

    /// <summary>The card, with its numbers clamped to the designer's ranges.</summary>
    public static SimCard Make(double bandwidthGbs, double memoryGb, double bf16Tflops, double powerW = 0)
    {
        double bw = Math.Clamp(bandwidthGbs, MinBandwidthGbs, MaxBandwidthGbs);
        double mem = Math.Clamp(memoryGb, MinMemoryGb, MaxMemoryGb);
        double tf = Math.Clamp(bf16Tflops, MinTflops, MaxTflops);
        string nums = string.Create(CultureInfo.InvariantCulture, $"{bw:#,0} GB/s · {mem:0} GB · {tf:#,0} TFLOPS");
        var spec = SimSpec.ForCard("Imaginary card: " + nums, bw, mem, powerW, tf, imaginary: true);
        return new SimCard(Id, "Imaginary: " + nums, spec,
            "A card you designed: made-up numbers, no such card exists. The model, the scheduler and the fixed cost per step stay the RTX 3070's.");
    }

    /// <summary>What the simulator will do on <paramref name="s"/>, next to <paramref name="baseline"/> (the 3070).</summary>
    public static IReadOnlyList<string> Explain(SimSpec s, SimSpec baseline)
    {
        static string F(FormattableString f) => f.ToString(CultureInfo.InvariantCulture);
        double read = s.WeightsReadSeconds * 1000, fix = s.FixedStepSeconds * 1000, step = read + fix;
        double baseStep = (baseline.WeightsReadSeconds + baseline.FixedStepSeconds) * 1000;
        double speedUp = baseStep / step;
        var lines = new List<string>
        {
            F($"One user: {read:0.00} ms reading {s.WeightsBytes / 1e9:0.0} GB of weights + {fix:0.00} ms fixed = {step:0.00} ms per token, about {1000 / step:#,0} tokens/s."),
            F($"That is {speedUp:0.0}× the RTX 3070 at one user, for {s.BandwidthBytesPerSecond / baseline.BandwidthBytesPerSecond:0.0}× its bandwidth."),
            s.WeightsShare >= 0.5
                ? F($"Reading the weights is {s.WeightsShare * 100:0}% of a step: memory still sets the pace, so more bandwidth still helps.")
                : F($"Reading the weights is only {s.WeightsShare * 100:0}% of a step: the fixed cost dominates, so more bandwidth barely helps this small model."),
            F($"KV cache: {s.KvBlocks * s.BlockSize:#,0} tokens, room for about {s.KvBlocks * s.BlockSize / 4_000:#,0} agents' contexts of 4,000 tokens before vLLM queues or preempts."),
            F($"Prefill: about {s.PrefillTokensPerSecond:#,0} prompt tokens/s, from the compute: TTFT for a 4,000-token prompt alone is about {4_000 / s.PrefillTokensPerSecond * 1000:#,0} ms."),
        };
        return lines;
    }
}
