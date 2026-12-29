using System.Globalization;

namespace InferenceLabs.Observatory.Narration;

/// <summary>
/// Assist mode's "Now:" line: what the page shows at this moment, and why, in one or two sentences. Unlike the
/// narration cards it explains every moment, not only first occurrences. The text holds for a few seconds unless the
/// situation changes, so it can be read while the numbers move.
/// </summary>
public sealed class AssistNarrator
{
    /// <summary>Wall seconds a line stays before it is refreshed with new numbers (the situation changing replaces it at once).</summary>
    public const double HoldSeconds = 2.5;

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    string? _kind, _text;
    double _shownAt = double.NegativeInfinity;
    double _preemptions = double.NaN, _preemptedAt = double.NegativeInfinity;

    /// <summary>Forget the last line and the preemption count (a new run, a replay, another mode).</summary>
    public void Reset() { _kind = _text = null; _shownAt = double.NegativeInfinity; _preemptions = double.NaN; _preemptedAt = double.NegativeInfinity; }

    /// <param name="values">The narrator's values (running, waiting, kv, itl_ms…).</param>
    /// <param name="hubNow">Hub seconds, to tell a fresh preemption from an old one.</param>
    /// <param name="wall">Wall seconds, for how long a line holds.</param>
    public string Describe(IReadOnlyDictionary<string, double> values, double hubNow, double wall)
    {
        double V(string k) => values.TryGetValue(k, out var v) && double.IsFinite(v) ? v : 0;
        double pre = V("preemptions");
        if (!double.IsNaN(_preemptions) && pre > _preemptions) _preemptedAt = hubNow;
        _preemptions = pre;
        var (kind, text) = Situation(V, hubNow - _preemptedAt < 3);
        if (kind != _kind || wall - _shownAt >= HoldSeconds)
        {
            _kind = kind;
            _text = text;
            _shownAt = wall;
        }
        return _text!;
    }

    static (string Kind, string Text) Situation(Func<string, double> v, bool preemptedJustNow)
    {
        double running = v("running"), waiting = v("waiting"), kv = v("kv"), itl = v("itl_ms"), floor = v("floor_ms"),
               bandwidth = v("bandwidth_gbs"), prefill = v("prefill_tokps"), tokps = v("tokps"), tool = v("lanes_tool"),
               agents = v("agents"), done = v("lanes_done");
        string N(double x, string f = "0") => x.ToString(f, Inv);
        string Req(double n) => n == 1 ? "1 request" : N(n) + " requests";
        if (preemptedJustNow)
            return ("preempt", $"Preemption: the KV cache ran out of blocks, so vLLM paused a running request, freed its cache and will recompute it when there's room. {Req(waiting)} waiting, KV cache {N(kv)}% full.");
        if (waiting > 0 && kv >= 90)
            return ("wait-kv", $"{Req(waiting)} waiting for room in the KV cache ({N(kv)}% full): a new request can only start when a running one finishes and frees its blocks.");
        if (waiting > 0)
            return ("wait-budget", $"{Req(waiting)} waiting with the KV cache only {N(kv)}% full: each step's token budget is taken by other prompts' prefill, so new requests queue for a turn.");
        if (running > 0 && prefill > Math.Max(200, 2 * tokps))
            return ("prefill", $"Prefill: the engine is reading prompts at {N(prefill, "#,0")} tokens/s, a chunk per step. A request gets its first token once its whole prompt is read.");
        if (running >= 2)
            return ("decode", $"Decode: {N(running)} sequences share each step. A step reads all the weights once ({N(floor, "0.00")} ms at {N(bandwidth, "#,0")} GB/s) plus each sequence's KV cache, so every one of them gets a token every {N(itl, "0.0")} ms.");
        if (running == 1)
            return ("alone", $"One sequence decoding: each step reads all the weights for a single token, {N(itl, "0.0")} ms per token against a {N(floor, "0.00")} ms floor. More users would share that cost.");
        if (tool > 0)
            return ("tool", $"{(tool == 1 ? "1 agent is" : N(tool) + " agents are")} running a tool: they have nothing in flight, so the GPU waits for their next request.");
        if (agents > 0 && done >= agents)
            return ("done", "The run is over. Where the agents' time went, bottom left, splits it into queue and prefill, decode, and the tool.");
        return ("idle", "Idle: nothing in flight. Run agents, or pick a scenario.");
    }
}
