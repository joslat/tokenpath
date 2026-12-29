namespace InferenceLabs.Observatory.Model;

/// <summary>
/// One of AIPerf's live statistics over its run so far: the mean, the median, and the sum and count behind them (so two
/// readings give the mean between them). Milliseconds for latencies, tokens for lengths. Null when AIPerf has none yet.
/// </summary>
public sealed record AiperfStat(double? Avg, double? P50, double Sum, double Count)
{
    public static readonly AiperfStat None = new(null, null, 0, 0);

    /// <summary>The mean of what was added since <paramref name="earlier"/>, or null when nothing was.</summary>
    public double? MeanSince(AiperfStat? earlier)
    {
        double n = Count - (earlier?.Count ?? 0);
        return n > 0 ? (Sum - (earlier?.Sum ?? 0)) / n : null;
    }
}

/// <summary>
/// What a running AIPerf benchmark reports about itself (its <c>/api/metrics</c> and <c>/api/progress</c>), or what the
/// simulator's AIPerf-like client measured (<see cref="Simulated"/>). <see cref="At"/> is a hub time.
/// </summary>
public sealed record AiperfSnapshot
{
    public double At { get; init; }
    /// <summary>AIPerf's id for this run: a new id is a new run.</summary>
    public string BenchmarkId { get; init; } = "";
    /// <summary>The port AIPerf's API answers on (0 for the simulator's client).</summary>
    public int Port { get; init; }
    public bool Simulated { get; init; }
    public string Model { get; init; } = "";
    public int? Concurrency { get; init; }
    public double? RequestRate { get; init; }
    /// <summary>AIPerf's state: "profiling" while it measures; others while it starts or exports.</summary>
    public string State { get; init; } = "";
    /// <summary>
    /// The phase AIPerf is in: "warmup" (requests the server sees but AIPerf doesn't count), "profiling", or "" when it
    /// didn't say (no /api/progress answer, or the simulator).
    /// </summary>
    public string Phase { get; init; } = "";
    /// <summary>True once AIPerf counts what it sends: only then do its numbers and the server's cover the same requests.</summary>
    public bool Profiling => Simulated || Phase is "" or "profiling";
    /// <summary>How far the run is (0–100), from its duration or its request count; null when it has neither.</summary>
    public double? Percent { get; init; }
    public long Sent { get; init; }
    public long Completed { get; init; }
    public long Errors { get; init; }
    public AiperfStat Ttft { get; init; } = AiperfStat.None;
    public AiperfStat Itl { get; init; } = AiperfStat.None;
    /// <summary>Prompt tokens per request as AIPerf counted them, with its own tokenizer.</summary>
    public AiperfStat InputTokens { get; init; } = AiperfStat.None;
    /// <summary>Output tokens per request as AIPerf counted them.</summary>
    public AiperfStat OutputTokens { get; init; } = AiperfStat.None;
    /// <summary>Prompt tokens per request as the server reported them in each response's usage.</summary>
    public AiperfStat UsagePromptTokens { get; init; } = AiperfStat.None;
    public double? OutputTokensPerSecond { get; init; }

    /// <summary>"AIPerf" or "simulated AIPerf".</summary>
    public string Name => Simulated ? "simulated AIPerf" : "AIPerf";

    /// <summary>
    /// True when this run benchmarks a server serving <paramref name="model"/>: the same name, or the same last part
    /// when one side is a bare name or a local path (a served name such as "Qwen3-0.6B", or weights from a folder).
    /// Two different organisations' ids (meta/llama-3.1-8b-instruct, meta-llama/Llama-3.1-8B-Instruct) don't match.
    /// </summary>
    public bool Benchmarks(string? model)
    {
        if (string.IsNullOrWhiteSpace(model) || string.IsNullOrWhiteSpace(Model)) return false;
        if (string.Equals(Model, model, StringComparison.OrdinalIgnoreCase)) return true;
        static string Tail(string m) => m.TrimEnd('/')[(m.TrimEnd('/').LastIndexOf('/') + 1)..];
        static bool Loose(string m) => !m.Contains('/') || m.StartsWith('/') || m.StartsWith('.') || m.StartsWith('~') || m.Contains('\\');
        return (Loose(Model) || Loose(model)) && string.Equals(Tail(Model), Tail(model), StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// The same requests seen from both ends, over the same stretch of time: AIPerf's numbers (the client) beside vLLM's own
/// counters and histograms (the server), from the moment Observe found the run. Any value can be null: not reported yet,
/// or no request finished in the stretch. The server's numbers include every client, not only AIPerf.
/// </summary>
public sealed record AiperfComparison(
    double Seconds,
    double? ClientTtftMs, double? ServerTtftMs,
    double? ClientItlMs, double? ServerItlMs,
    double? ClientTokensPerSecond, double? ServerTokensPerSecond,
    double? ClientPromptTokens, double? ServerPromptTokens)
{
    /// <summary>Requests AIPerf finished in the window (its TTFT count): too few, and the two sides' means cover different requests.</summary>
    public double ClientRequests { get; init; }
    /// <summary>
    /// Observe's own agents used the server in this window too, so the server's means mix their requests with AIPerf's:
    /// only the throughput gap still means something.
    /// </summary>
    public bool AgentsShared { get; init; }
    public double? TtftGapMs => ClientTtftMs - ServerTtftMs;
    /// <summary>How much more the server generated than AIPerf received, in % of AIPerf's.</summary>
    public double? TokensGapPercent => ClientTokensPerSecond is > 0 ? (ServerTokensPerSecond - ClientTokensPerSecond) / ClientTokensPerSecond * 100 : null;
    public double? PromptGap => ServerPromptTokens - ClientPromptTokens;
}
