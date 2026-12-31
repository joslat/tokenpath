using System.Globalization;

namespace InferenceLabs.Observatory.Narration;

/// <summary>
/// Assist mode's "Now:" line: what the page shows at this moment, and why, in one or two sentences. Unlike the
/// narration cards it explains every moment, not only first occurrences. The text holds for a few seconds unless the
/// situation changes, so it can be read while the numbers move.
/// </summary>
public sealed class AssistNarrator
{
    /// <summary>Wall seconds a line stays before it is refreshed with new numbers, and a preemption's line stays up.</summary>
    public const double HoldSeconds = 2.5;
    /// <summary>Wall seconds any line stays before another replaces it (a preemption's excepted), or before its numbers
    /// are refreshed when they moved a lot: no line flickers past unread.</summary>
    public const double MinSeconds = 1.0;
    /// <summary>Hub seconds a preemption counts as "now" (it is an instant); its line then holds for <see cref="HoldSeconds"/>.</summary>
    public const double PreemptionSeconds = 0.75;

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    string? _kind, _text;
    double _shownAt = double.NegativeInfinity, _main = double.NaN, _shownPreemptedAt = double.NegativeInfinity;
    double _preemptions = double.NaN, _preemptedAt = double.NegativeInfinity;

    /// <summary>Forget the last line and the preemption count (a new run, a replay, another mode).</summary>
    public void Reset()
    {
        _kind = _text = null;
        _shownAt = _shownPreemptedAt = _preemptedAt = double.NegativeInfinity;
        _main = _preemptions = double.NaN;
    }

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
        var (kind, text, main) = Situation(V, Raw, hubNow - _preemptedAt < PreemptionSeconds);
        double up = wall - _shownAt;
        bool show = _kind == null
            // A preemption is an instant: its line shows at once, and holds with the numbers of that moment.
            || (kind == "preempt" && (_kind != "preempt" || (_preemptedAt > _shownPreemptedAt && up >= MinSeconds)))
            || (_kind == "preempt" ? kind != "preempt" && up >= HoldSeconds
                // A line saying nothing is happening gives way at once: what starts is worth showing.
                : kind != _kind ? up >= MinSeconds || _kind is "idle" or "done" or "noread"
                : up >= HoldSeconds || (up >= MinSeconds && Moved(main, _main)));
        if (show)
        {
            _kind = kind;
            _text = text;
            _main = main;
            _shownAt = wall;
            _shownPreemptedAt = _preemptedAt;
        }
        return _text!;
    }

    /// <summary>The line's main number moved by more than a quarter: worth showing before the hold ends.</summary>
    static bool Moved(double now, double shown) =>
        double.IsFinite(now) && double.IsFinite(shown) ? Math.Abs(now - shown) > 0.25 * Math.Max(Math.Abs(shown), 1) : double.IsFinite(now) != double.IsFinite(shown);

    static (string Kind, string Text, double Main) Situation(Func<string, double> v, Func<string, double> values, bool preemptedJustNow)
    {
        // In Simulated the engine's state at this moment; elsewhere the server's last reading.
        double Now(string now, string polled) => values(now) is var x && double.IsFinite(x) ? x : v(polled);
        double running = Now("now_running", "running"), waiting = Now("now_waiting", "waiting"), kv = Now("now_kv", "kv"),
               itl = v("itl_ms"), floor = v("floor_ms"),
               bandwidth = v("bandwidth_gbs"), tokps = v("tokps"), tool = v("lanes_tool"), fixedMs = v("fixed_ms"),
               agents = v("agents"), done = v("lanes_done"), inflight = v("inflight");
        bool reading = double.IsFinite(values("now_running")) || double.IsFinite(values("running"));
        bool replay = v("replaying") == 1;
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
        // A token's pace: the simulator's last step (a decode step: no prefill in it, or the line would be Prefill's);
        // elsewhere the mean over the last reading, whose steps may have computed prompt chunks too.
        double stepMs = values("step_ms");
        bool stepNow = double.IsFinite(stepMs) && stepMs > 0;
        double pace = stepNow ? stepMs : itl;
        bool mixed = !stepNow && prefill > 0 && pace > 0;
        string Every(string each) => pace > 0 ? $", so {each} gets a token every {N(pace, "0.0")} ms." : ".";
        string MixedNote() => $" The last reading's steps also computed about {N(prefill, "#,0")} prompt tokens/s of new requests, which lengthens them: a token came every {N(pace, "0.0")} ms, more than decode alone takes.";
        string Decode(string lead, string each) => mixed ? lead + "." + MixedNote() : lead + Every(each);

        if (!reading)
        {
            if (inflight > 0)
                return ("noread", $"{Req(inflight)} in flight, but the server's metrics couldn't be read just now, so what it is doing isn't shown.", inflight);
            if (tool > 0)
                return ("tool", $"{(tool == 1 ? "1 agent is" : N(tool) + " agents are")} running a tool: they have nothing in flight, so the GPU waits for their next request.", tool);
            if (agents > 0 && done >= agents)
                return ("done", "The run is over. Where the agents' time went, bottom left, splits it into queue and prefill, decode, and the tool.", double.NaN);
            return ("noread", "No reading from the server just now: its metrics couldn't be read.", double.NaN);
        }
        if (two)
        {
            if (preemptedJustNow)
                return ("preempt", $"Preemption: a replica's KV cache ran out of blocks, so vLLM paused a running request there, freed its cache and will recompute it when there's room. {Req(waiting)} waiting on the two replicas.", double.NaN);
            if (waiting > 0 && known)
                return (int)why switch
                {
                    1 => ("wait-budget", $"{Req(waiting)} waiting on the two replicas. The longer queue's next request waits for token budget: that replica's step is spent on prompts already admitted (prefill) and one token per running sequence.", waiting),
                    2 => ("wait-kv", $"{Req(waiting)} waiting on the two replicas. The longer queue's next request waits for room in its replica's KV cache: its prompt doesn't fit in the free blocks there, so it starts when a running request on that replica finishes.", waiting),
                    3 => ("wait-seqs", $"{Req(waiting)} waiting on the two replicas. The longer queue's replica already runs its maximum number of sequences, so its next request takes the slot of one that finishes there.", waiting),
                    4 => ("wait-preempted", $"{Req(waiting)} waiting on the two replicas. The longer queue's next request is one vLLM preempted: it is computed again from its prompt and the tokens it had written once its replica's cache has room.", waiting),
                    5 => ("wait-arrived", $"{Req(waiting)} waiting on the two replicas; the longer queue's next request just arrived, during a step already under way: each replica's scheduler looks at its queue when its own step ends, and admits a request then if there's room.", waiting),
                    _ => ("wait", $"{Req(waiting)} waiting on the two replicas.", waiting),
                };
            if (waiting > 0)
                return ("wait-either", $"{Req(waiting)} waiting on the two replicas, the fuller replica's KV cache {N(kv)}% full at the last reading: either a replica's step budget is taken by prompts being prefilled, or its cache lacks free blocks for the next request. "
                    + (values("simulated") == 1 ? "This recording didn't keep which." : "The server's metrics don't say which."), waiting);
            if (running >= 2 && !prefilling)
            {
                double r1 = values("replica_one_running"), r2 = values("replica_two_running");
                bool both = double.IsFinite(r1) && double.IsFinite(r2);
                // One replica idle: only the other steps.
                if (both && (r1 == 0 || r2 == 0))
                    return ("decode", Decode($"Decode: all {N(running)} sequences on replica {(r1 > 0 ? 1 : 2)}, the other idle. Its step reads {cost}, plus each sequence's KV cache", "every one of them"), pace);
                string split = both ? $", {N(r1)} and {N(r2)} sequences" : $", {N(running)} sequences in all";
                return ("decode", Decode($"Decode on two replicas{split}: each replica's step reads {cost} on its own GPU, plus each of its sequences' KV cache", "a sequence about"), pace);
            }
        }
        if (preemptedJustNow)
            return ("preempt", $"Preemption: the KV cache ran out of blocks, so vLLM paused a running request, freed its cache and will recompute it when there's room. {Req(waiting)} waiting, KV cache {N(kv)}% full.", double.NaN);
        if (waiting > 0 && known)
            return (int)why switch
            {
                1 => ("wait-budget", $"{Req(waiting)} waiting: this step's token budget is spent on prompts already admitted (prefill) and on one token per running sequence, so the next request waits for a step with budget left.", waiting),
                2 => ("wait-kv", $"{Req(waiting)} waiting for room in the KV cache ({N(kv)}% full): the next request's prompt doesn't fit in the free blocks, so it starts when a running request finishes and frees its blocks.", waiting),
                3 => ("wait-seqs", $"{Req(waiting)} waiting: the batch already runs its maximum number of sequences, so the next request takes the slot of one that finishes.", waiting),
                4 => ("wait-preempted", $"{Req(waiting)} waiting, KV cache {N(kv)}% full. The next is a request vLLM preempted: it is computed again from its prompt and the tokens it had written once the cache has room.", waiting),
                5 => ("wait-arrived", $"{Req(waiting)} waiting; the next just arrived, during a step already under way: the scheduler looks at the queue when the step ends, and admits it then if there's room.", waiting),
                _ => ("wait", $"{Req(waiting)} waiting.", waiting),
            };
        if (waiting > 0 && kv >= 90)
            // The server's metrics don't say why a request waits: with the cache this full, blocks are the likely limit.
            return ("wait-kv-likely", $"{Req(waiting)} waiting, the KV cache {N(kv)}% full: most likely for free blocks. vLLM starts a waiting request only when free blocks can hold the prompt tokens it computes in that step, and running requests free theirs as they finish. "
                + (values("simulated") == 1 ? "This recording didn't keep which limit held it back." : "The server's metrics don't say which limit holds it back."), waiting);
        if (waiting > 0)
            // A real server's metrics don't say which limit holds a request back: name both.
            return ("wait-either", $"{Req(waiting)} waiting, the KV cache {N(kv)}% full at the last reading: either each step's token budget is taken by prompts being prefilled, or the cache lacks free blocks for the next request. "
                + (values("simulated") == 1 ? "This recording didn't keep which." : "The server's metrics don't say which."), waiting);
        if (running > 0 && prefilling)
            return ("prefill", prefill > 0
                ? $"Prefill: the engine computes about {N(prefill, "#,0")} new prompt tokens/s (cached ones are skipped), a chunk per step. A request gets its first token once its whole prompt is in."
                : "Prefill: the engine is computing a prompt, a chunk per step. A request gets its first token once its whole prompt is in.", prefill);
        if (running >= 2)
            return ("decode", Decode($"Decode: {N(running)} sequences share each step. A step reads {cost}, plus each sequence's KV cache", "every one of them"), pace);
        if (running == 1)
            return ("alone", mixed
                ? $"One sequence decoding: each step reads {cost} for a single token.{MixedNote()} More users would share that cost."
                : $"One sequence decoding: each step reads {cost} for a single token{(pace > 0 ? $": {N(pace, "0.0")} ms per token" : "")}. More users would share that cost.", pace);
        // Sent but not yet in the server's counts: its metrics are read a poll behind what the agents send.
        if (inflight > 0)
            return ("sent", $"{Req(inflight)} sent by the agents, not yet in the server's last reading.", inflight);
        if (tool > 0)
            return ("tool", $"{(tool == 1 ? "1 agent is" : N(tool) + " agents are")} running a tool: they have nothing in flight, so the GPU waits for their next request.", tool);
        if (agents > 0 && done >= agents)
            return ("done", "The run is over. Where the agents' time went, bottom left, splits it into queue and prefill, decode, and the tool.", double.NaN);
        return ("idle", replay ? "Idle: nothing in flight at this point of the recording." : "Idle: nothing in flight. Run agents, or pick a scenario.", double.NaN);
    }
}
