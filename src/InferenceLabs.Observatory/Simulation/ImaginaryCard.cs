using System.Globalization;

namespace InferenceLabs.Observatory.Simulation;

/// <summary>
/// A card you design from three numbers (bandwidth, memory and dense BF16 compute) for Observe's simulator, and what
/// the simulator predicts for it before it runs. The model and the fixed cost per step stay the ones measured on the
/// RTX 3070, as for every simulated card; the scheduler takes vLLM's default limits for the card's memory.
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
        // Whole GB, as the label shows it: vLLM's 70 GiB rule must see the number you read.
        double mem = Math.Round(Math.Clamp(memoryGb, MinMemoryGb, MaxMemoryGb));
        double tf = Math.Clamp(bf16Tflops, MinTflops, MaxTflops);
        string nums = string.Create(CultureInfo.InvariantCulture, $"{bw:#,0} GB/s · {mem:0} GB · {tf:#,0} TFLOPS");
        var spec = SimSpec.ForCard("Imaginary card: " + nums, bw, mem, powerW, tf, imaginary: true);
        return new SimCard(Id, "Imaginary: " + nums, spec,
            "A card you designed: made-up numbers, no such card exists. The model and the fixed cost per step stay the RTX 3070's; the scheduler takes vLLM's limits for its memory.");
    }

    /// <summary>The context one agent's call carries on average in Observe's scripted run (system prompt and history).</summary>
    public const int AgentContext = 2_400;
    /// <summary>The prompt the TTFT line times.</summary>
    public const int LongPrompt = 4_000;

    /// <summary>What the simulator will do on <paramref name="s"/>, next to <paramref name="baseline"/> (the 3070).</summary>
    public static IReadOnlyList<string> Explain(SimSpec s, SimSpec baseline)
    {
        static string F(FormattableString f) => f.ToString(CultureInfo.InvariantCulture);
        // One user's step as the simulator times it: the weights, the user's own KV cache, the fixed cost.
        double read = s.WeightsReadSeconds * 1000, fix = s.FixedStepSeconds * 1000;
        double step = s.StepSeconds([AgentContext]) * 1000, kv = step - read - fix;
        double baseStep = baseline.StepSeconds([AgentContext]) * 1000;
        double share = (read + kv) / step;
        // Prefill in chunks of the scheduler's token budget: each chunk is a step, with its fixed cost and weight read.
        int chunks = (int)Math.Ceiling(LongPrompt / (double)s.MaxBatchedTokens);
        double attention = s.PrefillSeconds(0, LongPrompt) * 1000 - LongPrompt / s.PrefillTokensPerSecond * 1000;
        double ttft = (s.RequestOverheadSeconds + chunks * (s.FixedStepSeconds + s.WeightsReadSeconds) + s.PrefillSeconds(0, LongPrompt)) * 1000;
        int kvTokens = s.KvBlocks * s.BlockSize;
        int byKv = kvTokens / LongPrompt;
        return
        [
            F($"One user, with a {AgentContext:#,0}-token context: {read:0.00} ms reading {s.WeightsBytes / 1e9:0.0} GB of weights + {kv:0.00} ms its KV cache + {fix:0.00} ms fixed = {step:0.00} ms per token, about {1000 / step:#,0} tokens/s."),
            F($"That is {baseStep / step:0.0}× the RTX 3070 at one user, for {s.BandwidthBytesPerSecond / baseline.BandwidthBytesPerSecond:0.0}× its bandwidth."),
            share >= 0.5
                ? F($"Reading memory is {share * 100:0}% of a step: memory still sets the pace, so more bandwidth still helps.")
                : F($"Reading memory is only {share * 100:0}% of a step: the fixed cost dominates, so more bandwidth barely helps this small model. Each extra agent adds its own KV read."),
            byKv > s.MaxNumSeqs
                ? F($"KV cache: {kvTokens:#,0} tokens, room for {byKv:#,0} contexts of {LongPrompt:#,0} tokens, but vLLM runs at most {s.MaxNumSeqs:#,0} sequences at once: the batch limit binds first.")
                : F($"KV cache: {kvTokens:#,0} tokens, room for about {byKv:#,0} contexts of {LongPrompt:#,0} tokens before vLLM queues or preempts. Sized as on a server: 90% of memory less the weights (the measured 3070 keeps {baseline.KvCapacityTokens:#,0}, after Windows' share)."),
            F($"Prefill: about {s.PrefillTokensPerSecond:#,0} prompt tokens/s, plus attention, which grows with the square of the prompt ({attention:#,0} ms of a {LongPrompt:#,0}-token prompt). Alone it takes {chunks} chunk{(chunks == 1 ? "" : "s")} of up to {s.MaxBatchedTokens:#,0}: TTFT about {ttft:#,0} ms."),
            F($"Power limit: {s.PowerLimitW:0} W, kept from the card you started from: energy per token on a made-up card is a guess."),
        ];
    }
}
