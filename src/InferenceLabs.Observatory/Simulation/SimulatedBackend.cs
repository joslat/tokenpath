using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Sources;

namespace InferenceLabs.Observatory.Simulation;

/// <summary>
/// The simulated server behind the same interfaces as the real one: it streams tokens like an
/// OpenAI-compatible endpoint (with a usage chunk), serves vLLM's Prometheus text, and reports a
/// GPU sample. A driver thread advances <see cref="SimEngine"/> to the wall clock, so the agent and
/// the visuals can't tell it from a server.
/// <para>
/// With two replicas it models a router in front of two engines, each on its own card with its own KV cache: every
/// request, ours or another client's, goes to the replica <see cref="SimRouter"/> picks, and the metrics carry a series
/// per engine (engine="0", "1"), so the page can show each one.
/// </para>
/// </summary>
public sealed class SimulatedBackend : IChatBackend, IMetricsSource, IDisposable
{
    /// <summary>The most replicas the simulator runs (the page draws up to two engines).</summary>
    public const int MaxReplicas = 2;

    readonly SimEngine[] _engines;
    readonly SimRouter _router;
    readonly Func<double> _clock;
    readonly object _lock = new();
    readonly Thread? _driver;
    readonly List<SimRequest> _external = [];
    volatile bool _stop;
    int _externalUsers, _externalIsl = 600, _externalOsl = 150;
    long _externalSeed = 1, _statsRun;
    ClientStats? _stats;
    double _lastBusy, _lastSampleAt = double.NaN, _util;

    /// <param name="clock">Seconds, the same clock the agent and the hub use.</param>
    /// <param name="startDriver">False for tests that step the engine by hand with <see cref="AdvanceTo"/>.</param>
    /// <param name="replicas">1, or 2 for two engines behind a router (each with <paramref name="spec"/>).</param>
    /// <param name="routing">How the router picks a replica (with one replica there is nothing to pick).</param>
    public SimulatedBackend(SimSpec? spec, Func<double> clock, bool startDriver = true, int replicas = 1, SimRouting routing = SimRouting.RoundRobin)
    {
        var s = spec ?? new SimSpec();
        _engines = Enumerable.Range(0, Math.Clamp(replicas, 1, MaxReplicas)).Select(_ => new SimEngine(s)).ToArray();
        _router = new SimRouter(routing);
        _clock = clock;
        if (startDriver)
        {
            _driver = new Thread(Drive) { IsBackground = true, Name = "Observatory simulated vLLM", Priority = ThreadPriority.AboveNormal };
            _driver.Start();
        }
    }

    /// <summary>Each replica's spec (they are the same card).</summary>
    public SimSpec Spec => _engines[0].Spec;
    public int Replicas => _engines.Length;
    public SimRouting Routing => _router.Policy;

    /// <summary>
    /// Called with the page's id for a call (<see cref="ChatRequest.CallId"/>) and the replica the router sent it to, when
    /// there are two. Not under the backend's lock.
    /// </summary>
    public Action<long, int>? Routed { get; set; }

    /// <summary>Read the first replica's engine under the backend's lock (tests and the hover text).</summary>
    public T Inspect<T>(Func<SimEngine, T> read) { lock (_lock) return read(_engines[0]); }

    /// <summary>Read every replica's engine under the backend's lock, in replica order.</summary>
    public T InspectReplicas<T>(Func<IReadOnlyList<SimEngine>, T> read) { lock (_lock) return read(_engines); }

    public void AdvanceTo(double t)
    {
        lock (_lock)
        {
            foreach (var e in _engines) e.AdvanceTo(t);
            TopUpExternal();
        }
    }

    /// <summary>The router's pick for a prompt. Under the lock.</summary>
    SimEngine Route(ulong[] hashes, out int replica)
    {
        replica = _router.Pick(_engines, hashes);
        return _engines[replica];
    }

    void Drive()
    {
        // Windows sleeps in 15.6 ms steps by default, so tokens would reach the agents in bursts: ask for 1 ms while
        // the simulator runs, and give it back when it stops.
        bool fine = FineTimer(true);
        try
        {
            while (!_stop)
            {
                AdvanceTo(_clock());
                Thread.Sleep(1);
            }
        }
        finally { if (fine) FineTimer(false); }
    }

    [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [System.Runtime.InteropServices.DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);

    static bool FineTimer(bool on)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try { return (on ? timeBeginPeriod(1) : timeEndPeriod(1)) == 0; }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    // ---- external load -------------------------------------------------------------------------

    /// <summary>Keep <paramref name="users"/> requests from an AIPerf-like client in flight (closed loop, random prompts: no prefix hits).</summary>
    public void SetExternalLoad(int users, int inputTokens = 600, int outputTokens = 150)
    {
        lock (_lock)
        {
            users = Math.Max(0, users);
            // Each time the client starts, it measures afresh, like a new AIPerf run.
            if (users > 0 && _externalUsers == 0) _stats = new ClientStats(++_statsRun, _clock());
            if (users == 0) _stats = null;
            _externalUsers = users;
            _externalIsl = inputTokens;
            _externalOsl = outputTokens;
        }
    }

    /// <summary>
    /// What the AIPerf-like client has measured since it started, as AIPerf would report it (null while it is off).
    /// One-shot requests and bursts aren't part of it: they come from another client.
    /// </summary>
    public AiperfSnapshot? ClientSnapshot(double now)
    {
        lock (_lock)
        {
            if (_stats is not { } st || _externalUsers == 0) return null;
            double secs = now - st.StartedAt;
            var ttft = st.Ttfts.Count > 0 ? st.Ttfts.Order().ElementAt(st.Ttfts.Count / 2) : (double?)null;
            var input = new AiperfStat(st.Completed > 0 ? st.InputSum / st.Completed : null, null, st.InputSum, st.Completed);
            return new AiperfSnapshot
            {
                At = now,
                BenchmarkId = "simulated-" + st.Run.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Simulated = true,
                Model = Spec.Model,
                Concurrency = _externalUsers,
                State = "profiling",
                Sent = st.Sent,
                Completed = st.Completed,
                Ttft = new AiperfStat(st.Completed > 0 ? st.TtftSum / st.Completed : null, ttft, st.TtftSum, st.Completed),
                Itl = new AiperfStat(st.ItlCount > 0 ? st.ItlSum / st.ItlCount : null, null, st.ItlSum, st.ItlCount),
                InputTokens = input,
                OutputTokens = new AiperfStat(st.Completed > 0 ? st.OutputSum / st.Completed : null, null, st.OutputSum, st.Completed),
                UsagePromptTokens = input,            // the simulated server counts the same tokens
                OutputTokensPerSecond = secs >= 1 ? st.OutputSum / secs : null,
            };
        }
    }

    /// <summary>The AIPerf-like client's measurements: TTFT and ITL in ms, per request, as AIPerf takes them.</summary>
    sealed class ClientStats(long run, double startedAt) : ISimSink
    {
        public long Run { get; } = run;
        public double StartedAt { get; } = startedAt;
        public long Sent, Completed, ItlCount;
        public double TtftSum, ItlSum, InputSum, OutputSum;
        public readonly List<double> Ttfts = [];       // the latest 512, for the median

        public void OnToken(SimRequest request, string text, double at) { }

        public void OnFinished(SimRequest r, string reason, double at)
        {
            if (reason == "abort" || r.FirstTokenAt is not double first) return;
            Completed++;
            double ttft = (first - r.ArrivedAt) * 1000;
            TtftSum += ttft;
            Ttfts.Add(ttft);
            if (Ttfts.Count > 512) Ttfts.RemoveAt(0);
            if (r.Generated > 1 && r.LastTokenAt is double last) { ItlSum += (last - first) / (r.Generated - 1) * 1000; ItlCount++; }
            InputSum += r.PromptTokens;
            OutputSum += r.Generated;
        }
    }

    public int ExternalUsers { get { lock (_lock) return _externalUsers; } }

    /// <summary>Requests another client has sent so far: closed-loop, one-shot and bursts alike.</summary>
    public long ExternalSubmitted { get { lock (_lock) return _externalSeed - 1; } }

    /// <summary>One request from another client, now: <paramref name="inputTokens"/> random prompt tokens (no prefix hits),
    /// sent as token ids (as the long-prompt story's was) unless <paramref name="chat"/>.</summary>
    public void SubmitExternalOnce(int inputTokens, int outputTokens, bool chat = false)
    {
        lock (_lock)
        {
            long seed = _externalSeed++;
            var hashes = new ulong[inputTokens / Spec.BlockSize];
            for (int i = 0; i < hashes.Length; i++) hashes[i] = ((ulong)Engine.MathUtil.Hash((uint)(seed * 7919 + i)) << 32) | (uint)seed | 0x8000_0000_0000_0000UL;
            Route(hashes, out _).Submit(inputTokens, hashes, outputTokens, i => i < outputTokens ? Filler[(int)((seed + i) % Filler.Length)] : null, NullSink.Instance, _clock(), external: true, chat: chat);
        }
    }

    /// <summary>
    /// A burst from another client: <paramref name="count"/> one-shot requests at once, sized like the other client's
    /// (about 600 tokens in, 150 out, no shared prefix). They don't come back when they finish.
    /// </summary>
    public void SubmitExternalBurst(int count)
    {
        lock (_lock)                                  // re-entered by SubmitExternalOnce: the burst arrives in one go
            for (int n = 0; n < count; n++)
                SubmitExternalOnce((int)(600 * (0.9 + 0.2 * Engine.MathUtil.Hash01((uint)_externalSeed))), 150, chat: true);
    }

    void TopUpExternal()
    {
        _external.RemoveAll(r => r.State == SimState.Done);
        while (_external.Count < _externalUsers)
        {
            long seed = _externalSeed++;
            int isl = (int)(_externalIsl * (0.9 + 0.2 * Engine.MathUtil.Hash01((uint)seed)));
            var hashes = new ulong[isl / Spec.BlockSize];
            for (int i = 0; i < hashes.Length; i++) hashes[i] = ((ulong)Engine.MathUtil.Hash((uint)(seed * 7919 + i)) << 32) | (uint)seed | 0x8000_0000_0000_0000UL;
            int osl = _externalOsl;
            ISimSink sink = _stats is { } st ? st : NullSink.Instance;
            if (_stats is not null) _stats.Sent++;
            // AIPerf, as the labs run it (--endpoint-type chat), sends chat.
            _external.Add(Route(hashes, out _).Submit(isl, hashes, osl, i => i < osl ? Filler[(int)((seed + i) % Filler.Length)] : null, sink, _clock(), external: true, chat: true));
        }
    }

    static readonly string[] Filler = " the| model| reads| every| weight| once| per| step|,| so| a| bigger| batch| shares| that| cost|.".Split('|');

    sealed class NullSink : ISimSink
    {
        public static readonly NullSink Instance = new();
        public void OnToken(SimRequest request, string text, double at) { }
        public void OnFinished(SimRequest request, string reason, double at) { }
    }

    // ---- chat ----------------------------------------------------------------------------------

    sealed class ChannelSink(ChannelWriter<StreamEvent> writer) : ISimSink
    {
        public void OnToken(SimRequest request, string text, double at) => writer.TryWrite(new ContentDelta(text));

        public void OnFinished(SimRequest request, string reason, double at)
        {
            if (reason != "abort")
            {
                writer.TryWrite(new Finished(reason));
                writer.TryWrite(new UsageReport(new Usage(request.PromptTokens, request.Generated, request.CachedTokens)));
                writer.TryComplete();
            }
            else writer.TryComplete(new ChatBackendException("The simulated server aborted the request (it could never fit in the KV cache)."));
        }
    }

    public async IAsyncEnumerable<StreamEvent> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        var channel = Channel.CreateUnbounded<StreamEvent>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        string prompt = PseudoTokenizer.Render(request.Messages);
        var (tokens, hashes) = PseudoTokenizer.Blocks(prompt, Spec.BlockSize);
        var pieces = Writer.For(request);
        SimRequest r;
        SimEngine engine;
        int replica;
        lock (_lock)
        {
            double now = _clock();
            foreach (var e in _engines) e.AdvanceTo(now);
            engine = Route(hashes, out replica);
            r = engine.Submit(tokens, hashes, request.MaxTokens, i => i < pieces.Count ? pieces[i] : null, new ChannelSink(channel.Writer), now, chat: true);
        }
        if (_engines.Length > 1 && request.CallId != 0) Routed?.Invoke(request.CallId, replica);
        // The registration only ends the stream. The abort is in the finally: ReadAllAsync observes the same token,
        // and its own cancel can dispose this registration before Cancel() reaches it, so an abort here could be lost.
        using var reg = ct.Register(() => channel.Writer.TryComplete(new OperationCanceledException(ct)));
        bool completed = false;
        try
        {
            await foreach (var e in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                yield return e;
            completed = true;
        }
        finally
        {
            // Any early exit (cancelled, the consumer stopped reading, an error) aborts the request in the engine,
            // so it frees its KV blocks and counts as finished_reason="abort". Abort ignores requests that are done.
            if (!completed) lock (_lock) engine.Abort(r.Id);
        }
    }

    // ---- metrics and GPU -----------------------------------------------------------------------

    public Task<(string Text, string Path)?> FetchAsync(CancellationToken ct)
    {
        string text;
        lock (_lock) text = SimEngine.RenderPrometheus(_engines);
        return Task.FromResult<(string, string)?>((text, "/metrics"));
    }

    /// <summary>
    /// What nvidia-smi would print for the simulated card: busy fraction since the last sample, memory to scale. With two
    /// replicas, each on its own card of the same kind, it is one card's memory, the two cards' mean busy fraction, and
    /// the power a card draws at that busy fraction.
    /// </summary>
    public GpuSample SampleGpu(double at)
    {
        double busy;
        lock (_lock) busy = _engines.Average(e => e.BusySeconds);
        if (!double.IsNaN(_lastSampleAt) && at > _lastSampleAt)
            _util = Math.Clamp((busy - _lastBusy) / (at - _lastSampleAt), 0, 1);
        _lastBusy = busy;
        _lastSampleAt = at;
        var s = Spec;
        double used = s.OtherMemoryBytes + s.WeightsBytes + s.KvReservedBytes + s.ActivationBytes;
        // The curve was fitted on the 3070, where reading the weights is most of a step. On a card where the fixed cost
        // is most of it, the memory and tensor cores idle more of each step: scale the load share down to match.
        double load = Math.Min(1, s.WeightsShare / Baseline.WeightsShare);
        double power = s.IdlePowerW + (s.PowerLimitW * 0.85 - s.IdlePowerW) * load * Math.Pow(_util, 0.7);
        const double MiB = 1024 * 1024;
        return new GpuSample(s.GpuName, Math.Round(_util * 100), used / MiB, s.GpuMemoryBytes / MiB, power, s.PowerLimitW, at, Simulated: true);
    }

    static readonly SimSpec Baseline = new();

    public void Dispose()
    {
        _stop = true;
        _driver?.Join(500);
    }

    // ---- what the simulated model "says" ----------------------------------------------------

    /// <summary>Canned replies for the demo agent's prompts, filled from its own tool result. Split into token-sized pieces.</summary>
    internal static class Writer
    {
        const string PlanText = "1. Read the running, waiting and KV columns to see whether requests queue.\n2. Compare the ITL with the decode floor, weights ÷ bandwidth.\n3. Run the KV and decode-floor tool, then name the bottleneck.";

        public static List<string> For(ChatRequest request)
        {
            string last = request.Messages.Count > 0 ? request.Messages[^1].Content : "";
            if (last.Contains("Tool result", StringComparison.Ordinal)) return Split(Answer(last));
            if (last.Contains("plan", StringComparison.OrdinalIgnoreCase)) return Split(PlanText);
            return Split("Prefill processes the prompt's tokens together, a chunk per step; decode then writes one token per step, and every step reads all the weights.");
        }

        static string Answer(string toolMessage)
        {
            string V(string key, string fallback) => FieldValue(toolMessage, key) is { } v ? Spaced(v) : fallback;
            string verdict = V("verdict_hint", "decode-bound");
            string itl = V("mean_itl", "5 ms"), floor = V("decode_floor", "2.7 ms"), ratio = V("itl_over_floor", "2x"),
                   ttft = V("p50_ttft", "100 ms"), kv = V("peak_kv", "40%"), wait = V("peak_waiting", "0");
            return verdict switch
            {
                "kv-bound" => $"This replica is KV-bound: the cache peaks at {kv} and requests wait for free blocks, so TTFT climbs to {ttft} even though decode is only {ratio} its floor. Each token holds 112 KiB of KV cache, so long prompts crowd it out. First change: give vLLM more memory for the KV cache, shorten the context, or store the KV cache in FP8.",
                "queue-bound" => $"This replica is queueing: up to {wait} requests wait while the KV cache still has room, so the step's token budget and prefill are the limit, and a TTFT p50 of {ttft} is mostly time in the queue. ITL is {ratio} the decode floor because a big batch shares every step. First change: raise max_num_batched_tokens or add a second replica so prefill stops holding new requests back.",
                _ => $"This replica is decode-bound and healthy: nothing waits and the KV cache stays low, while an ITL of {itl} sits close to the {floor} floor that reading 1.2 GB of weights at 448 GB/s sets. Every step reads all the weights once, so more users cost little per token until the batch grows. First change: more concurrency, or FP8 weights to halve the bytes per step, before adding replicas.",
            };
        }

        static string? FieldValue(string text, string key)
        {
            var m = Regex.Match(text, Regex.Escape(key) + @"=([^\s,;]+)");
            return m.Success ? m.Groups[1].Value : null;
        }

        /// <summary>"9.8ms" reads better as "9.8 ms".</summary>
        static string Spaced(string v) => v.Length > 2 && v.EndsWith("ms", StringComparison.Ordinal) && char.IsDigit(v[^3]) ? v[..^2] + " ms" : v;

        /// <summary>Words keep their leading space; punctuation and newlines are pieces of their own.</summary>
        public static List<string> Split(string text)
        {
            var list = new List<string>();
            int i = 0;
            while (i < text.Length)
            {
                int start = i;
                if (text[i] == ' ') i++;
                if (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
                    while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] is '_' or '.' or '%' or '-') && !(text[i] == '.' && (i + 1 >= text.Length || !char.IsDigit(text[i + 1])))) i++;
                else if (i < text.Length) i++;
                list.Add(text[start..i]);
            }
            return list;
        }
    }
}
