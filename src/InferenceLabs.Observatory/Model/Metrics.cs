namespace InferenceLabs.Observatory.Model;

/// <summary>A Prometheus histogram folded over its label sets: cumulative counts per upper bound.</summary>
public sealed record Histogram(double[] UpperBounds, double[] Cumulative, double Sum, double Count)
{
    /// <summary>The q-quantile by linear interpolation inside the bucket (as Prometheus' histogram_quantile does).</summary>
    public double? Quantile(double q)
    {
        if (Count <= 0 || UpperBounds.Length == 0) return null;
        double rank = q * Count;
        double prevBound = 0, prevCum = 0;
        for (int i = 0; i < UpperBounds.Length; i++)
        {
            double bound = UpperBounds[i], cum = Cumulative[i];
            if (cum >= rank)
            {
                if (double.IsPositiveInfinity(bound)) return prevBound;   // above the last finite bucket
                double inBucket = cum - prevCum;
                double f = inBucket > 0 ? (rank - prevCum) / inBucket : 0;
                return prevBound + (bound - prevBound) * f;
            }
            prevBound = double.IsPositiveInfinity(bound) ? prevBound : bound;
            prevCum = cum;
        }
        return prevBound;
    }

    public double? Mean => Count > 0 ? Sum / Count : null;

    /// <summary>The bucket the q-quantile falls in: (lower bound, upper bound; +∞ above the last finite bound).</summary>
    public (double Low, double High)? BucketOf(double q)
    {
        if (Count <= 0 || UpperBounds.Length == 0) return null;
        double rank = q * Count, prevBound = 0;
        for (int i = 0; i < UpperBounds.Length; i++)
        {
            if (Cumulative[i] >= rank) return (prevBound, UpperBounds[i]);
            if (!double.IsPositiveInfinity(UpperBounds[i])) prevBound = UpperBounds[i];
        }
        return (prevBound, double.PositiveInfinity);
    }

    /// <summary>Observations between <paramref name="earlier"/> and this one (null on a reset or a bucket change).</summary>
    public Histogram? Since(Histogram? earlier)
    {
        if (earlier is null) return this;
        if (earlier.UpperBounds.Length != UpperBounds.Length || earlier.Count > Count) return null;
        var cum = new double[Cumulative.Length];
        for (int i = 0; i < cum.Length; i++) cum[i] = Math.Max(0, Cumulative[i] - earlier.Cumulative[i]);
        return new Histogram(UpperBounds, cum, Sum - earlier.Sum, Count - earlier.Count);
    }
}

/// <summary>
/// What the server's Prometheus endpoint reported at one moment. Every value is optional: a metric
/// the server doesn't expose stays null and the UI says "not reported".
/// </summary>
public sealed record MetricsSnapshot
{
    /// <summary>Seconds on the observatory clock when this was read.</summary>
    public double At { get; init; }
    /// <summary>The path that answered (/metrics or /v1/metrics).</summary>
    public string Path { get; init; } = "/metrics";

    public double? Running { get; init; }
    public double? Waiting { get; init; }
    /// <summary>KV-cache usage as a fraction 0..1.</summary>
    public double? KvUsage { get; init; }
    public double? PromptTokens { get; init; }
    public double? GenerationTokens { get; init; }
    public double? PrefixQueries { get; init; }
    public double? PrefixHits { get; init; }
    /// <summary>Older vLLM (V0) reports a hit-rate gauge instead of counters.</summary>
    public double? PrefixHitRateGauge { get; init; }
    public double? Preemptions { get; init; }
    public double? RequestSuccess { get; init; }

    public Histogram? Ttft { get; init; }
    public Histogram? Itl { get; init; }
    public Histogram? E2e { get; init; }
    public Histogram? QueueTime { get; init; }
    /// <summary>Prompt tokens per finished request (vllm:request_prompt_tokens): exact, unlike prompt tokens ÷ requests,
    /// which counts a prompt when its prefill runs but its request only when it ends.</summary>
    public Histogram? PromptLength { get; init; }
    /// <summary>Generated tokens per finished request (vllm:request_generation_tokens), counted when the request ends: the
    /// moment a client such as AIPerf counts them too, unlike generation_tokens_total, which grows token by token.</summary>
    public Histogram? GenerationLength { get; init; }

    /// <summary>From vllm:cache_config_info's labels.</summary>
    public int? NumGpuBlocks { get; init; }
    public int? BlockSize { get; init; }

    /// <summary>Which metric names were found (normalised, without the "vllm:" prefix).</summary>
    public IReadOnlySet<string> Found { get; init; } = new HashSet<string>();

    /// <summary>
    /// Each engine's own numbers, in engine order, when the series name two engines or more (the simulator's two
    /// replicas, say); null for one. The fields above are then the whole server's: sums, and the fullest KV cache.
    /// </summary>
    public IReadOnlyList<EngineMetrics>? Engines { get; init; }

    public double? KvCapacityTokens => NumGpuBlocks is int b && BlockSize is int s ? (double)b * s : null;
}

/// <summary>One engine's share of a <see cref="MetricsSnapshot"/>: the numbers the page shows per replica.</summary>
public sealed record EngineMetrics
{
    /// <summary>The series' engine label ("0", "1"…).</summary>
    public string Engine { get; init; } = "0";
    public double? Running { get; init; }
    public double? Waiting { get; init; }
    /// <summary>KV-cache usage as a fraction 0..1.</summary>
    public double? KvUsage { get; init; }
    public double? PrefixQueries { get; init; }
    public double? PrefixHits { get; init; }
    public double? Preemptions { get; init; }
    public int? NumGpuBlocks { get; init; }

    /// <summary>Hits ÷ queries since the engine started, in tokens (null before its first lookup).</summary>
    public double? PrefixHitRate => PrefixQueries is double q && q > 0 && PrefixHits is double h ? Math.Clamp(h / q, 0, 1) : null;
}

/// <summary>Rates and window statistics derived from two consecutive snapshots.</summary>
public sealed record MetricsWindow
{
    public double Seconds { get; init; }
    public double? GenerationTokensPerSecond { get; init; }
    public double? PromptTokensPerSecond { get; init; }
    public double? RequestsPerSecond { get; init; }
    public double? GenerationTokens { get; init; }
    public double? RequestsFinished { get; init; }
    /// <summary>Prefix-cache hits ÷ queries in this window (tokens), or null when nothing was queried.</summary>
    public double? PrefixHitRate { get; init; }
    /// <summary>Server TTFT mean in this window: the histogram's Δsum ÷ Δcount, exact.</summary>
    public double? TtftMean { get; init; }
    /// <summary>Median by linear interpolation inside a bucket: with few requests per window, mostly a bucket's midpoint.</summary>
    public double? TtftP50 { get; init; }
    public (double Low, double High)? TtftP50Bucket { get; init; }
    public double? TtftCount { get; init; }
    public double? ItlMean { get; init; }
    public double? Preemptions { get; init; }

    public static MetricsWindow? Between(MetricsSnapshot? prev, MetricsSnapshot cur)
    {
        if (prev is null) return null;
        double dt = cur.At - prev.At;
        if (dt <= 1e-3) return null;
        static double? D(double? a, double? b) => a is double x && b is double y && y >= x ? y - x : null;
        var gen = D(prev.GenerationTokens, cur.GenerationTokens);
        var prompt = D(prev.PromptTokens, cur.PromptTokens);
        var req = D(prev.RequestSuccess, cur.RequestSuccess);
        var q = D(prev.PrefixQueries, cur.PrefixQueries);
        var h = D(prev.PrefixHits, cur.PrefixHits);
        var ttft = cur.Ttft?.Since(prev.Ttft);
        var itl = cur.Itl?.Since(prev.Itl);
        return new MetricsWindow
        {
            Seconds = dt,
            GenerationTokens = gen,
            GenerationTokensPerSecond = gen / dt,
            PromptTokensPerSecond = prompt / dt,
            RequestsFinished = req,
            RequestsPerSecond = req / dt,
            PrefixHitRate = q is double qq && qq > 0 && h is double hh ? Math.Clamp(hh / qq, 0, 1) : null,
            TtftMean = ttft is { Count: > 0 } ? ttft.Mean : null,
            TtftP50 = ttft is { Count: > 0 } ? ttft.Quantile(0.5) : null,
            TtftP50Bucket = ttft is { Count: > 0 } ? ttft.BucketOf(0.5) : null,
            TtftCount = ttft?.Count,
            ItlMean = itl is { Count: > 0 } ? itl.Mean : null,
            Preemptions = D(prev.Preemptions, cur.Preemptions),
        };
    }
}

/// <summary>One nvidia-smi line (or the simulator's equivalent).</summary>
public sealed record GpuSample(
    string Name,
    double? UtilizationPercent,
    double? MemoryUsedMiB,
    double? MemoryTotalMiB,
    double? PowerW,
    double? PowerLimitW,
    double At,
    bool Simulated = false);
