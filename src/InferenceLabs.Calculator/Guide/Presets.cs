using InferenceSizer.Core;

namespace InferenceLabs.Calculator.Guide;

public record Preset(string Name, Func<Catalog, Workload?> Create)
{
    public override string ToString() => Name;
}

public static class Presets
{
    public static readonly Catalog FallbackCatalog = new(
        [new ModelSpec("Llama 3.1 70B", 70, 70, 80, 8, 128, 8192)], [new GpuSpec("H100", 80, 3350, 989, 1979, 0)]);

    static Workload? With(Catalog c, string model, string gpu, Func<Workload, Workload> change)
    {
        var m = c.Models.FirstOrDefault(x => x.Name.StartsWith(model));
        var g = c.Gpus.FirstOrDefault(x => x.Name == gpu);
        return m is null || g is null ? null : change(new Workload { Model = m, Gpu = g });
    }

    public static Workload Default(Catalog c) =>
        With(c, "Llama 3.1 70B", "H100", w => w) ?? new Workload { Model = c.Models[0], Gpu = c.Gpus[0] };

    // The requests per second one copy holds are practice values, not published benchmarks.
    public static readonly Preset[] All =
    [
        new("Chatbot, 70B (sizing drill 7)", c => With(c, "Llama 3.1 70B", "H100", w => w)),
        new("Long documents (RAG), 70B", c => With(c, "Llama 3.1 70B", "H100", w => w with { Kv = Precision.Fp8, Tp = 4, InputTokens = 32000, OutputTokens = 500, AverageLoad = 5, TtftTarget = 2, ItlTargetMs = 40, CopyLoad = .4 })),
        new("Agents on a MoE, 235B", c => With(c, "Qwen3 235B", "H200", w => w with { Kv = Precision.Fp8, Tp = 4, InputTokens = 8000, AverageLoad = 20, TtftTarget = 1, ItlTargetMs = 20, CopyLoad = 5 })),
        new("Small helpdesk, 8B", c => With(c, "Llama 3.1 8B", "L40S", w => w with { Tp = 1, OutputTokens = 250, AverageLoad = 10, ItlTargetMs = 30, CopyLoad = 3 })),
        // Lab 2's sweep: 512 tokens in, 256 out, ITL target 25 ms, TTFT target 0.5 s. One GPU, so TP1 and one server.
        // The price is roughly the electricity of a 220 W card; the load one copy holds is a practice value: measure yours in Lab 2.
        new(Rtx3070, c => With(c, "Qwen3 0.6B", "RTX 3070", w => w with { Weights = Precision.Bf16, Kv = Precision.Bf16, Tp = 1, InputTokens = 512, OutputTokens = 256,
            AverageLoad = 1, TtftTarget = .5, ItlTargetMs = 25, CopyLoad = 4, PricePerGpuHour = .1 })),
        new("Surprise me (practice)", Surprise),
    ];

    public const string Rtx3070 = "Your RTX 3070: Qwen3-0.6B (Lab 2)";

    /// <summary>Random numbers for practice, kept only if the setup could plausibly work.</summary>
    static Workload? Surprise(Catalog c)
    {
        var r = Random.Shared;
        T Pick<T>(params T[] a) => a[r.Next(a.Length)];
        // Data-center GPUs only: the practice prices ($2–6 per GPU-hour) and splits over 2 to 8 GPUs are a cloud's.
        var gpus = c.Gpus.Where(g => g.MemoryGb >= 40).ToArray();
        if (gpus.Length == 0) gpus = c.Gpus;
        for (var i = 0; i < 2000; i++)
        {
            var w = new Workload
            {
                Model = Pick(c.Models), Gpu = Pick(gpus), Weights = Pick(Precision.Fp8, Precision.Fp8, Precision.Bf16, Precision.NvFp4), Kv = Pick(Precision.Kv),
                Tp = Pick(1, 2, 4, 8), InputTokens = Pick(500, 1000, 2000, 4000, 8000), OutputTokens = Pick(250, 400, 500, 1000), AverageLoad = Pick(5, 10, 20, 30, 50, 80, 100),
                TtftTarget = Pick(.5, 1, 2), ItlTargetMs = Pick(20, 25, 30, 40, 50), PricePerGpuHour = Pick(2, 3, 4, 6), BusyPercent = Pick(40, 50, 60, 70, 80), TokensKept = Pick(2, 2.5, 3),
            };
            var s = new Sizing(w);
            if (w.Weights == Precision.NvFp4 && w.Gpu.Fp4Tflops == 0 || s.FreeGb < s.CopyMemoryGb * .2 || s.RequestsThatFit < 8
                || s.DecodeFloorMs > w.ItlTargetMs * .6 || s.PrefillWithAttention > w.TtftTarget * .5) continue;
            var load = Math.Round(Math.Min(20, Math.Min(s.RequestsThatFit * .4 / s.StaySeconds, .4 / s.PrefillWithAttention)), 1);
            if (load < .2) continue;
            w = w with { CopyLoad = load };
            if (new Sizing(w).Servers <= 12) return w;
        }
        return null;
    }
}
