using System.Collections.Concurrent;
using InferenceLabs.Observatory.Replay;

namespace InferenceLabs.Observatory.Model;

/// <summary>
/// Live: a real OpenAI-compatible server. Simulated: the built-in model of one replica. Replay: a recorded session
/// played back (no server, no simulator: every number is the recorded one; <see cref="ServerInfo.RecordedMode"/> says
/// where it was recorded).
/// </summary>
public enum ObservatoryMode { Live, Simulated, Replay }

/// <summary>What we know about the server.</summary>
public sealed record ServerInfo
{
    public ObservatoryMode Mode { get; init; } = ObservatoryMode.Simulated;
    public string Endpoint { get; init; } = "";
    public string Model { get; init; } = "";
    /// <summary>"vLLM", "NIM", "simulated vLLM" or "unknown".</summary>
    public string Kind { get; init; } = "unknown";
    public string? Version { get; init; }
    /// <summary>True when the server is a NIM. False draws the NIM layer as bypassed.</summary>
    public bool IsNim { get; init; }
    /// <summary>True when the server runs in a container (a NIM does). False draws the Docker layer as bypassed.</summary>
    public bool InContainer { get; init; }
    /// <summary>Live: the server answers. False after a failed Connect, or once the metrics poller loses it.</summary>
    public bool Connected { get; init; }
    /// <summary>A Connect is probing the endpoint: nothing is known about the server yet.</summary>
    public bool Connecting { get; init; }
    /// <summary>A one-line explanation for the header (why Simulated was picked, what failed).</summary>
    public string Message { get; init; } = "";
    public string? MetricsPath { get; init; }
    public string MetricsStatus { get; init; } = "not polled yet";
    /// <summary>In a replay: the mode the session was recorded in (Live or Simulated). Null otherwise.</summary>
    public ObservatoryMode? RecordedMode { get; init; }
    /// <summary>
    /// Engine replicas behind a router: 1, or 2 when the simulator models Lab 7's router in front of two engines.
    /// The page draws one engine per replica.
    /// </summary>
    public int Replicas { get; init; } = 1;
    /// <summary>With two replicas, the router's policy: "round-robin" or "kv-aware". Null with one.</summary>
    public string? Routing { get; init; }

    /// <summary>The most replicas the page draws.</summary>
    public const int MaxReplicas = 2;

    public bool IsReplay => Mode == ObservatoryMode.Replay;

    /// <summary>Where the numbers come from: Live or Simulated, also in a replay (the mode it was recorded in).</summary>
    public ObservatoryMode Source => Mode == ObservatoryMode.Replay ? RecordedMode ?? ObservatoryMode.Live : Mode;
}

/// <summary>Traffic the server reports beyond our own agents' requests (for example an AIPerf sweep).</summary>
public sealed record ExternalLoad(bool Active, int InSystem, int Running, int Waiting, double TokensPerSecond, double RequestsPerSecond)
{
    public static readonly ExternalLoad None = new(false, 0, 0, 0, 0, 0);
}

/// <summary>A replay in progress: what it plays, from when (hub time), for how long, and where it stands.</summary>
public sealed record ReplayInfo
{
    /// <summary>A short label for the banner ("28 Dec 21:10 · live · 16 agents · Qwen3-0.6B · 24 s").</summary>
    public string Title { get; init; } = "";
    public string? Path { get; init; }
    public ObservatoryMode RecordedMode { get; init; } = ObservatoryMode.Live;
    public DateTimeOffset RecordedAt { get; init; }
    public string? Gpu { get; init; }
    /// <summary>Hub time at which the session's first second plays.</summary>
    public double Base { get; init; }
    /// <summary>Recorded seconds the replay lasts.</summary>
    public double Duration { get; init; }
    /// <summary>The recording's own time (its events' t) at which the replay starts, after the skipped lead-in.</summary>
    public double RecordedStart { get; init; }
    /// <summary>The last event has played: the page holds the last frame.</summary>
    public bool Ended { get; init; }
    /// <summary>The clock stands still on a narration card until the user continues.</summary>
    public bool WaitingForCue { get; init; }
    /// <summary>The user pressed Pause.</summary>
    public bool UserPaused { get; init; }

    /// <summary>Recorded seconds played so far.</summary>
    public double Position(double hubNow) => Math.Clamp(hubNow - Base, 0, Duration);

    /// <summary>Where the replay stands on the recording's own clock (the t its events carry).</summary>
    public double RecordedTime(double hubNow) => RecordedStart + Position(hubNow);
}

/// <summary>A fixed-length history of one measure, for a sparkline. NaN = not reported.</summary>
public sealed class MetricSeries
{
    readonly float[] _values;
    int _start, _count;

    public MetricSeries(string label, string unit, int capacity = 120)
    {
        Label = label; Unit = unit;
        _values = new float[capacity];
    }

    public string Label { get; }
    public string Unit { get; }
    public int Capacity => _values.Length;
    public int Count { get { lock (_values) return _count; } }

    public void Add(double value)
    {
        lock (_values)
        {
            float v = double.IsFinite(value) ? (float)value : float.NaN;
            if (_count < _values.Length) _values[(_start + _count++) % _values.Length] = v;
            else { _values[_start] = v; _start = (_start + 1) % _values.Length; }
        }
    }

    /// <summary>Copy oldest-first into <paramref name="into"/>; returns the count.</summary>
    public int CopyTo(float[] into)
    {
        lock (_values)
        {
            int n = Math.Min(_count, into.Length);
            int skip = _count - n;
            for (int i = 0; i < n; i++) into[i] = _values[(_start + skip + i) % _values.Length];
            return n;
        }
    }

    public float Last { get { lock (_values) return _count == 0 ? float.NaN : _values[(_start + _count - 1) % _values.Length]; } }

    public void Clear() { lock (_values) { _start = 0; _count = 0; } }
}

/// <summary>
/// The shared state between the data sources, the agents and the visuals. Any thread may write;
/// the render thread drains <see cref="Events"/> and reads lanes under <see cref="Sync"/>.
/// <para>
/// Every input goes through the methods and setters here, each stamped with the hub's <see cref="Clock"/>; a
/// <see cref="SessionRecorder"/> attached with <see cref="StartRecording"/> sees them all, and a replay feeds them back
/// with their recorded times. During a replay the hub is sealed: only the replay's own thread may write, so a source
/// that is still stopping can't leak a live number into it.
/// </para>
/// </summary>
public sealed class ObservatoryHub
{
    readonly Dictionary<long, (int Agent, AgentStep Step, int Chunks)> _requests = new();
    long _nextRequestId;
    long _ourTokens, _ourTokensAtPoll, _ourFinished, _ourFinishedAtPoll;
    int _inFlight, _inFlightPeak, _externalPolls;
    volatile ServerInfo _server = new() { Mode = ObservatoryMode.Live, Connecting = true, Message = "Starting…" };
    volatile MetricsSnapshot? _metrics;
    volatile MetricsWindow? _window;
    volatile GpuSample? _gpu;
    volatile ExternalLoad _external = ExternalLoad.None;
    // AIPerf's latest reading and the comparison's starting point change together, under one lock: the feed's thread
    // writes them, the metrics poll fills in the server's side, and the painter and narrator read both.
    readonly object _aiperfLock = new();
    AiperfSnapshot? _aiperf;
    AiperfBase? _aiperfBase;
    // The server's recent readings (about two minutes): the comparison starts at the one before AIPerf's profiling
    // began, and reads the one nearest the moment AIPerf's numbers describe, which lag by up to its stats interval.
    readonly List<MetricsSnapshot> _serverHistory = new();
    const double ServerHistorySeconds = 120;
    // The token gap at AIPerf's last three different readings (what they showed, their moment, the gap), for a gap that
    // holds. Two polls of the same numbers are one reading.
    readonly List<(AiperfSnapshot Shown, double At, double? Gap)> _gapHistory = new();
    volatile string _gpuStatus = "nvidia-smi not started";
    volatile string? _driverVersion, _lastTracePath;
    TimeSpan _toolPause;
    AgentLane[] _lanes = [];
    // This batch's progress, for narration: requests sent, first tokens, tools started, agents finished.
    int _sent, _firstTokens, _toolsStarted, _agentsFinished;
    double? _lastClientTtft;
    volatile SessionRecorder? _recorder;
    volatile ReplayInfo? _replay;
    volatile bool _sealed;
    [ThreadStatic] static ObservatoryHub? t_writer;

    public ObservatoryHub(HubClock? clock = null) => Clock = clock ?? new HubClock();

    /// <summary>Guards the lanes and their spans and transcripts.</summary>
    public object Sync { get; } = new();

    /// <summary>The clock every span and event uses. Real time, except in a replay (slower, or paused).</summary>
    public HubClock Clock { get; }

    /// <summary>Seconds since the hub was created, on <see cref="Clock"/>.</summary>
    public double Now => Clock.Now;

    public ConcurrentQueue<VisualEvent> Events { get; } = new();

    // Sealed for a replay: inputs from any other thread are dropped.
    bool Blocked => _sealed && !ReferenceEquals(t_writer, this);

    public ServerInfo Server
    {
        get => _server;
        set
        {
            if (Blocked) return;
            var old = _server;
            _server = value;
            if (!Equals(old, value)) _recorder?.Record(new ServerEvent(Now, value));
        }
    }

    public MetricsSnapshot? Metrics => _metrics;
    public MetricsWindow? Window => _window;
    public GpuSample? Gpu => _gpu;

    /// <summary>
    /// The serving card's peak memory bandwidth in bytes/s: the simulated card's, the one the host says is in the PC
    /// (Live), or the one a session was recorded on. Narration's decode floor is <see cref="WeightsBytes"/> ÷ this.
    /// </summary>
    public double ServingBandwidth { get; set; } = 448e9;
    /// <summary>The served model's weights (Qwen3-0.6B in BF16 by default), or NaN for a model Observe can't size.</summary>
    public double WeightsBytes { get; set; } = 1.2e9;
    /// <summary>The per-step cost that doesn't scale with bytes: the simulator's, or the 1.05 ms Lab 2 measured on the 3070.</summary>
    public double FixedStepSeconds { get; set; } = 0.00105;
    /// <summary>
    /// What only the simulator can know, refreshed on each narration tick: why the first waiting request can't start
    /// (a <c>WaitReason</c> as a number), and whether the last step prefilled. Null from a real server and in replays.
    /// </summary>
    public double? SimWaitReason { get; set; }
    public bool? SimPrefilling { get; set; }
    /// <summary>The simulator at this moment (the metrics trail it by a poll): its last step's length (the slower busy
    /// replica's), requests running and waiting (both replicas), and the fuller KV cache as a fraction. Null elsewhere.</summary>
    public double? SimStepSeconds { get; set; }
    public double? SimRunning { get; set; }
    public double? SimWaiting { get; set; }
    public double? SimKv { get; set; }
    /// <summary>The simulator: prompt tokens its last steps computed (both replicas), and each replica's running count.</summary>
    public double? SimPrefillTokens { get; set; }
    public double[]? SimReplicaRunning { get; set; }
    /// <summary>The simulator's preemptions so far, at this moment (its metrics are polled every 500 ms).</summary>
    public double? SimPreemptions { get; set; }

    /// <summary>
    /// Prompt tokens the server admitted whose prefill hasn't ended, from its counters: the prefix cache is queried when
    /// a prompt is admitted, and the prompt counter credited when its prefill ends. Null when the counters are missing,
    /// or while requests wait (a waiting request is queried again at each try, so the count would grow by those).
    /// </summary>
    public double? PrefillPendingTokens => double.IsNaN(_prefillPending) ? null : _prefillPending;
    double _prefillPending = double.NaN;
    // Prefix-cache queries minus prompt tokens credited, at a reading known to have no prefill pending: what retries
    // (a waiting request queried again at each try, a preempted one re-admitted) added before it. NaN: no such reading.
    double _pendingBase = double.NaN;
    bool _pendingTrusted;
    int _endedInPrefill;

    public string GpuStatus
    {
        get => _gpuStatus;
        set
        {
            if (Blocked) return;
            var old = _gpuStatus;
            _gpuStatus = value;
            if (old != value) _recorder?.Record(new GpuStatusEvent(Now, value));
        }
    }

    public string? DriverVersion
    {
        get => _driverVersion;
        set
        {
            if (Blocked) return;
            var old = _driverVersion;
            _driverVersion = value;
            if (old != value) _recorder?.Record(new DriverEvent(Now, value));
        }
    }

    public ExternalLoad External => _external;

    /// <summary>The AIPerf run Observe is reading (or the simulator's AIPerf-like client), null when there is none.</summary>
    public AiperfSnapshot? Aiperf { get { lock (_aiperfLock) return _aiperf; } }

    // Both ends when AIPerf started counting: the comparison starts there, so both cover the same requests. During
    // AIPerf's warmup the server counts requests that AIPerf doesn't, so there's no starting point yet. Aligned: the
    // start is AIPerf's profiling start itself (AIPerf's counts zero, the server's reading just before it), so the first
    // wave counts on both sides; otherwise it's the moment Observe first read the run in profiling. OurTokens: our
    // agents' tokens then, to tell whether they shared the server in the comparison's window.
    // Provisional: taken from counts Observe hadn't seen change, so their moment was a guess (empty counts are empty
    // whenever they were read); it's taken again at the first change. TtftClient/TtftServer: both ends after the first round. A closed loop's first wave starts all at once
    // and waits longest for its first token, and the server counts those TTFTs when the tokens come out, AIPerf when the
    // requests end: TTFT is compared from the second round on.
    sealed record AiperfBase(AiperfSnapshot Client, double ClientAt, MetricsSnapshot? Server, long OurTokens, bool Aligned)
    {
        public bool Provisional { get; init; }
        public AiperfSnapshot? TtftClient { get; init; }
        public MetricsSnapshot? TtftServer { get; init; }
    }
    // Whether the current run's numbers have changed between two of Observe's polls: until then their moment is unknown.
    bool _numbersTimed;

    static bool SameRun(AiperfSnapshot a, AiperfSnapshot b) =>
        a.BenchmarkId == b.BenchmarkId && a.Port == b.Port && a.Simulated == b.Simulated;

    AiperfBase NewBase(AiperfSnapshot s)
    {
        long ours = Interlocked.Read(ref _ourTokens);
        if (!s.Simulated && s.PhaseStart is double start)
        {
            MetricsSnapshot? before = null;
            foreach (var m in _serverHistory) if (m.At <= start) before = m;
            if (before is not null) return new AiperfBase(new AiperfSnapshot { At = start }, start, before, ours, true);
        }
        return new AiperfBase(s, s.DataAt, ServerNear(s.DataAt, null) ?? _metrics, ours, false) { Provisional = !s.Simulated && !_numbersTimed && s.Ttft.Count > 0 };
    }

    /// <summary>The server's reading nearest <paramref name="t"/>, not before <paramref name="from"/>'s.</summary>
    MetricsSnapshot? ServerNear(double t, MetricsSnapshot? from)
    {
        MetricsSnapshot? best = null;
        foreach (var m in _serverHistory)
            if ((from is null || m.At >= from.At) && (best is null || Math.Abs(m.At - t) < Math.Abs(best.At - t))) best = m;
        return best;
    }

    /// <summary>A new reading from AIPerf, or null when its run ended (or the feed stopped).</summary>
    public void OnAiperf(AiperfSnapshot? snapshot)
    {
        if (Blocked) return;
        var input = snapshot;
        lock (_aiperfLock)
        {
            var prev = _aiperf;
            if (snapshot is null)
            {
                if (prev is null) return;
                _aiperf = null;
                _aiperfBase = null;
                _gapHistory.Clear();
            }
            else
            {
                // /api/progress didn't answer this time: the run is still in the phase it was in.
                bool same = prev is not null && SameRun(prev, snapshot);
                if (snapshot.Phase.Length == 0 && !snapshot.Simulated && same && prev!.Phase.Length > 0)
                    snapshot = snapshot with { Phase = prev.Phase, PhaseElapsed = null, ProgressAge = null };
                // The moment AIPerf's numbers describe: when they last changed. They change once per stats interval;
                // between two polls that saw a change, it happened about half a poll ago.
                if (!same) _numbersTimed = false;
                if (!snapshot.Simulated)
                {
                    bool changed = same && !snapshot.SameNumbers(prev!);
                    if (changed) _numbersTimed = true;
                    snapshot = snapshot with
                    {
                        DataAge = same && !changed ? Math.Max(0, snapshot.At - prev!.DataAt)
                            : same ? Math.Clamp((snapshot.At - prev!.At) / 2, 0, 0.5) : 0,
                    };
                }
                if (!snapshot.Profiling)
                    _aiperfBase = null;
                else if (_aiperfBase is null || !same)
                    _aiperfBase = NewBase(snapshot);
                // A start taken before AIPerf said when its phase began is taken again, aligned, once it does.
                else if (_aiperfBase is { Aligned: false } && !snapshot.Simulated && snapshot.PhaseStart is not null
                         && NewBase(snapshot) is { Aligned: true } aligned)
                {
                    _aiperfBase = aligned;
                    _gapHistory.Clear();
                }
                // Joined mid-run: the first start paired numbers of unknown age with the server as it was. Now that they
                // changed, their moment is known: start again here.
                else if (_aiperfBase is { Aligned: false, Provisional: true } && _numbersTimed)
                {
                    _aiperfBase = NewBase(snapshot);
                    _gapHistory.Clear();
                }
                if (_aiperfBase is { TtftClient: null } tb && snapshot.Profiling
                    && (snapshot.Ttft.Count - tb.Client.Ttft.Count) / snapshot.RoundSize >= 1)
                    _aiperfBase = tb with { TtftClient = snapshot, TtftServer = ServerNear(snapshot.DataAt, tb.Server) ?? _metrics };
                if (!same) _gapHistory.Clear();
                _aiperf = snapshot;
                if (_aiperfBase is { } b && Compare(snapshot, b) is { } cmp)
                {
                    if (_gapHistory.Count > 0 && _gapHistory[^1].Shown.SameNumbers(snapshot)) _gapHistory[^1] = (snapshot, snapshot.DataAt, cmp.TokensGapPercent);
                    else _gapHistory.Add((snapshot, snapshot.DataAt, cmp.TokensGapPercent));
                    if (_gapHistory.Count > 3) _gapHistory.RemoveAt(0);
                }
            }
        }
        // What the feed read, as it read it: a replay works the timing out again.
        _recorder?.Record(new AiperfEvent(Now, input));
    }

    /// <summary>
    /// AIPerf's view beside the server's, both from when Observe found the run to now; null without a run, or when the
    /// run benchmarks another model than this server's.
    /// </summary>
    public AiperfComparison? CompareAiperf()
    {
        lock (_aiperfLock)
        {
            if (_aiperf is not { } a || _aiperfBase is not { } b) return null;
            var cmp = Compare(a, b);
            if (cmp is null) return null;
            // Held: the smallest of the last three readings' gaps, when they span 2 s or more.
            double? held = null;
            if (_gapHistory.Count == 3 && _gapHistory[2].At - _gapHistory[0].At >= 2 && _gapHistory.All(g => g.Gap is not null))
                held = _gapHistory.Min(g => g.Gap!.Value);
            return cmp with { TokensGapHeldPercent = held };
        }
    }

    // Call under _aiperfLock.
    AiperfComparison? Compare(AiperfSnapshot a, AiperfBase b)
    {
        if (!a.Benchmarks(_server.Model)) return null;
        // The server's side at the moment AIPerf's numbers describe, not at the latest poll.
        var s0 = b.Server;
        var m = ServerNear(a.DataAt, s0) ?? _metrics;
        var c0 = b.Client;
        double secs = a.DataAt - b.ClientAt;
        double? clientTok = secs >= 1 ? (a.OutputTokens.Sum - c0.OutputTokens.Sum) / secs : null;
        double? serverTtft = null, serverItl = null, serverTok = null, serverPrompt = null;
        // TTFT from the second round on once a request has ended since; until then, the whole window.
        bool settled = b.TtftClient is { } tcl && a.Ttft.Count > tcl.Ttft.Count;
        var clientTtftFrom = settled ? b.TtftClient!.Ttft : c0.Ttft;
        if (m is not null && s0 is not null)
        {
            static double? MeanSince(Histogram? now, Histogram? then)
            {
                if (now is null) return null;
                double n = now.Count - (then?.Count ?? 0);
                return n > 0 ? (now.Sum - (then?.Sum ?? 0)) / n : null;
            }
            serverTtft = MeanSince(m.Ttft, (settled ? b.TtftServer ?? s0 : s0).Ttft) * 1000;
            serverItl = MeanSince(m.Itl, s0.Itl) * 1000;
            double ss = m.At - s0.At;
            // Tokens of the requests that finished, as AIPerf counts them: a closed loop finishes in waves, and a running
            // count (generation_tokens_total) would run ahead of AIPerf between waves. Servers without the histogram: the count.
            if (ss >= 1 && m.GenerationLength is { } gl && s0.GenerationLength is { } gl0) serverTok = Math.Max(0, gl.Sum - gl0.Sum) / ss;
            else if (ss >= 1 && m.GenerationTokens is double g && s0.GenerationTokens is double g0) serverTok = Math.Max(0, g - g0) / ss;
            // Per finished request from vLLM's histogram; servers without it: counters, which run high while prompts are in flight.
            serverPrompt = MeanSince(m.PromptLength, s0.PromptLength);
            if (serverPrompt is null && m.PromptLength is null && m.PromptTokens is double p && s0.PromptTokens is double p0
                && m.RequestSuccess is double r && s0.RequestSuccess is double r0 && r - r0 > 0)
                serverPrompt = (p - p0) / (r - r0);
        }
        return new AiperfComparison(secs,
            a.Ttft.MeanSince(clientTtftFrom), serverTtft,
            a.Itl.MeanSince(c0.Itl), serverItl,
            clientTok, serverTok,
            a.InputTokens.MeanSince(c0.InputTokens), serverPrompt)
        {
            AgentsShared = Interlocked.Read(ref _ourTokens) > b.OurTokens || InFlight > 0,
            ClientRequests = Math.Max(0, a.Ttft.Count - c0.Ttft.Count),
            Rounds = Math.Max(0, a.Ttft.Count - c0.Ttft.Count) / a.RoundSize,
            TtftSettled = settled || a.Simulated,
            Aligned = b.Aligned,
        };
    }

    /// <summary>
    /// The last window that had observations, and when (hub seconds). The sparklines show gaps for quiet windows;
    /// these say what the last real value was and how old it is.
    /// </summary>
    public double? LastTtftMean { get; private set; }
    public double? LastTtftAt { get; private set; }
    /// <summary>The median of that same window, read from the histogram buckets: an estimate.</summary>
    public double? LastTtftP50 { get; private set; }
    public (double Low, double High)? LastTtftP50Bucket { get; private set; }
    public double? LastItlMean { get; private set; }
    public double? LastItlAt { get; private set; }
    public double? LastHitRate { get; private set; }
    public double? LastHitAt { get; private set; }

    /// <summary>The demo agent's fixed pause in its tool step (the tool itself takes microseconds).</summary>
    public TimeSpan ToolPause
    {
        get => _toolPause;
        set
        {
            if (Blocked) return;
            var old = _toolPause;
            _toolPause = value;
            if (old != value) _recorder?.Record(new ToolPauseEvent(Now, value));
        }
    }

    public MetricSeries TokensPerSecond { get; } = new("Tokens per second", "tok/s");
    public MetricSeries Running { get; } = new("Running", "requests");
    public MetricSeries Waiting { get; } = new("Waiting", "requests");
    public MetricSeries KvPercent { get; } = new("KV cache used", "%");
    /// <summary>Server-side TTFT per poll window: the histogram's sum ÷ count (exact). NaN when no request got its first token.</summary>
    public MetricSeries TtftMeanMs { get; } = new("TTFT mean (server)", "ms");
    public MetricSeries PrefixHitPercent { get; } = new("Prefix-cache hit rate", "%");

    public int BatchId { get; private set; }
    public double BatchStartedAt { get; private set; }
    /// <summary>The server's preemption counter when this run started (null before the first poll): narration turned on
    /// mid-run counts the run's preemptions from here.</summary>
    public double? PreemptionsAtBatchStart => double.IsNaN(_startPreemptions) ? null : _startPreemptions;
    /// <summary>The last preemption counter any poll read from this source, kept across a failed poll.</summary>
    public double? LastPreemptions => double.IsNaN(_lastPreemptions) ? null : _lastPreemptions;
    // Plain doubles (NaN for none): read from the narration timer while a poll writes them, and a double is read whole.
    double _startPreemptions = double.NaN;
    /// <summary>Goes up each time the server series are cleared (a new source): counters from before are another server's.</summary>
    public int SeriesGeneration { get; private set; }
    /// <summary>The last counter any poll read from this source: a poll that failed just before a run doesn't lose it.</summary>
    double _lastPreemptions = double.NaN;
    public double? BatchFinishedAt { get; private set; }
    public bool BatchRunning { get; private set; }

    /// <summary>Where the last batch's trace was written (a local path: never recorded in a session).</summary>
    public string? LastTracePath
    {
        get => _lastTracePath;
        set { if (!Blocked) _lastTracePath = value; }
    }

    /// <summary>Our agents' requests between sending and their last token.</summary>
    public int InFlight => Volatile.Read(ref _inFlight);

    /// <summary>The current batch's lanes. Read under <see cref="Sync"/>.</summary>
    public IReadOnlyList<AgentLane> Lanes => _lanes;

    /// <summary>The client-side TTFT of this batch's latest first token (seconds), as the agent measured it.</summary>
    public double? LastClientTtft { get { lock (Sync) return _lastClientTtft; } }

    /// <summary>The replay being played (null outside a replay).</summary>
    public ReplayInfo? Replay => _replay;

    /// <summary>The recorder attached, if a recording is in progress.</summary>
    public SessionRecorder? Recorder => _recorder;

    /// <summary>Hub time a recording started at (null when not recording).</summary>
    public double? RecordingSince => _recorder?.StartedAtHub;

    /// <summary>This batch's progress (narration's events read it).</summary>
    internal (int BatchId, bool Running, int Sent, int FirstTokens, int ToolsStarted, int AgentsFinished) Progress()
    {
        lock (Sync) return (BatchId, BatchRunning, _sent, _firstTokens, _toolsStarted, _agentsFinished);
    }

    // ---- recording and replay ------------------------------------------------------------------

    /// <summary>Attach a recorder: it starts with the current state, then sees every input. Null while a replay plays.</summary>
    public SessionRecorder? StartRecording(string? app = null)
    {
        if (_sealed) return null;
        var r = new SessionRecorder(this, app);
        _recorder = r;
        return r;
    }

    /// <summary>Detach the recorder (null when none was attached). Save it with <see cref="SessionRecorder.Save"/>.</summary>
    public SessionRecorder? StopRecording() => Interlocked.Exchange(ref _recorder, null);

    /// <summary>
    /// Start a replay: the hub forgets the last run, the series, the GPU and the metrics (a fresh page), shows
    /// <paramref name="server"/> and is sealed: from now on only the thread that calls <see cref="EnterReplayWriter"/>
    /// may write. Any recording stops.
    /// </summary>
    internal void BeginReplay(ServerInfo server, ReplayInfo info)
    {
        _recorder = null;
        _sealed = true;
        double now = Now;
        lock (Sync)
        {
            _lanes = [];
            _requests.Clear();
            BatchRunning = false;
            BatchFinishedAt = null;
            BatchStartedAt = now;
            _sent = _firstTokens = _toolsStarted = _agentsFinished = 0;
            _lastClientTtft = null;
        }
        Interlocked.Exchange(ref _inFlight, 0);
        Interlocked.Exchange(ref _inFlightPeak, 0);
        Interlocked.Exchange(ref _ourTokens, 0); _ourTokensAtPoll = 0;
        Interlocked.Exchange(ref _ourFinished, 0); _ourFinishedAtPoll = 0;
        ClearSeries();
        _gpu = null;
        _gpuStatus = "recorded GPU numbers follow";
        _driverVersion = null;
        _lastTracePath = null;
        _server = server;
        _replay = info;
        Events.Enqueue(new VisualEvent(VisualEventKind.Cleared, 0, 0, AgentStep.Plan, 0, 0, 0, now));
    }

    /// <summary>The calling thread becomes the replay's writer (its inputs pass the seal).</summary>
    internal void EnterReplayWriter() => t_writer = this;
    internal static void LeaveReplayWriter() => t_writer = null;

    /// <summary>Update the replay's state (position, pause, end) for the banner.</summary>
    internal void SetReplayInfo(ReplayInfo info) { if (_sealed) _replay = info; }

    /// <summary>
    /// Leave the replay: what was still open is cut (lanes stop, requests leave the picture), the seal comes off and the
    /// clock goes back to real time.
    /// </summary>
    internal void EndReplay()
    {
        if (!_sealed && _replay is null) return;
        double now = Now;
        lock (Sync)
        {
            foreach (var l in _lanes)
                if (l.Active) { CutTool(l, now); l.Status = LaneStatus.Stopped; l.FinishedAt ??= now; l.Version++; }
            _requests.Clear();
            if (BatchRunning) { BatchRunning = false; BatchFinishedAt ??= now; }
        }
        Interlocked.Exchange(ref _inFlight, 0);
        Interlocked.Exchange(ref _inFlightPeak, 0);
        Events.Enqueue(new VisualEvent(VisualEventKind.Cleared, 0, 0, AgentStep.Plan, 0, 0, 0, now));
        _replay = null;
        _sealed = false;
        Clock.RealTime();
    }

    // ---- server side ---------------------------------------------------------------------------

    public void ResetServerSeries()
    {
        if (Blocked) return;
        ClearSeries();
        _recorder?.Record(new SeriesResetEvent(Now));
    }

    void ClearSeries()
    {
        _metrics = null; _window = null; _external = ExternalLoad.None; _externalPolls = 0;
        SeriesGeneration++;
        _startPreemptions = double.NaN;
        _lastPreemptions = double.NaN;
        _prefillPending = _pendingBase = double.NaN;
        _pendingTrusted = false;
        lock (_aiperfLock) { _aiperf = null; _aiperfBase = null; _serverHistory.Clear(); _gapHistory.Clear(); }
        LastTtftMean = null; LastTtftAt = null; LastTtftP50 = null; LastTtftP50Bucket = null;
        LastItlMean = null; LastItlAt = null; LastHitRate = null; LastHitAt = null;
        TokensPerSecond.Clear(); Running.Clear(); Waiting.Clear(); KvPercent.Clear(); TtftMeanMs.Clear(); PrefixHitPercent.Clear();
    }

    /// <summary>The latest GPU sample; null clears it (a mode switch: no number from the old source survives).</summary>
    public void SetGpu(GpuSample? sample)
    {
        if (Blocked) return;
        _gpu = sample;
        _recorder?.Record(new GpuEvent(Now, sample));
    }

    /// <summary>A metrics poll failed or the server has none: series get gaps, the UI says "not reported".</summary>
    public void OnMetricsMissing()
    {
        if (Blocked) return;
        _metrics = null;
        _window = null;
        Interlocked.Exchange(ref _inFlightPeak, Volatile.Read(ref _inFlight));
        TokensPerSecond.Add(double.NaN); Running.Add(double.NaN); Waiting.Add(double.NaN);
        KvPercent.Add(double.NaN); TtftMeanMs.Add(double.NaN); PrefixHitPercent.Add(double.NaN);
        _recorder?.Record(new MetricsMissingEvent(Now));
    }

    /// <summary>
    /// Prompt tokens the server admitted whose prefill hasn't ended. vLLM queries the prefix cache with a prompt when
    /// it admits it, and credits the prompt counter when its prefill ends, so every query not yet credited is a
    /// prefill under way: except a waiting request's query at each failed try, and a preempted one's when it is
    /// admitted again, and a request's that ended before its first token. So the count is measured from a reading
    /// known to have none pending (nothing running or waiting, or queries equal to credits since that reading), and
    /// only while none of those can have happened: no request waiting, no preemption, the cache under 85% full at each
    /// reading, and none of the agents' requests ended before its first token. Otherwise it is unknown until the next
    /// such reading. A request another client stops mid-prefill isn't seen: the count then holds it until idle. With
    /// no prefix cache nothing is queried, so the count is never known.
    /// </summary>
    void UpdatePrefillPending(MetricsSnapshot? prev, MetricsSnapshot now)
    {
        if (now is not { PrefixQueries: double q, PromptTokens: double p, Running: double running, Waiting: double waiting })
        {
            _prefillPending = _pendingBase = double.NaN;
            _pendingTrusted = false;
            return;
        }
        // A server restarted: its counters start over.
        if (prev is { PrefixQueries: double q0, PromptTokens: double p0 } && (q < q0 || p < p0)) { _pendingBase = double.NaN; _pendingTrusted = false; }
        // Read and cleared at once: a request that ends meanwhile counts for the next reading.
        bool endedInPrefill = Interlocked.Exchange(ref _endedInPrefill, 0) == 1;
        // No prefix cache (vLLM's --no-enable-prefix-caching): nothing is queried, so nothing can be counted.
        if (q == 0 && p > 0) { _prefillPending = _pendingBase = double.NaN; _pendingTrusted = false; return; }
        double d = q - p;
        if (running == 0 && waiting == 0) { _pendingBase = d; _pendingTrusted = true; _prefillPending = 0; return; }
        // Back to the base: nothing pending, and no retry since (a retry's query is never credited).
        if (d == (double.IsNaN(_pendingBase) ? 0 : _pendingBase)) { _pendingBase = d; _pendingTrusted = true; _prefillPending = 0; return; }
        // A try fails when the free blocks can't hold the chunk it computes: with the 3070's cache of about 20,000
        // tokens and 2,048-token chunks, above about 90% full. 85% leaves room for a bigger chunk or a smaller cache.
        // One of the agents' requests stopped or failed before its first token: its query is never credited.
        bool clean = prev is { Waiting: 0, KvUsage: < 0.85 } && waiting == 0 && now.KvUsage is < 0.85 && !endedInPrefill
                     && !(now.Preemptions is double pre && prev.Preemptions is double pre0 && pre > pre0);
        if (_pendingTrusted && clean && d > _pendingBase) { _prefillPending = d - _pendingBase; return; }
        _pendingTrusted = false;
        _prefillPending = double.NaN;
    }

    /// <summary>A new metrics snapshot: derive the window, the external load, and extend the sparklines.</summary>
    public void OnMetrics(MetricsSnapshot snapshot) => OnMetrics(snapshot, null);

    /// <param name="external">A replay passes the external load the recording hub derived, so it shows exactly that.</param>
    internal void OnMetrics(MetricsSnapshot snapshot, ExternalLoad? external)
    {
        if (Blocked) return;
        var prev = _metrics;
        var window = MetricsWindow.Between(prev, snapshot);
        _metrics = snapshot;
        UpdatePrefillPending(prev, snapshot);
        if (snapshot.Preemptions is double pre) _lastPreemptions = pre;
        // AIPerf was found before the server's first reading: the server's side starts now.
        lock (_aiperfLock)
        {
            _serverHistory.Add(snapshot);
            while (_serverHistory.Count > 0 && snapshot.At - _serverHistory[0].At > ServerHistorySeconds) _serverHistory.RemoveAt(0);
            if (_aiperfBase is { Server: null } ab) _aiperfBase = ab with { Server = snapshot };
        }
        _window = window;
        double at = snapshot.At;
        if (window?.TtftMean is double t)
        {
            LastTtftMean = t; LastTtftAt = at;
            LastTtftP50 = window.TtftP50; LastTtftP50Bucket = window.TtftP50Bucket;
        }
        if (window?.ItlMean is double i) { LastItlMean = i; LastItlAt = at; }
        // Only this window's hits ÷ queries; older vLLM (V0) reports a hit-rate gauge instead, which is current too.
        double? hitNow = window?.PrefixHitRate ?? snapshot.PrefixHitRateGauge;
        if (hitNow is double h) { LastHitRate = h; LastHitAt = at; }

        // External load: what the server holds beyond the most of our own requests in flight since the last poll.
        int ourPeak = Interlocked.Exchange(ref _inFlightPeak, Volatile.Read(ref _inFlight));
        long ourTokens = Interlocked.Read(ref _ourTokens), ourFinished = Interlocked.Read(ref _ourFinished);
        long dTok = ourTokens - _ourTokensAtPoll, dFin = ourFinished - _ourFinishedAtPoll;
        _ourTokensAtPoll = ourTokens; _ourFinishedAtPoll = ourFinished;
        if (external is { } forced) _external = forced;
        else
        {
            int ourPending = 0;
            lock (Sync) foreach (var l in _lanes) if (l.Status == LaneStatus.WaitingFirstToken) ourPending++;
            int running = (int)Math.Round(snapshot.Running ?? 0), waiting = (int)Math.Round(snapshot.Waiting ?? 0);
            int extTotal = snapshot.Running is null ? 0 : Math.Max(0, running + waiting - ourPeak);
            int extWaiting = Math.Min(extTotal, Math.Max(0, waiting - ourPending));
            double extTok = window is { GenerationTokens: double g2 } ? Math.Max(0, g2 - dTok) / window.Seconds : 0;
            double extReq = window is { RequestsFinished: double r2 } ? Math.Max(0, r2 - dFin) / window.Seconds : 0;
            _externalPolls = extTotal > 0 || extTok > 30 ? _externalPolls + 1 : 0;
            bool active = _externalPolls >= 2;
            _external = active ? new ExternalLoad(true, extTotal, extTotal - extWaiting, extWaiting, extTok, extReq) : ExternalLoad.None;
        }

        TokensPerSecond.Add(window?.GenerationTokensPerSecond ?? (prev is null && snapshot.GenerationTokens is not null ? 0 : double.NaN));
        Running.Add(snapshot.Running ?? double.NaN);
        Waiting.Add(snapshot.Waiting ?? double.NaN);
        KvPercent.Add(snapshot.KvUsage is double kv ? kv * 100 : double.NaN);
        TtftMeanMs.Add(window?.TtftMean is double tt ? tt * 1000 : double.NaN);
        PrefixHitPercent.Add(hitNow is double hr ? hr * 100 : double.NaN);
        _recorder?.Record(new MetricsEvent(Now, snapshot, _external));
    }

    // ---- agent side ----------------------------------------------------------------------------
    // Each input has an overload with an explicit hub time, which a replay uses so every span keeps its recorded length.

    public void BeginBatch(int agents) => BeginBatch(agents, Now);

    internal void BeginBatch(int agents, double now)
    {
        if (Blocked) return;
        lock (Sync)
        {
            _lanes = new AgentLane[agents];
            for (int i = 0; i < agents; i++) _lanes[i] = new AgentLane(i) { StartedAt = now };
            BatchId++;
            BatchStartedAt = now;
            _startPreemptions = _lastPreemptions;
            BatchFinishedAt = null;
            BatchRunning = true;
            _requests.Clear();
            _sent = _firstTokens = _toolsStarted = _agentsFinished = 0;
            _lastClientTtft = null;
        }
        Events.Enqueue(new VisualEvent(VisualEventKind.BatchStarted, agents, 0, AgentStep.Plan, 0, 0, 0, now));
        _recorder?.Record(new BatchStartEvent(now, agents));
    }

    public void EndBatch() => EndBatch(Now);

    internal void EndBatch(double now)
    {
        if (Blocked) return;
        lock (Sync)
        {
            BatchRunning = false;
            BatchFinishedAt = now;
            foreach (var l in _lanes)
                if (l.Active) { CutTool(l, now); l.Status = LaneStatus.Stopped; l.FinishedAt ??= now; l.Version++; }
        }
        _recorder?.Record(new BatchEndEvent(now));
    }

    AgentLane? Lane(int agent) => agent >= 0 && agent < _lanes.Length ? _lanes[agent] : null;

    /// <summary>A tool step that was stopped still took its time: keep it as a cut span. Call under <see cref="Sync"/>.</summary>
    static void CutTool(AgentLane l, double now)
    {
        if (l.Status == LaneStatus.RunningTool && l.ToolStartedAt is double t)
            l.Spans.Add(new AgentSpan(l.Index, AgentStep.Tool, SpanKind.Tool, t, now) { Cut = true });
    }

    /// <summary>An agent sends a chat request. Returns the request id the other calls use.</summary>
    public long CallStarted(int agent, AgentStep step, int estimatedPromptTokens, int maxTokens) => CallStarted(agent, step, estimatedPromptTokens, maxTokens, Now);

    internal long CallStarted(int agent, AgentStep step, int estimatedPromptTokens, int maxTokens, double now)
    {
        if (Blocked) return 0;
        long id = Interlocked.Increment(ref _nextRequestId);
        lock (Sync)
        {
            _requests[id] = (agent, step, 0);
            _sent++;
            if (Lane(agent) is { } l)
            {
                l.Step = step; l.Status = LaneStatus.WaitingFirstToken; l.CallTokens = 0;
                l.CallStartedAt = now; l.FirstTokenAt = null; l.LastTokenAt = null;
                l.EstimatedPromptTokens = estimatedPromptTokens;
                l.Transcript.Append(l.Transcript.Length > 0 ? "\n" : "").Append(step == AgentStep.Plan ? "PLAN  " : "ANSWER  ");
                l.Version++;
            }
        }
        int f = Interlocked.Increment(ref _inFlight);
        int peak;
        do { peak = Volatile.Read(ref _inFlightPeak); } while (f > peak && Interlocked.CompareExchange(ref _inFlightPeak, f, peak) != peak);
        Events.Enqueue(new VisualEvent(VisualEventKind.RequestSent, agent, id, step, estimatedPromptTokens, maxTokens, 0, now));
        _recorder?.Record(new CallStartEvent(now, id, agent, step, estimatedPromptTokens, maxTokens));
        return id;
    }

    public void Tokens(long requestId, string text, int count = 1) => Tokens(requestId, text, count, Now);

    internal void Tokens(long requestId, string text, int count, double now)
    {
        if (Blocked) return;
        bool first = false;
        int agent = -1; AgentStep step = AgentStep.Plan;
        lock (Sync)
        {
            if (!_requests.TryGetValue(requestId, out var r)) return;
            agent = r.Agent; step = r.Step;
            first = r.Chunks == 0;
            _requests[requestId] = (r.Agent, r.Step, r.Chunks + count);
            if (Lane(agent) is { } l)
            {
                if (first)
                {
                    l.FirstTokenAt = now;
                    l.Status = LaneStatus.Streaming;
                    _lastClientTtft = now - l.CallStartedAt;
                }
                l.CallTokens += count;
                l.LastTokenAt = now;
                l.Transcript.Append(text);
                l.Version++;
            }
            if (first) _firstTokens++;
        }
        Interlocked.Add(ref _ourTokens, count);
        if (first) Events.Enqueue(new VisualEvent(VisualEventKind.FirstToken, agent, requestId, step, 0, 0, 0, now));
        Events.Enqueue(new VisualEvent(VisualEventKind.Tokens, agent, requestId, step, count, 0, 0, now));
        _recorder?.Record(new TokensEvent(now, requestId, text, count));
    }

    /// <summary>The stream ended. Records the TTFT and decode spans.</summary>
    public void CallFinished(long requestId, Usage? usage, string text) => CallFinished(requestId, usage, text, Now);

    internal void CallFinished(long requestId, Usage? usage, string text, double now)
    {
        if (Blocked) return;
        int agent; AgentStep step; int chunks;
        lock (Sync)
        {
            if (!_requests.Remove(requestId, out var r)) return;
            (agent, step, chunks) = r;
            if (Lane(agent) is { } l)
            {
                double first = l.FirstTokenAt ?? now, last = l.LastTokenAt ?? now;
                l.Spans.Add(new AgentSpan(agent, step, SpanKind.QueuePrefill, l.CallStartedAt, first, 0, usage?.PromptTokens ?? l.EstimatedPromptTokens, usage?.CachedTokens));
                l.Spans.Add(new AgentSpan(agent, step, SpanKind.Decode, first, last, usage?.CompletionTokens ?? l.CallTokens));
                if (usage is not null) { l.LastUsage = usage; l.Usages.Add((step, usage)); }
                if (step == AgentStep.Plan) l.Plan = text; else l.Answer = text;
                l.Version++;
            }
        }
        if (usage is not null && usage.CompletionTokens > chunks) Interlocked.Add(ref _ourTokens, usage.CompletionTokens - chunks);
        Interlocked.Decrement(ref _inFlight);
        Interlocked.Increment(ref _ourFinished);
        Events.Enqueue(new VisualEvent(VisualEventKind.RequestDone, agent, requestId, step,
            usage?.PromptTokens ?? -1, usage?.CompletionTokens ?? -1, usage?.CachedTokens ?? -1, now));
        _recorder?.Record(new CallEndEvent(now, requestId, usage, text));
    }

    public void CallFailed(long requestId, string error, bool cancelled) => CallFailed(requestId, error, cancelled, Now);

    internal void CallFailed(long requestId, string error, bool cancelled, double now)
    {
        if (Blocked) return;
        int agent = -1; AgentStep step = AgentStep.Plan;
        lock (Sync)
        {
            if (!_requests.Remove(requestId, out var r)) return;
            agent = r.Agent; step = r.Step;
            if (Lane(agent) is { } l)
            {
                // What the call measured before it ended still counts: its spans are kept, marked as cut.
                double first = l.FirstTokenAt ?? now;
                // Ended before its first token: its prompt may have been queried and never credited.
                if (l.FirstTokenAt is null) Interlocked.Exchange(ref _endedInPrefill, 1);
                l.Spans.Add(new AgentSpan(agent, step, SpanKind.QueuePrefill, l.CallStartedAt, first, 0, l.EstimatedPromptTokens) { Cut = true });
                if (l.FirstTokenAt is double f)
                    l.Spans.Add(new AgentSpan(agent, step, SpanKind.Decode, f, l.LastTokenAt ?? now, l.CallTokens) { Cut = true });
                l.Status = cancelled ? LaneStatus.Stopped : LaneStatus.Failed;
                l.Error = cancelled ? null : error;
                l.FinishedAt = now;
                l.Version++;
            }
        }
        Interlocked.Decrement(ref _inFlight);
        Events.Enqueue(new VisualEvent(VisualEventKind.RequestFailed, agent, requestId, step, 0, 0, 0, now));
        _recorder?.Record(new CallFailEvent(now, requestId, error, cancelled));
    }

    /// <summary>
    /// With two replicas, the router sent a call to <paramref name="replica"/> (0-based). The scene draws the request
    /// on to that replica's engine; the lane remembers where its calls went.
    /// </summary>
    public void RequestRouted(long requestId, int replica) => RequestRouted(requestId, replica, Now);

    internal void RequestRouted(long requestId, int replica, double now)
    {
        if (Blocked) return;
        replica = Math.Clamp(replica, 0, ServerInfo.MaxReplicas - 1);
        int agent;
        AgentStep step;
        lock (Sync)
        {
            if (!_requests.TryGetValue(requestId, out var r)) return;
            agent = r.Agent; step = r.Step;
            if (Lane(agent) is { } l)
            {
                l.Replica = replica;
                l.ReplicasUsed |= 1 << replica;
                l.Version++;
            }
        }
        Events.Enqueue(new VisualEvent(VisualEventKind.Routed, agent, requestId, step, replica, 0, 0, now));
        _recorder?.Record(new RouteEvent(now, requestId, replica));
    }

    public void ToolStarted(int agent) => ToolStarted(agent, Now);

    internal void ToolStarted(int agent, double now)
    {
        if (Blocked) return;
        lock (Sync)
        {
            if (Lane(agent) is { } l)
            {
                l.Step = AgentStep.Tool; l.Status = LaneStatus.RunningTool; l.ToolStartedAt = now;
                l.Transcript.Append("\nTOOL  ");
                l.Version++;
                _toolsStarted++;
            }
        }
        Events.Enqueue(new VisualEvent(VisualEventKind.ToolStarted, agent, 0, AgentStep.Tool, 0, 0, 0, now));
        _recorder?.Record(new ToolStartEvent(now, agent));
    }

    public void ToolFinished(int agent, string result) => ToolFinished(agent, result, Now);

    internal void ToolFinished(int agent, string result, double now)
    {
        if (Blocked) return;
        lock (Sync)
        {
            if (Lane(agent) is { } l)
            {
                l.Spans.Add(new AgentSpan(agent, AgentStep.Tool, SpanKind.Tool, l.ToolStartedAt ?? now, now));
                l.ToolResult = result;
                l.Transcript.Append(result);
                l.Version++;
            }
        }
        Events.Enqueue(new VisualEvent(VisualEventKind.ToolFinished, agent, 0, AgentStep.Tool, 0, 0, 0, now));
        _recorder?.Record(new ToolEndEvent(now, agent, result));
    }

    public void AgentFinished(int agent, LaneStatus status, string? error = null) => AgentFinished(agent, status, error, Now);

    internal void AgentFinished(int agent, LaneStatus status, string? error, double now)
    {
        if (Blocked) return;
        lock (Sync)
        {
            if (Lane(agent) is not { } l) return;
            if (l.Status is LaneStatus.Failed or LaneStatus.Stopped && status == LaneStatus.Done) return;
            if (status != LaneStatus.Done) CutTool(l, now);
            l.Status = status;
            l.Error ??= error;
            l.FinishedAt ??= now;
            l.Version++;
            _agentsFinished++;
        }
        _recorder?.Record(new AgentEndEvent(now, agent, status, error));
    }
}
