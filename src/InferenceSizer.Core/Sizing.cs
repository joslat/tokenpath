namespace InferenceSizer.Core;

/// <summary>Everything the customer tells you, plus the choices you make for them.</summary>
public record Workload
{
    public required ModelSpec Model { get; init; }
    public required GpuSpec Gpu { get; init; }
    public Precision Weights { get; init; } = Precision.Fp8;
    public Precision Kv { get; init; } = Precision.Bf16;
    /// <summary>Tensor parallelism: GPUs per copy of the model.</summary>
    public int Tp { get; init; } = 2;
    public double InputTokens { get; init; } = 1000;
    public double OutputTokens { get; init; } = 400;
    /// <summary>Average requests per second in the busy hour.</summary>
    public double AverageLoad { get; init; } = 40;
    public double TtftTarget { get; init; } = 0.5;
    public double ItlTargetMs { get; init; } = 25;
    /// <summary>Requests per second one copy holds within the targets. Measured, never derived.</summary>
    public double CopyLoad { get; init; } = 4.5;
    public double PricePerGpuHour { get; init; } = 3;
    public double BusyPercent { get; init; } = 60;
    public double TokensKept { get; init; } = 3;
    public double TokensDrafted { get; init; } = 4;
    public double GuessCostPercent { get; init; } = 5;
}

/// <summary>
/// All sizing results for one workload. Memory is in GB (10^9 bytes). A card's memory is counted as its spec sheet's
/// number of GB, though that is really GiB (80 GB is 85.9 × 10^9 bytes): the usable share is rough enough to cover it.
/// </summary>
public class Sizing
{
    public const double UsableMemory = 0.9, PrefillEfficiency = 0.5, P95Factor = 1.65;
    /// <summary>
    /// GB per card a desktop PC keeps beyond the usable share: Windows draws the screen with the same card (1.5 to 2.5 GB,
    /// Lab 5's headroom), and vLLM's activations and CUDA graphs take about 1 GB more. With it, an 8 GB RTX 3070 running
    /// Qwen3 0.6B has 3.0 GB for KV cache, where Lab 5's server reported 2.7 GiB (2.9 GB).
    /// </summary>
    public const double DesktopReserveGb = 3;
    public const int GpusPerServer = 8;

    public Workload W { get; }

    // Fit
    public double WeightsGb { get; }
    public double KvBytesPerToken { get; }
    public double TokensPerRequest { get; }
    public double CopyMemoryGb { get; }
    /// <summary>What a copy can use for weights and KV cache: the usable share, less the desktop's reserve on a consumer card.</summary>
    public double UsableGb { get; }
    public bool Desktop => W.Gpu.Desktop;
    /// <summary>
    /// How many GPUs hold each KV head. vLLM splits the KV heads over the GPUs of a copy, but each GPU keeps at least one:
    /// with TP8 and 4 KV heads, every head is stored twice, so the copy's cache per token doubles.
    /// </summary>
    public double KvHeadCopies => Math.Max(1, (double)W.Tp / W.Model.KvHeads);
    /// <summary>KV cache per token across one copy, heads stored more than once included.</summary>
    public double KvBytesPerTokenInCopy => KvBytesPerToken * KvHeadCopies;
    public double FreeGb { get; }
    public double TokensThatFit { get; }
    public int RequestsThatFit { get; }
    public double RequestGb => KvBytesPerTokenInCopy * TokensPerRequest / 1e9;

    // Fast
    public double ComputeTflops { get; }
    public string ComputeFormat { get; }
    /// <summary>2 × parameters × tokens ÷ compute, in seconds.</summary>
    public double PrefillSeconds { get; }
    /// <summary>
    /// Extra work of attention itself, as a share of <see cref="PrefillSeconds"/>: attention width × layers × input tokens ÷
    /// parameters. Small until prompts get long. An estimate: at 15,000 tokens it gives 59% of prefill for Qwen3 0.6B and 34%
    /// for Qwen3 1.7B, where Lab 11 measured 59% and 43% on an RTX 3070. ActiveB counts the embedding table, which prefill
    /// barely uses, and attention's kernels run at their own speed, so the estimate and the measurement don't track exactly.
    /// </summary>
    public double AttentionShare { get; }
    public double PrefillWithAttention => PrefillSeconds * (1 + AttentionShare);
    public double ReadGb { get; }
    public double DecodeFloorMs { get; }
    /// <summary>
    /// KV cache read by one decode step of one copy at peak: every sequence in flight is read, on average
    /// halfway through its answer. In GB.
    /// </summary>
    public double KvReadGb => InFlightPerCopy * (W.InputTokens + W.OutputTokens / 2) * KvBytesPerTokenInCopy / 1e9;
    /// <summary>
    /// For a mixture of experts: the share of the experts one decode step touches at peak. Each of the b tokens in the
    /// batch picks k of E experts, so a given expert is skipped by all of them with chance (1 − k/E)^b. 1 for a dense model.
    /// </summary>
    public double ExpertShareAtPeak => W.Model.IsMoe ? 1 - Math.Pow(1 - (double)W.Model.ExpertsPerToken / W.Model.Experts, Math.Max(1, InFlightPerCopy)) : 1;
    /// <summary>
    /// Weights one decode step reads at peak: the active parameters for a dense model; for a mixture of experts, the shared
    /// layers plus every expert some token in the batch picked. Equal to <see cref="ReadGb"/> with one user.
    /// </summary>
    public double OperatingReadGb => W.Model.IsMoe
        ? (W.Model.TotalB - W.Model.ExpertB + W.Model.ExpertB * ExpertShareAtPeak) * W.Weights.Bytes
        : ReadGb;
    /// <summary>Time per token at the operating batch: the weights a step reads plus the KV cache of everyone in flight, over the bandwidth. In ms.</summary>
    public double OperatingItlMs => (OperatingReadGb + KvReadGb) / (W.Gpu.BandwidthGbs * W.Tp) * 1000;
    public double DraftStepCost { get; }
    public double DraftSpeedUp { get; }

    // Flow
    public double PeakShortcut { get; }
    public int Peak { get; }
    public double StaySeconds { get; }
    public double InFlight { get; }

    // Fleet and fee
    public int Copies { get; }
    public double InFlightPerCopy => InFlight / Copies;
    public int Gpus { get; }
    /// <summary>GPUs one machine holds: an 8-GPU server, or for a desktop card one PC per copy.</summary>
    public int ServerGpus => Desktop ? W.Tp : GpusPerServer;
    public int Servers { get; }
    public double TokensPerSecondPerGpu { get; }
    public double MillionTokensPerGpuHour { get; }
    public double CostPerMillion { get; }

    public Sizing(Workload w)
    {
        W = w;
        var (m, g) = (w.Model, w.Gpu);

        WeightsGb = m.TotalB * w.Weights.Bytes;
        KvBytesPerToken = 2.0 * m.Layers * m.KvHeads * m.HeadDim * w.Kv.Bytes;
        TokensPerRequest = w.InputTokens + w.OutputTokens;
        CopyMemoryGb = g.MemoryGb * w.Tp;
        UsableGb = CopyMemoryGb * UsableMemory - (g.Desktop ? DesktopReserveGb * w.Tp : 0);
        FreeGb = UsableGb - WeightsGb;
        TokensThatFit = Math.Max(0, FreeGb * 1e9 / KvBytesPerTokenInCopy);
        RequestsThatFit = (int)Math.Floor(TokensThatFit / TokensPerRequest);

        // A format without native tensor cores is computed in the next one up.
        (ComputeTflops, ComputeFormat) = w.Weights.Bytes switch
        {
            < 1 when g.Fp4Tflops > 0 => (g.Fp4Tflops, "FP4"),
            1 when g.Fp8Tflops > 0 => (g.Fp8Tflops, "FP8"),
            _ => (g.Bf16Tflops, "BF16"),
        };
        PrefillSeconds = 2 * m.ActiveB * 1e9 * w.InputTokens / (ComputeTflops * 1e12 * w.Tp * PrefillEfficiency);
        AttentionShare = m.AttentionWidth * (double)m.Layers * w.InputTokens / (m.ActiveB * 1e9);
        ReadGb = m.ActiveB * w.Weights.Bytes;
        DecodeFloorMs = ReadGb / (g.BandwidthGbs * w.Tp) * 1000;
        DraftStepCost = 1 + w.GuessCostPercent / 100 * w.TokensDrafted;
        DraftSpeedUp = w.TokensKept / DraftStepCost;

        PeakShortcut = w.AverageLoad + P95Factor * Math.Sqrt(w.AverageLoad);
        Peak = PoissonP95(w.AverageLoad);
        StaySeconds = w.TtftTarget + w.ItlTargetMs / 1000 * (w.OutputTokens - 1);
        InFlight = Peak * StaySeconds;

        Copies = Math.Max(1, RoundUp(Peak / w.CopyLoad));
        Gpus = Copies * w.Tp;
        Servers = RoundUp(Gpus / (double)ServerGpus);
        TokensPerSecondPerGpu = w.CopyLoad * w.OutputTokens / w.Tp;
        MillionTokensPerGpuHour = TokensPerSecondPerGpu * 3600 * w.BusyPercent / 100 / 1e6;
        CostPerMillion = w.PricePerGpuHour / MillionTokensPerGpuHour;
    }

    static int RoundUp(double v) => (int)Math.Ceiling(v - 1e-9);

    /// <summary>The smallest count that at least 95% of seconds stay at or below, for Poisson arrivals.</summary>
    public static int PoissonP95(double mean)
    {
        double logP = -mean, sum = Math.Exp(logP);
        var k = 0;
        while (sum < 0.95 && k < 100_000)
        {
            k++;
            logP += Math.Log(mean / k);
            sum += Math.Exp(logP);
        }
        return k;
    }

    /// <summary>Probability of exactly k arrivals in one second.</summary>
    public static double Poisson(double mean, int k)
    {
        var logP = -mean;
        for (var i = 1; i <= k; i++) logP += Math.Log(mean / i);
        return Math.Exp(logP);
    }
}

/// <summary>One benchmarked way to split the 8 GPUs of a server. Zero means not measured.</summary>
public record TpMeasurement(int Tp, double CopyLoad, double ItlMs)
{
    public int CopiesPerServer => Sizing.GpusPerServer / Tp;
    public double ServerLoad => CopiesPerServer * CopyLoad;
    public bool Measured => CopyLoad > 0 && ItlMs > 0;
    public bool Meets(double itlTargetMs) => Measured && ItlMs <= itlTargetMs;

    /// <summary>The split that serves the most per server among those that meet the ITL target.</summary>
    public static TpMeasurement? Best(IEnumerable<TpMeasurement> splits, double itlTargetMs) =>
        splits.Where(s => s.Meets(itlTargetMs)).MaxBy(s => s.ServerLoad);
}
