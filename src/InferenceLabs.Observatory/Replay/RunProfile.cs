using System.Globalization;
using InferenceLabs.Observatory.Model;

namespace InferenceLabs.Observatory.Replay;

/// <summary>
/// What a recorded run did, read from its session file, for comparing two runs: the server's numbers over time
/// (tokens per second, running, waiting, KV cache) and each call's time to first token and inter-token latency, all
/// timed from the moment the agents first started. <see cref="Seconds"/> and the mean rate count only the time while
/// agents ran; the time lines span the whole recording, gaps between batches included (Record stops 2 s after a run).
/// </summary>
public sealed record RunProfile
{
    public string Title { get; init; } = "";
    /// <summary>The card the run used, short ("RTX 3070", "H100 SXM"), when the session says.</summary>
    public string? Card { get; init; }
    public int Agents { get; init; }
    public int Batches { get; init; }
    /// <summary>Seconds while agents ran, summed over the batches.</summary>
    public double Seconds { get; init; }
    public IReadOnlyList<(double T, double V)> TokensPerSecond { get; init; } = [];
    public IReadOnlyList<(double T, double V)> Running { get; init; } = [];
    public IReadOnlyList<(double T, double V)> Waiting { get; init; } = [];
    public IReadOnlyList<(double T, double V)> KvPercent { get; init; } = [];
    /// <summary>Each call's time to first token, at the time the call started, with the agent step it served.</summary>
    public IReadOnlyList<(double T, double Ms, AgentStep Step)> Calls { get; init; } = [];
    /// <summary>Each call's mean gap between tokens after the first, at the time the call started.</summary>
    public IReadOnlyList<(double T, double Ms)> Itl { get; init; } = [];
    /// <summary>Calls that failed (not cancelled): they have no first token, so they're in no time.</summary>
    public int Failed { get; init; }
    public IReadOnlyList<(double T, double Ms)> Ttft => Calls.Select(c => (c.T, c.Ms)).ToList();
    /// <summary>TTFT p50 for one kind of call: an agent's plan call waits for its prompt, its answer call reuses it.</summary>
    public double? TtftP50Ms(AgentStep step) => Median(Calls.Where(c => c.Step == step).Select(c => c.Ms));
    public IEnumerable<AgentStep> Steps => Calls.Select(c => c.Step).Distinct().OrderBy(s => s);
    public double? ItlP50Ms => Median(Itl.Select(x => x.Ms));
    public double? PeakTokensPerSecond => TokensPerSecond.Count > 0 ? TokensPerSecond.Max(x => x.V) : null;
    public double? PeakWaiting => Waiting.Count > 0 ? Waiting.Max(x => x.V) : null;
    public double? PeakKvPercent => KvPercent.Count > 0 ? KvPercent.Max(x => x.V) : null;
    /// <summary>The share of prompt tokens found in the prefix cache during the run, when the server reported it.</summary>
    public double? PrefixHitPercent { get; init; }
    /// <summary>The server counted prompt tokens but no prefix-cache lookups: caching was off.</summary>
    public bool PrefixCachingOff { get; init; }
    public double? Preemptions { get; init; }
    /// <summary>Output tokens per second while agents ran: every call's tokens over <see cref="Seconds"/>.</summary>
    public double? MeanTokensPerSecond { get; init; }

    internal static double? Median(IEnumerable<double> values)
    {
        var v = values.Where(double.IsFinite).OrderBy(x => x).ToList();
        if (v.Count == 0) return null;
        return v.Count % 2 == 1 ? v[v.Count / 2] : (v[v.Count / 2 - 1] + v[v.Count / 2]) / 2;
    }

    /// <summary>The runs in a session, from its first Run agents to its last end (or the end of the file).</summary>
    public static RunProfile From(ObserveSession session)
    {
        var events = session.Events;
        double fileStart = events.Count > 0 ? events.Min(e => e.T) : 0, fileEnd = events.Count > 0 ? events.Max(e => e.T) : 0;

        // Batches: each start to its end (a batch still running at the end of the file ends there).
        var batches = new List<(double Start, double End, int Agents)>();
        (double T, int Agents)? open = null;
        foreach (var e in events)
        {
            if (e is BatchStartEvent bs) { if (open is { } o) batches.Add((o.T, bs.T, o.Agents)); open = (bs.T, bs.Agents); }
            else if (e is BatchEndEvent be && open is { } o2) { batches.Add((o2.T, Math.Max(o2.T, be.T), o2.Agents)); open = null; }
        }
        if (open is { } last) batches.Add((last.T, Math.Max(last.T, fileEnd), last.Agents));
        double start = batches.Count > 0 ? batches[0].Start : fileStart;
        double end = batches.Count > 0 ? batches[^1].End : fileEnd;
        double seconds = batches.Count > 0 ? batches.Sum(b => b.End - b.Start) : Math.Max(0, fileEnd - fileStart);

        // Calls: start, step, first and last token time, text tokens, and the server's own count of completion tokens.
        var calls = new Dictionary<long, (double Start, AgentStep Step, double? First, double Last, int Tokens, int FirstCount, int? Usage)>();
        long outputTokens = 0;
        int failed = 0;
        foreach (var e in events)
        {
            switch (e)
            {
                case CallStartEvent c: calls[c.Id] = (c.T, c.Step, null, c.T, 0, 0, null); break;
                case TokensEvent t when calls.TryGetValue(t.Id, out var k):
                    calls[t.Id] = k.First is null
                        ? k with { First = t.T, Last = t.T, Tokens = t.Count, FirstCount = t.Count }
                        : k with { Last = Math.Max(k.Last, t.T), Tokens = k.Tokens + t.Count };
                    outputTokens += t.Count;
                    break;
                case CallEndEvent ce when ce.Usage is { } u && calls.TryGetValue(ce.Id, out var k2):
                    calls[ce.Id] = k2 with { Usage = u.CompletionTokens };
                    break;
                case CallFailEvent f when !f.Cancelled: failed++; break;
            }
        }
        var timed = new List<(double, double, AgentStep)>();
        var itl = new List<(double, double)>();
        foreach (var c in calls.Values.OrderBy(c => c.Start))
        {
            if (c.First is not double ft) continue;
            timed.Add((c.Start - start, (ft - c.Start) * 1000, c.Step));
            // Tokens after the first: from the chunks, or from the server's count when chunks carry several tokens
            // (its count includes the stop token, which streams no text).
            int after = Math.Max(c.Tokens - c.FirstCount, (c.Usage ?? 0) - 1 - c.FirstCount);
            if (after >= 1 && c.Last > ft) itl.Add((c.Start - start, (c.Last - ft) / after * 1000));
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
        double? hit = null;
        bool cachingOff = false;
        if (firstSnap is { PrefixQueries: double q0, PrefixHits: double h0 } && lastSnap is { PrefixQueries: double q1, PrefixHits: double h1 })
        {
            if (q1 > q0) hit = (h1 - h0) / (q1 - q0) * 100;
            else cachingOff = lastSnap.PromptTokens > firstSnap.PromptTokens;
        }
        double? preempt = firstSnap?.Preemptions is double p0 && lastSnap?.Preemptions is double p1 ? Math.Max(0, p1 - p0) : null;

        var h = session.Header;
        return new RunProfile
        {
            Title = h.Describe(),
            Card = h.Gpu is { Length: > 0 } g ? SessionHeader.ShortGpuName(g, h.BandwidthGbs) : null,
            Agents = batches.Count > 0 ? batches.Max(b => b.Agents) : h.Agents,
            Batches = batches.Count,
            Seconds = seconds,
            TokensPerSecond = tps,
            Running = running,
            Waiting = waiting,
            KvPercent = kv,
            Calls = timed,
            Itl = itl,
            Failed = failed,
            PrefixHitPercent = hit,
            PrefixCachingOff = cachingOff,
            Preemptions = preempt,
            MeanTokensPerSecond = seconds > 0 && outputTokens > 0 ? outputTokens / seconds : null,
        };
    }

    static string F(FormattableString f) => f.ToString(CultureInfo.InvariantCulture);

    /// <summary>B against A in words: "about the same" within 5%, a percentage below 1.5×, a ratio above.</summary>
    internal static string Change(double a, double b, string nameB)
    {
        if (a <= 0 || b <= 0) return "";
        double r = b / a;
        if (Math.Abs(r - 1) < 0.05) return "about the same";
        if (r >= 1.5) return F($"{r:0.#}× higher in {nameB}");
        if (r <= 1 / 1.5) return F($"{1 / r:0.#}× lower in {nameB}");
        return r > 1 ? F($"{(r - 1) * 100:0}% higher in {nameB}") : F($"{(1 - r) * 100:0}% lower in {nameB}");
    }

    static string Tail(string change) => change.Length == 0 ? "." : change == "about the same" ? ", about the same." : $", {change}.";

    static string StepWord(AgentStep s) => s switch { AgentStep.Plan => "plan calls", AgentStep.Answer => "answer calls", _ => "tool calls" };

    /// <summary>What differs between two runs, in a few sentences: B against A.</summary>
    public static IReadOnlyList<string> Compare(RunProfile a, RunProfile b, string nameA = "A", string nameB = "B")
    {
        var lines = new List<string>();
        bool cardsDiffer = a.Card is { } ca && b.Card is { } cb && !string.Equals(ca, cb, StringComparison.OrdinalIgnoreCase);
        if (cardsDiffer)
            lines.Add($"{nameA} ran on {a.Card}, {nameB} on {b.Card}: per-token speed compares the cards as much as the load.");

        // The run that waited more, the one with more agents: the sentences name whichever it is.
        var (queued, qName) = (b.PeakWaiting ?? 0) >= (a.PeakWaiting ?? 0) ? (b, nameB) : (a, nameA);
        var (more, mName, fewer) = b.Agents >= a.Agents ? (b, nameB, a) : (a, nameA, b);
        bool first = true;
        foreach (var step in a.Steps.Intersect(b.Steps).OrderBy(s => s))
        {
            if (a.TtftP50Ms(step) is not double ta || b.TtftP50Ms(step) is not double tb) continue;
            lines.Add(F($"Time to first token, {StepWord(step)} (p50): {ta:#,0} ms in {nameA}, {tb:#,0} ms in {nameB}") + Tail(Change(ta, tb, nameB)) +
                      (first && queued.PeakWaiting is > 0 ? F($" Up to {queued.PeakWaiting:0} requests waited in {qName}: its first tokens include time in the queue.") : ""));
            first = false;
        }
        if (a.ItlP50Ms is double ia && b.ItlP50Ms is double ib)
        {
            string why;
            if (Math.Abs(ib / ia - 1) <= 0.05) why = " Decode speed per user barely moved.";     // the same 5% as "about the same"
            else if (a.Agents == b.Agents) why = cardsDiffer ? " Same load, different speed per token: the cards differ." : " Same load, different speed per token: compare the servers.";
            else if (more.ItlP50Ms > fewer.ItlP50Ms) why = $" {mName} carries more sequences in each step, so each user's tokens come slower.";
            else why = $" {mName} is faster per token although it carries more sequences" + (cardsDiffer ? $": its card ({more.Card}) is faster." : ".");
            lines.Add(F($"Inter-token latency (p50): {ia:0.0} ms in {nameA}, {ib:0.0} ms in {nameB}") + Tail(Change(ia, ib, nameB)) + why);
        }
        if (a.MeanTokensPerSecond is double ga && b.MeanTokensPerSecond is double gb)
            lines.Add(F($"Output tokens per second while agents ran: {ga:#,0} in {nameA}, {gb:#,0} in {nameB}") + Tail(Change(ga, gb, nameB)) +
                      (more.Agents > fewer.Agents && more.MeanTokensPerSecond > fewer.MeanTokensPerSecond * 1.5
                          ? $" Batching: in {mName}, one weight read serves every sequence in the step." : ""));
        if (a.PrefixHitPercent is double pa && b.PrefixHitPercent is double pb && Math.Abs(pa - pb) >= 5)
        {
            string less = pb < pa ? nameB : nameA;
            lines.Add(F($"Prefix-cache hit rate: {pa:0}% in {nameA}, {pb:0}% in {nameB}: {less} found less of its prompts in the cache, so it prefilled more tokens."));
        }
        else if (a.PrefixCachingOff != b.PrefixCachingOff && (a.PrefixCachingOff ? b : a).PrefixHitPercent is double on)
        {
            string off = a.PrefixCachingOff ? nameA : nameB, onName = a.PrefixCachingOff ? nameB : nameA;
            lines.Add(F($"Prefix caching was off in {off} (the server looked nothing up) and found {on:0}% of the prompt tokens in {onName}: {off} prefilled every prompt in full."));
        }
        if (b.Preemptions is > 0 || a.Preemptions is > 0)
            lines.Add(F($"Preemptions: {a.Preemptions ?? 0:0} in {nameA}, {b.Preemptions ?? 0:0} in {nameB}: a preempted request frees its KV blocks and is recomputed later."));
        if (a.Failed > 0 || b.Failed > 0)
            lines.Add(F($"Failed calls: {a.Failed} in {nameA}, {b.Failed} in {nameB}. Calls that failed before their first token are left out of the times above."));
        if (a.Batches > 1 || b.Batches > 1)
            lines.Add(F($"Batches: {a.Batches} in {nameA}, {b.Batches} in {nameB}. Times and rates count only while agents ran."));
        return lines;
    }
}
