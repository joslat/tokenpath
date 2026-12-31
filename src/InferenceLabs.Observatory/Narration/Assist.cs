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
    /// <summary>Hub seconds a preemption is "now": a preemption is an instant, so the line moves on quickly (the hold still applies).</summary>
    public const double PreemptionSeconds = 0.75;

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
        double Raw(string k) => values.TryGetValue(k, out var v) ? v : double.NaN;
        // Only a reading counts: a failed poll (no number) isn't "none", and the next reading isn't a new preemption.
        double pre = Raw("preemptions");
        if (double.IsFinite(pre))
        {
            if (!double.IsNaN(_preemptions) && pre > _preemptions) _preemptedAt = hubNow;
            _preemptions = pre;
        }
        var (kind, text) = Situation(V, Raw, hubNow - _preemptedAt < PreemptionSeconds);
        if (kind != _kind || wall - _shownAt >= HoldSeconds)
        {
            _kind = kind;
            _text = text;
            _shownAt = wall;
        }
        return _text!;
    }

    static (string Kind, string Text) Situation(Func<string, double> v, Func<string, double> values, bool preemptedJustNow)
    {
        double running = v("running"), waiting = v("waiting"), kv = v("kv"), itl = v("itl_ms"), floor = v("floor_ms"),
               bandwidth = v("bandwidth_gbs"), tokps = v("tokps"), tool = v("lanes_tool"), fixedMs = v("fixed_ms"),
               agents = v("agents"), done = v("lanes_done");
        // Two replicas: running and waiting are both replicas' sums, the KV figure is the fuller cache, and the wait
        // reason is the longer queue's. Each replica steps on its own GPU, so the lines say so instead of "one step".
        bool two = v("replicas") >= 2;
        // Prompt tokens counted per second include the ones found in the prefix cache: only the rest are computed.
        // The counter credits a prompt when its prefill ends, so it lags; the simulator says what the step is doing.
        double prefill = v("prefill_tokps") * (1 - Math.Clamp(v("hit"), 0, 100) / 100);
        double prefillNow = values("prefill_now"), why = values("wait_reason");
        bool known = !double.IsNaN(why);
        bool prefilling = !double.IsNaN(prefillNow) ? prefillNow > 0 : prefill > Math.Max(200, 2 * tokps);
        // A model Observe can't size has no floor (V reads it as 0): say what a step reads, without a number.
        string weights = floor > 0 ? $"all the weights ({N(floor, "0.00")} ms at {N(bandwidth, "#,0")} GB/s)" : "all the weights";
        string cost = fixedMs > 0 ? $"{weights} plus about {N(fixedMs, "0.0")} ms of fixed cost per step" : weights;
        string N(double x, string f = "0") => x.ToString(f, Inv);
        string Req(double n) => n == 1 ? "1 request" : N(n) + " requests";
        if (two)
        {
            if (preemptedJustNow || (waiting > 0 && known && (int)why == 4))
                return ("preempt", $"Preemption: a replica's KV cache ran out of blocks, so vLLM paused a running request there, freed its cache and will recompute it when there's room. {Req(waiting)} waiting on the two replicas.");
            if (waiting > 0 && known)
                return (int)why switch
                {
                    1 => ("wait-budget", $"{Req(waiting)} waiting on the two replicas. The longer queue's next request waits for token budget: that replica's step is spent on prompts already admitted (prefill) and one token per running sequence."),
                    2 => ("wait-kv", $"{Req(waiting)} waiting on the two replicas. The longer queue's next request waits for room in its replica's KV cache: its prompt doesn't fit in the free blocks there, so it starts when a running request on that replica finishes."),
                    3 => ("wait-seqs", $"{Req(waiting)} waiting on the two replicas. The longer queue's replica already runs its maximum number of sequences, so its next request takes the slot of one that finishes there."),
                    5 => ("wait-arrived", $"{Req(waiting)} just arrived, during a step already under way: each replica's scheduler looks at its queue when its own step ends, and admits a request then if there's room."),
                    _ => ("wait", $"{Req(waiting)} waiting on the two replicas."),
                };
            if (waiting > 0)
                return ("wait-either", $"{Req(waiting)} waiting on the two replicas, the fuller replica's KV cache {N(kv)}% full at the last reading: either a replica's step budget is taken by prompts being prefilled, or its cache lacks free blocks for the next request. "
                    + (values("simulated") == 1 ? "This recording didn't keep which." : "The server's metrics don't say which."));
            if (running >= 2 && !prefilling)
            {
                double r1 = values("replica_one_running"), r2 = values("replica_two_running");
                bool both = double.IsFinite(r1) && double.IsFinite(r2);
                // One replica idle: only the other steps.
                if (both && (r1 == 0 || r2 == 0))
                    return ("decode", $"Decode: all {N(running)} sequences on replica {(r1 > 0 ? 1 : 2)}, the other idle. Its step reads {cost}, plus each sequence's KV cache, so every one of them gets a token every {N(itl, "0.0")} ms.");
                string split = both ? $", {N(r1)} and {N(r2)} sequences" : $", {N(running)} sequences in all";
                return ("decode", $"Decode on two replicas{split}: each replica's step reads {cost} on its own GPU, plus each of its sequences' KV cache, so a sequence gets a token about every {N(itl, "0.0")} ms.");
            }
        }
        if (preemptedJustNow)
            return ("preempt", $"Preemption: the KV cache ran out of blocks, so vLLM paused a running request, freed its cache and will recompute it when there's room. {Req(waiting)} waiting, KV cache {N(kv)}% full.");
        if (waiting > 0 && known)
            return (int)why switch
            {
                1 => ("wait-budget", $"{Req(waiting)} waiting: this step's token budget is spent on prompts already admitted (prefill) and on one token per running sequence, so the next request waits for a step with budget left."),
                2 => ("wait-kv", $"{Req(waiting)} waiting for room in the KV cache ({N(kv)}% full): the next request's prompt doesn't fit in the free blocks, so it starts when a running request finishes and frees its blocks."),
                3 => ("wait-seqs", $"{Req(waiting)} waiting: the batch already runs its maximum number of sequences, so the next request takes the slot of one that finishes."),
                4 => ("preempt", $"Preemption: the KV cache ran out of blocks, so vLLM paused a running request, freed its cache and will recompute it when there's room. {Req(waiting)} waiting, KV cache {N(kv)}% full."),
                5 => ("wait-arrived", $"{Req(waiting)} just arrived, during a step already under way: the scheduler looks at the queue when the step ends, and admits it then if there's room."),
                _ => ("wait", $"{Req(waiting)} waiting."),
            };
        if (waiting > 0 && kv >= 90)
            return ("wait-kv", $"{Req(waiting)} waiting for room in the KV cache ({N(kv)}% full): a new request can only start when a running one finishes and frees its blocks.");
        if (waiting > 0)
            // A real server's metrics don't say which limit holds a request back: name both.
            return ("wait-either", $"{Req(waiting)} waiting, the KV cache {N(kv)}% full at the last reading: either each step's token budget is taken by prompts being prefilled, or the cache lacks free blocks for the next request. "
                + (values("simulated") == 1 ? "This recording didn't keep which." : "The server's metrics don't say which."));
        if (running > 0 && prefilling)
            return ("prefill", prefill > 0
                ? $"Prefill: the engine computes about {N(prefill, "#,0")} new prompt tokens/s (cached ones are skipped), a chunk per step. A request gets its first token once its whole prompt is in."
                : "Prefill: the engine is computing a prompt, a chunk per step. A request gets its first token once its whole prompt is in.");
        if (running >= 2)
            return ("decode", $"Decode: {N(running)} sequences share each step. A step reads {cost}, plus each sequence's KV cache, so every one of them gets a token every {N(itl, "0.0")} ms.");
        if (running == 1)
            return ("alone", $"One sequence decoding: each step reads {cost} for a single token: {N(itl, "0.0")} ms per token. More users would share that cost.");
        if (tool > 0)
            return ("tool", $"{(tool == 1 ? "1 agent is" : N(tool) + " agents are")} running a tool: they have nothing in flight, so the GPU waits for their next request.");
        if (agents > 0 && done >= agents)
            return ("done", "The run is over. Where the agents' time went, bottom left, splits it into queue and prefill, decode, and the tool.");
        return ("idle", "Idle: nothing in flight. Run agents, or pick a scenario.");
    }
}
