using System.Globalization;
using InferenceLabs.Observatory.Model;

namespace InferenceLabs.Observatory.Replay;

/// <summary>
/// What a recorded run did, read from its session file, for comparing two runs: the server's numbers over time
/// (tokens per second, running, waiting, KV cache) and each call's time to first token and inter-token latency, all
/// timed from the moment the agents started.
/// </summary>
public sealed record RunProfile
{
    public string Title { get; init; } = "";
    public int Agents { get; init; }
    public double Seconds { get; init; }
    public IReadOnlyList<(double T, double V)> TokensPerSecond { get; init; } = [];
    public IReadOnlyList<(double T, double V)> Running { get; init; } = [];
    public IReadOnlyList<(double T, double V)> Waiting { get; init; } = [];
    public IReadOnlyList<(double T, double V)> KvPercent { get; init; } = [];
    /// <summary>Each call's time to first token, at the time the call started.</summary>
    public IReadOnlyList<(double T, double Ms)> Ttft { get; init; } = [];
    /// <summary>Each call's mean gap between tokens after the first, at the time the call started.</summary>
    public IReadOnlyList<(double T, double Ms)> Itl { get; init; } = [];
    public int Calls => Ttft.Count;
    public double? TtftP50Ms => Median(Ttft.Select(x => x.Ms));
    public double? ItlP50Ms => Median(Itl.Select(x => x.Ms));
    public double? PeakTokensPerSecond => TokensPerSecond.Count > 0 ? TokensPerSecond.Max(x => x.V) : null;
    public double? PeakWaiting => Waiting.Count > 0 ? Waiting.Max(x => x.V) : null;
    public double? PeakKvPercent => KvPercent.Count > 0 ? KvPercent.Max(x => x.V) : null;
    /// <summary>The share of prompt tokens found in the prefix cache during the run, when the server reported it.</summary>
    public double? PrefixHitPercent { get; init; }
    public double? Preemptions { get; init; }
    /// <summary>Output tokens per second over the whole run: every call's tokens over the run's length.</summary>
    public double? MeanTokensPerSecond { get; init; }

    static double? Median(IEnumerable<double> values)
    {
        var v = values.Where(double.IsFinite).OrderBy(x => x).ToList();
        if (v.Count == 0) return null;
        return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }

    /// <summary>The run in a session: from its first Run agents to its last end (or the end of the file).</summary>
    public static RunProfile From(ObserveSession session)
    {
        var events = session.Events;
        var first = events.OfType<BatchStartEvent>().FirstOrDefault();
        double start = first?.T ?? (events.Count > 0 ? events.Min(e => e.T) : 0);
        double end = events.OfType<BatchEndEvent>().LastOrDefault()?.T ?? (events.Count > 0 ? events.Max(e => e.T) : start);
        if (end < start) end = events.Count > 0 ? events.Max(e => e.T) : start;

        // Calls: start time, first token, last token, tokens.
        var calls = new Dictionary<long, (double Start, double? First, double Last, int Tokens, int FirstCount)>();
        long outputTokens = 0;
        foreach (var e in events)
        {
            switch (e)
            {
                case CallStartEvent c: calls[c.Id] = (c.T, null, c.T, 0, 0); break;
                case TokensEvent t when calls.TryGetValue(t.Id, out var k):
                    calls[t.Id] = k.First is null ? (k.Start, t.T, t.T, t.Count, t.Count) : (k.Start, k.First, t.T, k.Tokens + t.Count, k.FirstCount);
                    outputTokens += t.Count;
                    break;
            }
        }
        var ttft = new List<(double, double)>();
        var itl = new List<(double, double)>();
        foreach (var (s, f, l, n, fc) in calls.Values.OrderBy(c => c.Start))
        {
            if (f is not double ft) continue;
            ttft.Add((s - start, (ft - s) * 1000));
            if (n - fc >= 1 && l > ft) itl.Add((s - start, (l - ft) / (n - fc) * 1000));
        }

        // The server's numbers: rates from counter deltas, gauges as they are.
        var tps = new List<(double, double)>();
        var running = new List<(double, double)>();
        var waiting = new List<(double, double)>();
        var kv = new List<(double, double)>();
        MetricsSnapshot? prev = null, firstSnap = null, lastSnap = null;
        foreach (var m in events.OfType<MetricsEvent>())
        {
            var s = m.Snapshot;
            double t = m.T - start;
            if (m.T >= start - 1 && m.T <= end + 1)
            {
                firstSnap ??= s;
                lastSnap = s;
                if (s.Running is double r) running.Add((t, r));
                if (s.Waiting is double w) waiting.Add((t, w));
                if (s.KvUsage is double u) kv.Add((t, u * 100));
                if (prev is { GenerationTokens: double g0 } && s.GenerationTokens is double g1 && s.At > prev.At && g1 >= g0)
                    tps.Add((t, (g1 - g0) / (s.At - prev.At)));
            }
            prev = s;
        }
        double? hit = firstSnap is { PrefixQueries: double q0, PrefixHits: double h0 } && lastSnap is { PrefixQueries: double q1, PrefixHits: double h1 } && q1 > q0
            ? (h1 - h0) / (q1 - q0) * 100 : null;
        double? preempt = firstSnap?.Preemptions is double p0 && lastSnap?.Preemptions is double p1 ? Math.Max(0, p1 - p0) : null;

        double seconds = Math.Max(0, end - start);
        return new RunProfile
        {
            Title = session.Header.Describe(),
            Agents = first?.Agents ?? session.Header.Agents,
            Seconds = seconds,
            TokensPerSecond = tps,
            Running = running,
            Waiting = waiting,
            KvPercent = kv,
            Ttft = ttft,
            Itl = itl,
            PrefixHitPercent = hit,
            Preemptions = preempt,
            MeanTokensPerSecond = seconds > 0 && outputTokens > 0 ? outputTokens / seconds : null,
        };
    }

    /// <summary>What differs between two runs, in a few sentences: B against A.</summary>
    public static IReadOnlyList<string> Compare(RunProfile a, RunProfile b, string nameA = "A", string nameB = "B")
    {
        static string F(FormattableString f) => f.ToString(CultureInfo.InvariantCulture);
        static string Ratio(double x, double y) => y <= 0 ? "" : x / y >= 1 ? F($"{x / y:0.#}× higher") : F($"{y / x:0.#}× lower");
        var lines = new List<string>();
        // The run that waited more, the one with more agents: the sentences name whichever it is.
        var (queued, qName) = (b.PeakWaiting ?? 0) >= (a.PeakWaiting ?? 0) ? (b, nameB) : (a, nameA);
        var (more, mName, fewer) = b.Agents >= a.Agents ? (b, nameB, a) : (a, nameA, b);
        if (a.TtftP50Ms is double ta && b.TtftP50Ms is double tb)
            lines.Add(F($"Time to first token (p50): {ta:0} ms in {nameA}, {tb:0} ms in {nameB}, {Ratio(tb, ta)} in {nameB}.") +
                      (queued.PeakWaiting is > 0 ? F($" Up to {queued.PeakWaiting:0} requests waited in {qName}: its first tokens include time in the queue.") : ""));
        if (a.ItlP50Ms is double ia && b.ItlP50Ms is double ib)
            lines.Add(F($"Inter-token latency (p50): {ia:0.0} ms in {nameA}, {ib:0.0} ms in {nameB}, {Ratio(ib, ia)} in {nameB}.") +
                      (Math.Abs(ib / ia - 1) <= 0.15 ? " Decode speed per user barely moved."
                       : more.Agents > fewer.Agents && more.ItlP50Ms > fewer.ItlP50Ms ? $" {mName} carries more sequences in each step, so each user's tokens come slower."
                       : " Same load, different speed per token: compare the cards or the servers."));
        if (a.MeanTokensPerSecond is double ga && b.MeanTokensPerSecond is double gb)
            lines.Add(F($"Output tokens per second over the run: {ga:0} in {nameA}, {gb:0} in {nameB}, {Ratio(gb, ga)} in {nameB}.") +
                      (more.Agents > fewer.Agents && more.MeanTokensPerSecond > fewer.MeanTokensPerSecond * 1.5
                          ? $" Batching: in {mName}, one weight read serves every sequence in the step." : ""));
        if (a.PrefixHitPercent is double pa && b.PrefixHitPercent is double pb && Math.Abs(pa - pb) >= 5)
            lines.Add(F($"Prefix-cache hit rate: {pa:0}% in {nameA}, {pb:0}% in {nameB}: ") +
                      (pb < pa ? $"{nameB} prefilled more of its prompts again, which costs TTFT." : $"{nameB} reused more of its prompts, which saves TTFT."));
        if (b.Preemptions is > 0 || a.Preemptions is > 0)
            lines.Add(F($"Preemptions: {a.Preemptions ?? 0:0} in {nameA}, {b.Preemptions ?? 0:0} in {nameB}: a preempted request frees its KV blocks and is recomputed later."));
        return lines;
    }
}
