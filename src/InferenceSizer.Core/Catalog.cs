using System.Text.Json;

namespace InferenceSizer.Core;

/// <summary>A model as the sizing formulas see it. Parameter counts are in billions.</summary>
/// <param name="ActiveB">Parameters used per token. Smaller than TotalB for a mixture of experts.</param>
/// <param name="Heads">Query heads (the config's num_attention_heads). 0: the hidden size is the attention width.</param>
/// <param name="Experts">For a mixture of experts: experts per layer (num_experts). 0 for a dense model.</param>
/// <param name="ExpertsPerToken">Experts each token uses (num_experts_per_tok).</param>
public record ModelSpec(string Name, double TotalB, double ActiveB, int Layers, int KvHeads, int HeadDim, int Hidden, int Heads = 0,
    int Experts = 0, int ExpertsPerToken = 0)
{
    /// <summary>A mixture of experts the formulas can model: some experts per token, and fewer active parameters than total.</summary>
    public bool IsMoe => Experts > 0 && ExpertsPerToken > 0 && ExpertsPerToken < Experts && TotalB > ActiveB;
    /// <summary>Billions of parameters in the experts: Total − Active = experts × (1 − k/E).</summary>
    public double ExpertB => IsMoe ? (TotalB - ActiveB) / (1 - (double)ExpertsPerToken / Experts) : 0;

    /// <summary>
    /// Query heads × head size: the width attention works at. Usually the hidden size, but not always: Qwen3 0.6B has a
    /// hidden size of 1,024 and 16 heads of 128, so its attention is 2,048 wide.
    /// </summary>
    public int AttentionWidth => Heads > 0 ? Heads * HeadDim : Hidden;
}

/// <summary>Spec-sheet numbers. TFLOPS are dense, and 0 means the tensor cores have no such format.</summary>
/// <param name="Kind">consumer, workstation or datacenter. A consumer card is taken to sit in a desktop PC that also
/// draws the screen with it.</param>
public record GpuSpec(string Name, double MemoryGb, double BandwidthGbs, double Bf16Tflops, double Fp8Tflops, double Fp4Tflops,
    string Kind = "datacenter")
{
    public bool Desktop => Kind == "consumer";
}

public record Precision(string Name, double Bytes)
{
    public static readonly Precision Bf16 = new("BF16", 2);
    public static readonly Precision Fp8 = new("FP8", 1);
    public static readonly Precision NvFp4 = new("NVFP4", 0.5625);
    public static readonly Precision[] Weights = [Bf16, Fp8, NvFp4];
    public static readonly Precision[] Kv = [Bf16, Fp8];
    public override string ToString() => Name;
}

public record Catalog(ModelSpec[] Models, GpuSpec[] Gpus)
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>Reads the editable list of models and GPUs. Throws if an entry could not be used in a formula.</summary>
    public static Catalog Parse(string json)
    {
        var c = JsonSerializer.Deserialize<Catalog>(json, Json);
        if (c?.Models is not { Length: > 0 } || c.Gpus is not { Length: > 0 })
            throw new InvalidDataException("The catalog needs at least one model and one GPU.");
        foreach (var m in c.Models)
            if (string.IsNullOrWhiteSpace(m.Name) || m.TotalB <= 0 || m.ActiveB <= 0 || m.Layers <= 0 || m.KvHeads <= 0 || m.HeadDim <= 0 || m.Hidden <= 0 || m.Heads < 0)
                throw new InvalidDataException($"Model '{m.Name}' has a missing or zero value.");
            else if (m.Experts < 0 || m.ExpertsPerToken < 0 || m.ExpertsPerToken > m.Experts || (m.Experts > 0) != (m.ExpertsPerToken > 0))
                throw new InvalidDataException($"Model '{m.Name}' needs both experts and expertsPerToken, with no more per token than there are.");
        foreach (var g in c.Gpus)
            if (string.IsNullOrWhiteSpace(g.Name) || g.MemoryGb <= 0 || g.BandwidthGbs <= 0 || g.Bf16Tflops <= 0)
                throw new InvalidDataException($"GPU '{g.Name}' has a missing or zero value.");
        return c;
    }

    /// <summary>
    /// The catalog's GPUs plus <paramref name="more"/>, such as the card files of content/gpus. A GPU with the same
    /// memory (within 1 GB) and bandwidth (within 1.5%) as one already listed is left out: the catalog's entry wins.
    /// </summary>
    public Catalog WithGpus(IEnumerable<GpuSpec> more)
    {
        var all = Gpus.ToList();
        foreach (var g in more)
        {
            if (string.IsNullOrWhiteSpace(g.Name) || g.MemoryGb <= 0 || g.BandwidthGbs <= 0 || g.Bf16Tflops <= 0) continue;
            if (all.Any(x => string.Equals(x.Name, g.Name, StringComparison.OrdinalIgnoreCase))) continue;
            // The same card under another name in the catalog: same memory, bandwidth and compute. Other card files are
            // never compared with each other (an RTX 4070 and a 4070 Super share memory and bandwidth, not compute).
            if (Gpus.Any(x => Math.Abs(x.MemoryGb - g.MemoryGb) <= 1 && Math.Abs(x.BandwidthGbs - g.BandwidthGbs) <= 0.015 * x.BandwidthGbs
                              && Math.Abs(x.Bf16Tflops - g.Bf16Tflops) <= 0.1 * x.Bf16Tflops)) continue;
            all.Add(g);
        }
        return this with { Gpus = [.. all] };
    }
}
