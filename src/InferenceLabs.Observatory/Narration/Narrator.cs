using InferenceLabs.Observatory.Model;

namespace InferenceLabs.Observatory.Narration;

/// <summary>
/// Reads the hub each tick, works out the values and events a narration file can use, and returns the cues whose
/// rule fired, filled with the numbers of the moment. A cue fires when its condition becomes true (it was false on the
/// tick before, or it is the first tick); <c>once</c> cues fire at most once per run. Not thread-safe: one caller.
/// </summary>
public sealed class Narrator
{
    readonly NarrationScript _script;
    readonly bool[] _was, _fired;
    readonly Dictionary<string, double> _values = new(StringComparer.Ordinal);
    readonly HashSet<string> _events = new(StringComparer.Ordinal);
    int _batch = -1, _sent, _firstTokens, _tools, _finished, _series = -1;
    bool _running;
    double _preemptBase = double.NaN;
    /// <summary>The server's counter when narration came on, or NaN: cues on preemptions wait until a reading goes above it.</summary>
    double _quietUntil = double.NaN;
    readonly bool[] _onPreemptions;

    public Narrator(NarrationScript script)
    {
        _script = script;
        _was = new bool[script.Cues.Count];
        _fired = new bool[script.Cues.Count];
        _onPreemptions = script.Cues.Select(c => c.When.Terms.Any(t => t.Name == "preemptions")).ToArray();
    }

    public NarrationScript Script => _script;

    /// <summary>The values read on the last tick (for tests and the host's debugging).</summary>
    public IReadOnlyDictionary<string, double> Values => _values;
    public IReadOnlySet<string> EventsThisTick => _events;

    /// <summary>Start over from what the hub shows now: nothing that already happened fires.</summary>
    public void Reset(ObservatoryHub hub)
    {
        var p = hub.Progress();
        _batch = p.BatchId; _running = p.Running;
        _sent = p.Sent; _firstTokens = p.FirstTokens; _tools = p.ToolsStarted; _finished = p.AgentsFinished;
        _series = hub.SeriesGeneration;
        // Turned on during a run: its preemptions count from its start, for the numbers. A card on them waits for the
        // next one: those that already happened don't fire it, a poll that failed in between doesn't either, and the
        // first new one does, with the run's total. Before any run, they count from now.
        var last = hub.LastPreemptions ?? double.NaN;
        _preemptBase = (p.Running ? hub.PreemptionsAtBatchStart : null) ?? (double.IsNaN(last) ? double.NaN : last);
        // Below the run's start: the server restarted during the run. Its count since is the run's, and is past too.
        if (last < _preemptBase) _preemptBase = 0;
        _quietUntil = last;
        Array.Clear(_was);
        Array.Clear(_fired);
    }

    /// <summary>Read the hub; returns the cues that fired on this tick, in file order.</summary>
    public IReadOnlyList<ObserveCue> Evaluate(ObservatoryHub hub)
    {
        Read(hub);
        List<ObserveCue>? fired = null;
        for (int i = 0; i < _script.Cues.Count; i++)
        {
            var cue = _script.Cues[i];
            bool now = !(_onPreemptions[i] && !double.IsNaN(_quietUntil)) && cue.When.Evaluate(_values, _events);
            bool rising = now && !_was[i];
            _was[i] = now;
            if (!rising || (cue.Once && _fired[i])) continue;
            _fired[i] = true;
            (fired ??= []).Add(new ObserveCue(cue.Id, cue.Target, cue.Title.Fill(_values), cue.Text.Fill(_values), cue.Pause));
        }
        return fired ?? (IReadOnlyList<ObserveCue>)[];
    }

    void Read(ObservatoryHub hub)
    {
        _events.Clear();
        var p = hub.Progress();
        if (p.BatchId != _batch)
        {
            // A new run: every cue may teach again, and the counters start over.
            if (p.BatchId > 0) _events.Add("batch_started");
            _batch = p.BatchId;
            _sent = _firstTokens = _tools = _finished = 0;
            _running = p.BatchId > 0;          // it ran since the last tick, even if it is over already
            // From the run's start, as the hub saw it when the run began: a poll that failed since doesn't lose it.
            _preemptBase = hub.PreemptionsAtBatchStart ?? hub.Metrics?.Preemptions ?? double.NaN;
            _quietUntil = double.NaN;
            Array.Clear(_fired);
        }
        if (p.Sent > 0 && _sent == 0) _events.Add("first_request");
        if (p.FirstTokens > 0 && _firstTokens == 0) _events.Add("first_token");
        if (p.ToolsStarted > _tools) _events.Add("tool_started");
        if (p.AgentsFinished > _finished) _events.Add("agent_finished");
        if (_running && !p.Running) _events.Add("batch_finished");
        _sent = p.Sent; _firstTokens = p.FirstTokens; _tools = p.ToolsStarted; _finished = p.AgentsFinished; _running = p.Running;

        // The source first, then its reading: a connect between the two would make the old source's counter the new base.
        if (hub.SeriesGeneration != _series) { _series = hub.SeriesGeneration; _preemptBase = double.NaN; _quietUntil = double.NaN; }
        var m = hub.Metrics;
        var w = hub.Window;
        double now = hub.Now;
        _values["clock_s"] = hub.Replay is { } replay ? replay.RecordedTime(now) : now;   // in a replay: the recording's t
        _values["running"] = m?.Running ?? double.NaN;
        _values["waiting"] = m?.Waiting ?? double.NaN;
        _values["kv"] = m?.KvUsage is double kv ? kv * 100 : double.NaN;
        _values["hit"] = (w?.PrefixHitRate ?? m?.PrefixHitRateGauge) is double h ? h * 100 : double.NaN;
        _values["tokps"] = w?.GenerationTokensPerSecond ?? double.NaN;
        _values["prefill_tokps"] = w?.PromptTokensPerSecond ?? double.NaN;
        _values["inflight"] = hub.InFlight;
        // Another source's counter isn't this one's: counted from its first poll. A counter that went down started over
        // (a restarted server): all of it is new.
        if (double.IsNaN(_preemptBase) && m?.Preemptions is double first) _preemptBase = first;
        else if (m?.Preemptions is double now2 && now2 < _preemptBase) { _preemptBase = 0; _quietUntil = double.NaN; }
        if (m?.Preemptions is double raw && raw > _quietUntil) _quietUntil = double.NaN;   // a new one: cues on them may fire
        _values["preemptions"] = m?.Preemptions is double pre && !double.IsNaN(_preemptBase) ? Math.Max(0, pre - _preemptBase) : double.NaN;
        _values["itl_ms"] = (w?.ItlMean ?? hub.LastItlMean) is double itl ? itl * 1000 : double.NaN;
        _values["ttft_ms"] = hub.LastClientTtft is double ttft ? ttft * 1000 : double.NaN;
        _values["tool_ms"] = hub.ToolPause.TotalMilliseconds;
        _values["bandwidth_gbs"] = hub.ServingBandwidth > 0 ? hub.ServingBandwidth / 1e9 : double.NaN;
        _values["weights_gb"] = hub.WeightsBytes > 0 ? hub.WeightsBytes / 1e9 : double.NaN;
        _values["floor_ms"] = hub.ServingBandwidth > 0 && hub.WeightsBytes > 0 ? hub.WeightsBytes / hub.ServingBandwidth * 1000 : double.NaN;
        _values["fixed_ms"] = hub.FixedStepSeconds * 1000;
        _values["wait_reason"] = hub.SimWaitReason ?? double.NaN;
        _values["simulated"] = hub.Server.Source == ObservatoryMode.Simulated ? 1 : 0;
        _values["prefill_now"] = hub.SimPrefilling is bool pf ? (pf ? 1 : 0) : double.NaN;
        _values["step_ms"] = hub.SimStepSeconds is double step ? step * 1000 : double.NaN;
        _values["now_running"] = hub.SimRunning ?? double.NaN;
        _values["now_waiting"] = hub.SimWaiting ?? double.NaN;
        _values["now_kv"] = hub.SimKv is double kvNow ? kvNow * 100 : double.NaN;
        _values["replaying"] = hub.Replay is not null ? 1 : 0;
        _values["prefill_step_tokens"] = hub.SimPrefillTokens ?? double.NaN;
        _values["prefill_pending"] = hub.PrefillPendingTokens ?? double.NaN;
        _values["now_preemptions"] = hub.SimPreemptions ?? double.NaN;
        // Two replicas behind a router: each replica's own hit rate so far, from its engine's series.
        var engines = m?.Engines;
        _values["replicas"] = hub.Server.Replicas;
        _values["replica_one_hit"] = engines is { Count: >= 1 } && engines[0].PrefixHitRate is double h1 ? h1 * 100 : double.NaN;
        _values["replica_two_hit"] = engines is { Count: >= 2 } && engines[1].PrefixHitRate is double h2 ? h2 * 100 : double.NaN;
        // In Simulated this moment's, like now_running, so a line never splits one moment's total by another's.
        var each = hub.SimReplicaRunning;
        _values["replica_one_running"] = each is { Length: >= 1 } ? each[0] : engines is { Count: >= 1 } && engines[0].Running is double r1 ? r1 : double.NaN;
        _values["replica_two_running"] = each is { Length: >= 2 } ? each[1] : engines is { Count: >= 2 } && engines[1].Running is double r2 ? r2 : double.NaN;
        // AIPerf beside the server: both over the same seconds, from when Observe found the run.
        var ap = hub.Aiperf;
        var cmp = hub.CompareAiperf();
        _values["aiperf"] = cmp is not null ? 1 : 0;
        _values["aiperf_alone"] = cmp is null ? double.NaN : cmp.AgentsShared ? 0 : 1;
        _values["aiperf_conc"] = ap?.Concurrency ?? double.NaN;
        _values["aiperf_pct"] = ap?.Percent ?? double.NaN;
        _values["aiperf_secs"] = cmp?.Seconds ?? double.NaN;
        _values["aiperf_rounds"] = cmp?.Rounds ?? double.NaN;
        _values["tok_gap_held"] = cmp?.TokensGapHeldPercent ?? double.NaN;
        _values["ttft_settled"] = cmp is null ? double.NaN : cmp.TtftSettled ? 1 : 0;
        _values["aiperf_ttft_ms"] = cmp?.ClientTtftMs ?? double.NaN;
        _values["server_ttft_ms"] = cmp?.ServerTtftMs ?? double.NaN;
        _values["ttft_gap_ms"] = cmp?.TtftGapMs ?? double.NaN;
        _values["aiperf_tokps"] = cmp?.ClientTokensPerSecond ?? double.NaN;
        _values["server_tokps"] = cmp?.ServerTokensPerSecond ?? double.NaN;
        _values["tok_gap_pct"] = cmp?.TokensGapPercent ?? double.NaN;
        _values["aiperf_prompt"] = cmp?.ClientPromptTokens ?? double.NaN;
        _values["server_prompt"] = cmp?.ServerPromptTokens ?? double.NaN;
        _values["prompt_gap"] = cmp?.PromptGap ?? double.NaN;
        // How much of a one-user step is reading the weights: above 50, bandwidth sets the pace; below, the fixed cost.
        _values["floor_share"] = _values["floor_ms"] is double fl && double.IsFinite(fl) ? fl / (fl + hub.FixedStepSeconds * 1000) * 100 : double.NaN;

        int agents, done = 0, tool = 0, waiting = 0, split = 0;
        double qp = 0, dec = 0, tl = 0, batchS = double.NaN;
        lock (hub.Sync)
        {
            var lanes = hub.Lanes;
            agents = lanes.Count;
            foreach (var l in lanes)
            {
                if (System.Numerics.BitOperations.PopCount((uint)l.ReplicasUsed) > 1) split++;
                switch (l.Status)
                {
                    case LaneStatus.Done: done++; break;
                    case LaneStatus.RunningTool: tool++; tl += now - (l.ToolStartedAt ?? now); break;
                    case LaneStatus.WaitingFirstToken: waiting++; qp += now - l.CallStartedAt; break;
                    case LaneStatus.Streaming: qp += (l.FirstTokenAt ?? now) - l.CallStartedAt; dec += now - (l.FirstTokenAt ?? now); break;
                }
                foreach (var s in l.Spans)
                    switch (s.Kind)
                    {
                        case SpanKind.QueuePrefill: qp += s.Duration; break;
                        case SpanKind.Decode: dec += s.Duration; break;
                        default: tl += s.Duration; break;
                    }
            }
            if (agents > 0) batchS = (hub.BatchFinishedAt ?? now) - hub.BatchStartedAt;
        }
        double total = qp + dec + tl;
        _values["agents"] = agents;
        _values["lanes_done"] = done;
        _values["lanes_tool"] = tool;
        _values["lanes_waiting"] = waiting;
        _values["split_agents"] = split;
        _values["batch_s"] = batchS;
        _values["queue_pct"] = total > 0 ? qp / total * 100 : double.NaN;
        _values["decode_pct"] = total > 0 ? dec / total * 100 : double.NaN;
        _values["tool_pct"] = total > 0 ? tl / total * 100 : double.NaN;
    }
}

/// <summary>
/// Which cue shows, and for how long. A pausing cue (in a replay) shows at once and holds until the user continues;
/// the others show for a while (longer for more words) and give way to the next. Not thread-safe: the controller
/// calls it under its narration lock.
/// </summary>
internal sealed class CueDirector
{
    /// <summary>A cue shows at least this long before the next non-pausing one replaces it (wall seconds).</summary>
    public const double MinShow = 2.5;

    readonly List<ObserveCue> _queue = [];
    double _shownAt;

    public ObserveCue? Current { get; private set; }
    /// <summary>The current cue holds the replay until <see cref="Continue"/>.</summary>
    public bool Holding { get; private set; }

    public static double ShowFor(ObserveCue cue)
    {
        int words = (cue.Title + " " + cue.Text).Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        return Math.Clamp(words * 0.33, 6, 15);
    }

    public void Add(ObserveCue cue)
    {
        _queue.Add(cue);
        // Live runs are fast: don't let stale explanations pile up.
        while (_queue.Count > 4 && _queue.FindIndex(c => !c.Pause) is int i and >= 0) _queue.RemoveAt(i);
    }

    /// <summary>Advance; returns true when <see cref="Current"/> changed (show it, or hide when it became null).</summary>
    /// <param name="canPause">A replay is playing: pausing cues hold it. Otherwise every cue comes with Pause false.</param>
    public bool Tick(double wall, bool canPause)
    {
        if (Holding) return false;
        int pausing = canPause ? _queue.FindIndex(c => c.Pause) : -1;
        if (Current is not null && wall - _shownAt < MinShow && pausing < 0) return false;
        if (_queue.Count > 0)
        {
            int take = pausing >= 0 ? pausing : 0;
            var next = _queue[take];
            _queue.RemoveAt(take);
            Current = canPause ? next : next with { Pause = false };
            Holding = Current.Pause;
            _shownAt = wall;
            return true;
        }
        if (Current is not null && wall - _shownAt >= ShowFor(Current))
        {
            Current = null;
            return true;
        }
        return false;
    }

    /// <summary>The user read the card: let go of it. True when something was shown.</summary>
    public bool Continue()
    {
        if (Current is null) return false;
        Current = null;
        Holding = false;
        return true;
    }

    public void Clear()
    {
        _queue.Clear();
        Current = null;
        Holding = false;
    }
}
