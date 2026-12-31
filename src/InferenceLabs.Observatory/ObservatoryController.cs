using InferenceLabs.Observatory.Agent;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Narration;
using InferenceLabs.Observatory.Replay;
using InferenceLabs.Observatory.Simulation;
using InferenceLabs.Observatory.Sources;

namespace InferenceLabs.Observatory;

/// <summary>How the host creates the page.</summary>
public sealed record ObservatoryOptions
{
    /// <summary>The OpenAI-compatible server (vLLM or a NIM). "/v1" at the end is optional; "localhost" becomes 127.0.0.1.</summary>
    public string Endpoint { get; init; } = "http://127.0.0.1:8000";
    /// <summary>Where each batch of agent runs is written as JSON. Null: traces stay in memory only.</summary>
    public string? TraceFolder { get; init; }
    /// <summary>Null = automatic: Live when a server answers, Simulated (with a message) when none does.</summary>
    public ObservatoryMode? Mode { get; init; }
    /// <summary>Overrides NIM detection: true draws the NIM layer as running, false as bypassed.</summary>
    public bool? ServerIsNim { get; init; }
    /// <summary>
    /// Whether the server runs in a container, so the Docker layer is in the path. Null = only a NIM does:
    /// plain vLLM in these labs runs from ~/.venvs/vllm straight in WSL.
    /// </summary>
    public bool? ServerInContainer { get; init; }
    /// <summary>Overrides the model taken from /v1/models.</summary>
    public string? Model { get; init; }
    /// <summary>Agents per run: 1, 4 or 16.</summary>
    public int Agents { get; init; } = 4;
    public SimSpec Simulation { get; init; } = new();
    /// <summary>
    /// The cards the GPU ▾ menu offers for Simulated mode, first the default. Empty: only <see cref="Simulation"/>.
    /// </summary>
    /// <summary>The cards Simulated can model. Settable: the app replaces it when the card in the PC changes.</summary>
    public IReadOnlyList<SimCard> SimulatedCards { get; set; } = [];
    /// <summary>How long a scenario's opening card shows before its agents start, so it can be read first.</summary>
    public TimeSpan ScenarioLead { get; init; } = TimeSpan.FromSeconds(3);
    /// <summary>
    /// The bandwidth of the card in this PC, for Live (bytes/s), asked again on every narration tick so a card Setup
    /// finds later counts. Null, or a null answer: the RTX 3070's 448 GB/s. Live assumes the server runs on this PC.
    /// </summary>
    public Func<double?>? LiveBandwidth { get; init; }
    /// <summary>
    /// The weights a model loads, in bytes, from the host's list of models; null for one it doesn't know. Live and
    /// replays size the model they actually serve with it: without it, only the simulator's model is sized.
    /// </summary>
    public Func<string, double?>? WeightsFor { get; init; }
    public DemoAgentOptions Agent { get; init; } = new();
    /// <summary>Null = follow Windows' "Show animations" setting.</summary>
    public bool? ReducedMotion { get; init; }
    /// <summary>Read Windows' nvidia-smi.exe in Live mode.</summary>
    public bool UseNvidiaSmi { get; init; } = true;
    public TimeSpan MetricsInterval { get; init; } = TimeSpan.FromMilliseconds(500);
    /// <summary>The host's local server, if it has one: Observe then offers Install, Start and Stop for it.</summary>
    public ILocalServer? LocalServer { get; init; }
    /// <summary>
    /// Where recorded sessions go, one JSON Lines file each (Tokenpath: &lt;runs&gt;/observe/sessions). Null: a
    /// "sessions" folder inside <see cref="TraceFolder"/>, or no recording when that is null too.
    /// </summary>
    public string? SessionsFolder { get; init; }
    /// <summary>
    /// Observe's bundled content: narration.json (the replay's narration) and sample-session.jsonl (Tokenpath:
    /// &lt;root&gt;/content/observe). Null: a content/observe folder found next to the app or above it, if any.
    /// </summary>
    public string? ContentFolder { get; init; }
    /// <summary>Narrate Live and Simulated runs too (off by default; a replay narrates unless the user turns it off).</summary>
    public bool Narrate { get; init; }
    /// <summary>
    /// In Live, look for a running AIPerf's API on these ports and show its numbers beside the server's. Null: don't.
    /// </summary>
    public (int First, int Count)? AiperfPorts { get; init; } = (AiperfFeed.FirstPort, AiperfFeed.PortCount);
    /// <summary>How often the AIPerf feed reads a run it found (it looks for one every three of these).</summary>
    public TimeSpan AiperfInterval { get; init; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// Owns the data sources, the backend (live or simulated) and the agent runs, and feeds the hub.
/// No UI: <see cref="Controls.ObservatoryView"/> wraps it, and tests drive it directly.
/// </summary>
public sealed class ObservatoryController : IDisposable
{
    readonly HttpClient _http = ObserveHttp.CreateClient();
    readonly SemaphoreSlim _switch = new(1, 1);
    // Guards starting and stopping the sources, so Suspend or Dispose can never interleave with a Connect that is
    // about to start the poller and nvidia-smi.
    readonly object _gate = new();
    IChatBackend? _backend;
    OpenAiBackend? _live;
    SimulatedBackend? _sim;
    MetricsPoller? _poller;
    AiperfFeed? _aiperf;
    NvidiaSmiMonitor? _smi;
    Timer? _simGpu;
    CancellationTokenSource? _agents;
    CancellationTokenSource? _connectCts;
    Task? _agentsTask;
    int _generation;
    int _replayPicks, _connects;     // replays and Connects asked for: the later one wins, whichever is ready first
    readonly object _picks = new();  // a Connect and a replay's go-ahead don't interleave
    bool _paused;
    volatile bool _disposed;
    // Replay and recording.
    volatile SessionPlayer? _player;
    // Narration: the rules (loaded once), the evaluator, what shows, and a timer for Live, Simulated and hiding.
    readonly Lock _narration = new();
    readonly CueDirector _cues = new();
    readonly System.Diagnostics.Stopwatch _wall = System.Diagnostics.Stopwatch.StartNew();
    NarrationScript? _script;
    Narrator? _narrator;
    SessionStory? _story;            // the replay's own narration, when its session has one
    Narrator? _storyNarrator;
    bool _scriptLoaded, _narrateLive, _narrateReplay = true, _assist;
    readonly AssistNarrator _assistNarrator = new();
    string? _assistText;
    Timer? _narrationTimer;

    public ObservatoryController(ObservatoryOptions? options = null, ObservatoryHub? hub = null)
    {
        Options = options ?? new ObservatoryOptions();
        Hub = hub ?? new ObservatoryHub();
        string e = OpenAiBackend.NormaliseEndpoint(Options.Endpoint);
        Endpoint = OpenAiBackend.CheckEndpoint(e) is null ? e : OpenAiBackend.NormaliseEndpoint(new ObservatoryOptions().Endpoint);
        SessionsFolder = Options.SessionsFolder ?? (Options.TraceFolder is { Length: > 0 } t ? Path.Combine(t, "sessions") : null);
        ContentFolder = Options.ContentFolder ?? FindContentFolder();
        _simCard = Options.SimulatedCards.FirstOrDefault();
        Hub.WeightsBytes = Options.Simulation.WeightsBytes;
        _narrateLive = Options.Narrate;
        if (_narrateLive)
        {
            lock (_narration) EnsureScriptLocked();
            EnsureNarrationTimer();
        }
    }

    public ObservatoryOptions Options { get; }
    public ObservatoryHub Hub { get; }
    public string Endpoint { get; private set; }
    public ObservatoryMode Mode => Hub.Server.Mode;

    SimCard? _simCard;
    double _simSpeed = 1;

    /// <summary>Simulated mode's clock speed: 1 = real time, 0.1 = a tenth (slow time). Replays have their own speed.</summary>
    public double SimulatedSpeed => _simSpeed;

    /// <summary>Run the simulator in slow time (0.05–1). Takes effect at once in Simulated mode, else at its next start.</summary>
    public void SetSimulatedSpeed(double speed)
    {
        _simSpeed = Math.Clamp(double.IsFinite(speed) ? speed : 1, HubClock.MinSpeed, 1);
        if (Mode == ObservatoryMode.Simulated && !ReplayActive) Hub.Clock.Speed = _simSpeed;
    }
    /// <summary>The card Simulated mode models now: one of <see cref="ObservatoryOptions.SimulatedCards"/>, or null for the default.</summary>
    public SimCard? SimulatedCard => _simCard;
    /// <summary>The card's spec, before any scenario changes it.</summary>
    public SimSpec SimulatedSpec => _simCard?.Spec ?? Options.Simulation;

    int _replicas = 1;
    SimRouting _routing = SimRouting.RoundRobin;

    /// <summary>Engine replicas the next Simulated start models behind a router (1 or 2), unless a scenario sets them.</summary>
    public int SimulatedReplicas => _replicas;
    /// <summary>The router's policy with two replicas, unless a scenario sets it.</summary>
    public SimRouting SimulatedRouting => _routing;

    /// <summary>
    /// One replica, or two behind a router with <paramref name="routing"/> (Lab 7's comparison): the next Simulated start
    /// models it. Connect in Simulated mode to start it.
    /// </summary>
    public void SelectSimulatedReplicas(int replicas, SimRouting routing)
    {
        _replicas = Math.Clamp(replicas, 1, SimulatedBackend.MaxReplicas);
        _routing = routing;
    }

    ObserveScenario? _scenario;
    /// <summary>The scenario Simulated mode runs now, or null. Any other Connect ends it.</summary>
    public ObserveScenario? ActiveScenario => _scenario;

    IReadOnlyList<ObserveScenario>? _scenarios;
    /// <summary>Why scenarios.json couldn't be read, or null.</summary>
    public string? ScenarioError { get; private set; }

    /// <summary>The scenarios in content/observe/scenarios.json (empty when it's missing or has a mistake: see <see cref="ScenarioError"/>).</summary>
    public IReadOnlyList<ObserveScenario> Scenarios
    {
        get
        {
            if (_scenarios is { } done) return done;
            string? path = ContentFolder is { } c ? Path.Combine(c, "scenarios.json") : null;
            try { _scenarios = path is not null && File.Exists(path) ? ScenarioFile.Load(path) : []; }
            catch (Exception e) when (e is ScenarioException or IOException or UnauthorizedAccessException)
            {
                ScenarioError = "No scenarios: " + e.Message;
                _scenarios = [];
            }
            return _scenarios;
        }
    }

    /// <summary>
    /// Run <paramref name="scenario"/> on the card picked: <see cref="PrepareScenarioAsync"/>, wait
    /// <see cref="ObservatoryOptions.ScenarioLead"/> so its card can be read, then <see cref="StartScenarioTrafficAsync"/>.
    /// </summary>
    public async Task RunScenarioAsync(ObserveScenario scenario, CancellationToken ct = default)
    {
        if (!await PrepareScenarioAsync(scenario, ct).ConfigureAwait(false)) return;
        await Task.Delay(Options.ScenarioLead, ct).ConfigureAwait(false);
        await StartScenarioTrafficAsync(scenario).ConfigureAwait(false);
    }

    /// <summary>
    /// Simulated starts again with the scenario's changes, and its opening card says what to watch (Narrate turns on).
    /// False when it didn't start: agents were running, or another Connect took over.
    /// </summary>
    public async Task<bool> PrepareScenarioAsync(ObserveScenario scenario, CancellationToken ct = default)
    {
        if (AgentsRunning) return false;
        await ConnectCoreAsync(null, ObservatoryMode.Simulated, scenario, ct).ConfigureAwait(false);
        if (!ReferenceEquals(_scenario, scenario) || _sim is null) return false;
        lock (_narration)
        {
            NarrateLiveLocked();
            // Marked as pausing so a busy run can't drop it from the queue; outside a replay nothing pauses.
            _cues.Add(new ObserveCue("scenario:" + scenario.Id, scenario.Target, scenario.Title, scenario.Watch, Pause: true));
        }
        EnsureNarrationTimer();
        return true;
    }

    /// <summary>
    /// The scenario's traffic: its long prompt first, the other client or its burst, then its agents. The other client
    /// stops when the agents are done. False, doing nothing, when the scenario is no longer the one running or agents
    /// already run.
    /// </summary>
    public async Task<bool> StartScenarioTrafficAsync(ObserveScenario scenario)
    {
        if (!ReferenceEquals(_scenario, scenario) || _sim is not { } sim || AgentsRunning) return false;
        if (scenario.LongPromptTokens > 0)
        {
            sim.SubmitExternalOnce(scenario.LongPromptTokens, scenario.LongPromptOutputTokens);
            await Task.Delay(50).ConfigureAwait(false);         // it reaches the queue first
            if (!ReferenceEquals(_sim, sim)) return false;
        }
        int before = sim.ExternalUsers;
        if (scenario.OtherClient > 0) sim.SetExternalLoad(scenario.OtherClient, scenario.OtherClientPromptTokens, scenario.OtherClientAnswerTokens);
        if (scenario.BurstRequests > 0) sim.SubmitExternalBurst(scenario.BurstRequests);
        try
        {
            // Each round is a batch of its own, on the same simulator: what the caches kept carries over. Stop, or
            // another Connect, ends the rounds too.
            for (int round = 0; round < scenario.Rounds; round++)
            {
                if (round > 0 && (!ReferenceEquals(_sim, sim) || _agents is not { IsCancellationRequested: false })) break;
                await RunAgentsAsync(scenario.Agents).ConfigureAwait(false);
            }
        }
        finally { if (scenario.OtherClient > 0) sim.SetExternalLoad(before); }
        return true;
    }

    /// <summary>The card the next Simulated start models. Connect in Simulated mode to start it.</summary>
    public void SelectSimulatedCard(SimCard card) => _simCard = card;
    public bool AgentsRunning => _agentsTask is { IsCompleted: false };
    public SimulatedBackend? Simulator => _sim;

    /// <summary>Whether a backend is up (a Live server or the simulator), so agents can run. False after a failed or cancelled Connect.</summary>
    public bool HasBackend { get { lock (_gate) return _backend is not null; } }

    /// <summary>Where recordings are saved (null: recording is off).</summary>
    public string? SessionsFolder { get; }

    /// <summary>Observe's bundled content (narration.json, sample-session.jsonl), if found.</summary>
    public string? ContentFolder { get; }

    /// <summary>The bundled sample session, when the content folder has one.</summary>
    public string? SampleSessionPath => ContentFolder is { } c && File.Exists(Path.Combine(c, "sample-session.jsonl")) ? Path.Combine(c, "sample-session.jsonl") : null;

    /// <summary>The replay being played or held at its end (null outside a replay).</summary>
    public SessionPlayer? Player => _player;

    /// <summary>The page shows a replay (playing, paused, or holding its last frame).</summary>
    public bool ReplayActive => _player is not null;

    /// <summary>A replay is playing or paused (not yet at its end).</summary>
    public bool IsReplaying => _player is { IsPlaying: true };

    public bool IsRecording => Hub.Recorder is not null;

    /// <summary>The last session saved by <see cref="StopRecording"/> (or by a Connect that ended a recording).</summary>
    public string? LastSessionPath { get; private set; }

    /// <summary>Raised when the replay reaches its end (on the player's thread).</summary>
    public event Action? ReplayEnded;

    static string? FindContentFolder()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            string c = Path.Combine(d.FullName, "content", "observe");
            if (File.Exists(Path.Combine(c, "narration.json"))) return c;
        }
        return null;
    }

    bool Stale(int generation) => _disposed || generation != Volatile.Read(ref _generation);

    /// <summary>A Connect that just finished may have disposed its token source already: nothing left to cancel then.</summary>
    static void TryCancel(CancellationTokenSource? cts)
    {
        try { cts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// Connect: <paramref name="mode"/> Simulated starts the simulator; Live (or null) probes the endpoint
    /// and falls back to Simulated with a clear message when no server answers. An endpoint that is not an
    /// http(s) address throws <see cref="ArgumentException"/> before anything changes. A Connect overtaken by a
    /// newer one, by <see cref="Suspend"/> or by <see cref="Dispose"/> returns without starting anything.
    /// </summary>
    public Task ConnectAsync(string? endpoint = null, ObservatoryMode? mode = null, CancellationToken ct = default) =>
        ConnectCoreAsync(endpoint, mode, null, ct);

    async Task ConnectCoreAsync(string? endpoint, ObservatoryMode? mode, ObserveScenario? scenario, CancellationToken ct)
    {
        if (mode == ObservatoryMode.Replay)
            throw new ArgumentException("Replay is not a server to connect to: call StartReplayAsync with a session file.", nameof(mode));
        string? next = endpoint is null ? null : OpenAiBackend.NormaliseEndpoint(endpoint);
        if (next is not null && OpenAiBackend.CheckEndpoint(next) is { } why)
        {
            // The simulator needs no address: keep the old one. Live can't probe a typo: say so, change nothing.
            if (mode == ObservatoryMode.Simulated) next = null;
            else throw new ArgumentException(why, nameof(endpoint));
        }

        int gen;
        lock (_picks) { gen = Interlocked.Increment(ref _generation); _connects++; }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        TryCancel(Interlocked.Exchange(ref _connectCts, cts));     // a newer Connect overtakes an older one
        try { await _switch.WaitAsync(cts.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (Stale(gen)) { return; }
        try
        {
            if (Stale(gen)) return;
            await StopAgentsAsync().ConfigureAwait(false);
            lock (_gate)
            {
                if (Stale(gen)) return;
                SaveRecordingQuietly();      // a recording ends where its source does
                TearDown();
                _scenario = mode == ObservatoryMode.Simulated ? scenario : null;
                if (next is not null) Endpoint = next;
                Hub.ResetServerSeries();
                if (mode == ObservatoryMode.Simulated)
                {
                    StartSimulated(_scenario is { } sc
                        ? $"Scenario · {sc.Title}: {sc.Setup}"
                        : _replicas > 1
                        ? $"Simulated by choice: a model of {_replicas} {Short(SimulatedSpec.GpuName)} replicas behind a {(_routing == SimRouting.KvAware ? "KV-aware" : "round-robin")} router, no server needed."
                        : $"Simulated by choice: a model of one {Short(SimulatedSpec.GpuName)} replica, no server needed.");
                    return;
                }
                Hub.Server = new ServerInfo
                {
                    Mode = ObservatoryMode.Live, Endpoint = Endpoint, Connecting = true,
                    Message = $"Looking for a server at {Endpoint}…",
                };
            }
            var probe = await ServerProbe.ProbeAsync(_http, Endpoint, cts.Token).ConfigureAwait(false);
            lock (_gate)
            {
                if (Stale(gen)) return;     // the page went away meanwhile, or a newer Connect took over: start nothing
                if (!probe.Ok) StartSimulated($"{probe.Message} Showing the simulator until a server answers.");
                else StartLive(probe);
            }
        }
        catch (Exception) when (Stale(gen)) { }
        catch (Exception e)
        {
            Hub.Server = new ServerInfo
            {
                Mode = mode ?? ObservatoryMode.Live, Endpoint = Endpoint, Connected = false,
                Message = e is OperationCanceledException ? "Connect was cancelled." : "Could not connect: " + e.Message,
            };
            throw;
        }
        finally
        {
            Interlocked.CompareExchange(ref _connectCts, null, cts);
            _switch.Release();
        }
    }

    /// <summary>The weights of the model a server serves, or NaN: then narration says nothing about the decode floor.</summary>
    double WeightsNow(string model)
    {
        if (model.Length == 0 || string.Equals(model, Options.Simulation.Model, StringComparison.OrdinalIgnoreCase)) return Options.Simulation.WeightsBytes;
        try { return Options.WeightsFor?.Invoke(model) is > 0 and double b ? b : double.NaN; }
        catch (Exception) { return double.NaN; }
    }

    double LiveBandwidthNow()
    {
        try { return Options.LiveBandwidth?.Invoke() is > 0 and double b ? b : 448e9; }
        catch (Exception) { return 448e9; }
    }

    /// <summary>"NVIDIA GeForce RTX 3070" → "RTX 3070".</summary>
    static string Short(string gpu) => System.Text.RegularExpressions.Regex.Replace(gpu, @"^(NVIDIA\s+)?(GeForce\s+)?", "");

    void StartLive(ProbeResult probe)
    {
        _live = new OpenAiBackend(Endpoint, _http);
        Hub.ServingBandwidth = LiveBandwidthNow();
        Hub.FixedStepSeconds = 0.00105;
        Hub.Clock.RealTime();                  // a real server runs in real time
        _backend = _live;
        bool nim = Options.ServerIsNim ?? probe.IsNim;
        bool container = Options.ServerInContainer ?? nim;
        string model = Options.Model ?? probe.Model ?? "";
        Hub.WeightsBytes = WeightsNow(model);
        Hub.Server = new ServerInfo
        {
            Mode = ObservatoryMode.Live,
            Endpoint = Endpoint,
            Model = model,
            Kind = nim ? "NIM" : probe.Kind,
            Version = probe.Version,
            IsNim = nim,
            InContainer = container,
            Connected = true,
            Message = probe.Message + (nim ? "" : " Not a NIM, so the NIM layer is bypassed.") + (container ? "" : " Not in a container, so Docker is bypassed."),
        };
        // No sample from another mode survives: until nvidia-smi answers, the card says it is starting.
        Hub.SetGpu(null);
        if (Hub.Aiperf is { Simulated: true }) Hub.OnAiperf(null);   // the simulator's client isn't AIPerf on this server
        Hub.DriverVersion = null;
        Hub.GpuStatus = Options.UseNvidiaSmi ? "nvidia-smi starting…" : "GPU numbers off (nvidia-smi not used)";
        _poller = new MetricsPoller(Hub, _live, model, Options.MetricsInterval);
        _aiperf = Options.AiperfPorts is { } ports ? new AiperfFeed(Hub, Options.AiperfInterval, ports.First, ports.Count) : null;
        _paused = false;
        StartSources();
    }

    void StartSimulated(string message)
    {
        var spec = _scenario?.Apply(SimulatedSpec) ?? SimulatedSpec;
        // A scenario runs on the engines it names (one if it names none: its texts are written for one); the page's
        // own choice is for running without a scenario. Routing with no policy named is the page's.
        int replicas = _scenario is { } sc ? sc.Replicas ?? 1 : _replicas;
        var routing = _scenario?.Routing ?? _routing;
        _sim = new SimulatedBackend(spec, () => Hub.Now, replicas: replicas, routing: routing);
        _sim.Routed = Hub.RequestRouted;
        _backend = _sim;
        Hub.ServingBandwidth = spec.BandwidthBytesPerSecond;
        Hub.WeightsBytes = spec.WeightsBytes;
        Hub.FixedStepSeconds = spec.FixedStepSeconds;
        Hub.Clock.Speed = _simSpeed;           // slow time, if it was chosen
        Hub.Server = new ServerInfo
        {
            Mode = ObservatoryMode.Simulated,
            Endpoint = Endpoint,
            Model = spec.Model,
            Kind = "simulated vLLM",
            Version = null,
            IsNim = false,
            InContainer = false,
            Connected = true,
            Message = message,
            Replicas = _sim.Replicas,
            Routing = _sim.Replicas > 1 ? SimRouter.Name(_sim.Routing) : null,
        };
        Hub.SetGpu(null);
        Hub.GpuStatus = "simulated GPU (no nvidia-smi)";
        Hub.DriverVersion = null;
        _poller = new MetricsPoller(Hub, _sim, spec.Model, Options.MetricsInterval);
        _paused = false;
        StartSources();
    }

    /// <summary>The poller, and the GPU numbers: nvidia-smi in Live, the simulated card in Simulated.</summary>
    void StartSources()
    {
        _poller?.Start();
        _aiperf?.Start();
        if (_sim is { } sim)
            _simGpu ??= new Timer(_ =>
            {
                // A tick already under way as the simulator stops must not write its card into Live.
                if (!ReferenceEquals(_sim, sim)) return;
                double now = Hub.Now;
                Hub.SetGpu(sim.SampleGpu(now));
                // The AIPerf-like client reports like AIPerf; it says so (simulated AIPerf).
                var client = sim.ClientSnapshot(now);
                if (client is not null || Hub.Aiperf is { Simulated: true }) Hub.OnAiperf(client);
            }, null, TimeSpan.Zero, TimeSpan.FromMilliseconds(500));
        else if (_live is not null && Options.UseNvidiaSmi)
        {
            _smi ??= new NvidiaSmiMonitor(Hub);
            _smi.Start();
        }
    }

    void StopSources()
    {
        _poller?.Stop();
        _aiperf?.Stop();
        _simGpu?.Dispose(); _simGpu = null;
        _smi?.Stop();
    }

    void TearDown()
    {
        StopReplay();
        StopSources();
        _poller?.Dispose(); _poller = null;
        _aiperf?.Dispose(); _aiperf = null;
        _sim?.Dispose(); _sim = null;
        _live?.Dispose(); _live = null;
        _backend = null;
        _paused = false;
    }

    /// <summary>In Simulated mode, keep <paramref name="users"/> AIPerf-like requests in flight (0 = off).</summary>
    public void SetExternalLoad(int users) => _sim?.SetExternalLoad(users);

    /// <summary>
    /// Run <paramref name="agents"/> scripted agents in parallel; the batch's trace goes to the trace folder.
    /// A page that shows it should call <see cref="Controls.ObservatoryView.RunAgents"/> instead, so its buttons agree.
    /// </summary>
    public Task RunAgentsAsync(int agents)
    {
        if (AgentsRunning || _backend is null || _player is not null) return _agentsTask ?? Task.CompletedTask;
        var backend = _backend;
        string model = Hub.Server.Model;
        var cts = new CancellationTokenSource();
        _agents = cts;
        Hub.ToolPause = Options.Agent.ToolDelay;
        Hub.BeginBatch(Math.Clamp(agents, 1, 64));
        var started = DateTimeOffset.Now;
        int n = Hub.Lanes.Count;
        _agentsTask = Task.Run(async () =>
        {
            var runs = new Task[n];
            for (int i = 0; i < n; i++)
            {
                int a = i;
                runs[i] = Task.Run(() => DemoAgent.RunAsync(a, backend, model, Hub, Options.Agent, cts.Token));
            }
            await Task.WhenAll(runs).ConfigureAwait(false);
            Hub.EndBatch();
            if (Options.TraceFolder is { Length: > 0 } folder)
            {
                try { Hub.LastTracePath = TraceWriter.Write(folder, Hub, started); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Hub.LastTracePath = "trace not written: " + e.Message; }
            }
        });
        return _agentsTask;
    }

    /// <summary>Cancel the running agents (their HTTP streams close, so the server aborts the requests).</summary>
    public void StopAgents() => _agents?.Cancel();

    async Task StopAgentsAsync()
    {
        _agents?.Cancel();
        if (_agentsTask is { } t)
        {
            try { await t.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
            catch (TimeoutException) { }
        }
        _agents?.Dispose();
        _agents = null;
    }

    /// <summary>
    /// The view went away: a Connect still probing gives up, and the poller and nvidia-smi stop. The backend and a
    /// running batch of agents carry on, so <see cref="Resume"/> picks up where the page left off.
    /// </summary>
    public void Suspend()
    {
        lock (_gate)
        {
            Interlocked.Increment(ref _generation);
            TryCancel(_connectCts);
            if (_player is { } player) { player.HostPaused = true; return; }     // the replay waits for the page to come back
            if (_backend is null || _paused) return;
            StopSources();
            Hub.OnMetricsMissing();      // the sparklines get a gap, and the first window after Resume starts fresh
            _paused = true;
        }
    }

    /// <summary>The view is back: restart what <see cref="Suspend"/> stopped. False when there is nothing to resume (connect instead).</summary>
    public bool Resume()
    {
        lock (_gate)
        {
            if (_disposed) return false;
            if (_player is { } player) { player.HostPaused = false; return true; }
            if (_backend is null) return false;
            if (_paused)
            {
                _paused = false;
                StartSources();
            }
            return true;
        }
    }

    // ---- recording ------------------------------------------------------------------------------

    /// <summary>
    /// Start recording every input the hub receives, in Live or Simulated mode. Headless use: StartRecording, run the
    /// agents, wait until <see cref="AgentsRunning"/> is false and about a second more (the last metrics poll), then
    /// <see cref="StopRecording"/>. Throws <see cref="InvalidOperationException"/> in a replay, with no sessions folder,
    /// or before a backend is up. Calling it while recording does nothing.
    /// </summary>
    public void StartRecording()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsRecording) return;
        if (_player is not null) throw new InvalidOperationException("A replay can't be recorded: press Live or Simulated first.");
        if (SessionsFolder is null) throw new InvalidOperationException("Recording is off: there is no sessions folder (ObservatoryOptions.SessionsFolder or TraceFolder).");
        if (!HasBackend) throw new InvalidOperationException("Nothing to record yet: connect to a server or start the simulator first.");
        Hub.StartRecording();
    }

    /// <summary>Stop recording and save the session file; returns its path (null when nothing was being recorded).</summary>
    public string? StopRecording()
    {
        var r = Hub.StopRecording();
        if (r is null || SessionsFolder is null) return null;
        LastSessionPath = r.Save(SessionsFolder);
        return LastSessionPath;
    }

    void SaveRecordingQuietly()
    {
        try { StopRecording(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { LastSessionPath = "session not saved: " + e.Message; }
    }

    /// <summary>Observe's bundled stories: recordings with their own narration, in content/observe/recordings.</summary>
    public string? StoriesFolder => ContentFolder is { } c && Directory.Exists(Path.Combine(c, "recordings")) ? Path.Combine(c, "recordings") : null;

    /// <summary>
    /// The sessions a picker offers: the bundled sample first, then the bundled stories (by file name), then the user's
    /// recordings, newest first. A bundled story whose narration can't be read or parsed is left out (its replay would
    /// say why). A user's recording with a story file beside it is labelled with the story's title.
    /// </summary>
    public IReadOnlyList<SessionListing> ListSessions(int max = 30)
    {
        var list = new List<SessionListing>();
        if (SampleSessionPath is { } sp && ObserveSession.ReadHeader(sp) is { } h) list.Add(new SessionListing(sp, h, Bundled: true));
        if (StoriesFolder is { } stories)
            foreach (var file in Files(stories).OrderBy(x => x.Name, StringComparer.Ordinal))
                if (StoryTitle(file.FullName) is { } title && ObserveSession.ReadHeader(file.FullName) is { } sh)
                    list.Add(new SessionListing(file.FullName, sh, Bundled: true, Story: title));
        if (SessionsFolder is { } f && Directory.Exists(f))
            foreach (var file in Files(f).OrderByDescending(x => x.LastWriteTimeUtc).Take(max))
                if (ObserveSession.ReadHeader(file.FullName) is { } hh)
                    list.Add(new SessionListing(file.FullName, hh, Bundled: false, Story: StoryTitle(file.FullName)));
        return list;

        static FileInfo[] Files(string folder)
        {
            try { return new DirectoryInfo(folder).GetFiles("*.jsonl"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
        }

        // One file that can't be read leaves out only its own story.
        static string? StoryTitle(string session)
        {
            try { return SessionStory.For(session)?.Title; }
            catch (Exception e) when (e is NarrationException or IOException or UnauthorizedAccessException) { return null; }
        }
    }

    // ---- replay ---------------------------------------------------------------------------------

    /// <summary>
    /// Play a recorded session back at <paramref name="speed"/> (0.25 = a quarter of the recorded pace; 0.05 to 8).
    /// The real sources stop first (agents, server, metrics, nvidia-smi, simulator; a recording in progress is saved),
    /// and the page shows REPLAY until the next Connect. Returns once it plays; <see cref="Player"/>'s Completion and
    /// <see cref="ReplayEnded"/> mark the end, where the page holds the last frame. A file that is not a session throws
    /// <see cref="InvalidDataException"/> before anything changes. Returns false when a Connect or another replay asked
    /// for while this file loaded took over, so this one didn't start.
    /// </summary>
    public async Task<bool> StartReplayAsync(string sessionPath, double speed = 0.25, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int pick = Interlocked.Increment(ref _replayPicks), connects = Volatile.Read(ref _connects);
        var session = await Task.Run(() => ObserveSession.Load(sessionPath), ct).ConfigureAwait(false);
        // Its story, if it has one, combined with the usual cards: before anything stops, so a broken story or a
        // card id that clashes with a usual one fails the replay and leaves the page as it was.
        var story = await Task.Run(() => SessionStory.For(sessionPath), ct).ConfigureAwait(false);
        NarrationScript? storyScript = null;
        if (story is not null) lock (_narration) { EnsureScriptLocked(); storyScript = story.ScriptWith(_script); }
        // A replay or a Connect asked for while this file loaded wins, even if it was ready first.
        int gen;
        lock (_picks)
        {
            if (_disposed || pick != Volatile.Read(ref _replayPicks) || connects != _connects) return false;
            gen = Interlocked.Increment(ref _generation);
        }
        TryCancel(_connectCts);                  // a Connect still probing gives up and starts nothing
        await _switch.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Stale(gen)) return false;
            await StopAgentsAsync().ConfigureAwait(false);
            lock (_gate)
            {
                if (Stale(gen)) return false;
                SaveRecordingQuietly();
                TearDown();
                _scenario = null;
                // Sessions recorded before the header carried it were all made on the RTX 3070.
                Hub.ServingBandwidth = session.Header.BandwidthGbs is > 0 and double gbs ? gbs * 1e9 : 448e9;
                Hub.WeightsBytes = WeightsNow(session.Header.Model);
                Hub.FixedStepSeconds = 0.00105;
                var player = new SessionPlayer(Hub, session, speed);
                player.AfterApply = NarrateTick;
                player.Finished += () => ReplayEnded?.Invoke();
                lock (_narration)
                {
                    _cues.Clear();
                    if (_narrateReplay) EnsureScriptLocked();
                    _story = story;
                    _storyNarrator = storyScript is null ? null : new Narrator(storyScript);
                    _player = player;
                    // The narrators start over once the hub is cleared and before the first event plays. Reset after
                    // Begin, a slow machine let the player's thread apply the run's start first, and "A run starts"
                    // never fired.
                    player.Begin(() => { _narrator?.Reset(Hub); _storyNarrator?.Reset(Hub); });
                }
            }
        }
        finally { _switch.Release(); }
        EnsureNarrationTimer();
        return true;
    }

    /// <summary>Change a replay's speed while it plays (0.25, 0.5, 1…).</summary>
    public void SetReplaySpeed(double speed) { if (_player is { } p) p.Speed = speed; }

    /// <summary>Pause or resume a replay (a narration card's pause is separate: see <see cref="ContinueAfterCue"/>).</summary>
    public void PauseReplay(bool paused) { if (_player is { } p) p.UserPaused = paused; }

    // Under _gate.
    void StopReplay()
    {
        var p = _player;
        if (p is null) return;
        _player = null;
        p.Stop();
        Hub.EndReplay();
        bool hide;
        lock (_narration)
        {
            hide = _cues.Current is not null;
            _cues.Clear();
            _narrator?.Reset(Hub);
            _assistNarrator.Reset();     // the recording's line isn't what comes after it
            _story = null;
            _storyNarrator = null;
        }
        if (hide) CueChanged?.Invoke(null);
    }

    // ---- narration ------------------------------------------------------------------------------

    /// <summary>A narration card to show (null: hide it). Raised on a background thread.</summary>
    public event Action<ObserveCue?>? CueChanged;

    /// <summary>The card showing now, if any.</summary>
    public ObserveCue? CurrentCue { get { lock (_narration) return _cues.Current; } }

    /// <summary>Why narration is unavailable (no narration.json, or one that doesn't parse); null when it loaded.</summary>
    public string? NarrationError { get; private set; }

    /// <summary>The story of the session being replayed (its own narration), or null.</summary>
    public SessionStory? Story { get { lock (_narration) return _player is not null ? _story : null; } }

    /// <summary>The narration rules (loaded from the content folder on first use); null when unavailable.</summary>
    public NarrationScript? Narration { get { lock (_narration) { EnsureScriptLocked(); return _script; } } }

    /// <summary>
    /// Narration for what the page shows now: a replay's (on unless the user turns it off) or Live and Simulated's
    /// (<see cref="ObservatoryOptions.Narrate"/>, off by default). Turning it off hides the card and lets a replay go on.
    /// </summary>
    public bool Narrate
    {
        get { lock (_narration) return _player is not null ? _narrateReplay : _narrateLive; }
        set
        {
            bool hide = false;
            lock (_narration)
            {
                if (_player is not null) _narrateReplay = value; else _narrateLive = value;
                if (value)
                {
                    EnsureScriptLocked();
                    _narrator?.Reset(Hub);               // what already happened doesn't fire now
                    _storyNarrator?.Reset(Hub);
                }
                else
                {
                    hide = _cues.Current is not null;
                    _cues.Clear();
                    if (_player is { } p) p.CuePaused = false;
                }
            }
            if (value) EnsureNarrationTimer();
            if (hide) CueChanged?.Invoke(null);
        }
    }

    /// <summary>Narrate replays (on by default). The same as <see cref="Narrate"/> while a replay shows.</summary>
    public bool NarrateReplay
    {
        get { lock (_narration) return _narrateReplay; }
        set { if (_player is not null) Narrate = value; else lock (_narration) _narrateReplay = value; }
    }

    /// <summary>Narrate Live and Simulated runs (<see cref="ObservatoryOptions.Narrate"/>). The same as <see cref="Narrate"/> outside a replay.</summary>
    public bool NarrateLive
    {
        get { lock (_narration) return _narrateLive; }
        set { if (_player is null) Narrate = value; else lock (_narration) _narrateLive = value; }
    }

    /// <summary>
    /// Assist mode: a "Now:" line that explains every moment (<see cref="AssistText"/>), with narration on. The page
    /// also slows time when it turns it on.
    /// </summary>
    public bool Assist
    {
        get { lock (_narration) return _assist; }
        set
        {
            lock (_narration)
            {
                _assist = value;
                _assistText = null;
                _assistNarrator.Reset();
                if (value)
                {
                    bool was = _player is not null ? _narrateReplay : _narrateLive;
                    _narrateLive = true; _narrateReplay = true;
                    EnsureScriptLocked();
                    // As the Narrate switch does: what happened while narration was off doesn't fire now.
                    if (!was) { _narrator?.Reset(Hub); _storyNarrator?.Reset(Hub); }
                }
            }
            if (value) EnsureNarrationTimer();
        }
    }

    /// <summary>Live narration on, as a scenario turns it on: if it was off, what happened meanwhile doesn't fire now.</summary>
    void NarrateLiveLocked()
    {
        bool was = _narrateLive;
        _narrateLive = true;
        EnsureScriptLocked();
        if (!was) _narrator?.Reset(Hub);
    }

    /// <summary>Assist mode's line for this moment, or null when Assist is off or nothing was read yet.</summary>
    public string? AssistText { get { lock (_narration) return _assistText; } }
    long _assistSeries = -1;

    /// <summary>Assist's line and the requests in flight, read together: tests compare one with the other.</summary>
    internal (string? Text, int InFlight) AssistNow() { lock (_narration) return (_assistText, Hub.InFlight); }

    /// <summary>The user read the card: hide it and, if it held the replay, play on (the next card may show at once).</summary>
    public void ContinueAfterCue()
    {
        bool changed;
        ObserveCue? show;
        lock (_narration)
        {
            changed = _cues.Continue();
            var p = _player;
            if (_cues.Tick(_wall.Elapsed.TotalSeconds, p is { IsPlaying: true })) changed = true;
            if (p is not null) p.CuePaused = _cues.Holding;
            show = _cues.Current;
        }
        if (changed) CueChanged?.Invoke(show);
    }

    void EnsureScriptLocked()
    {
        if (_scriptLoaded) return;
        _scriptLoaded = true;
        string? path = ContentFolder is { } c ? Path.Combine(c, "narration.json") : null;
        if (path is null || !File.Exists(path)) { NarrationError = "No narration: content/observe/narration.json was not found."; return; }
        try
        {
            _script = NarrationScript.Load(path);
            _narrator = new Narrator(_script);
            _narrator.Reset(Hub);
        }
        catch (Exception e) when (e is NarrationException or IOException or UnauthorizedAccessException)
        {
            NarrationError = "Narration off: " + e.Message;
        }
    }

    void EnsureNarrationTimer()
    {
        lock (_narration)
        {
            if (_disposed || _narrationTimer is not null) return;
            _narrationTimer = new Timer(_ => NarrateTick(), null, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(100));
        }
    }

    /// <summary>One narration step: read the hub, queue what fired, show or hide a card. The player calls it after each group of events.</summary>
    void NarrateTick()
    {
        bool changed;
        ObserveCue? show;
        lock (_narration)
        {
            if (_disposed) return;
            var p = _player;
            bool on = p is not null ? _narrateReplay : _narrateLive;
            if (p is null && Mode == ObservatoryMode.Live) Hub.ServingBandwidth = LiveBandwidthNow();
            // Only the simulator knows why a request waits; a real server's metrics don't say.
            if (p is null && _sim is { } simNow)
            {
                // With two replicas: the reason of the one with the longer queue, and what both prefilled.
                var (why, pre, waiting, step, running, allWaiting, kv, prefillTokens, each, preemptions) = simNow.InspectReplicas(es =>
                {
                    var e = es.MaxBy(x => x.WaitingCount)!;
                    var busy = es.Where(x => x.RunningCount > 0).ToList();
                    return (e.HeadWaitReason, es.Any(x => x.PrefilledLastStep), e.WaitingCount,
                            busy.Count > 0 ? busy.Max(x => x.LastStepSeconds) : (double?)null,
                            es.Sum(x => x.RunningCount), es.Sum(x => x.WaitingCount), es.Max(x => x.KvUsage),
                            es.Sum(x => x.PrefilledLastStep ? x.PrefillTokensLastStep : 0), es.Select(x => (double)x.RunningCount).ToArray(),
                            es.Sum(x => x.Preemptions));
                });
                // A request that came in during the current step hasn't been looked at yet: the reason is from before it.
                if (why == WaitReason.None && waiting > 0) why = WaitReason.Arrived;
                Hub.SimWaitReason = (double)why;
                Hub.SimPrefilling = pre;
                Hub.SimStepSeconds = step;
                Hub.SimRunning = running;
                Hub.SimWaiting = allWaiting;
                Hub.SimKv = kv;
                Hub.SimPrefillTokens = prefillTokens;
                Hub.SimReplicaRunning = each;
                Hub.SimPreemptions = preemptions;
            }
            else
            {
                Hub.SimWaitReason = null; Hub.SimPrefilling = null; Hub.SimStepSeconds = Hub.SimRunning = Hub.SimWaiting = Hub.SimKv = Hub.SimPrefillTokens = null;
                Hub.SimReplicaRunning = null;
                Hub.SimPreemptions = null;
            }
            if (on || _assist) EnsureScriptLocked();
            // A replay with a story narrates with its cues (and the usual ones after them, if the story keeps them).
            var narrator = (p is not null ? _storyNarrator : null) ?? _narrator;
            if ((on || _assist) && narrator is not null)
            {
                var fired = narrator.Evaluate(Hub);
                if (on) foreach (var cue in fired) _cues.Add(cue);
                if (_assist)
                {
                    // Another source (a replay, its end, a connect) starts the line over: nothing held from the last one.
                    if (Hub.SeriesGeneration != _assistSeries) { _assistSeries = Hub.SeriesGeneration; _assistNarrator.Reset(); }
                    _assistText = _assistNarrator.Describe(narrator.Values, Hub.Now, _wall.Elapsed.TotalSeconds);
                }
            }
            changed = _cues.Tick(_wall.Elapsed.TotalSeconds, p is { IsPlaying: true });
            if (changed && p is not null) p.CuePaused = _cues.Holding;
            show = _cues.Current;
        }
        if (changed) CueChanged?.Invoke(show);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Increment(ref _generation);
            TryCancel(_connectCts);
        }
        _agents?.Cancel();
        try { _agentsTask?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        lock (_narration) { _narrationTimer?.Dispose(); _narrationTimer = null; }
        lock (_gate)
        {
            SaveRecordingQuietly();          // closing the app mid-recording keeps what was recorded
            TearDown();
            _smi?.Dispose();
            _smi = null;
        }
        _http.Dispose();
    }
}
