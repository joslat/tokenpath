using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using InferenceLabs.Observatory.Model;

namespace InferenceLabs.Observatory.Narration;

/// <summary>A narration file that can't be used: which cue, which field, and why.</summary>
public sealed class NarrationException(string message) : Exception(message);

/// <summary>
/// The names a narration rule can read, each tick, from the hub. Values are numbers ("not reported" makes every
/// comparison false); events are true only on the tick they happen.
/// </summary>
public static class NarrationNames
{
    /// <summary>Name → what it means. Shown in errors, and documented in content/observe/narration.json.</summary>
    public static readonly IReadOnlyDictionary<string, string> Values = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["clock_s"] = "seconds on the page's clock: since it connected, or in a replay the recording's own time, the t of its events (a story's cues can use it)",
        ["running"] = "requests in the server's batch (vllm:num_requests_running)",
        ["waiting"] = "requests waiting in the server's queue (vllm:num_requests_waiting)",
        ["kv"] = "KV cache used, 0-100 (%)",
        ["hit"] = "prefix-cache hit rate in the last poll window, 0-100 (%)",
        ["tokps"] = "tokens per second the server generated in the last poll window",
        ["inflight"] = "our agents' requests between sending and their last token",
        ["preemptions"] = "preemptions since this run started (before any run: since narration came on, or the source connected). When narration comes on, a cue that reads it waits for the next preemption",
        ["agents"] = "agents in this run",
        ["lanes_done"] = "agents that finished",
        ["lanes_tool"] = "agents in their tool step now",
        ["lanes_waiting"] = "agents waiting for a first token now",
        ["ttft_ms"] = "the latest call's time to first token, as the agent measured it (ms)",
        ["itl_ms"] = "the server's mean inter-token latency in the last poll window (ms; else the last one seen)",
        ["tool_ms"] = "the demo tool step's fixed pause (ms)",
        ["bandwidth_gbs"] = "the serving card's peak memory bandwidth in GB/s: the simulated card's, the one in this PC (Live), or the one a session was recorded on",
        ["floor_ms"] = "the decode floor in ms: the model's weights read once at that bandwidth (NaN for a model Observe can't size)",
        ["weights_gb"] = "the served model's weights in GB (NaN for a model Observe can't size)",
        ["prefill_tokps"] = "prompt tokens credited per second in the last poll window: vLLM credits a prompt when its prefill ends",
        ["aiperf"] = "1 while AIPerf (or the simulator's AIPerf-like client) benchmarks this server, else 0",
        ["aiperf_alone"] = "1 when only AIPerf used the server in the comparison's window (no agents of ours), else 0",
        ["aiperf_conc"] = "AIPerf's concurrency",
        ["aiperf_pct"] = "how far AIPerf's run is, in %",
        ["aiperf_secs"] = "seconds since AIPerf started counting (its profiling phase): the comparison's window",
        ["ttft_settled"] = "1 once TTFT is compared from AIPerf's second round on, without the first wave's one-off wait",
        ["tok_gap_held"] = "the smallest token gap of AIPerf's last three readings (2 s or more apart in all): a gap that holds, not one wave",
        ["aiperf_rounds"] = "requests AIPerf finished in that window ÷ its concurrency: below 2, the two sides' means cover different requests",
        ["aiperf_ttft_ms"] = "AIPerf's mean TTFT over that window, in ms",
        ["server_ttft_ms"] = "the server's mean TTFT over the same window, in ms",
        ["ttft_gap_ms"] = "AIPerf's mean TTFT minus the server's, in ms",
        ["aiperf_tokps"] = "output tokens per second AIPerf received over that window",
        ["server_tokps"] = "output tokens per second the server generated over the same window",
        ["tok_gap_pct"] = "how much more the server generated than AIPerf received, in % of AIPerf's",
        ["aiperf_prompt"] = "prompt tokens per request, as AIPerf counted them",
        ["server_prompt"] = "prompt tokens per request, as the server counted them",
        ["prompt_gap"] = "the server's prompt tokens per request minus AIPerf's",
        ["wait_reason"] = "the simulator only: why the first waiting request can't start (1 token budget, 2 free blocks, 3 sequence limit, 4 a preemption, 5 it arrived during the step; 0 nothing waits)",
        ["simulated"] = "1 when the numbers come from the simulator (also in a replay of a simulated session), else 0",
        ["prefill_now"] = "the simulator only: 1 when the last step prefilled prompt tokens, else 0",
        ["step_ms"] = "the simulator only: its last step's length in ms (with two replicas, the slower busy one's); none while no request runs",
        ["now_running"] = "the simulator only: requests running at this moment (running is the last reading)",
        ["now_waiting"] = "the simulator only: requests waiting at this moment (waiting is the last reading)",
        ["now_kv"] = "the simulator only: KV cache use at this moment, % (the fuller replica's)",
        ["now_preemptions"] = "the simulator only: preemptions so far, at this moment (preemptions is the last reading)",
        ["replaying"] = "1 while a recording replays, else 0",
        ["prefill_step_tokens"] = "the simulator only: prompt tokens its last step computed (both replicas)",
        ["prefill_pending"] = "prompt tokens the server admitted whose prefill hasn't ended, from its counters; none while requests wait",
        ["fixed_ms"] = "the fixed cost per step in ms (kernel launches, sampling, scheduling): the simulator's, or Lab 2's 1.05 ms",
        ["floor_share"] = "the share of a one-user step spent reading the weights, 0-100: above 50 bandwidth sets the pace, below it the fixed cost",
        ["batch_s"] = "seconds since this run started (its length once it ended)",
        ["queue_pct"] = "share of the agents' time spent before a first token (queue + prefill), 0-100",
        ["decode_pct"] = "share of the agents' time spent decoding, 0-100",
        ["tool_pct"] = "share of the agents' time spent in tools, 0-100",
        ["replicas"] = "engine replicas behind a router: 1, or 2 when the simulator models Lab 7's router",
        ["replica_one_hit"] = "with two replicas: replica 1's prefix-cache hit rate since it started, 0-100 (%)",
        ["replica_two_hit"] = "with two replicas: replica 2's prefix-cache hit rate since it started, 0-100 (%)",
        ["split_agents"] = "with two replicas: agents in this run whose calls went to both replicas",
        ["replica_one_running"] = "with two replicas: sequences running on replica 1",
        ["replica_two_running"] = "with two replicas: sequences running on replica 2",
    };

    public static readonly IReadOnlyDictionary<string, string> Events = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["batch_started"] = "a run of agents started",
        ["first_request"] = "this run's first request was sent",
        ["first_token"] = "this run's first token arrived",
        ["tool_started"] = "an agent started a tool step",
        ["agent_finished"] = "an agent finished",
        ["batch_finished"] = "the run ended",
    };
}

/// <summary>
/// When a cue fires: terms joined by <c>&amp;&amp;</c>, each either an event name (<c>first_token</c>) or
/// <c>name op number</c> with op one of <c>&gt; &gt;= &lt; &lt;= == !=</c> (<c>waiting &gt; 0</c>, <c>kv &gt;= 25.5</c>).
/// Nothing else: no <c>||</c>, no parentheses, no arithmetic.
/// </summary>
public sealed partial class NarrationCondition
{
    public enum Op { Gt, Ge, Lt, Le, Eq, Ne }

    public sealed record Term(string Name, Op? Operator, double Number)
    {
        public bool IsEvent => Operator is null;
    }

    NarrationCondition(string source, IReadOnlyList<Term> terms) { Source = source; Terms = terms; }

    public string Source { get; }
    public IReadOnlyList<Term> Terms { get; }

    public static NarrationCondition Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new NarrationException("is empty: write an event name or \"name op number\", e.g. \"waiting > 0\"");
        var terms = new List<Term>();
        foreach (var part in text.Split("&&"))
        {
            var m = TermRegex().Match(part);
            if (!m.Success)
                throw new NarrationException(part.Trim().Length == 0
                    ? "has an empty term around \"&&\""
                    : $"can't read \"{part.Trim()}\": write an event name or \"name op number\" (ops > >= < <= == !=), joined by && only");
            string name = m.Groups["name"].Value;
            if (!m.Groups["op"].Success)
            {
                if (!NarrationNames.Events.ContainsKey(name))
                    throw new NarrationException(NarrationNames.Values.ContainsKey(name)
                        ? $"\"{name}\" is a value: compare it, e.g. \"{name} > 0\""
                        : $"unknown event \"{name}\" (events: {string.Join(", ", NarrationNames.Events.Keys)})");
                terms.Add(new Term(name, null, 0));
                continue;
            }
            if (!NarrationNames.Values.ContainsKey(name))
                throw new NarrationException(NarrationNames.Events.ContainsKey(name)
                    ? $"\"{name}\" is an event: write it alone, without a comparison"
                    : $"unknown name \"{name}\" (values: {string.Join(", ", NarrationNames.Values.Keys)})");
            var op = m.Groups["op"].Value switch
            {
                ">" => Op.Gt, ">=" => Op.Ge, "<" => Op.Lt, "<=" => Op.Le, "==" => Op.Eq, _ => Op.Ne,
            };
            terms.Add(new Term(name, op, double.Parse(m.Groups["num"].Value, NumberStyles.Float, CultureInfo.InvariantCulture)));
        }
        return new NarrationCondition(text.Trim(), terms);
    }

    /// <summary>True when every term holds. A value that is not reported (NaN or missing) makes its comparison false.</summary>
    public bool Evaluate(IReadOnlyDictionary<string, double> values, IReadOnlySet<string> events)
    {
        foreach (var t in Terms)
        {
            if (t.IsEvent) { if (!events.Contains(t.Name)) return false; continue; }
            if (!values.TryGetValue(t.Name, out double v) || double.IsNaN(v)) return false;
            bool ok = t.Operator switch
            {
                Op.Gt => v > t.Number,
                Op.Ge => v >= t.Number,
                Op.Lt => v < t.Number,
                Op.Le => v <= t.Number,
                Op.Eq => Math.Abs(v - t.Number) < 1e-9,
                _ => Math.Abs(v - t.Number) >= 1e-9,
            };
            if (!ok) return false;
        }
        return true;
    }

    public override string ToString() => Source;

    [GeneratedRegex(@"^\s*(?<name>[a-z_]+)\s*(?:(?<op>>=|<=|==|!=|>|<)\s*(?<num>-?\d+(?:\.\d+)?)\s*)?$")]
    private static partial Regex TermRegex();
}

/// <summary>
/// A card's text with placeholders for the numbers of the moment: <c>{waiting}</c>, <c>{kv:0}</c> (a .NET number
/// format after the colon). Any value name works; one that is not reported prints as "n/a".
/// </summary>
public sealed partial class NarrationTemplate
{
    readonly List<(string Text, string? Name, string Format)> _parts = [];

    NarrationTemplate(string source) => Source = source;

    public string Source { get; }
    public IEnumerable<string> Names => _parts.Where(p => p.Name is not null).Select(p => p.Name!);

    public static NarrationTemplate Parse(string text)
    {
        var t = new NarrationTemplate(text);
        int at = 0;
        foreach (Match m in Placeholder().Matches(text))
        {
            if (m.Index > at) t._parts.Add((text[at..m.Index], null, ""));
            string name = m.Groups["name"].Value;
            if (!NarrationNames.Values.ContainsKey(name))
                throw new NarrationException($"unknown placeholder {{{name}}} (values: {string.Join(", ", NarrationNames.Values.Keys)})");
            string fmt = m.Groups["fmt"].Success ? m.Groups["fmt"].Value : "#,0.#";
            try { _ = 1234.5.ToString(fmt, CultureInfo.InvariantCulture); }
            catch (FormatException) { throw new NarrationException($"placeholder {m.Value} has a bad number format \"{fmt}\""); }
            t._parts.Add(("", name, fmt));
            at = m.Index + m.Length;
        }
        if (at < text.Length) t._parts.Add((text[at..], null, ""));
        // A brace left over is a typo (a placeholder with a space, an unclosed one): say so instead of printing it.
        foreach (var (literal, name, _) in t._parts)
            if (name is null && (literal.Contains('{') || literal.Contains('}')))
                throw new NarrationException($"has a stray brace in \"{literal.Trim()}\": placeholders look like {{waiting}} or {{kv:0}}");
        return t;
    }

    public string Fill(IReadOnlyDictionary<string, double> values)
    {
        var sb = new StringBuilder(Source.Length + 16);
        foreach (var (text, name, fmt) in _parts)
        {
            if (name is null) { sb.Append(text); continue; }
            sb.Append(values.TryGetValue(name, out double v) && double.IsFinite(v) ? v.ToString(fmt, CultureInfo.InvariantCulture) : "n/a");
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"\{(?<name>[a-z_]+)(?::(?<fmt>[0-9#.,%]+))?\}")]
    private static partial Regex Placeholder();
}

/// <summary>One rule of a narration file.</summary>
public sealed record NarrationCue(string Id, NarrationCondition When, bool Once, string Target, NarrationTemplate Title, NarrationTemplate Text, bool Pause);

/// <summary>
/// A narration file (content/observe/narration.json): cues that fire when the page reaches a moment, e.g.
/// <code>{ "id": "queue", "when": "waiting > 0", "once": true, "target": "TourQueue", "title": "A queue forms", "text": "{waiting:0} requests wait…", "pause": true }</code>
/// <c>once</c> (default true): at most once per run. Without it a cue fires each time its condition becomes true.
/// <c>pause</c>: a replay stands still on the card until the user continues. Keys starting with "_" are comments.
/// </summary>
public sealed class NarrationScript
{
    static readonly JsonDocumentOptions Options = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    static readonly HashSet<string> CueKeys = ["id", "when", "once", "target", "title", "text", "pause"];

    NarrationScript(List<NarrationCue> cues) => Cues = cues;

    public IReadOnlyList<NarrationCue> Cues { get; }

    public static NarrationScript Load(string path)
    {
        try { return Parse(File.ReadAllText(path)); }
        catch (NarrationException e) { throw new NarrationException($"{Path.GetFileName(path)}: {e.Message}"); }
    }

    /// <param name="targets">The region names a cue may point at (default <see cref="ObserveRegions.All"/>).</param>
    public static NarrationScript Parse(string json, IReadOnlySet<string>? targets = null)
    {
        targets ??= ObserveRegions.All;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, Options); }
        catch (JsonException e) { throw new NarrationException($"not valid JSON ({e.Message})"); }
        using (doc)
        {
            var root = doc.RootElement;
            JsonElement list = root.ValueKind switch
            {
                JsonValueKind.Array => root,
                JsonValueKind.Object when root.TryGetProperty("cues", out var c) && c.ValueKind == JsonValueKind.Array => c,
                _ => throw new NarrationException("expected an object with a \"cues\" array"),
            };
            var cues = new List<NarrationCue>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            int index = 0;
            foreach (var e in list.EnumerateArray())
            {
                index++;
                string where = $"cue {index}";
                if (e.ValueKind != JsonValueKind.Object) throw new NarrationException($"{where} is not an object");
                foreach (var p in e.EnumerateObject())
                    if (!p.Name.StartsWith('_') && !CueKeys.Contains(p.Name))
                        throw new NarrationException($"{where} has an unknown key \"{p.Name}\" (keys: {string.Join(", ", CueKeys)})");
                string id = Str(e, "id") ?? throw new NarrationException($"{where} has no \"id\"");
                where = $"cue \"{id}\"";
                if (!ids.Add(id)) throw new NarrationException($"{where} appears twice");
                string when = Str(e, "when") ?? throw new NarrationException($"{where} has no \"when\"");
                string target = Str(e, "target") ?? throw new NarrationException($"{where} has no \"target\"");
                if (!targets.Contains(target))
                    throw new NarrationException($"{where}: unknown target \"{target}\" (targets: {string.Join(", ", targets.Order(StringComparer.Ordinal))})");
                string title = Str(e, "title") ?? throw new NarrationException($"{where} has no \"title\"");
                string text = Str(e, "text") ?? throw new NarrationException($"{where} has no \"text\"");
                NarrationCondition cond;
                NarrationTemplate t1, t2;
                try { cond = NarrationCondition.Parse(when); }
                catch (NarrationException x) { throw new NarrationException($"{where}: \"when\" {x.Message}"); }
                try { t1 = NarrationTemplate.Parse(title); }
                catch (NarrationException x) { throw new NarrationException($"{where}: \"title\" {x.Message}"); }
                try { t2 = NarrationTemplate.Parse(text); }
                catch (NarrationException x) { throw new NarrationException($"{where}: \"text\" {x.Message}"); }
                cues.Add(new NarrationCue(id, cond, Bool(e, "once", true, where), target, t1, t2, Bool(e, "pause", false, where)));
            }
            return new NarrationScript(cues);
        }
    }

    /// <summary>Both scripts' cues, <paramref name="first"/>'s first. An id in both throws <see cref="NarrationException"/>.</summary>
    public static NarrationScript Combine(NarrationScript first, NarrationScript then)
    {
        var ids = first.Cues.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        if (then.Cues.FirstOrDefault(c => ids.Contains(c.Id)) is { } dup)
            throw new NarrationException($"cue \"{dup.Id}\" is in both the story and narration.json: give the story's another id");
        return new NarrationScript([.. first.Cues, .. then.Cues]);
    }

    static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static bool Bool(JsonElement e, string name, bool fallback, string where)
    {
        if (!e.TryGetProperty(name, out var v)) return fallback;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new NarrationException($"{where}: \"{name}\" must be true or false"),
        };
    }
}
