using InferenceSizer.Core;
using static InferenceLabs.Calculator.Guide.Fmt;

namespace InferenceLabs.Calculator.Guide;

/// <summary>What a number measures. The app gives each unit its own colour.</summary>
public enum Unit { Constant, Memory, Speed, Time, Count, Money }

/// <summary>One piece of a formula. An operator has only a Value.</summary>
public record Part(string Value, string Name = "", Unit Unit = Unit.Constant, string Help = "")
{
    public bool IsOperator => Name == "";
    public static implicit operator Part(string op) => new(op);
}

public record Answer(double Raw, string Unit, string Text);

public enum StepId { Weights, Kv, Fit, Prefill, Decode, Drafting, Peak, InFlight, Copies, Servers, Cost, TpChoice }

/// <summary>One screen of the guide: a question, its inputs, its formula and how to talk about it.</summary>
public record Step(StepId Id, string Short, string Question, string AskCustomer, string Idea)
{
    public required string ResultName { get; init; }
    /// <summary>The result's label for this scenario, when it depends on it (PCs on a desktop card); else <see cref="ResultName"/>.</summary>
    public Func<Sizing, string>? ResultNameFor { get; init; }
    public Unit ResultUnit { get; init; }
    public required Func<Sizing, Answer> Result { get; init; }
    public required Func<Sizing, Part[]> Top { get; init; }
    public Func<Sizing, Part[]> Bottom { get; init; } = _ => [];
    public required Func<Sizing, string> InYourHead { get; init; }
    public required string UnitCheck { get; init; }
    public required string Trap { get; init; }
    /// <summary>What the number means for this workload, and whether it is a problem.</summary>
    public required Func<Sizing, (string Text, bool Bad)> Verdict { get; init; }
    /// <summary>The sentence for the finished answer.</summary>
    public required Func<Sizing, string> Say { get; init; }
    public string[] Inputs { get; init; } = [];
}

public record GuideTask(string Title, string When, StepId[] Steps);

public static class Steps
{
    public static readonly GuideTask[] Tasks =
    [
        new("Size a service end to end", "\"How many servers do we need for this chatbot?\" The classic sizing question, start to finish.",
            [StepId.Weights, StepId.Kv, StepId.Fit, StepId.Prefill, StepId.Decode, StepId.Peak, StepId.InFlight, StepId.Copies, StepId.Servers, StepId.Cost]),
        new("Check that a model fits", "\"Can we run this model on the GPUs we have?\"", [StepId.Weights, StepId.Kv, StepId.Fit]),
        new("Check that it is fast enough", "\"Will users see the first word, and then the text, quickly enough?\"", [StepId.Prefill, StepId.Decode, StepId.Drafting]),
        new("Turn traffic into servers", "\"We get this many requests per second. What hardware is that?\"", [StepId.Peak, StepId.InFlight, StepId.Copies, StepId.Servers]),
        new("Choose TP2, TP4 or TP8", "\"Here is a benchmark of three splits. Which one do you pick?\"", [StepId.Decode, StepId.TpChoice]),
        new("Work out the cost", "\"What does a million tokens cost us, and how do we lower it?\"", [StepId.Copies, StepId.Servers, StepId.Cost]),
    ];

    public static Step Get(StepId id) => All.First(s => s.Id == id);

    static string Model(Sizing s) => s.W.Model.Name;

    public static readonly Step[] All =
    [
        new(StepId.Weights, "Weights", "How big is the model?", "Which model, and which precision is acceptable for quality?",
            "A model is a big file of numbers that must sit in GPU memory. Precision is how many bytes each number takes.")
        {
            ResultName = "Weights", ResultUnit = Unit.Memory, Inputs = ["model", "weights"],
            Result = s => new(s.WeightsGb, "GB", N(s.WeightsGb) + " GB"),
            Top = s => [new(N(s.W.Model.TotalB) + "B", "parameters", Unit.Count, "How many learned numbers the model holds. For a mixture of experts, count all experts: they must all be loaded."),
                "×", new(N(s.W.Weights.Bytes), "bytes per number", Unit.Memory, "BF16 is 2 bytes, FP8 is 1, NVFP4 is about 0.56 (4 bits plus small scale factors).")],
            InYourHead = _ => "Billions × bytes = GB. The nine zeros cancel, so 70B in FP8 is simply 70 GB.",
            UnitCheck = "numbers × bytes per number = bytes",
            Trap = "A mixture of experts saves compute, not memory. All experts sit in memory.",
            Verdict = s => ($"That is {N(s.WeightsGb / s.W.Gpu.MemoryGb, 1)} × the memory of one {s.W.Gpu.Name}{(s.W.Gpu.Name.Contains("GB") ? "" : $" ({N(s.W.Gpu.MemoryGb)} GB)")}, before a single user arrives.", false),
            Say = s => $"{Model(s)} in {s.W.Weights.Name} is {N(s.WeightsGb)} GB of weights.",
        },
        new(StepId.Kv, "KV per token", "What does one token leave behind?", "Is an FP8 KV cache acceptable for quality?",
            "The KV cache is the model's notes on the conversation so far. Every token leaves a Key and a Value on every layer.")
        {
            ResultName = "KV cache per token", ResultUnit = Unit.Memory, Inputs = ["model", "kv"],
            Result = s => new(s.KvBytesPerToken / 1024, "KiB", Bytes(s.KvBytesPerToken)),
            Top = s => [new("2", "K and V", Unit.Constant, "One Key and one Value vector. The Query is only needed for the new token, so it is not stored."),
                "×", new(N(s.W.Model.Layers), "layers", Unit.Count, "Every layer keeps its own notes on every token."),
                "×", new(N(s.W.Model.KvHeads), "KV heads", Unit.Count, "Heads that store K and V. With grouped-query attention, Llama 3.1 70B has 64 query heads but only 8 KV heads."),
                "×", new(N(s.W.Model.HeadDim), "head size", Unit.Count, "Numbers in each head vector."),
                "×", new(N(s.W.Kv.Bytes), "bytes per number", Unit.Memory, "Precision of the cache, set separately from the weights.")],
            InYourHead = s => $"1 GB holds about {N(1e9 / s.KvBytesPerToken, 0)} tokens of this model. Remember 320 KiB for 70B in BF16, and halve it for FP8.",
            UnitCheck = "numbers × bytes = bytes, for each token",
            Trap = "Using the 64 query heads instead of the 8 KV heads makes the cache 8 times too big. With more GPUs per copy than KV heads, each GPU still keeps a whole head, so heads are stored twice or more. DeepSeek's MLA needs a different formula.",
            Verdict = s => ($"One request of {N(s.TokensPerRequest, 0)} tokens carries {Gb(s.RequestGb)} GB of notes"
                + (s.KvHeadCopies > 1 ? $": with TP{s.W.Tp} and {s.W.Model.KvHeads} KV heads, each head is stored on {N(s.KvHeadCopies)} GPUs, so a copy holds {N(s.KvHeadCopies)} × the formula." : "."), false),
            Say = s => $"Each token costs {Bytes(s.KvBytesPerToken)} of KV cache in {s.W.Kv.Name}.",
        },
        new(StepId.Fit, "Requests that fit", "How many requests fit in one copy?", "How long are prompts and answers, on average and at worst?",
            "A car park. The weights are the building and the rest is parking. Each request is one car, and longer conversations are longer cars.")
        {
            ResultName = "Requests that fit", ResultUnit = Unit.Count, Inputs = ["gpu", "tp", "input", "output"],
            Result = s => new(s.RequestsThatFit, "requests", N(s.RequestsThatFit, 0)),
            Top = s => [.. (Part[])["(", new(N(s.CopyMemoryGb) + " GB", "memory per copy", Unit.Memory, $"GPU memory × GPUs per copy: {N(s.W.Gpu.MemoryGb)} × {s.W.Tp}. Spec sheets mean GiB here (80 GB is 85.9 billion bytes); the sizing counts it as GB, and the usable share is rough enough to cover the difference."),
                "×", new(N(Sizing.UsableMemory), "usable share", Unit.Constant, "About 10% is kept for the runtime: CUDA, buffers, fragmentation."), ")"],
                .. s.Desktop ? (Part[])["−", new(N(Sizing.DesktopReserveGb * s.W.Tp) + " GB", "the desktop's share", Unit.Memory,
                    "A desktop card also draws the screen: Windows keeps 1.5 to 2.5 GB of it, and vLLM's activations and CUDA graphs take about 1 GB more. On an 8 GB RTX 3070, Lab 5's server had 2.7 GiB of KV cache beside 1.1 GiB of Qwen3 0.6B.")] : [],
                "−", new(N(s.WeightsGb) + " GB", "weights", Unit.Memory, "Total parameters × bytes per number.")],
            Bottom = s => [new(Bytes(s.KvBytesPerTokenInCopy), "KV per token", Unit.Memory, s.KvHeadCopies > 1
                    ? $"From the KV formula, × {N(s.KvHeadCopies)}: with TP{s.W.Tp} and {s.W.Model.KvHeads} KV heads, vLLM stores each head on {N(s.KvHeadCopies)} GPUs, so every GPU holds at least one."
                    : "From the KV formula."),
                "×", new(N(s.TokensPerRequest, 0), "tokens per request", Unit.Count, "Input plus output tokens.")],
            InYourHead = s => $"{N(s.CopyMemoryGb * Sizing.UsableMemory)}{(s.Desktop ? $" − {N(Sizing.DesktopReserveGb * s.W.Tp)}" : "")} − {N(s.WeightsGb)} = {N(s.FreeGb)} GB free. One request takes {Gb(s.RequestGb)} GB. Divide.",
            UnitCheck = "GB ÷ GB per request = requests",
            Trap = "A model that only just fits has no room for users.",
            Verdict = s => s.FreeGb <= 0 ? ($"It does not load: the weights need {N(s.WeightsGb)} GB and only {N(s.UsableGb)} GB is usable. Raise TP, use fewer bits or pick a bigger GPU.", true)
                : s.RequestsThatFit < 1 ? ("It loads, but not even one request of this length fits beside it.", true)
                : s.InFlightPerCopy > s.RequestsThatFit ? ($"At peak each copy must hold {N(s.InFlightPerCopy, 0)} requests, but only {N(s.RequestsThatFit, 0)} fit. Use FP8 KV, a bigger GPU or more copies.", true)
                : ($"At peak each copy holds about {N(s.InFlightPerCopy, 0)} requests, so memory is not the limit.", false),
            Say = s => s.RequestsThatFit > 0 ? $"With TP{s.W.Tp} on {s.W.Gpu.Name}, {N(s.FreeGb)} GB is left for KV cache, about {N(s.RequestsThatFit, 0)} requests per copy."
                : $"TP{s.W.Tp} on {s.W.Gpu.Name} leaves no room for users, so I would change precision, TP or GPU first.",
        },
        new(StepId.Prefill, "Prefill", "How long until the first token?", "What wait for the first word is acceptable? Do prompts repeat?",
            "Before the first word, the model reads the whole prompt at once. That is limited by compute, like painting a wall: more GPUs are more brushes.")
        {
            ResultName = "Prefill time, best case", ResultUnit = Unit.Time, Inputs = ["input", "gpu", "tp", "ttft"],
            Result = s => s.PrefillSeconds < .0995 ? new(s.PrefillSeconds * 1000, "ms", Seconds(s.PrefillSeconds)) : new(s.PrefillSeconds, "s", Seconds(s.PrefillSeconds)),
            Top = s => [new("2", "FLOPs per weight", Unit.Constant, "Each weight does one multiply and one add for every token."),
                "×", new(N(s.W.Model.ActiveB) + "B", "active parameters", Unit.Count, "Weights used per token. In a mixture of experts only the chosen experts work."),
                "×", new(N(s.W.InputTokens, 0), "input tokens", Unit.Count, "The whole prompt is read in one go.")],
            Bottom = s => [new(s.ComputeTflops * s.W.Tp >= 1000 ? N(s.ComputeTflops * s.W.Tp / 1000) + " PFLOP/s" : N(s.ComputeTflops * s.W.Tp) + " TFLOP/s", "compute per copy", Unit.Speed, $"Dense {s.ComputeFormat} rate of one {s.W.Gpu.Name} ({N(s.ComputeTflops)} TFLOPS) × {s.W.Tp}."),
                "×", new("0.5", "real-world share", Unit.Constant, "Real prefill reaches roughly half of the spec-sheet peak.")],
            InYourHead = _ => "70B needs 0.14 PFLOP per 1,000 input tokens, and one H100 really does about 1 PFLOP/s in FP8. So about 0.14 s per 1,000 tokens, divided by TP.",
            UnitCheck = "FLOP ÷ FLOP per second = seconds",
            Trap = "Time to first token also includes queueing and the first decode step, so real numbers are higher.",
            Verdict = s => s.PrefillWithAttention > s.W.TtftTarget
                ? ($"Too slow. With attention (+{N(s.AttentionShare * 100, 0)}%) it takes {Seconds(s.PrefillWithAttention)}, over the {N(s.W.TtftTarget)} s target. Raise TP, cache shared prefixes or shorten the prompt.", true)
                : s.AttentionShare > .05 ? ($"Long prompt: attention adds about {N(s.AttentionShare * 100, 0)}%, so call it {Seconds(s.PrefillWithAttention)} for one request alone. The target is {N(s.W.TtftTarget)} s.", false)
                : ($"That is {N(s.PrefillWithAttention / s.W.TtftTarget * 100, 0)}% of the TTFT target. The rest is room for queueing.", false),
            Say = s => $"Prefill is compute-bound and takes about {Seconds(s.PrefillWithAttention)} against a {N(s.W.TtftTarget)} s TTFT target{(s.PrefillWithAttention > s.W.TtftTarget ? ", so it misses it" : "")}.",
        },
        new(StepId.Decode, "Decode floor", "How fast can text run?", "What gap between tokens is acceptable? Is the answer streamed?",
            "To write each token, the GPU re-reads all active weights. The limit is how fast it turns pages (bandwidth), not how fast it thinks (TFLOPS).")
        {
            ResultName = "Time per token, at best", ResultUnit = Unit.Time, Inputs = ["weights", "gpu", "tp", "itl"],
            Result = s => new(s.DecodeFloorMs, "ms", N(s.DecodeFloorMs) + " ms"),
            Top = s => [new(N(s.ReadGb) + " GB", "weights read", Unit.Memory, "Active parameters × bytes. Every new token needs one pass through all of them.")],
            Bottom = s => [new(N(s.W.Gpu.BandwidthGbs, 0) + " GB/s", "bandwidth per GPU", Unit.Speed, "How fast the GPU reads its own memory."),
                "×", new(N(s.W.Tp), "GPUs per copy (TP)", Unit.Count, "Each GPU reads only its own share, all at the same time.")],
            InYourHead = s => $"Turn it over for speed: {N(s.W.Gpu.BandwidthGbs * s.W.Tp, 0)} ÷ {N(s.ReadGb)} = at most {N(1000 / s.DecodeFloorMs)} tokens/s for one user.",
            UnitCheck = "GB ÷ GB per second = seconds",
            Trap = "It is a floor, not a forecast. Expect 60 to 80% of the bandwidth, plus KV reads and communication between GPUs. For a mixture of experts it holds for one user only: a full batch picks most of the experts, and reads them all.",
            Verdict = s => s.DecodeFloorMs > s.W.ItlTargetMs ? ("Impossible, even with one user. Use fewer bits, more GPUs per copy or faster memory.", true)
                : ($"The floor is {N(s.DecodeFloorMs / s.W.ItlTargetMs * 100, 0)}% of the ITL target. "
                   + (s.W.Model.IsMoe
                       ? $"At peak, the {N(s.InFlightPerCopy, 0)} requests in flight per copy pick {N(s.ExpertShareAtPeak * 100, 0)}% of the experts between them, so a step reads {N(s.OperatingReadGb)} GB of weights, not {N(s.ReadGb)}, plus {Gb(s.KvReadGb)} GB of KV cache"
                       : $"At peak, each step also reads {Gb(s.KvReadGb)} GB of KV cache ({N(s.InFlightPerCopy, 0)} requests in flight per copy)")
                   + $", so expect about {N(s.OperatingItlMs)} ms, against the {N(s.W.ItlTargetMs)} ms target"
                   + (s.OperatingItlMs > s.W.ItlTargetMs ? ". That misses it: use an FP8 KV cache, more GPUs per copy or fewer requests per copy." : ". The rest pays for compute and overhead."),
                   s.OperatingItlMs > s.W.ItlTargetMs),
            Say = s => $"Decode is bandwidth-bound: the floor is {N(s.DecodeFloorMs)} ms per token against a {N(s.W.ItlTargetMs)} ms ITL target{(s.DecodeFloorMs > s.W.ItlTargetMs ? ", so this setup cannot work" : "")}.",
        },
        new(StepId.Drafting, "Speculative decoding", "Would speculative decoding help?", "How many users are active at once? What acceptance do you get on their own prompts?",
            "A small helper guesses the next few tokens and the big model checks them all in one go. Good guesses give several tokens for about one step.")
        {
            ResultName = "Speed-up per user", ResultUnit = Unit.Constant, Inputs = ["kept", "drafted", "guess"],
            Result = s => new(s.DraftSpeedUp, "×", N(s.DraftSpeedUp, 1) + "×"),
            Top = s => [new(N(s.W.TokensKept, 1), "tokens kept per step", Unit.Count, "Acceptance length: the right guesses plus one token from the big model. At most drafted tokens + 1.")],
            Bottom = s => [new("1", "one big step", Unit.Constant, "Checking all guesses costs about one normal decode step."),
                "+", new(N(s.W.GuessCostPercent / 100), "cost of one guess", Unit.Constant, "One drafter step as a share of one big-model step."),
                "×", new(N(s.W.TokensDrafted), "tokens drafted", Unit.Count, "How many tokens the drafter guesses each time.")],
            InYourHead = _ => "Keep 3, pay 1.2: 2.5 times faster. Keep 2: 1.7 times.",
            UnitCheck = "tokens per step ÷ cost per step = times faster",
            Trap = "On a busy GPU the checking is no longer free, and the gain can drop below 1×.",
            Verdict = s => s.DraftSpeedUp < 1 ? ("Slower than no drafting: too much effort for too few good guesses.", true) : ("This holds with few users on the GPU. It fades as the batch grows.", false),
            Say = s => $"Speculative decoding could give about {N(s.DraftSpeedUp, 1)}× per user at low concurrency. I would measure acceptance on their own prompts first.",
        },
        new(StepId.Peak, "Peak load", "What load do you size for?", "Is the average over the busy hour or the whole day? Are there known spikes?",
            "Requests arrive like customers in a shop: an average of 10 a second sometimes means 6 and sometimes 15. Size for the busy seconds.")
        {
            ResultName = "Peak load (p95)", ResultUnit = Unit.Speed, Inputs = ["load"],
            Result = s => new(s.Peak, "req/s", N(s.Peak, 0) + " req/s"),
            Top = s => [new(N(s.W.AverageLoad) + "/s", "average load", Unit.Speed, "Average requests per second in the busy hour."),
                "+", new("1.65", "p95 factor", Unit.Constant, "95% of a bell curve lies below the average plus 1.65 typical swings. Use 2.33 for p99."),
                "×", new(N(Math.Sqrt(s.W.AverageLoad)), "√ average load", Unit.Speed, "The typical swing of random (Poisson) arrivals.")],
            InYourHead = s => $"√{N(s.W.AverageLoad)} ≈ {N(Math.Sqrt(s.W.AverageLoad), 1)}, times 1.65 ≈ {N(1.65 * Math.Sqrt(s.W.AverageLoad), 1)}. Add it: {N(s.PeakShortcut, 1)}. The app uses the exact Poisson value, {N(s.Peak, 0)}.",
            UnitCheck = "requests per second + swing = requests per second",
            Trap = "Adding a flat 20% to every service. Small services swing more in proportion.",
            Verdict = s => ($"You need {N((s.Peak / s.W.AverageLoad - 1) * 100, 0)}% more than the average.", false),
            Say = s => $"{PerSecond(s.W.AverageLoad, "request", "requests")} on average means sizing for {N(s.Peak, 0)} at p95.",
        },
        new(StepId.InFlight, "In flight", "How many requests are inside at once?", "Do users stream the answer, or wait for all of it?",
            "A restaurant. Guests arriving per minute × minutes each one stays = seats taken. This is Little's law.")
        {
            ResultName = "Requests in flight", ResultUnit = Unit.Count, Inputs = ["load", "ttft", "itl", "output"],
            Result = s => new(s.InFlight, "requests", N(s.InFlight, 0)),
            Top = s => [new(N(s.Peak, 0) + "/s", "peak load", Unit.Speed, "The p95 load."), "× (",
                new(N(s.W.TtftTarget) + " s", "TTFT", Unit.Time, "Time to first token: the wait before text starts."),
                "+", new(N(s.W.ItlTargetMs) + " ms", "ITL", Unit.Time, "Inter-token latency: the gap between two tokens."),
                "×", new(N(s.W.OutputTokens - 1, 0), "output tokens − 1", Unit.Count, "The first token is already covered by TTFT."), ")"],
            InYourHead = s => $"Skip the TTFT first: {N(s.W.OutputTokens, 0)} × {N(s.W.ItlTargetMs)} ms ≈ {N(s.W.OutputTokens * s.W.ItlTargetMs / 1000)} s. Then {N(s.Peak, 0)} × about {N(s.StaySeconds, 1)}.",
            UnitCheck = "requests per second × seconds = requests",
            Trap = "Requests per second is not concurrent users. With long answers, concurrency is far larger.",
            Verdict = s => ($"Each request stays about {N(s.StaySeconds, 1)} s. This is what the KV cache and the batch must hold.", false),
            Say = s => $"Each request stays about {N(s.StaySeconds, 1)} s, so about {N(s.InFlight, 0)} are in flight at peak.",
        },
        new(StepId.Copies, "Copies", "How many copies of the model?", "Has one copy been benchmarked at these lengths and targets?",
            "A copy (or instance) is one complete running model that answers requests on its own. Fill copies like buckets, and always round up.")
        {
            ResultName = "Copies (instances)", ResultUnit = Unit.Count, Inputs = ["copyload", "load"],
            Result = s => new(s.Copies, "copies", N(s.Copies, 0)),
            Top = s => [new(N(s.Peak, 0) + "/s", "peak load", Unit.Speed, "The p95 load.")],
            Bottom = s => [new(N(s.W.CopyLoad) + "/s", "one copy holds", Unit.Speed, "Benchmark one copy (for example with AIPerf) at the highest load that still meets TTFT and ITL.")],
            InYourHead = s => $"{N(s.Peak, 0)} ÷ {N(s.W.CopyLoad)} = {N(s.Peak / s.W.CopyLoad, 1)}, round up to {N(s.Copies, 0)}.",
            UnitCheck = "requests per second ÷ requests per second per copy = copies",
            Trap = "Always ask: per copy or per server? And never quote the benchmark as if it were a spec.",
            Verdict = s => s.InFlightPerCopy > s.RequestsThatFit ? ($"Memory check fails: {N(s.InFlightPerCopy, 0)} in flight per copy, but only {N(s.RequestsThatFit, 0)} fit.", true)
                : ($"Memory check passes: {N(s.InFlightPerCopy, 0)} in flight per copy, and {N(s.RequestsThatFit, 0)} fit.", false),
            Say = s => $"A benchmark says one copy holds {PerSecond(s.W.CopyLoad, "request", "requests")} within the targets, so I need {Count(s.Copies, "copy", "copies")}.",
        },
        new(StepId.Servers, "Servers", "How many servers is that?", "Do you want one spare server (N+1)? How fast will traffic grow?",
            "A server (node) has 8 GPUs. TP is GPUs per copy, so 8 ÷ TP copies fit on each server. A desktop card counts PCs instead: one copy per PC.")
        {
            ResultName = "Servers (nodes)", ResultNameFor = s => s.Desktop ? "PCs (one per copy)" : "Servers (nodes)", ResultUnit = Unit.Count, Inputs = ["tp", "copyload"],
            Result = s => new(s.Servers, s.Desktop ? "PCs" : "servers", N(s.Servers, 0)),
            Top = s => [new(N(s.Copies, 0), "copies", Unit.Count, "Complete running models."),
                "×", new(N(s.W.Tp), "GPUs per copy (TP)", Unit.Count, "TP2 means each copy is split over 2 GPUs. It does not mean 2 servers or 2 copies.")],
            Bottom = s => [s.Desktop ? new(N(s.ServerGpus), "GPUs per PC", Unit.Constant, "A desktop card: one PC per copy, with its own card or cards.")
                : new("8", "GPUs per server", Unit.Constant, "An HGX or DGX server holds 8 GPUs.")],
            InYourHead = s => s.Desktop ? $"One PC per copy: {Count(s.Copies, "copy", "copies")}, {Count(s.Servers, "PC", "PCs")}."
                : $"8 ÷ TP{s.W.Tp} = {Count(8 / s.W.Tp, "copy", "copies")} per server. {N(s.Copies, 0)} ÷ {8 / s.W.Tp}, round up.",
            UnitCheck = "GPUs ÷ GPUs per server (or PC) = servers (or PCs)",
            Trap = "Mixing up instance, node and TP. Instance = one copy. Node = one server. TP = GPUs per copy.",
            Verdict = s => s.Desktop ? ($"A desktop card: count PCs, not 8-GPU servers. {Count(s.Servers, "PC", "PCs")} at peak; one failure and you miss the target, so keep a spare.", false)
                : (s.Servers * 8 / s.W.Tp - s.Copies) is > 0 and var spare ? ($"{Count(spare, "more copy fits", "more copies fit")} in the empty slots: that is your headroom.", false)
                : ("Every slot is full. One failure at peak and you miss the target, so offer N+1.", false),
            Say = s => s.Desktop ? $"At TP{s.W.Tp} that is {Count(s.Gpus, "GPU", "GPUs")} in {Count(s.Servers, "PC", "PCs")}, plus a spare for N+1."
                : $"At TP{s.W.Tp} that is {Count(s.Gpus, "GPU", "GPUs")}, so {Count(s.Servers, "server", "servers")}, plus one for N+1.",
        },
        new(StepId.Cost, "Cost per million", "What do a million tokens cost?", "Cloud or on-premises? Does traffic follow office hours?",
            "A taxi by the hour. You pay whether it carries someone or not, so idle time makes every ride dearer.")
        {
            ResultName = "Per 1M output tokens", ResultUnit = Unit.Money, Inputs = ["price", "busy", "copyload", "output", "tp"],
            Result = s => new(s.CostPerMillion, "$", Money(s.CostPerMillion)),
            Top = s => [new(Money(s.W.PricePerGpuHour), "price per GPU-hour", Unit.Money, "What one GPU costs for one hour, busy or not.")],
            Bottom = s => [new(N(s.TokensPerSecondPerGpu, 0), "tokens/s per GPU", Unit.Speed, $"Requests/s per copy × output tokens ÷ GPUs per copy: {N(s.W.CopyLoad)} × {N(s.W.OutputTokens, 0)} ÷ {s.W.Tp}."),
                "×", new("3,600", "seconds per hour", Unit.Constant, "Turns tokens per second into tokens per hour."),
                "×", new(N(s.W.BusyPercent) + "%", "busy share", Unit.Constant, "Utilisation: the part of the hour with real traffic."), "÷ 1M"],
            InYourHead = s => $"1,000 tokens/s non-stop is 3.6M an hour. Here: {N(s.TokensPerSecondPerGpu, 0)} tokens/s at {N(s.W.BusyPercent)}% busy = {N(s.MillionTokensPerGpuHour)}M an hour.",
            UnitCheck = "money per hour ÷ tokens per hour = money per token",
            Trap = "Quoting the cost at 100% busy, or using the maximum speed instead of the speed at the latency target.",
            Verdict = s => (s.W.InputTokens >= 10 * s.W.OutputTokens ? $"Most of this work is reading: {N(s.W.InputTokens / s.W.OutputTokens, 0)} input tokens for each output token. Prefix caching is the lever."
                : s.W.BusyPercent < 100 ? $"Always busy, it would be {Money(s.CostPerMillion * s.W.BusyPercent / 100)}." : "No real service is busy 100% of the day.", false),
            Say = s => $"At {Money(s.W.PricePerGpuHour)} per GPU-hour and {N(s.W.BusyPercent)}% busy, that is about {Money(s.CostPerMillion)} per million output tokens. The first lever is {(s.W.InputTokens >= 10 * s.W.OutputTokens ? "prefix caching" : "utilisation")}.",
        },
    ];

    /// <summary>The split comparison works on a table of measurements, so it is built from them.</summary>
    public static Step TpChoice(IReadOnlyList<TpMeasurement> splits)
    {
        TpMeasurement? Best(Sizing s) => TpMeasurement.Best(splits, s.W.ItlTargetMs);
        return new(StepId.TpChoice, "Best split", "Which split serves the most, fast enough?", "Is the ITL target p50 or p95? Are all 8 GPUs connected with NVLink?",
            "You always have the same 8 GPUs: many small copies, or a few big ones. A big copy writes faster for each user, but fewer copies fit on the server.")
        {
            ResultName = "Best split", ResultUnit = Unit.Count, Inputs = ["itl"],
            Result = s => Best(s) is { } b ? new(b.Tp, "GPUs per copy", "TP" + b.Tp) : new(0, "GPUs per copy", "None"),
            Top = s => Best(s) is { } b
                ? [new(N(b.CopiesPerServer), "copies per server", Unit.Count, "8 GPUs ÷ TP."), "×", new(N(b.CopyLoad) + "/s", "one copy holds", Unit.Speed, "From the benchmark table."), "=", new(N(b.ServerLoad) + "/s", "whole server", Unit.Speed, "This is the number to compare, never the load of one copy.")]
                : [],
            InYourHead = _ => "Multiply first: copies × req/s per copy. Cross out the splits that miss the ITL target. Take the highest number left.",
            UnitCheck = "copies per server × requests per second per copy = requests per second per server",
            Trap = "Comparing the load of one copy. TP8 looks best there, but that one copy uses the whole server.",
            Verdict = s => Best(s) is { } b ? ($"TP{b.Tp} serves {N(b.ServerLoad)} req/s per server at {N(b.ItlMs)} ms, within the {N(s.W.ItlTargetMs)} ms target.", false)
                : ("No measured split meets this target. Use fewer bits, faster memory or a looser target.", true),
            Say = s => Best(s) is { } b ? $"I take the smallest TP that meets latency and spend the rest of the server on copies: TP{b.Tp}, {N(b.ServerLoad)} requests a second per server at {N(b.ItlMs)} ms."
                : $"None of the measured splits meets {N(s.W.ItlTargetMs)} ms, so I would change precision or GPU and measure again.",
        };
    }
}
