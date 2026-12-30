using InferenceSizer.Core;
using static InferenceLabs.Calculator.Guide.Fmt;

namespace InferenceLabs.Calculator.Guide;

/// <summary>One finger of the hand: one question a sizing answer must cover, and the steps that answer it.</summary>
/// <param name="Name">The question in one word: Fit, Fast, Flow, Fleet, Fee.</param>
/// <param name="Digit">Thumb, Index finger and so on.</param>
/// <param name="Mnemonic">Why this finger holds this question.</param>
public record Finger(string Name, string Digit, string Mnemonic, StepId[] Steps)
{
    public string Title => $"{Digit}: {Name}";
}

/// <summary>A piece that looks as if it belongs in a formula but does not, and why.</summary>
public record Distractor(string Name, string Reason);

/// <summary>
/// What recall mode needs for one step. Groups has one letter per formula piece (top first, then bottom):
/// pieces with the same letter may be placed in any order, because they are multiplied or added together.
/// </summary>
public record RecallCard(string Groups, Distractor[] Distractors);

/// <summary>"Inference on one hand": five fingers, eleven formulas, and the answer said finger by finger.</summary>
public static class Hand
{
    public static readonly Finger[] Fingers =
    [
        new("Fit", "Thumb", "Your thumb is the grip: if the model does not fit, nothing else matters.", [StepId.Weights, StepId.Kv, StepId.Fit]),
        new("Fast", "Index finger", "Your index finger points ahead: how soon does text start, and how fast does it run?", [StepId.Prefill, StepId.Decode, StepId.Drafting]),
        new("Flow", "Middle finger", "Your middle finger is the tallest: size for the peak.", [StepId.Peak, StepId.InFlight]),
        new("Fleet", "Ring finger", "Your ring finger is the commitment: how many servers do you promise?", [StepId.Copies, StepId.Servers]),
        new("Fee", "Little finger", "Your little finger is the small print: what does it cost?", [StepId.Cost]),
    ];

    /// <summary>The eleven steps in hand order, as a task of their own.</summary>
    public static readonly GuideTask Task = new("Inference on one hand", "All eleven formulas, finger by finger, from the thumb to the little finger.",
        [.. Fingers.SelectMany(f => f.Steps)]);

    public static int Count => Task.Steps.Length;

    public static Finger? FingerOf(StepId id) => Fingers.FirstOrDefault(f => f.Steps.Contains(id));

    /// <summary>Short names that fit on a finger segment.</summary>
    public static string Label(StepId id) => id switch
    {
        StepId.Weights => "Weights", StepId.Kv => "KV / token", StepId.Fit => "Users fit",
        StepId.Prefill => "Prefill", StepId.Decode => "Decode", StepId.Drafting => "Drafting",
        StepId.Peak => "Peak", StepId.InFlight => "In flight",
        StepId.Copies => "Copies", StepId.Servers => "Servers",
        StepId.Cost => "Cost / 1M",
        _ => Steps.Get(id).Short,
    };

    /// <summary>The live value as a finger segment shows it.</summary>
    public static string Value(StepId id, Sizing s) => id == StepId.Peak ? $"{N(s.Peak, 0)}/s" : Steps.Get(id).Result(s).Text;

    /// <summary>
    /// The recall card for a step on this workload. A desktop card's fit formula has one piece more (the desktop's
    /// share, subtracted like the weights, so the two go in either order).
    /// </summary>
    public static RecallCard RecallFor(StepId id, Sizing s) =>
        id == StepId.Fit && s.Desktop ? Recall[id] with { Groups = "aabbcc" } : Recall[id];

    public static readonly IReadOnlyDictionary<StepId, RecallCard> Recall = new Dictionary<StepId, RecallCard>
    {
        [StepId.Weights] = new("aa", [new("bandwidth", "Bandwidth gives speed, not size. It belongs to the decode floor."), new("layers", "The parameter count already includes every layer.")]),
        [StepId.Kv] = new("aaaaa", [new("query heads", "The classic slip. Only the KV heads are stored: using 64 query heads instead of 8 KV heads makes the cache 8 times too big."),
            new("parameters", "KV size depends on the shape of attention, not on the total parameter count.")]),
        [StepId.Fit] = new("aabcc", [new("requests per second", "That is the arrival rate. This formula is only about space."), new("TFLOPS", "Compute does not decide what fits.")]),
        [StepId.Prefill] = new("aaabb", [new("bandwidth", "Reading a prompt handles many tokens per weight read, so it waits on maths, not on memory. Bandwidth is for decode."),
            new("output tokens", "Output has not started yet.")]),
        [StepId.Decode] = new("abb", [new("TFLOPS", "At small batch the maths units mostly wait for memory. TFLOPS is for prefill."),
            new("input tokens", "The prompt adds KV reads, but the floor counts only the weights.")]),
        [StepId.Drafting] = new("abcc", [new("batch size", "Batch decides when the gain fades, but it is not in the simple formula."), new("bandwidth", "It cancels out: this compares steps with steps.")]),
        [StepId.Peak] = new("abb", [new("a flat 20%", "Small services swing more in proportion: +20% at 64 per second, but +50% at 10."), new("ITL", "Latency comes next, in Little's law.")]),
        [StepId.InFlight] = new("abcc", [new("input tokens", "Their cost is already inside TTFT."), new("TP", "Little's law does not care about hardware.")]),
        [StepId.Copies] = new("ab", [new("req/s per server", "Always ask: per copy or per server? This formula needs per copy."), new("average load", "You would miss your targets in every busy second.")]),
        [StepId.Servers] = new("aab", [new("req/s one copy holds", "Already used, to get the number of copies."), new("KV heads", "KV heads belong to the KV cache, not to how GPUs are grouped into servers.")]),
        [StepId.Cost] = new("abbb", [new("peak tokens/s", "Use the speed at the latency target. The maximum looks cheap and makes users wait."), new("servers", "Cost per token does not depend on the size of the fleet.")]),
    };

    /// <summary>The whole answer in five sentences, one per finger, with these numbers.</summary>
    public static (string Finger, string Text)[] Say(Sizing s)
    {
        var w = s.W;
        var model = w.Model.Name.Split(" (")[0];
        return
        [
            ("Fit", $"{model} in {w.Weights.Name} is {N(s.WeightsGb)} GB. " + (s.RequestsThatFit > 0
                ? $"With TP{w.Tp} on {w.Gpu.Name}, that leaves {N(s.FreeGb)} GB for KV cache, so about {N(s.RequestsThatFit, 0)} requests per copy."
                : $"It does not fit with room for users on TP{w.Tp} {w.Gpu.Name}, so I would change precision, TP or GPU first.")),
            ("Fast", $"Prefill takes about {Seconds(s.PrefillWithAttention)} against a {N(w.TtftTarget)} s TTFT target{(s.PrefillWithAttention > w.TtftTarget ? ", which misses it" : "")}. "
                + $"The decode floor is {N(s.DecodeFloorMs)} ms against {N(w.ItlTargetMs)} ms ITL{(s.DecodeFloorMs > w.ItlTargetMs ? ", so this setup cannot work" : "")}; "
                + $"with the KV reads{(w.Model.IsMoe ? $" and the {N(s.ExpertShareAtPeak * 100, 0)}% of experts a full batch picks" : "")} at peak, about {N(s.OperatingItlMs)} ms."),
            ("Flow", $"{PerSecond(w.AverageLoad, "request", "requests")} on average means sizing for {N(s.Peak, 0)} at p95. Each stays about {N(s.StaySeconds, 1)} s, so about {N(s.InFlight, 0)} are in flight."),
            ("Fleet", $"A benchmark says one copy holds {N(w.CopyLoad)} req/s at the target. That is {Count(s.Copies, "copy", "copies")}, {Count(s.Gpus, "GPU", "GPUs")}, "
                + (s.Desktop ? $"{Count(s.Servers, "PC", "PCs")}, plus a spare." : $"{Count(s.Servers, "server", "servers")}, plus one for N+1.")),
            ("Fee", $"At {Money(w.PricePerGpuHour)} per GPU-hour and {N(w.BusyPercent)}% busy, that is about {Money(s.CostPerMillion)} per million output tokens. "
                + (w.InputTokens >= 10 * w.OutputTokens ? "Most of the work is reading input, so the first lever is prefix caching." : "The first lever is utilisation.")),
        ];
    }
}
