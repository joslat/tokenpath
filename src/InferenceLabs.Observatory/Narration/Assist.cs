using System.Globalization;

namespace InferenceLabs.Observatory.Narration;

/// <summary>
/// Assist mode's "Now:" line: what the page shows at this moment, and why, in one or two sentences. Unlike the
/// narration cards it explains every moment, not only first occurrences. The text holds for a few seconds unless the
/// situation changes, so it can be read while the numbers move.
/// </summary>
public sealed class AssistNarrator
{
    /// <summary>Seconds a line stays before it is refreshed with new numbers, and a preemption's line stays up (from
    /// its first preemption: a later one refreshes its numbers, not its time): wall seconds, or the clock's when it
    /// runs faster (a fast replay moves on sooner).</summary>
    public const double HoldSeconds = 2.5;
    /// <summary>Seconds any line stays before another replaces it, or before its numbers are refreshed when they moved a
    /// lot, counted as <see cref="HoldSeconds"/> are: no line flickers past unread. A preemption, and a line about a
    /// moment that passes (nothing happening, requests on their way), give way at once; but the line that follows a
    /// preemption's stays its second, so the queue it left is read before the next preemption.</summary>
    public const double MinSeconds = 1.0;
    /// <summary>Hub seconds a preemption may wait to be shown before it is too old to show: longer than its longest
    /// wait (a refreshed preemption line's second, then the next line's), so in practice only a replay that jumps
    /// ahead drops one. A preemption shows once, with the numbers of the reading that counted it.</summary>
    public const double PreemptionSeconds = 2.5;

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    string? _kind, _text;
    double _shownAt = double.NegativeInfinity, _shownHub = double.NegativeInfinity, _main = double.NaN;
    double _kindAt = double.NegativeInfinity, _kindHub = double.NegativeInfinity, _shownRunning = double.NaN;
    double _preemptions = double.NaN, _preemptedAt = double.NegativeInfinity;
    bool _afterPreempt;
    /// <summary>The preemption not yet shown, with its reading's numbers; null once shown, or too old.</summary>
    Moment? _due;

    /// <summary>The numbers of the reading (or, in Simulated, the moment) that counted a preemption.</summary>
    internal sealed record Moment(double Running, double Waiting, double Kv, double Count = 1);

    /// <summary>Forget the last line and the preemption count (a new run, a replay, another mode).</summary>
    public void Reset()
    {
        _kind = _text = null;
        _shownAt = _shownHub = _preemptedAt = _kindAt = _kindHub = double.NegativeInfinity;
        _main = _preemptions = _shownRunning = double.NaN;
        _afterPreempt = false;
        _due = null;
    }

    /// <param name="values">The narrator's values (running, waiting, kv, itl_ms…).</param>
    /// <param name="hubNow">Hub seconds, to tell a fresh preemption from an old one.</param>
    /// <param name="wall">Wall seconds, for how long a line holds.</param>
    public string Describe(IReadOnlyDictionary<string, double> values, double hubNow, double wall)
    {
        double V(string k) => values.TryGetValue(k, out var v) && double.IsFinite(v) ? v : 0;
        double Raw(string k) => values.TryGetValue(k, out var v) ? v : double.NaN;
        // Only a reading counts: a failed poll (no number) isn't "none", and the next reading isn't a new preemption.
        // The simulator's count is this moment's, as its wait reason is: a preempted request's reason never shows first.
        double Now(string now, string polled) => double.IsFinite(Raw(now)) ? Raw(now) : V(polled);
        double pre = double.IsFinite(Raw("now_preemptions")) ? Raw("now_preemptions") : Raw("preemptions");
        if (double.IsFinite(pre))
        {
            // Each preemption is one event, due until its line shows, told with the numbers of the reading that
            // counted it: a line shown later never takes another moment's, and a shown one never comes back.
            if (!double.IsNaN(_preemptions) && pre > _preemptions)
            {
                _preemptedAt = hubNow;
                // A reading can count several; and one not yet shown is told with this one, not dropped.
                _due = new Moment(Now("now_running", "running"), Now("now_waiting", "waiting"), Now("now_kv", "kv"),
                                  pre - _preemptions + (_due?.Count ?? 0));
            }
            _preemptions = pre;
        }
        if (_due != null && hubNow - _preemptedAt >= PreemptionSeconds) _due = null;      // too old to say "just now"
        bool Up(double s) => wall - _shownAt >= s || hubNow - _shownHub >= s;
        bool KindUp(double s) => wall - _kindAt >= s || hubNow - _kindHub >= s;
        // A preemption's line past its hold, and up a second since its last refresh, gives way to what the queue is
        // doing, even while more come: one still due shows once that line has had its second.
        bool preemptDone = _kind == "preempt" && KindUp(HoldSeconds) && Up(MinSeconds);
        var preempt = preemptDone ? null : _due;
        var (kind, text, main) = Situation(V, Raw, preempt);
        double running = double.IsFinite(Raw("now_running")) ? Raw("now_running") : Raw("running");
        bool show = _kind == null
            // A preemption shows at once (unless the line after the last one hasn't had its second), and a later one
            // refreshes its line once that has been up a second.
            || (kind == "preempt" && (_kind != "preempt" ? !_afterPreempt || KindUp(MinSeconds) || Passing(_kind) : Up(MinSeconds)))
            || (_kind == "preempt" ? kind != "preempt" && (preemptDone || (kind is "idle" or "done" && Up(MinSeconds)))
                : kind != _kind ? Up(MinSeconds) || Passing(_kind)
                // The same kind: its numbers, or how many requests run, moved a lot.
                : Up(HoldSeconds) || (Up(MinSeconds) && (Moved(main, _main) || Moved(running, _shownRunning))));
        if (show)
        {
            if (kind != _kind)
            {
                _afterPreempt = _kind == "preempt";
                _kindAt = wall;
                _kindHub = hubNow;
            }
            _kind = kind;
            _text = text;
            _main = main;
            _shownRunning = running;
            _shownAt = wall;
            _shownHub = hubNow;
            if (kind == "preempt") _due = null;
        }
        return _text!;
    }

    /// <summary>A line about a moment that passes: what comes next shows at once.</summary>
    static bool Passing(string kind) => kind is "idle" or "done" or "noread" or "sent" or "wait-arrived" or "running";

    /// <summary>The line's main number moved by more than a quarter: worth showing before the hold ends.</summary>
    static bool Moved(double now, double shown) =>
        double.IsFinite(now) && double.IsFinite(shown) ? Math.Abs(now - shown) > 0.25 * Math.Max(Math.Abs(shown), 1) : double.IsFinite(now) != double.IsFinite(shown);

    static (string Kind, string Text, double Main) Situation(Func<string, double> v, Func<string, double> values, Moment? preempted)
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
        // Which steps prefill. The simulator says. A server's prompt counter credits a prompt only when its prefill
        // ends, and its prefix cache is queried when the prompt is admitted: tokens queried and not yet credited are a
        // prefill under way (prefill_pending; unknown while requests wait, as a waiting one is queried at each try).
        // Neither gives a rate of prompt tokens computed, so a server's lines quote none.
        double prefillNow = values("prefill_now"), why = values("wait_reason"), pending = values("prefill_pending"), gen = values("tokps");
        bool known = !double.IsNaN(why);
        bool stepsKnown = double.IsFinite(gen);                    // two readings to compare
        bool credited = v("prefill_tokps") > 0;                    // a prefill ended during the last reading
        bool sim = !double.IsNaN(prefillNow);
        // Unknown and tokens decoded: the decode line, with the mixed note if a prefill ended meanwhile. A prompt
        // credited during the last reading has ended its prefill, so it is no sign of one under way.
        bool prefilling = sim ? prefillNow > 0 : pending > 0 || (running > 0 && stepsKnown && gen < 0.5);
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
        // A server's pace is the last reading's mean. Tokens per second times seconds per token is how many decoded on
        // average over that reading, idle time included: idle time lowers it but not the pace, so only a count clearly
        // above this one shows a bigger batch set the pace (one that drained during the reading). Then the pace is said
        // as that reading's. A batch that grew comes with a prefill ending, and the mixed note says it as the reading's.
        double sharing = tokps * pace / 1000;
        bool other = !stepNow && pace > 0 && tokps > 0 && sharing > running * 1.25 + 0.5;
        bool mixed = !stepNow && pace > 0 && credited && !other;
        string WindowPace() => $" Over the last reading about {N(sharing)} sequences were decoding on average, more than now, and a token came every {N(pace, "0.0")} ms: that reading's pace, not this batch's."
            + (credited ? " A prompt's prefill also ended during it, so some of its steps computed prompt chunks too, which lengthens them." : "");
        string Every(string subject, bool about = false) =>
            pace <= 0 ? "."
            : stepNow && two ? $", so {subject} gets a token per step of its replica; the slower replica's last step took {N(pace, "0.0")} ms."
            : stepNow ? $", so {subject} gets a token per step, and the last step took {N(pace, "0.0")} ms."
            : $", so {subject} gets a token {(about ? "about " : "")}every {N(pace, "0.0")} ms.";
        string MixedNote() => $" A prompt's prefill also ended during the last reading, so some of its steps computed prompt chunks too, which lengthens them: a token came every {N(pace, "0.0")} ms over that reading.";
        string Decode(string lead, string subject, bool about = false) =>
            other ? lead + "." + WindowPace() : mixed ? lead + "." + MixedNote() : lead + Every(subject, about);
        // A server's first reading has nothing to compare with: running requests may be prefilling or decoding.
        bool unsure = running > 0 && !sim && !stepsKnown && !(pending > 0);
        (string, string, double) Unsure() => ("running", $"{Req(running)} running on the server. Its next reading will show whether {(running == 1 ? "it is" : "they are")} prefilling or decoding.", running);
        // A preempted request waits until it is admitted again; with nothing waiting at its reading it already was, and
        // with nothing running either it has finished since.
        string AfterPreempt(Moment m, string where) =>
            m.Waiting > 0 ? $"{Req(m.Waiting)} waiting{where}"
            : m.Running > 0 ? $"Nothing waiting{where} by then: {(m.Count > 1 ? "they are" : "it is")} already running again"
            : $"Nothing running or waiting{where} by then: {(m.Count > 1 ? "they have" : "it has")} finished since";
        string Paused(Moment m, string there) => m.Count > 1
            ? $"paused {N(m.Count)} running requests{there}, freed their cache and recomputes them"
            : $"paused a running request{there}, freed its cache and recomputes it";

        if (!reading)
        {
            if (inflight > 0)
                return ("noread", $"{Req(inflight)} in flight, but the server's metrics aren't available right now, so what it is doing isn't shown.", inflight);
            if (tool > 0)
                return ("tool", $"{(tool == 1 ? "1 agent is" : N(tool) + " agents are")} running a tool: they have nothing in flight, so the GPU waits for their next request.", tool);
            if (agents > 0 && done >= agents)
                return ("done", "The run is over. Where the agents' time went, bottom left, splits it into queue and prefill, decode, and the tool.", double.NaN);
            return ("noread", "No reading from the server: its metrics aren't available right now.", double.NaN);
        }
        if (two)
        {
            if (preempted is { } p2)
                return ("preempt", $"Preemption: a replica's KV cache ran out of blocks, so vLLM {Paused(p2, " there")} when there's room. {AfterPreempt(p2, " on the two replicas")}.", double.NaN);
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
            if (unsure && !prefilling && waiting == 0) return Unsure();
            if (running >= 2 && !prefilling)
            {
                double r1 = values("replica_one_running"), r2 = values("replica_two_running");
                bool both = double.IsFinite(r1) && double.IsFinite(r2);
                // One replica idle: only the other steps.
                if (both && (r1 == 0 || r2 == 0))
                    return ("decode", Decode($"Decode: {(running == 2 ? "both" : "all " + N(running))} sequences on replica {(r1 > 0 ? 1 : 2)}, the other idle. Its step reads {cost}, plus each sequence's KV cache", "every one of them"), pace);
                string split = both ? $", {N(r1)} and {N(r2)} sequences" : $", {N(running)} sequences in all";
                return ("decode", Decode($"Decode on two replicas{split}: each replica's step reads {cost} on its own GPU, plus each of its sequences' KV cache", "a sequence", about: true), pace);
            }
        }
        if (preempted is { } p)
            return ("preempt", $"Preemption: the KV cache ran out of blocks, so vLLM {Paused(p, "")} when there's room. {AfterPreempt(p, "")}, KV cache {N(p.Kv)}% full {(sim ? "at that moment" : "at that reading")}.", double.NaN);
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
        {
            double stepTokens = values("prefill_step_tokens");
            if (sim && double.IsFinite(stepTokens) && stepTokens > 0)
                return ("prefill", $"Prefill: {(two ? "the two replicas' last steps computed " + N(stepTokens, "#,0") + " prompt tokens between them" : "the last step computed " + N(stepTokens, "#,0") + " prompt tokens")}, a chunk of each prompt being prefilled (tokens found in the prefix cache are skipped). A request gets its first token once its whole prompt is in.", stepTokens);
            // Others decoding in the same steps: tokens came during the reading.
            string shared = !sim && stepsKnown && gen >= 0.5 ? " Requests already decoding share those steps, so their tokens come slower." : "";
            return ("prefill", pending > 0
                ? $"Prefill: {N(pending, "#,0")} prompt tokens the server admitted haven't finished prefill. It computes them a chunk per step, skipping any found in the prefix cache, and a request gets its first token once its whole prompt is in.{shared}"
                : $"Prefill: the engine is computing a prompt, a chunk per step. A request gets its first token once its whole prompt is in.{shared}", pending);
        }
        if (unsure) return Unsure();
        // A server's count of prompts in prefill unknown (a queue, a preemption or a nearly full cache since the last
        // idle reading): a long prompt may share these steps without the line knowing.
        string maybe = !sim && double.IsNaN(pending) && stepsKnown && !mixed
            ? " The server's counters can't show a prompt in prefill just now, so one may share these steps." : "";
        if (running >= 2)
            return ("decode", Decode($"Decode: {N(running)} sequences share each step. A step reads {cost}, plus each sequence's KV cache", "every one of them") + maybe, pace);
        if (running == 1)
            return ("alone", other
                ? $"One sequence decoding: each step reads {cost} for a single token.{WindowPace()} More users would share that cost."
                : mixed
                ? $"One sequence decoding: each step reads {cost} for a single token.{MixedNote()} More users would share that cost."
                : $"One sequence decoding: each step reads {cost} for a single token{(pace > 0 ? $": {N(pace, "0.0")} ms per token" : "")}. More users would share that cost.{maybe}", pace);
        // Sent but not yet counted: a server's metrics are read a poll behind what the agents send; the simulator's
        // counts are this moment's, so there the requests are still on their way into the engine.
        if (inflight > 0)
            return ("sent", double.IsFinite(values("now_running"))
                ? $"{Req(inflight)} sent by the agents, on their way into the engine's queue."
                : $"{Req(inflight)} sent by the agents, not yet in the server's last reading.", inflight);
        if (tool > 0)
            return ("tool", $"{(tool == 1 ? "1 agent is" : N(tool) + " agents are")} running a tool: they have nothing in flight, so the GPU waits for their next request.", tool);
        if (agents > 0 && done >= agents)
            return ("done", "The run is over. Where the agents' time went, bottom left, splits it into queue and prefill, decode, and the tool.", double.NaN);
        return ("idle", replay ? "Idle: nothing in flight at this point of the recording." : "Idle: nothing in flight. Run agents, or pick a scenario.", double.NaN);
    }
}
