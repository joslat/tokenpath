using System.Globalization;
using System.Text;

namespace InferenceLabs.Observatory.Simulation;

/// <summary>Why the head of the waiting queue can't start: the step's token budget is used up, the KV cache lacks free
/// blocks for it, the batch has its maximum of sequences, or a preemption this step admits nobody.</summary>
/// <c>Arrived</c>: it came in during the step under way, so the scheduler hasn't looked at it yet.
public enum WaitReason { None = 0, Budget = 1, Blocks = 2, Sequences = 3, Preempted = 4, Arrived = 5 }

/// <summary>
/// The model of one replica. Defaults: Qwen3-0.6B on an RTX 3070 in WSL, as measured in Lab 2
/// (ITL 4.47 ms at one user = 1.05 ms fixed + 1.2 GB of weights read at 352 GB/s; here at the
/// card's 448 GB/s peak plus each sequence's KV read).
/// </summary>
public sealed record SimSpec
{
    public string Model { get; init; } = "Qwen/Qwen3-0.6B";
    public string GpuName { get; init; } = "NVIDIA GeForce RTX 3070";
    public double WeightsBytes { get; init; } = 1.2e9;
    public double BandwidthBytesPerSecond { get; init; } = 448e9;
    /// <summary>Per-step overhead that doesn't scale with bytes (kernel launches, sampling, scheduling).</summary>
    public double FixedStepSeconds { get; init; } = 0.00105;
    /// <summary>Qwen3-0.6B in BF16: 28 layers × 8 KV heads × 128 dims × 2 (K and V) × 2 bytes = 112 KiB per token.</summary>
    public double KvBytesPerToken { get; init; } = 114_688;
    /// <summary>A small compute cost per sequence per step, on top of reading its KV cache.</summary>
    public double PerSequenceSeconds { get; init; } = 0.00003;
    public int KvCapacityTokens { get; init; } = 20_000;
    public int BlockSize { get; init; } = 16;
    /// <summary>
    /// Prefill's part that grows with the prompt: each new token through the weights. Lab 11 measured Qwen3-0.6B on the
    /// RTX 3070 with random prompts of 512 to 15,000 tokens: TTFT = 9.0 ms + 31.5 ms per 1,000 tokens + 3.12 ms per
    /// (1,000 tokens)². With 2,048-token chunks, 1.8 µs of the 31.5 is each chunk's step (weights and fixed cost, timed
    /// separately here), which leaves 29.7 µs a token.
    /// </summary>
    public double PrefillTokensPerSecond { get; init; } = 33_700;
    /// <summary>
    /// Prefill's part that grows with the square of the prompt: attention, each new token against every token before it.
    /// A chunk from position <c>o</c> to <c>o + n</c> costs this × ((o + n)² − o²), so cached tokens still count as
    /// context. Lab 11's fit: 3.12 ms per (1,000 tokens)², 59% of a 15,000-token TTFT.
    /// </summary>
    public double AttentionSecondsPerTokenSquared { get; init; } = 3.12e-9;
    /// <summary>
    /// From a request's arrival until the scheduler sees it: the HTTP request and vLLM's API server. Lab 11's measured TTFT
    /// for Qwen3-0.6B was about 8 ms more than its engine steps at every length (its fit's intercept, 9 ms, holds a step's
    /// fixed cost too). Not counted as waiting: vLLM's queue doesn't hold the request yet.
    /// </summary>
    public double RequestOverheadSeconds { get; init; } = 0.008;
    /// <summary>
    /// What a chat request adds to <see cref="RequestOverheadSeconds"/>: the chat template and tokenizing the text in the
    /// API server, which a prompt sent as token ids skips. Measured with vLLM 0.19.1 and Qwen3-0.6B on the RTX 3070, the
    /// same cached prompt sent both ways, back to back, twelve pairs at each of five lengths. The median gaps (3.4, 4.2,
    /// 5.5, 7.5 and 11.7 ms at 206, 776, 1,676, 3,126 and 5,426 tokens) fit 2.95 ms + 1.55 µs per prompt token within 4%.
    /// The agents and the other client's traffic are chat; Lab 11's prompts and the long prompt are token ids.
    /// </summary>
    public double ChatSeconds { get; init; } = 0.00295;
    /// <inheritdoc cref="ChatSeconds"/>
    public double ChatSecondsPerPromptToken { get; init; } = 1.55e-6;

    /// <summary>From a request's arrival until the scheduler sees it.</summary>
    public double ApiSeconds(int promptTokens, bool chat) =>
        RequestOverheadSeconds + (chat ? ChatSeconds + ChatSecondsPerPromptToken * promptTokens : 0);
    public int MaxNumSeqs { get; init; } = 256;
    /// <summary>The scheduler's token budget per step (vLLM's max_num_batched_tokens; chunked prefill).</summary>
    public int MaxBatchedTokens { get; init; } = 2048;
    public bool PrefixCaching { get; init; } = true;
    public double GpuMemoryBytes { get; init; } = 8L * 1024 * 1024 * 1024;
    /// <summary>The Windows desktop, the CUDA context and the like.</summary>
    public double OtherMemoryBytes { get; init; } = 0.95e9;
    public double ActivationBytes { get; init; } = 0.45e9;
    public double IdlePowerW { get; init; } = 22;
    public double PowerLimitW { get; init; } = 220;

    /// <summary>A card with made-up numbers: labelled as imaginary wherever it appears.</summary>
    public bool Imaginary { get; init; }

    /// <summary>The 3070's dense BF16 tensor rate, which <see cref="PrefillTokensPerSecond"/> was measured at.</summary>
    public const double BaselineBf16Tflops = 40.6;
    /// <summary>vLLM's default share of GPU memory (--gpu-memory-utilization) on a server.</summary>
    public const double ServerMemoryUtilization = 0.9;

    /// <summary>
    /// The same replica on another card. The model and the fixed cost per step stay the ones measured on the RTX 3070
    /// (a server outside WSL may pay less of the latter).
    /// <list type="bullet">
    /// <item>the scheduler's limits are vLLM's defaults for the card (<see cref="VllmSchedulerDefaults"/>);</item>
    /// <item>bandwidth, memory and power are the card's;</item>
    /// <item>on a server card, the KV cache gets what vLLM's default 90% of memory leaves after weights, activations
    /// and the CUDA context; on a desktop card, the 3070's measured KV cache (the labs give vLLM free memory less
    /// 1 GiB for Windows) plus 90% of every GiB beyond its 8;</item>
    /// <item>prefill and the per-sequence compute scale with the dense BF16 rate (with bandwidth when it isn't known).</item>
    /// </list>
    /// </summary>
    /// <summary>
    /// vLLM's default scheduler limits for its API server on a GPU (vLLM 0.19, EngineArgs.get_batch_defaults): 70 GiB or
    /// more and not an A100 gets 1,024 sequences and an 8,192-token budget per step; every other GPU 256 and 2,048 (a
    /// larger budget slowed the A100 down, vLLM PR #17885).
    /// </summary>
    public static (int MaxNumSeqs, int MaxBatchedTokens) VllmSchedulerDefaults(string gpuName, double memoryGib) =>
        memoryGib >= 70 && !gpuName.Contains("a100", StringComparison.OrdinalIgnoreCase) ? (1024, 8192) : (256, 2048);

    public static SimSpec ForCard(string gpuName, double bandwidthGbs, double memoryGb, double powerW = 0, double bf16Tflops = 0,
        bool desktop = false, bool imaginary = false)
    {
        var b = new SimSpec();
        double memory = memoryGb * 1024 * 1024 * 1024;
        double other = desktop ? b.OtherMemoryBytes : 0.5e9;
        double kvBytes = desktop
            ? b.KvReservedBytes + (memory >= b.GpuMemoryBytes ? (memory - b.GpuMemoryBytes) * ServerMemoryUtilization : memory - b.GpuMemoryBytes)
            : memory * ServerMemoryUtilization - other - b.WeightsBytes - b.ActivationBytes;
        int kvTokens = Math.Max(b.BlockSize * 64, (int)Math.Min(int.MaxValue / 2, kvBytes / b.KvBytesPerToken) / b.BlockSize * b.BlockSize);
        double compute = bf16Tflops > 0 ? bf16Tflops / BaselineBf16Tflops : bandwidthGbs * 1e9 / b.BandwidthBytesPerSecond;
        double power = powerW > 0 ? powerW : b.PowerLimitW;
        var (seqs, budget) = VllmSchedulerDefaults(gpuName, memoryGb);
        return b with
        {
            MaxNumSeqs = seqs,
            MaxBatchedTokens = budget,
            GpuName = gpuName,
            BandwidthBytesPerSecond = bandwidthGbs * 1e9,
            GpuMemoryBytes = memory,
            OtherMemoryBytes = other,
            KvCapacityTokens = kvTokens,
            PrefillTokensPerSecond = b.PrefillTokensPerSecond * compute,
            AttentionSecondsPerTokenSquared = b.AttentionSecondsPerTokenSquared / compute,
            PerSequenceSeconds = b.PerSequenceSeconds / compute,
            PowerLimitW = power,
            IdlePowerW = Math.Round(power * b.IdlePowerW / b.PowerLimitW),
            Imaginary = imaginary,
        };
    }

    public int KvBlocks => Math.Max(1, KvCapacityTokens / BlockSize);

    /// <summary>One decode step with the given sequences' context lengths: the fixed cost, the weights read once, and
    /// each sequence's KV cache read plus its small compute cost.</summary>
    public double StepSeconds(IEnumerable<int> contexts)
    {
        double t = FixedStepSeconds + WeightsReadSeconds;
        foreach (int c in contexts) t += c * KvBytesPerToken / BandwidthBytesPerSecond + PerSequenceSeconds;
        return t;
    }
    /// <summary>The compute of one prefill chunk of <paramref name="tokens"/> tokens after <paramref name="before"/> tokens
    /// of context (cached or computed earlier): the tokens through the weights, and their attention to everything before.</summary>
    public double PrefillSeconds(int before, int tokens) =>
        tokens / PrefillTokensPerSecond + AttentionSecondsPerTokenSquared * ((double)(before + tokens) * (before + tokens) - (double)before * before);
    public double WeightsReadSeconds => WeightsBytes / BandwidthBytesPerSecond;
    public double KvReservedBytes => (double)KvBlocks * BlockSize * KvBytesPerToken;
    /// <summary>The share of a one-user decode step spent reading the weights (the rest is the fixed cost).</summary>
    public double WeightsShare => WeightsReadSeconds / (WeightsReadSeconds + FixedStepSeconds);
    public string Describe() => string.Create(CultureInfo.InvariantCulture,
        $"{WeightsBytes / 1e9:0.0} GB weights ÷ {BandwidthBytesPerSecond / 1e9:0} GB/s = {WeightsReadSeconds * 1000:0.0} ms per step + {FixedStepSeconds * 1000:0.00} ms fixed; prefill {PrefillTokensPerSecond:#,0} tok/s + attention {AttentionSecondsPerTokenSquared * 1e9:0.00} ms per (1,000 tokens)²; KV {KvBlocks * BlockSize:#,0} tokens; up to {MaxNumSeqs:#,0} sequences and {MaxBatchedTokens:#,0} tokens a step");
}

/// <summary>A card Observe can simulate: what its GPU ▾ menu lists.</summary>
/// <param name="Id">The card file's id (rtx-3070, h100-sxm…), or a made-up id for an imaginary card.</param>
/// <param name="Label">The menu's line, e.g. "H100 SXM · 80 GB · 3,350 GB/s".</param>
/// <param name="Note">Where its numbers come from, for the tooltip.</param>
/// <summary>A card Simulated can model. <paramref name="Yours"/> marks the card in the PC: its menu line says so.</summary>
public sealed record SimCard(string Id, string Label, SimSpec Spec, string Note, bool Yours = false)
{
    /// <summary>The card's line in the menu.</summary>
    public string MenuLabel => Yours ? Label + " (your card)" : Label;
}

/// <summary>Receives what the engine produces for one request.</summary>
public interface ISimSink
{
    void OnToken(SimRequest request, string text, double at);
    void OnFinished(SimRequest request, string reason, double at);
}

public enum SimState { Waiting, Running, Done }

/// <summary>One request inside the simulated engine.</summary>
public sealed class SimRequest
{
    internal SimRequest(long id, int promptTokens, ulong[] blockHashes, int maxTokens, Func<int, string?> text, ISimSink sink, double at, bool external, bool chat, double apiSeconds)
    {
        Id = id; PromptTokens = promptTokens; BlockHashes = blockHashes; MaxTokens = maxTokens; Text = text; Sink = sink; ArrivedAt = at; External = external;
        Chat = chat; ApiSeconds = apiSeconds;
    }

    public long Id { get; }
    public bool External { get; }
    /// <summary>Sent as chat messages (templated and tokenized by the API server), not as token ids.</summary>
    public bool Chat { get; }
    /// <summary>Its time in the HTTP request and the API server, before the scheduler sees it.</summary>
    public double ApiSeconds { get; }
    public int PromptTokens { get; }
    public int MaxTokens { get; }
    public double ArrivedAt { get; }
    public double? AdmittedAt { get; internal set; }
    public double? FirstTokenAt { get; internal set; }
    public double? LastTokenAt { get; internal set; }
    public double? FinishedAt { get; internal set; }
    public int Generated { get; internal set; }
    /// <summary>Prompt tokens served from the prefix cache at the first admission.</summary>
    public int CachedTokens { get; internal set; }
    public int Preemptions { get; internal set; }
    public SimState State { get; internal set; } = SimState.Waiting;
    public string? FinishReason { get; internal set; }

    internal ulong[] BlockHashes { get; }
    internal Func<int, string?> Text { get; }
    internal ISimSink Sink { get; }
    internal int PrefillRemaining;
    internal int ContextTokens;          // tokens whose KV is computed
    internal readonly List<ulong> Held = [];  // hashed (shareable) blocks this request references
    internal int PrivateBlocks;          // blocks only this request uses
    internal long AdmitOrder;
    internal int HitBlocks;              // leading prompt blocks taken from the cache at the last admission
    internal bool PrefillDoneOnce;
}

/// <summary>
/// A deterministic model of one vLLM replica: continuous batching at every step, chunked prefill
/// under a token budget, a paged KV cache with prefix caching (blocks named by a hash chain, freed
/// blocks kept until evicted), FIFO admission with head-of-line blocking when the KV cache is full,
/// and recompute preemption when a running sequence needs a block and none is free.
/// Step time = fixed + weights ÷ bandwidth + Σ (each sequence's KV bytes ÷ bandwidth + a small cost) + each prefill chunk's tokens ÷ prefill rate
/// + its attention to the context before it.
/// Not thread-safe: <see cref="SimulatedBackend"/> wraps it in a lock.
/// </summary>
public sealed class SimEngine
{
    sealed class CacheEntry { public int Ref; public LinkedListNode<ulong>? Free; }

    sealed class Step
    {
        public double Start, End;
        public readonly List<SimRequest> Decoders = [];
        public readonly List<(SimRequest R, int Chunk)> Prefills = [];
    }

    static readonly double[] TtftBuckets = [0.001, 0.005, 0.01, 0.02, 0.04, 0.06, 0.08, 0.1, 0.25, 0.5, 0.75, 1.0, 2.5, 5.0, 7.5, 10.0, 20.0, 40.0, 80.0, 160.0, 640.0, 2560.0];
    static readonly double[] ItlBuckets = [0.01, 0.025, 0.05, 0.075, 0.1, 0.15, 0.2, 0.3, 0.4, 0.5, 0.75, 1.0, 2.5, 5.0, 7.5, 10.0, 20.0, 40.0, 80.0];
    // vLLM's request_prompt_tokens buckets (1, 2, 5, 10, 20, 50, … up to the model's context).
    static readonly double[] PromptBuckets = [1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000, 40000];
    static readonly double[] LatencyBuckets = [0.3, 0.5, 0.8, 1.0, 1.5, 2.0, 2.5, 5.0, 10.0, 15.0, 20.0, 30.0, 40.0, 50.0, 60.0, 120.0, 240.0, 480.0, 960.0, 1920.0, 7680.0];

    readonly Dictionary<ulong, CacheEntry> _cache = new();
    readonly LinkedList<ulong> _freeLru = new();
    readonly List<SimRequest> _waiting = [];
    readonly List<SimRequest> _arriving = [];   // submitted, not yet past the API server (in order of arrival)
    readonly List<SimRequest> _running = [];
    readonly Dictionary<long, SimRequest> _byId = new();
    long _nextId, _admitCounter;
    int _usedHashed, _private;
    Step? _step;

    readonly SimHistogram _ttft = new(TtftBuckets), _itl = new(ItlBuckets), _e2e = new(LatencyBuckets), _queue = new(LatencyBuckets),
        _promptLen = new(PromptBuckets), _genLen = new(PromptBuckets);
    double _promptTokens, _generationTokens, _prefixQueries, _prefixHits, _preemptions;
    readonly Dictionary<string, double> _success = new() { ["stop"] = 0, ["length"] = 0, ["abort"] = 0 };

    public SimEngine(SimSpec? spec = null) => Spec = spec ?? new SimSpec();

    public SimSpec Spec { get; }
    public double Now { get; private set; }
    public int TotalBlocks => Spec.KvBlocks;
    public int UsedBlocks => _usedHashed + _private;
    public double KvUsage => (double)UsedBlocks / TotalBlocks;
    /// <summary>Why the first waiting request didn't start at the last step (None when nothing waits).</summary>
    public WaitReason HeadWaitReason { get; private set; }
    /// <summary>The last step prefilled prompt tokens (a chunk of some request's prompt).</summary>
    public bool PrefilledLastStep { get; private set; }
    public int RunningCount => _running.Count;
    public int WaitingCount => _waiting.Count;
    public double BusySeconds { get; private set; }
    public double LastStepSeconds { get; private set; }
    /// <summary>Prompt tokens the last step computed, over all the prompts it prefilled a chunk of.</summary>
    public int PrefillTokensLastStep { get; private set; }
    public long Steps { get; private set; }
    public double GenerationTokens => _generationTokens;
    public double PromptTokensTotal => _promptTokens;
    public double PrefixHits => _prefixHits;
    public double PrefixQueries => _prefixQueries;
    public double Preemptions => _preemptions;
    public bool HasWork => _arriving.Count > 0 || _waiting.Count > 0 || _running.Count > 0;
    /// <summary>Requests this replica holds: still in the API server, waiting, or running. A router's measure of load.</summary>
    public int Load => _arriving.Count + _waiting.Count + _running.Count;
    public IReadOnlyList<SimRequest> Running => _running;
    public IReadOnlyList<SimRequest> WaitingRequests => _waiting;

    /// <summary>
    /// How many of a prompt's leading blocks this replica's prefix cache holds now, in use or freed but not yet evicted:
    /// what a KV-aware router reads from the replica's block table. 0 when prefix caching is off.
    /// </summary>
    public int CachedPrefixBlocks(ulong[] blockHashes)
    {
        if (!Spec.PrefixCaching) return 0;
        int n = 0;
        while (n < blockHashes.Length && _cache.ContainsKey(blockHashes[n])) n++;
        return n;
    }

    /// <summary>The time one decode step takes with the given sequences' context lengths (no prefill).</summary>
    public double DecodeStepSeconds(IEnumerable<int> contexts) => Spec.StepSeconds(contexts);

    // ---- requests ------------------------------------------------------------------------------

    public SimRequest Submit(int promptTokens, ulong[] blockHashes, int maxTokens, Func<int, string?> text, ISimSink sink, double at, bool external = false, bool chat = false)
    {
        if (at > Now && _step is null) Now = at;
        int tokens = Math.Max(1, promptTokens);
        var r = new SimRequest(++_nextId, tokens, blockHashes, Math.Max(1, maxTokens), text, sink, at, external, chat, Spec.ApiSeconds(tokens, chat));
        _arriving.Add(r);
        _byId[r.Id] = r;
        return r;
    }

    /// <summary>The client went away: vLLM aborts the request and frees its blocks.</summary>
    public void Abort(long id)
    {
        if (!_byId.TryGetValue(id, out var r) || r.State == SimState.Done) return;
        Finish(r, "abort", Math.Max(Now, r.ArrivedAt));
    }

    // ---- time ----------------------------------------------------------------------------------

    /// <summary>Run every engine step that ends at or before <paramref name="t"/>.</summary>
    public void AdvanceTo(double t)
    {
        int guard = 0;
        while (guard++ < 100_000)
        {
            if (_step is { } s)
            {
                if (s.End > t) { Arrive(t); return; }   // past the API server now: waiting, though the step runs on
                Now = s.End;
                Complete(s);
                _step = null;
                continue;
            }
            if (!HasWork) { if (t > Now) Now = t; return; }
            Arrive(Now);
            _step = Plan(Now);
            if (_step is null)
            {
                // Idle until the next request is past the API server, if that's before t: start there, not at t.
                double next = _arriving.Count > 0 ? _arriving.Min(a => a.ArrivedAt + a.ApiSeconds) : double.MaxValue;
                if (next > Now && next <= t) { Now = next; continue; }
                if (t > Now) Now = t;
                return;
            }
        }
    }

    /// <summary>Requests whose API-server time is over join the scheduler's queue, in order of arrival.</summary>
    void Arrive(double now)
    {
        for (int i = 0; i < _arriving.Count; i++)
        {
            var r = _arriving[i];
            if (r.ArrivedAt + r.ApiSeconds > now + 1e-12) continue;
            _arriving.RemoveAt(i--);
            _waiting.Add(r);
        }
    }

    Step? Plan(double now)
    {
        var step = new Step { Start = now };
        int budget = Spec.MaxBatchedTokens;
        bool preempted = false;

        // 1. Running sequences that finished prefill decode one token each; each needs a slot for it.
        for (int i = 0; i < _running.Count && budget > 0; i++)
        {
            var r = _running[i];
            if (r.PrefillRemaining > 0) continue;
            bool self = false;
            while (!TryGrow(r))
            {
                var victim = LastRunningNotIn(step, r);
                Preempt(victim ?? r);
                preempted = true;
                if (victim is null) { self = true; break; }
            }
            if (self) { i--; continue; }   // r left _running; the list shifted
            i = _running.IndexOf(r);       // a victim before r shifts it too
            step.Decoders.Add(r);
            budget--;
        }
        // 2. Prefills already under way continue with what is left of the budget.
        foreach (var r in _running)
        {
            if (budget <= 0) break;
            if (r.PrefillRemaining <= 0 || step.Decoders.Contains(r)) continue;
            int chunk = Math.Min(r.PrefillRemaining, budget);
            step.Prefills.Add((r, chunk));
            budget -= chunk;
        }
        // 3. Admit from the waiting queue in order while blocks and budget allow (none after a preemption).
        while (!preempted && budget > 0 && _waiting.Count > 0 && _running.Count < Spec.MaxNumSeqs)
        {
            var r = _waiting[0];
            if (!TryAdmit(r, now)) break;   // head-of-line: the queue waits for blocks
            _waiting.RemoveAt(0);
            _running.Add(r);
            int chunk = Math.Min(r.PrefillRemaining, budget);
            step.Prefills.Add((r, chunk));
            budget -= chunk;
        }

        HeadWaitReason = _waiting.Count == 0 ? WaitReason.None
            : preempted ? WaitReason.Preempted
            : _running.Count >= Spec.MaxNumSeqs ? WaitReason.Sequences
            : budget <= 0 ? WaitReason.Budget
            : WaitReason.Blocks;                                   // TryAdmit found too few free blocks
        PrefilledLastStep = step.Prefills.Count > 0;
        PrefillTokensLastStep = step.Prefills.Sum(p => p.Item2);

        if (step.Decoders.Count == 0 && step.Prefills.Count == 0)
        {
            // Nothing can run: a request bigger than the whole KV cache would wait forever. vLLM rejects it.
            if (_running.Count == 0 && _waiting.Count > 0) Finish(_waiting[0], "abort", now);
            return null;
        }

        double dur = Spec.StepSeconds(step.Decoders.Select(r => r.ContextTokens));
        foreach (var (r, c) in step.Prefills) dur += Spec.PrefillSeconds(r.ContextTokens, c);
        step.End = now + dur;
        LastStepSeconds = dur;
        return step;
    }

    SimRequest? LastRunningNotIn(Step step, SimRequest except)
    {
        for (int i = _running.Count - 1; i >= 0; i--)
        {
            var r = _running[i];
            if (r == except || step.Decoders.Contains(r)) continue;
            return r;
        }
        return null;
    }

    void Complete(Step s)
    {
        Steps++;
        BusySeconds += s.End - s.Start;
        foreach (var r in s.Decoders)
        {
            if (r.State != SimState.Running) continue;
            r.ContextTokens++;
            Emit(r, s.End);
        }
        foreach (var (r, chunk) in s.Prefills)
        {
            if (r.State != SimState.Running) continue;
            r.PrefillRemaining -= chunk;
            r.ContextTokens += chunk;
            if (r.PrefillRemaining > 0) continue;
            Register(r, s.End);
            if (!r.PrefillDoneOnce)
            {
                r.PrefillDoneOnce = true;
                _promptTokens += r.PromptTokens;
            }
            Emit(r, s.End);   // the step that finishes a prefill samples a token
        }
    }

    void Emit(SimRequest r, double at)
    {
        if (r.State != SimState.Running) return;
        string? piece = r.Text(r.Generated);
        if (piece is null) { Finish(r, "stop", at); return; }
        r.Generated++;
        _generationTokens++;
        if (r.FirstTokenAt is null) { r.FirstTokenAt = at; _ttft.Observe(at - r.ArrivedAt); }
        else if (r.LastTokenAt is double last) _itl.Observe(at - last);
        r.LastTokenAt = at;
        r.Sink.OnToken(r, piece, at);
        if (r.Generated >= r.MaxTokens) Finish(r, "length", at);
        else if (r.Text(r.Generated) is null) Finish(r, "stop", at);
    }

    void Finish(SimRequest r, string reason, double at)
    {
        if (r.State == SimState.Done) return;
        Release(r);
        _running.Remove(r);
        _waiting.Remove(r);
        _arriving.Remove(r);
        _byId.Remove(r.Id);
        r.State = SimState.Done;
        r.FinishReason = reason;
        r.FinishedAt = at;
        _success[reason] = _success.GetValueOrDefault(reason) + 1;
        if (reason != "abort") { _e2e.Observe(at - r.ArrivedAt); _promptLen.Observe(r.PromptTokens); _genLen.Observe(r.Generated); }
        r.Sink.OnFinished(r, reason, at);
    }

    // ---- KV blocks -----------------------------------------------------------------------------

    bool TryAdmit(SimRequest r, double now)
    {
        int B = Spec.BlockSize;
        int context = r.PromptTokens + r.Generated;       // after a preemption the output is recomputed too
        int hits = CachedPrefixBlocks(r.BlockHashes);
        int cached = Math.Min(hits * B, context - 1);       // the last token is always recomputed
        int hitBlocks = Math.Max(0, cached / B);
        cached = hitBlocks * B;
        int totalBlocks = (context + B - 1) / B;
        int need = totalBlocks - hitBlocks;
        int revived = 0;
        for (int i = 0; i < hitBlocks; i++) if (_cache[r.BlockHashes[i]].Ref == 0) revived++;
        if (UsedBlocks + need + revived > TotalBlocks) return false;

        for (int i = 0; i < hitBlocks; i++) Ref(r.BlockHashes[i], r);
        AllocatePrivate(r, need);
        r.HitBlocks = hitBlocks;
        r.ContextTokens = cached;
        r.PrefillRemaining = context - cached;
        r.State = SimState.Running;
        r.AdmitOrder = ++_admitCounter;
        if (Spec.PrefixCaching)            // vLLM counts lookups only when it has a prefix cache to look in
        {
            _prefixQueries += r.PromptTokens;
            _prefixHits += Math.Min(cached, r.PromptTokens);
        }
        if (r.AdmittedAt is null)
        {
            r.AdmittedAt = now;
            r.CachedTokens = Math.Min(cached, r.PromptTokens);
            _queue.Observe(Math.Max(0, now - r.ArrivedAt - r.ApiSeconds));   // vLLM times its queue from when it gets the request
        }
        return true;
    }

    /// <summary>Make room for one more token's KV. False when a new block is needed and none is free.</summary>
    bool TryGrow(SimRequest r)
    {
        int capacity = (r.Held.Count + r.PrivateBlocks) * Spec.BlockSize;
        if (r.ContextTokens + 1 <= capacity) return true;
        if (UsedBlocks + 1 > TotalBlocks) return false;
        AllocatePrivate(r, 1);
        return true;
    }

    void AllocatePrivate(SimRequest r, int blocks)
    {
        while (_cache.Count + _private + blocks > TotalBlocks && _freeLru.First is { } oldest)
        {
            _freeLru.RemoveFirst();
            _cache.Remove(oldest.Value);
        }
        _private += blocks;
        r.PrivateBlocks += blocks;
    }

    void Ref(ulong hash, SimRequest r)
    {
        var e = _cache[hash];
        if (e.Ref++ == 0)
        {
            _usedHashed++;
            if (e.Free is not null) { _freeLru.Remove(e.Free); e.Free = null; }
        }
        r.Held.Add(hash);
    }

    /// <summary>Prefill done: the prompt's full blocks become shareable (named by their hash).</summary>
    void Register(SimRequest r, double at)
    {
        if (!Spec.PrefixCaching) return;
        int full = Math.Min(r.BlockHashes.Length, r.PromptTokens / Spec.BlockSize);
        for (int i = r.HitBlocks; i < full; i++)
        {
            if (r.PrivateBlocks == 0) break;
            ulong h = r.BlockHashes[i];
            r.PrivateBlocks--;
            _private--;
            if (_cache.ContainsKey(h)) Ref(h, r);   // another request computed it meanwhile: share it
            else
            {
                _cache[h] = new CacheEntry { Ref = 1 };
                _usedHashed++;
                r.Held.Add(h);
            }
        }
        r.HitBlocks = full;
    }

    void Release(SimRequest r)
    {
        foreach (var h in r.Held)
        {
            if (!_cache.TryGetValue(h, out var e)) continue;
            if (--e.Ref == 0)
            {
                _usedHashed--;
                e.Free = _freeLru.AddLast(h);
            }
        }
        r.Held.Clear();
        _private -= r.PrivateBlocks;
        r.PrivateBlocks = 0;
    }

    void Preempt(SimRequest r)
    {
        Release(r);
        _running.Remove(r);
        r.State = SimState.Waiting;
        r.PrefillRemaining = 0;
        r.ContextTokens = 0;
        r.HitBlocks = 0;
        r.Preemptions++;
        _preemptions++;
        _waiting.Insert(0, r);
    }

    // ---- metrics -------------------------------------------------------------------------------

    /// <summary>vLLM 0.19 (V1) Prometheus text, so the live parser reads the simulator exactly as it reads the real server.</summary>
    public string RenderPrometheus() => RenderPrometheus([this]);

    /// <summary>
    /// The text of several engines in one exposition, the way vLLM labels a server with more than one engine: each
    /// family once, with a series per engine (engine="0", "1"…). A reader sums them for the whole server, or reads each
    /// engine on its own. The engines serve the same model.
    /// </summary>
    public static string RenderPrometheus(IReadOnlyList<SimEngine> engines)
    {
        var sb = new StringBuilder(8192 * engines.Count);
        string model = engines[0].Spec.Model;
        string L(int i) => string.Create(CultureInfo.InvariantCulture, $"engine=\"{i}\",model_name=\"{model}\"");
        void Family(string name, string help, string type) =>
            sb.Append("# HELP vllm:").Append(name).Append(' ').Append(help).Append('\n').Append("# TYPE vllm:").Append(name).Append(' ').Append(type).Append('\n');
        void Gauge(string name, string help, Func<SimEngine, double> v)
        {
            Family(name, help, "gauge");
            for (int i = 0; i < engines.Count; i++) sb.Append("vllm:").Append(name).Append('{').Append(L(i)).Append("} ").Append(F(v(engines[i]))).Append('\n');
        }
        void Counter(string name, string help, Func<SimEngine, double> v)
        {
            Family(name + "_total", help, "counter");
            for (int i = 0; i < engines.Count; i++) sb.Append("vllm:").Append(name).Append("_total{").Append(L(i)).Append("} ").Append(F(v(engines[i]))).Append('\n');
        }
        void Hist(string name, string help, Func<SimEngine, SimHistogram> h)
        {
            Family(name, help, "histogram");
            for (int i = 0; i < engines.Count; i++) h(engines[i]).Render(sb, name, L(i));
        }
        Gauge("num_requests_running", "Number of requests in model execution batches.", e => e._running.Count);
        Gauge("num_requests_waiting", "Number of requests waiting to be processed.", e => e._waiting.Count);
        Gauge("kv_cache_usage_perc", "KV-cache usage. 1 means 100 percent usage.", e => e.KvUsage);
        Counter("prefix_cache_queries", "Prefix cache queries, in terms of number of queried tokens.", e => e._prefixQueries);
        Counter("prefix_cache_hits", "Prefix cache hits, in terms of number of cached tokens.", e => e._prefixHits);
        Counter("num_preemptions", "Cumulative number of preemption from the engine.", e => e._preemptions);
        Counter("prompt_tokens", "Number of prefill tokens processed.", e => e._promptTokens);
        Counter("generation_tokens", "Number of generation tokens processed.", e => e._generationTokens);
        Family("request_success_total", "Count of successfully processed requests.", "counter");
        for (int i = 0; i < engines.Count; i++)
            foreach (var (reason, v) in engines[i]._success)
                sb.Append("vllm:request_success_total{engine=\"").Append(i).Append("\",finished_reason=\"").Append(reason).Append("\",model_name=\"").Append(model).Append("\"} ").Append(F(v)).Append('\n');
        Hist("time_to_first_token_seconds", "Histogram of time to first token in seconds.", e => e._ttft);
        Hist("inter_token_latency_seconds", "Histogram of inter-token latency in seconds.", e => e._itl);
        Hist("e2e_request_latency_seconds", "Histogram of e2e request latency in seconds.", e => e._e2e);
        Hist("request_queue_time_seconds", "Histogram of time spent in WAITING phase for request.", e => e._queue);
        Hist("request_prompt_tokens", "Number of prefill tokens processed.", e => e._promptLen);
        Hist("request_generation_tokens", "Number of generation tokens processed.", e => e._genLen);
        Family("cache_config_info", "Information of the LLMEngine CacheConfig", "gauge");
        for (int i = 0; i < engines.Count; i++)
        {
            var e = engines[i];
            sb.Append("vllm:cache_config_info{block_size=\"").Append(e.Spec.BlockSize).Append("\",cache_dtype=\"auto\",enable_prefix_caching=\"")
              .Append(e.Spec.PrefixCaching ? "True" : "False").Append("\",engine=\"").Append(i).Append("\",num_gpu_blocks=\"").Append(e.TotalBlocks).Append("\"} 1.0\n");
        }
        return sb.ToString();
    }

    static string F(double v) => v.ToString("0.0###########", CultureInfo.InvariantCulture);

    sealed class SimHistogram(double[] bounds)
    {
        readonly double[] _counts = new double[bounds.Length + 1];
        double _sum, _count;

        public void Observe(double v)
        {
            int i = 0;
            while (i < bounds.Length && v > bounds[i]) i++;
            _counts[i]++;
            _sum += v; _count++;
        }

        /// <summary>One engine's series of the histogram (its family's HELP and TYPE lines come first, once).</summary>
        public void Render(StringBuilder sb, string name, string labels)
        {
            double cum = 0;
            for (int i = 0; i <= bounds.Length; i++)
            {
                cum += _counts[i];
                string le = i < bounds.Length ? bounds[i].ToString("0.0###", CultureInfo.InvariantCulture) : "+Inf";
                sb.Append("vllm:").Append(name).Append("_bucket{").Append(labels).Append(",le=\"").Append(le).Append("\"} ").Append(F(cum)).Append('\n');
            }
            sb.Append("vllm:").Append(name).Append("_count{").Append(labels).Append("} ").Append(F(_count)).Append('\n');
            sb.Append("vllm:").Append(name).Append("_sum{").Append(labels).Append("} ").Append(F(_sum)).Append('\n');
        }
    }
}
