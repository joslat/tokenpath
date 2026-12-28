using System.Numerics;
using InferenceLabs.Observatory.Engine;
using InferenceLabs.Observatory.Model;
using SkiaSharp;

namespace InferenceLabs.Observatory.Rendering;

/// <summary>Anything the compositor host can tick and paint (the observatory, the stack diagram).</summary>
public interface ISkiaScene
{
    /// <summary>Advance by a wall-clock frame delta (seconds).</summary>
    void Tick(double seconds);
    /// <summary>Paint into <paramref name="canvas"/> sized width × height DIPs.</summary>
    void Render(SKCanvas canvas, float width, float height);
    /// <summary>False when nothing moves, so the host can drop to an idle frame rate.</summary>
    bool IsAnimating { get; }
}

/// <summary>Where one of our requests is, as the picture shows it.</summary>
public enum VisPhase : byte { Travelling, Pending, Running, Done }

/// <summary>The visual life of one request: travel down, wait or prefill, run in a batch slot, stream tokens back.</summary>
public sealed class VisRequest
{
    public long Id;
    public int Agent;
    public AgentStep Step;
    public int PromptTokens;
    public int MaxTokens;
    public VisPhase Phase;
    public bool FirstTokenSeen;
    public bool InQueue;            // pending and counted as waiting by the server
    public int Slot = -1;
    public int Tokens;              // received so far
    public int PendingEmit;         // received but not yet sent up as particles
    public float EmitCarry;
    public float Flash;
    public float DoneAge;
    public bool Finished;
    public double SentAt;
    public float StartedAt;          // scene time when it started running
    public bool CacheResolved;
    public int CachedExact = -1;     // cached_tokens from the usage chunk, when the server reports it
}

/// <summary>A short-lived effect at the engine: a prefill pulse, or a prefix-cache shortcut.</summary>
public struct Pulse
{
    public bool Shortcut;
    public Vector2 At;
    public Vector2 From;
    public float Age;
    public float Life;
    public float Radius;
    public int Tokens;
    public int Agent;
}

/// <summary>
/// The render-thread state of the Observe page: it drains the hub's events, keeps one
/// <see cref="VisRequest"/> per in-flight request, emits particles at the real token rate and
/// smooths the layers' activity. <see cref="ObservatoryPainter"/> draws it. Callable headlessly:
/// a test ticks it and renders frames onto any <see cref="SKCanvas"/>.
/// </summary>
public sealed class ObservatoryScene : ISkiaScene, IArrivalSink, IDisposable
{
    public const float RequestSpeed = 1900f, TokenSpeed = 1300f, KernelSpeed = 650f;

    readonly ObservatoryPainter _painter = new();
    readonly Dictionary<long, VisRequest> _requests = new();
    readonly List<VisRequest> _scratch = [];
    readonly List<Pulse> _pulses = [];
    volatile ObservatoryLayout? _layout;
    int _layoutLanes = -1;
    float _layoutW, _layoutH;
    float _extReqCarry, _extTokCarry, _kernelCarry;
    int _selected;
    volatile int _hoverLayer = -1;

    public ObservatoryScene(ObservatoryHub hub, int particleCapacity = 8192)
    {
        Hub = hub;
        Pool = new ParticlePool(particleCapacity);
        Flow = new RouteFlow(Pool);
    }

    public ObservatoryHub Hub { get; }
    public ParticlePool Pool { get; }
    public RouteFlow Flow { get; }
    public float Time { get; private set; }
    public bool ReducedMotion { get => Flow.ReducedMotion; set => Flow.ReducedMotion = value; }

    /// <summary>The agent whose tokens, waterfall and transcript are shown (0-based).</summary>
    public int SelectedAgent { get => Volatile.Read(ref _selected); set => Volatile.Write(ref _selected, Math.Max(0, value)); }
    /// <summary>The hovered layer index (−1 = none); set from the UI thread.</summary>
    public int HoverLayer { get => _hoverLayer; set => _hoverLayer = value; }
    /// <summary>Which bottom-strip card the pointer is over (-1: none).</summary>
    public int HoverCard { get; set; } = -1;
    /// <summary>Pointer position in DIPs while hovering a layer or a card (the hover card is drawn next to it).</summary>
    public Vector2 HoverPoint { get; set; } = new(-1, -1);
    /// <summary>The last layout used to paint (null before the first frame). Safe to read from any thread.</summary>
    public ObservatoryLayout? Layout => _layout;

    public IReadOnlyCollection<VisRequest> Requests => _requests.Values;
    public IReadOnlyList<Pulse> Pulses => _pulses;
    public VisRequest?[] SlotOwner { get; } = new VisRequest?[ObservatoryLayout.SlotCount];
    /// <summary>Running requests that have no visible slot (more than the grid shows).</summary>
    public int Overflowing { get; private set; }
    public float[] Activity { get; } = new float[8];
    /// <summary>Model weights in bytes, for the GPU memory bar (the server doesn't report them).</summary>
    public double WeightsBytes { get; set; } = 1.2e9;
    /// <summary>KV bytes per token (Qwen3-0.6B: 112 KiB), to size the KV cache from vllm:cache_config_info.</summary>
    public double KvBytesPerToken { get; set; } = 114_688;
    /// <summary>The model those two sizes belong to. For any other live model the memory bar does not split weights and KV.</summary>
    public string SizedModel { get; set; } = "Qwen/Qwen3-0.6B";
    /// <summary>The newest prefill the picture showed: its prompt tokens and the estimated share from the prefix cache.</summary>
    public int LastPrefillTokens { get; private set; }
    public int LastCachedTokens { get; private set; }
    public int LastPrefillAgent { get; private set; } = -1;
    public float[] LaneFlash { get; private set; } = new float[16];
    public float GpuFlash { get; private set; }

    /// <summary>A replay paused on a card or by the user holds its frame: nothing moves, so the host can idle.</summary>
    public bool IsAnimating =>
        !Hub.Events.IsEmpty || (Hub.Clock.Rate > 0 && (Pool.ActiveCount > 0 || _pulses.Count > 0 || _requests.Count > 0
        || Hub.InFlight > 0 || Hub.External.Active || GpuFlash > 0.01f || Moving(Activity)));

    static bool Moving(float[] a)
    {
        foreach (var v in a) if (v > 0.01f) return true;
        return false;
    }

    // ---- frame ---------------------------------------------------------------------------------

    public void Tick(double seconds)
    {
        // The picture runs on the hub's clock: real time in Live and Simulated, slower in a replay, still when it is paused.
        float dt = (float)(Math.Clamp(seconds, 0, 0.1) * Hub.Clock.Rate);
        Time += dt;
        var layout = _layout;
        Drain(layout);
        Classify(layout);
        UpdateRequests(layout, dt);
        SpawnAmbient(layout, dt);
        if (layout is not null) Flow.Update(dt, this);
        for (int i = _pulses.Count - 1; i >= 0; i--)
        {
            var p = _pulses[i];
            p.Age += dt;
            if (p.Age >= p.Life) _pulses.RemoveAt(i); else _pulses[i] = p;
        }
        UpdateActivity(dt);
        for (int i = 0; i < LaneFlash.Length; i++) LaneFlash[i] = MathF.Max(0, LaneFlash[i] - dt * 3f);
        GpuFlash = MathF.Max(0, GpuFlash - dt * 2.5f);
    }

    public void Render(SKCanvas canvas, float width, float height)
    {
        int lanes;
        lock (Hub.Sync) lanes = Hub.Lanes.Count;
        lanes = Math.Max(lanes, 1);
        if (_layout is null || lanes != _layoutLanes || MathF.Abs(width - _layoutW) > 0.5f || MathF.Abs(height - _layoutH) > 0.5f)
        {
            var l = new ObservatoryLayout(width, height, lanes);
            Flow.SetRoutes(l.BuildRoutes());
            _painter.InvalidateStatic();
            _layout = l;
            _layoutLanes = lanes; _layoutW = width; _layoutH = height;
            if (LaneFlash.Length < lanes) LaneFlash = new float[lanes];
        }
        _painter.Paint(canvas, this, _layout);
    }

    // ---- events --------------------------------------------------------------------------------

    void Drain(ObservatoryLayout? layout)
    {
        int guard = 0;
        while (guard++ < 20_000 && Hub.Events.TryDequeue(out var e))
        {
            switch (e.Kind)
            {
                case VisualEventKind.BatchStarted:
                    foreach (var r in _requests.Values) FreeSlot(r);
                    _requests.Clear();
                    if (LaneFlash.Length < e.Agent) LaneFlash = new float[e.Agent];
                    break;
                case VisualEventKind.RequestSent:
                {
                    var r = new VisRequest { Id = e.RequestId, Agent = e.Agent, Step = e.Step, PromptTokens = e.A, MaxTokens = e.B, SentAt = e.At };
                    _requests[r.Id] = r;
                    bool flying = !ReducedMotion && layout is not null && e.Agent < layout.Lanes
                        && Flow.Spawn(layout.RequestRoute(e.Agent), ParticleKind.Request, TravelSpeed(layout.RequestRoute(e.Agent)), 9f, r.Id, spread: 2f, wobble: 1f);
                    r.Phase = flying ? VisPhase.Travelling : VisPhase.Pending;
                    break;
                }
                case VisualEventKind.FirstToken:
                    if (_requests.TryGetValue(e.RequestId, out var f))
                    {
                        f.FirstTokenSeen = true;
                        if (f.Phase == VisPhase.Pending) StartRunning(f, layout);
                    }
                    break;
                case VisualEventKind.Tokens:
                    if (_requests.TryGetValue(e.RequestId, out var t)) { t.Tokens += e.A; t.PendingEmit += e.A; }
                    break;
                case VisualEventKind.RequestDone:
                    if (_requests.TryGetValue(e.RequestId, out var d))
                    {
                        // Keep a travelling request alive: its tokens still go up once it has arrived.
                        d.Finished = true;
                        if (e.C >= 0) d.CachedExact = e.C;
                        if (e.A > 0) d.PromptTokens = e.A;
                        if (d.Phase == VisPhase.Pending && !d.FirstTokenSeen) d.Phase = VisPhase.Done;
                    }
                    break;
                case VisualEventKind.RequestFailed:
                    if (_requests.Remove(e.RequestId, out var x)) FreeSlot(x);
                    break;
                case VisualEventKind.Cleared:
                    foreach (var r in _requests.Values) FreeSlot(r);
                    _requests.Clear();
                    _pulses.Clear();
                    Flow.Clear();
                    Array.Clear(SlotOwner);
                    LastPrefillAgent = -1; LastPrefillTokens = 0; LastCachedTokens = 0;
                    break;
            }
        }
    }

    public void OnParticleArrived(in Particle p)
    {
        switch (p.Kind)
        {
            case ParticleKind.Request:
                if (_requests.TryGetValue(p.Tag, out var r) && r.Phase == VisPhase.Travelling)
                {
                    r.Phase = r.Finished && !r.FirstTokenSeen ? VisPhase.Done : VisPhase.Pending;
                    if (r.FirstTokenSeen) StartRunning(r, _layout);
                }
                break;
            case ParticleKind.Token:
                if (p.Tag >= 0 && p.Tag < LaneFlash.Length) LaneFlash[p.Tag] = 1f;
                break;
            case ParticleKind.Kernel:
                GpuFlash = MathF.Min(1f, GpuFlash + 0.35f);
                break;
        }
    }

    // ---- requests ------------------------------------------------------------------------------

    /// <summary>
    /// Before its first token a request is either waiting in the server's queue or being prefilled. The client
    /// can't tell; the metrics can. Of our pending requests the server already counted (sent before the last
    /// poll), the oldest are prefilling (vllm:num_requests_running minus the sequences already decoding) and
    /// the rest wait. Requests sent since the last poll wait if the server was queueing then, else prefill.
    /// </summary>
    void Classify(ObservatoryLayout? layout)
    {
        _scratch.Clear();
        foreach (var r in _requests.Values) if (r.Phase == VisPhase.Pending) _scratch.Add(r);
        if (_scratch.Count == 0) return;
        _scratch.Sort((a, b) => a.SentAt.CompareTo(b.SentAt));
        var m = Hub.Metrics;
        if (m?.Running is not double running)
        {
            foreach (var r in _scratch) { FreeSlot(r); r.InQueue = true; }   // unknown: "waiting or prefill"
            return;
        }
        int decoding = 0;
        foreach (var r in _requests.Values) if (r.Phase == VisPhase.Running && !r.Finished) decoding++;
        var ext = Hub.External;
        int prefilling = Math.Max(0, (int)Math.Round(running) - decoding - (ext.Active ? ext.Running : 0));
        bool serverQueueing = (m.Waiting ?? 0) > 0 || (m.KvUsage ?? 0) > 0.9;
        foreach (var r in _scratch) FreeSlot(r);   // prefill slots are re-packed oldest first; decoding ones never move
        foreach (var r in _scratch)
        {
            bool counted = r.SentAt < m.At;
            bool queued = counted ? prefilling-- <= 0 : serverQueueing;
            if (queued) { FreeSlot(r); r.InQueue = true; }
            else { if (r.Slot < 0) AssignSlot(r); r.InQueue = r.Slot < 0; }
        }
    }

    void StartRunning(VisRequest r, ObservatoryLayout? layout)
    {
        r.Phase = VisPhase.Running;
        r.StartedAt = Time;
        r.InQueue = false;
        if (r.Slot < 0) AssignSlot(r);
        if (layout is null) return;
        var at = r.Slot >= 0 ? new Vector2(layout.Slots[r.Slot].MidX, layout.Slots[r.Slot].MidY) : new Vector2(layout.SlotGrid.Right - 10, layout.SlotGrid.MidY);
        float radius = 8f + 22f * MathF.Sqrt(MathF.Min(r.PromptTokens, 4000) / 4000f);
        // Smaller slots (a small window) get smaller rings, so they don't cover the batch they point at.
        radius *= Math.Clamp(layout.Slots[0].Height / 34f, 0.5f, 1f);
        // A call that already finished (tokens still flying up) gets no late prefill pulse.
        if (!r.Finished) _pulses.Add(new Pulse { At = at, Life = ReducedMotion ? 1.2f : 0.9f, Radius = radius, Tokens = r.PromptTokens, Agent = r.Agent });
        LastPrefillTokens = r.PromptTokens;
        LastCachedTokens = 0;
        LastPrefillAgent = r.Agent;
        ResolveCache(r, layout);
    }

    /// <summary>
    /// Prefix-cache reuse for one request: exact when the server reported cached_tokens in the usage chunk,
    /// otherwise the hit rate (hits ÷ queries, in tokens) of the first metrics window that saw this request.
    /// </summary>
    void ResolveCache(VisRequest r, ObservatoryLayout? layout)
    {
        if (r.CacheResolved || layout is null) return;
        int cached;
        if (r.CachedExact >= 0) cached = r.CachedExact;
        else if (Hub.Metrics is { } m && m.At > r.SentAt && Hub.Window is { } w)
            cached = w.PrefixHitRate is double hit ? (int)Math.Round(r.PromptTokens * hit) : 0;
        else if (Hub.Metrics is null || Time - r.StartedAt > 1.5f) cached = 0;
        else return;
        r.CacheResolved = true;
        if (r.Agent == LastPrefillAgent) LastCachedTokens = cached;
        // Only while the prefill is fresh: a shortcut drawn after the call is done would tell the wrong story.
        if (cached < 16 || r.Finished || Time - r.StartedAt > 0.6f) return;
        var slot = r.Slot >= 0 ? layout.Slots[r.Slot] : layout.Slots[^1];
        var from = new Vector2(layout.QueueBox.Right - 4, layout.QueueBox.Top + 10);
        _pulses.Add(new Pulse { Shortcut = true, At = new Vector2(slot.Left + 2, slot.Top + 3), From = from, Life = 1.3f, Tokens = cached, Agent = r.Agent });
    }

    /// <summary>Requests reach the engine in about 0.15 s whatever the route length, so the picture never lags a fast TTFT by much.</summary>
    float TravelSpeed(int route) => MathF.Max(RequestSpeed, Flow.Route(route).TotalLength / 0.15f);

    void AssignSlot(VisRequest r)
    {
        for (int i = 0; i < SlotOwner.Length; i++)
            if (SlotOwner[i] is null) { SlotOwner[i] = r; r.Slot = i; return; }
    }

    void FreeSlot(VisRequest r)
    {
        if (r.Slot >= 0 && r.Slot < SlotOwner.Length && SlotOwner[r.Slot] == r) SlotOwner[r.Slot] = null;
        r.Slot = -1;
    }

    void UpdateRequests(ObservatoryLayout? layout, float dt)
    {
        _scratch.Clear();
        int over = 0;
        foreach (var r in _requests.Values)
        {
            r.Flash = MathF.Max(0, r.Flash - dt * 6f);
            if (r.Phase == VisPhase.Running)
            {
                if (r.Slot < 0) { AssignSlot(r); if (r.Slot < 0) over++; }
                ResolveCache(r, layout);
                if (r.PendingEmit > 0)
                {
                    // Smooth the bursts the network delivers into the stream's real rate (~0.12 s behind).
                    r.EmitCarry += MathF.Max(r.PendingEmit * MathF.Min(1f, dt / 0.12f), 60f * dt);
                    int n = Math.Min(r.PendingEmit, (int)r.EmitCarry);
                    r.EmitCarry -= n;
                    r.PendingEmit -= n;
                    if (n > 0) r.Flash = 1f;
                    for (int k = 0; k < n; k++)
                    {
                        if (ReducedMotion || layout is null || r.Agent >= layout.Lanes) { if (r.Agent < LaneFlash.Length) LaneFlash[r.Agent] = 1f; continue; }
                        // Spread this frame's tokens along the distance one frame covers, so a burst reads as a stream.
                        int route = layout.TokenRoute(r.Agent);
                        float ago = dt * (k + 0.5f) / n;
                        Flow.Spawn(route, ParticleKind.Token, TokenSpeed, 4.2f, r.Agent, spread: 2.5f, wobble: 1.2f,
                            startProgress: ago * TokenSpeed / MathF.Max(1f, Flow.Route(route).TotalLength));
                    }
                }
                else r.EmitCarry = 0;
                if (r.Finished && r.PendingEmit == 0) r.Phase = VisPhase.Done;
            }
            if (r.Phase == VisPhase.Done)
            {
                r.DoneAge += dt;
                if (r.DoneAge > 0.35f) { FreeSlot(r); _scratch.Add(r); }
            }
        }
        foreach (var r in _scratch) _requests.Remove(r.Id);
        _scratch.Clear();
        Overflowing = over;
    }

    /// <summary>Emit particles at <paramref name="rate"/> per second, each placed where it would be had it left on time.</summary>
    void Stream(ref float carry, float rate, float dt, int route, ParticleKind kind, float speed, float size, float spread, float wobble = 1.5f)
    {
        if (rate <= 0) { carry = 0; return; }
        carry += rate * dt;
        float perProgress = speed / MathF.Max(1f, Flow.Route(route).TotalLength);
        while (carry >= 1f)
        {
            carry -= 1f;
            float ago = MathF.Min(carry / rate, dt);
            Flow.Spawn(route, kind, speed, size, -1, spread, wobble, ago * perProgress);
        }
    }

    void SpawnAmbient(ObservatoryLayout? layout, float dt)
    {
        if (layout is null || ReducedMotion) return;
        var ext = Hub.External;
        if (ext.Active)
        {
            float reqRate = (float)Math.Clamp(ext.RequestsPerSecond > 0 ? ext.RequestsPerSecond : 1.5, 0.5, 30);
            Stream(ref _extReqCarry, reqRate, dt, layout.ExternalRequestRoute, ParticleKind.ExternalRequest, 700f, 8f, 2f);
            Stream(ref _extTokCarry, (float)Math.Min(ext.TokensPerSecond, 600), dt, layout.ExternalTokenRoute, ParticleKind.ExternalToken, TokenSpeed, 4.2f, 3f);
        }
        else { _extReqCarry = 0; _extTokCarry = 0; }

        // GPU work: every engine step reads the weights and the KV cache. One particle stands for several steps.
        double running = Math.Max(Hub.Metrics?.Running ?? 0, CountRunning());
        if (running > 0)
        {
            double itl = Hub.LastItlMean is double i && i > 0 ? i : 0.005;
            Stream(ref _kernelCarry, (float)Math.Min(1.0 / itl, 24), dt, layout.KernelRoute, ParticleKind.Kernel, KernelSpeed, 4f, 5f, 2f);
        }
        else _kernelCarry = 0;
    }

    int CountRunning()
    {
        int n = 0;
        foreach (var r in _requests.Values) if (r.Phase == VisPhase.Running) n++;
        return n;
    }

    void UpdateActivity(float dt)
    {
        var ext = Hub.External;
        var m = Hub.Metrics;
        bool ours = Hub.InFlight > 0 || _requests.Count > 0;
        bool traffic = ours || ext.Active || (m?.Running ?? 0) + (m?.Waiting ?? 0) > 0;
        double running = m?.Running ?? CountRunning();
        double util = Hub.Gpu?.UtilizationPercent ?? 0;
        float busy = running > 0 ? 1f : 0f;
        var server = Hub.Server;
        Span<float> target = stackalloc float[8];
        target[0] = traffic ? 1f : 0f;
        target[1] = traffic ? 1f : 0f;
        target[2] = server.IsNim && traffic ? 1f : 0f;
        target[3] = traffic ? 1f : 0f;
        // Docker is in the path only for a server in a container (a NIM); plain vLLM runs straight in WSL.
        target[4] = server.InContainer ? busy * 0.85f : 0f;
        target[5] = target[6] = busy * 0.85f;
        target[7] = MathF.Max(busy * 0.7f, (float)Math.Clamp(util / 100.0, 0, 1));
        // A Live server that stopped answering: the stack goes dark (our client may still be trying).
        if (!server.Connected) for (int i = 1; i < 8; i++) target[i] = 0f;
        for (int i = 0; i < 8; i++) Activity[i] = MathUtil.Approach(Activity[i], target[i], 5f, dt);
    }

    public void Dispose() => _painter.Dispose();
}
