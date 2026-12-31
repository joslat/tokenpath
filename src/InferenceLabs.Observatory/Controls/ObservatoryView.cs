using InferenceLabs.Observatory.Simulation;
using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Rendering;
using InferenceLabs.Observatory.Replay;
using SkiaSharp;

namespace InferenceLabs.Observatory.Controls;

/// <summary>
/// The Observe page: what a scripted agent does (left) and what the inference stack does for it (right),
/// side by side, with live sparklines underneath. Create it with options, put it anywhere in the tree,
/// and <see cref="Dispose"/> it when the page goes away for good (it stops the metrics poller, the agents and
/// nvidia-smi). Detaching from the tree pauses the poller and nvidia-smi (a run keeps going); attaching again resumes
/// them, in the mode last chosen.
/// <code>
/// var view = new ObservatoryView(new ObservatoryOptions { Endpoint = "http://127.0.0.1:8000", TraceFolder = folder });
/// </code>
/// <para>
/// Record and replay: <see cref="StartRecording"/>, <see cref="RunAgents"/>, then <see cref="StopRecording"/> saves a
/// session; <see cref="StartReplayAsync"/> plays one back slowly, narrated: <see cref="CueChanged"/> says which card to
/// show next to which region (see <see cref="TourRegions"/>), and <see cref="ContinueAfterCue"/> plays on.
/// </para>
/// </summary>
public sealed class ObservatoryView : UserControl, IDisposable
{
    static readonly int[] AgentChoices = [1, 4, 16];
    static readonly double[] SpeedChoices = [0.1, 0.25, 0.5, 1];

    readonly SkiaSceneHost _host;
    readonly DispatcherTimer _timer;
    readonly TextBox _endpoint;
    readonly Button _connect, _live, _sim, _gpuPick, _replicas, _run, _stop, _scenario, _external, _record, _replay, _gifButton, _pause, _narrate, _assist;
    GifCapture? _gif;
    SessionPlayer? _gifPlayer;          // the replay the GIF records: another one stops it
    Task _gifSaving = Task.CompletedTask;
    readonly TextBlock _assistLine;
    readonly Button[] _agentButtons, _speedButtons;
    MenuFlyout? _replayMenu;      // the Replay ▾ menu now open, if any
    MenuFlyout? _gpuMenu;         // the card menu now open, if any
    MenuFlyout? _replicaMenu;     // the replicas menu now open, if any
    MenuFlyout? _scenarioMenu;    // the Scenario ▾ menu now open, if any
    readonly TextBlock _status;
    // The local server bar: shown when the host can install and start a server (Tokenpath can).
    readonly SetupStrip? _road;  // the road to a live server: WSL, the GPU, uv, vLLM, the model, the server
    LocalServerState? _lastServer;
    int _agents;
    bool _connecting, _connected, _disposed, _externalOn, _attached, _scenarioPending;
    // The mode last asked for (null = probe): attaching again after a failed connect uses it, not the options' default.
    ObservatoryMode? _mode;
    string _note = "";
    double _speed = 0.25;          // the speed the next replay starts at
    bool _autoStopRecording;       // started with the Record button: it stops by itself after the run

    public ObservatoryView() : this(new ObservatoryOptions()) { }

    public ObservatoryView(ObservatoryOptions options)
    {
        Options = options;
        Hub = new ObservatoryHub();
        Controller = new ObservatoryController(options, Hub);
        Scene = new ObservatoryScene(Hub)
        {
            ReducedMotion = options.ReducedMotion ?? MotionPreference.IsReduced(),
            WeightsBytes = options.Simulation.WeightsBytes,
            KvBytesPerToken = options.Simulation.KvBytesPerToken,
            SizedModel = options.Simulation.Model,
        };
        _agents = AgentChoices.Contains(options.Agents) ? options.Agents : 4;

        _endpoint = new TextBox
        {
            Text = Controller.Endpoint,
            Width = 230,
            PlaceholderText = "http://127.0.0.1:8000",
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTip.SetTip(_endpoint, "The OpenAI-compatible server: vLLM in WSL (Lab 2) or a NIM (Lab 5), for example http://127.0.0.1:8000. Metrics come from /metrics or /v1/metrics.");
        _connect = Btn("Connect", "ghost", "Probe the endpoint: Live if a server answers, otherwise the simulator.");
        _connect.Click += (_, _) => Connect(null);
        _live = Btn("Live", "ghost", "Talk to the real server at the endpoint.");
        _live.Click += (_, _) => Connect(ObservatoryMode.Live);
        _sim = Btn("Simulated", "ghost", SimulatedTip(Controller.SimulatedSpec));
        _sim.Click += (_, _) => Connect(ObservatoryMode.Simulated);
        _gpuPick = Btn("on RTX 3070 ▾", "ghost",
            "Which card the simulator models: your RTX 3070 as measured, or a data-center card. Only the card changes: the model and the fixed cost per step stay the 3070's, and the scheduler takes vLLM's default limits for the card. Picking one starts Simulated on it.");
        _gpuPick.Name = "TourObserveGpu";
        _gpuPick.Click += (_, _) => OpenGpuMenu();
        _replicas = Btn("1 replica ▾", "ghost", ReplicasTip);
        _replicas.Name = "TourObserveReplicas";
        _replicas.Click += (_, _) => OpenReplicaMenu();
        _agentButtons = AgentChoices.Select(n =>
        {
            var b = Btn(n.ToString(System.Globalization.CultureInfo.InvariantCulture), "ghost", n == 1 ? "One agent: the cleanest timeline." : $"{n} agents at once: they share the batch, then queue.");
            b.MinWidth = 38;
            b.Click += (_, _) => { _agents = n; Refresh(); };
            return b;
        }).ToArray();
        _run = Btn("Run agents", "nv", "Start the scripted agents: plan → tool → answer, every call with the same long system prompt.");
        _run.Click += (_, _) => RunSelected();
        _stop = Btn("Stop", "stop", "Cancel the agents: their streams close and the server aborts the requests.");
        _stop.Click += (_, _) => Controller.StopAgents();
        _scenario = Btn("Scenario ▾", "ghost",
            "Scripted Simulated runs of classic situations: KV cache pressure, prefix caching off, one long prompt, a burst. Each opens with a card saying what to watch, then runs on the card picked under on … ▾.");
        _scenario.Name = "TourObserveScenario";
        _scenario.Click += (_, _) => OpenScenarioMenu();
        _external = Btn("Other client: off", "ghost", "Simulated only: keep 8 AIPerf-like requests in flight, so you see traffic that is not ours.");
        _external.Click += (_, _) => ToggleOtherClient();
        _record = Btn("● Record", "ghost", "Record what this page receives (calls, tokens, metrics, GPU numbers), to replay later: slowly, with narration. Press it, then Run agents: it stops by itself 2 s after the run ends.");
        _record.Click += (_, _) => ToggleRecording();
        _replay = Btn("Replay ▾", "ghost", "Play a recorded session back slowly, with narration that explains each moment: the bundled sample, or a session you recorded.");
        _replay.Click += (_, _) => OpenReplayMenu();
        _gifButton = Btn("● GIF", "ghost", "Record this replay's scene as an animated GIF, for a README, a post or a slide. Press it, let the replay play, and it stops by itself at the end (or press it again); pressed after the end, it plays the replay again from the start. Narration cards aren't in the GIF: turn Narrate off to play straight through (a wait for Continue is cut to 3 s). Up to 90 s, pauses included.");
        _gifButton.Click += (_, _) => _ = ToggleGifAsync();
        _speedButtons = SpeedChoices.Select(v =>
        {
            var b = Btn(SpeedLabel(v), "ghost", "");
            b.MinWidth = 38;
            b.Click += (_, _) => SetSpeed(v);
            return b;
        }).ToArray();
        _pause = Btn("Pause", "ghost", "Hold the replay on this frame, or play on.");
        _pause.Click += (_, _) => PauseOrContinue();
        _narrate = Btn("Narrate: off", "ghost", "Explain what happens, card by card, next to the part of the page it is about. A replay narrates by default; Live and Simulated runs when this is on.");
        _narrate.Click += (_, _) => { Controller.Narrate = !Controller.Narrate; Refresh(); };
        _assist = Btn("Assist: off", "ghost",
            "Slow time with explanations: a line under these buttons says what is happening at each moment and why (a queue, a preemption, prefill, decode), and the narration cards show. In Simulated it slows the simulator to ¼×; a replay keeps its speed.");
        _assist.Name = "TourObserveAssist";
        _assist.Click += (_, _) => ToggleAssist();
        _assistLine = new TextBlock
        {
            Foreground = Brush(Palette.Info),
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
            Name = "TourObserveNow",
        };

        _status = new TextBlock
        {
            Foreground = Brush(Palette.Soft),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(4, 0, 0, 0),
        };

        var row = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6, Name = "TourObserveBar" };
        row.Children.Add(Label("Observe", Palette.Nv, 15, FontWeight.SemiBold, new Thickness(0, 0, 10, 0)));
        row.Children.Add(Label("endpoint", Palette.Soft, 12));
        row.Children.Add(_endpoint);
        row.Children.Add(_connect);
        row.Children.Add(Gap());
        row.Children.Add(_live);
        row.Children.Add(_sim);
        row.Children.Add(_gpuPick);
        row.Children.Add(_replicas);
        row.Children.Add(Gap());
        row.Children.Add(Label("agents", Palette.Soft, 12));
        foreach (var b in _agentButtons) row.Children.Add(b);
        row.Children.Add(_run);
        row.Children.Add(_stop);
        row.Children.Add(_scenario);
        row.Children.Add(Gap());
        row.Children.Add(_external);
        row.Children.Add(_record);
        row.Children.Add(Gap());
        row.Children.Add(_replay);
        row.Children.Add(_gifButton);
        foreach (var b in _speedButtons) row.Children.Add(b);
        row.Children.Add(_pause);
        row.Children.Add(_narrate);
        row.Children.Add(_assist);

        if (options.LocalServer is { } local)
        {
            _road = new SetupStrip(local, LiveStep) { Name = "TourRoad" };
            _road.Acted += id => OnRoad(local, id);
        }

        var header = new Border
        {
            Background = Brush(Palette.Panel),
            BorderBrush = Brush(Palette.Line),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 8),
            Child = _road is null
                ? new StackPanel { Spacing = 6, Children = { row, _assistLine, _status } }
                : new StackPanel { Spacing = 6, Children = { row, _assistLine, _road, _status } },
        };

        _host = new SkiaSceneHost(Scene) { Focusable = false };
        _host.PointerMoved += OnPointerMoved;
        _host.PointerExited += (_, _) => { Scene.HoverLayer = -1; Scene.HoverCard = -1; Scene.HoverPoint = new(-1, -1); _host.Poke(); };
        _host.PointerPressed += OnPointerPressed;

        var dock = new DockPanel { Background = Brush(Palette.Bg) };
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);
        dock.Children.Add(_host);
        Content = dock;

        // The controller raises these on background threads: the page hears them on the UI thread, in order.
        Controller.CueChanged += cue => Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            _shownCue = cue;
            CueChanged?.Invoke(cue);
            Refresh();
        });
        Controller.ReplayEnded += () => Dispatcher.UIThread.Post(() => { if (!_disposed) Refresh(); });

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => Refresh();
        Refresh();
    }

    // ---- record, replay, narration (the host's walkthrough overlay draws the cards) ------------------

    /// <summary>
    /// A narration card to show next to its <see cref="ObserveCue.Target"/> region, or null to hide the card. Raised on
    /// the UI thread. A cue with <see cref="ObserveCue.Pause"/> holds the replay until <see cref="ContinueAfterCue"/>.
    /// </summary>
    public event Action<ObserveCue?>? CueChanged;

    /// <summary>The card showing now, if any: the last one <see cref="CueChanged"/> delivered on the UI thread (the
    /// controller's own value can be a moment ahead of it).</summary>
    public ObserveCue? CurrentCue => _shownCue;
    ObserveCue? _shownCue;

    /// <summary>
    /// Also write the card's title and text in the status line under the buttons (default true). A host that draws
    /// the card itself (from <see cref="CueChanged"/>) turns this off so the words don't show twice.
    /// </summary>
    public bool CueInStatusLine { get; set; } = true;

    /// <summary>The user read the card: hide it and play on (the next card may follow at once).</summary>
    public void ContinueAfterCue()
    {
        if (_disposed) return;
        Controller.ContinueAfterCue();
        _shownCue = Controller.CurrentCue; // the card goes now; the event that says so follows
        Refresh();
    }

    /// <summary>Narrate what the page shows now (a replay: on by default; Live and Simulated: off by default).</summary>
    public bool Narrate
    {
        get => Controller.Narrate;
        set { Controller.Narrate = value; if (!value) _shownCue = null; Refresh(); }
    }

    /// <summary>How many agents the next run starts (the lit 1 / 4 / 16 button).</summary>
    public int AgentCount => _agents;

    /// <summary>Select <paramref name="count"/> agents (its button lights up) and run them: the one way to start a run from code.</summary>
    public void RunAgents(int count)
    {
        if (_disposed) return;
        _agents = Math.Clamp(count, 1, 64);
        RunSelected();
    }

    /// <summary>A replay is playing or paused (false once it reached its end, where the page holds the last frame).</summary>
    public bool IsReplaying => Controller.IsReplaying;
    /// <summary>A replay is on the page and has played to its end.</summary>
    public bool IsReplayEnded => Controller.Player is { Ended: true };

    /// <summary>The page shows a replay (playing, paused or at its end) until Live or Simulated is pressed.</summary>
    public bool ShowsReplay => Controller.ReplayActive;

    public bool IsRecording => Controller.IsRecording;

    /// <summary>
    /// Play a session file back at <paramref name="speed"/> (0.25, 0.5 or 1; anything from 0.05 to 8 works). Everything
    /// live stops first; the page says REPLAY. Throws <see cref="InvalidDataException"/> for a file that isn't a session.
    /// </summary>
    public async Task StartReplayAsync(string sessionPath, double speed)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _speed = speed;
        _note = "Loading the session…";
        Refresh();
        try
        {
            // Overtaken by Live or Simulated (or another pick) while the file loaded: what runs now keeps its buttons.
            if (await Controller.StartReplayAsync(sessionPath, speed))
            {
                _connected = false;
                _externalOn = false;
            }
            _note = "";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _note = "Couldn't play that session: " + ex.Message;
            throw;
        }
        finally
        {
            if (!_disposed) Refresh();
        }
    }

    /// <summary>Change the replay's speed while it plays.</summary>
    public void SetReplaySpeed(double speed)
    {
        _speed = speed;
        Controller.SetReplaySpeed(speed);
        Refresh();
    }

    /// <summary>Hold the replay on its frame (true) or play on (false).</summary>
    public void PauseReplay(bool paused)
    {
        Controller.PauseReplay(paused);
        Refresh();
    }

    /// <summary>
    /// Start recording (Live or Simulated, once connected). From code: StartRecording, RunAgents(16), wait until
    /// <c>Controller.AgentsRunning</c> is false plus a second for the last metrics poll, then <see cref="StopRecording"/>.
    /// Throws <see cref="InvalidOperationException"/> when it can't record now (and says why).
    /// </summary>
    public void StartRecording()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Controller.StartRecording();
        _autoStopRecording = false;
        _note = "Recording: run the agents, then stop the recording.";
        Refresh();
    }

    /// <summary>Stop recording and save the session; returns the file's path (null when nothing was being recorded).</summary>
    public string? StopRecording()
    {
        _autoStopRecording = false;
        string? path = Controller.StopRecording();
        if (path is not null) _note = $"Session saved to {path}. Replay ▾ plays it back slowly, with narration.";
        if (!_disposed) Refresh();
        return path;
    }

    void ToggleRecording()
    {
        if (Controller.IsRecording) { SaveRecordingFromButton(); Refresh(); return; }
        try
        {
            Controller.StartRecording();
            _autoStopRecording = true;
            _note = "Recording. Press Run agents: the recording stops by itself 2 s after the run ends (or press Stop recording).";
        }
        catch (InvalidOperationException ex) { _note = ex.Message; }
        Refresh();
    }

    void SaveRecordingFromButton()
    {
        _autoStopRecording = false;
        try
        {
            if (Controller.StopRecording() is { } p) _note = $"Session saved to {p}. Replay ▾ plays it back slowly, with narration.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _note = "Couldn't save the session: " + ex.Message; }
    }

    void PauseOrContinue()
    {
        if (Controller.Player is not { } p) return;
        if (p.Ended)
        {
            if (p.Session.Path is { } path) Guard(() => StartReplayAsync(path, _speed), "play the session again");
            return;
        }
        if (p.CuePaused) { ContinueAfterCue(); return; }
        Controller.PauseReplay(!p.UserPaused);
        Refresh();
    }

    /// <summary>
    /// Replay ▾: a new menu each time, listing the sessions there are now, filled before it opens. (A menu filled in
    /// its Opening event showed up empty: the list it draws is taken before Opening runs.)
    /// </summary>
    void OpenReplayMenu()
    {
        if (_replayMenu is { IsOpen: true } open) { open.Hide(); return; }
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var item in ReplayMenuItems()) menu.Items.Add(item);
        menu.Closed += (_, _) => { if (ReferenceEquals(_replayMenu, menu)) _replayMenu = null; };
        _replayMenu = menu;
        menu.ShowAt(_replay);
    }

    static string SpeedLabel(double v) => v == 0.25 ? "¼×" : v == 0.5 ? "½×" : v == 1 ? "1×" : v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "×";
    static string SpeedWords(double v) => v == 0.25 ? "a quarter" : v == 0.5 ? "half" : v == 0.1 ? "a tenth" : v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "×";

    /// <summary>A replay plays at <paramref name="v"/> of its recorded pace; the simulator runs at it (slow time).</summary>
    public void SetSpeed(double v)
    {
        _speed = v;
        if (Controller.ReplayActive) Controller.SetReplaySpeed(v);
        else Controller.SetSimulatedSpeed(v);
        Refresh();
    }

    /// <summary>Simulated: the AIPerf-like other client on (8 requests in flight) or off.</summary>
    public void ToggleOtherClient()
    {
        _externalOn = !_externalOn;
        Controller.SetExternalLoad(_externalOn ? 8 : 0);
        Refresh();
    }

    /// <summary>Assist on: narration on, the "Now:" line, and slow time (¼×) for the simulator if it ran in real time. Off: back to real time.</summary>
    public void ToggleAssist()
    {
        bool on = !Controller.Assist;
        Controller.Assist = on;
        if (!Controller.ReplayActive)
        {
            if (on && Controller.SimulatedSpeed >= 1) Controller.SetSimulatedSpeed(0.25);
            else if (!on) Controller.SetSimulatedSpeed(1);
        }
        Refresh();
    }

    /// <summary>Scenario ▾: the scenarios in content/observe/scenarios.json, the one running ticked.</summary>
    void OpenScenarioMenu()
    {
        if (_scenarioMenu is { IsOpen: true } open) { open.Hide(); return; }
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var item in ScenarioMenuItems()) menu.Items.Add(item);
        menu.Closed += (_, _) => { if (ReferenceEquals(_scenarioMenu, menu)) _scenarioMenu = null; };
        _scenarioMenu = menu;
        menu.ShowAt(_scenario);
    }

    /// <summary>What Scenario ▾ lists, for tests: "✓ " marks the one running.</summary>
    public IReadOnlyList<string> ScenarioChoices() => ScenarioMenuItems().Select(i => i.Header as string ?? "").ToList();

    List<MenuItem> ScenarioMenuItems()
    {
        var active = Hub.Server.Mode == ObservatoryMode.Simulated ? Controller.ActiveScenario : null;
        return Controller.Scenarios.Select(sc =>
        {
            var mi = new MenuItem { Header = (ReferenceEquals(sc, active) ? "✓ " : "") + sc.Title };
            ToolTip.SetTip(mi, "Changes: " + sc.Setup);
            mi.Click += (_, _) => RunScenario(sc);
            return mi;
        }).ToList();
    }

    /// <summary>Run a scenario: Simulated starts again with its changes, its card shows, and its agents start after a moment.</summary>
    public async void RunScenario(ObserveScenario scenario)
    {
        if (_disposed || _connecting || Controller.AgentsRunning) return;
        _connecting = true;
        _mode = ObservatoryMode.Simulated;
        _note = $"Starting the scenario: {scenario.Title}…";
        _externalOn = false;
        Refresh();
        bool ready = false;
        try
        {
            ready = await Controller.PrepareScenarioAsync(scenario);
            _connected = Controller.HasBackend;
            _note = ready ? $"Scenario: {scenario.Title}. Read the card: its agents start in a moment." : "";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _connected = Controller.HasBackend;
            _note = "Could not start the scenario: " + ex.Message;
        }
        finally
        {
            _connecting = false;
            if (!_disposed) Refresh();
        }
        if (!ready) return;
        // Its card is being read: Run and Other client wait, so the scenario's own traffic starts as written.
        _scenarioPending = true;
        Refresh();
        try { await Task.Delay(Options.ScenarioLead); }
        finally { _scenarioPending = false; }
        if (_disposed || !ReferenceEquals(Controller.ActiveScenario, scenario)) { if (!_disposed) Refresh(); return; }
        _agents = scenario.Agents;
        _note = $"Scenario: {scenario.Title}.";
        var run = Controller.StartScenarioTrafficAsync(scenario);
        Refresh();
        try { if (!await run) _note = ""; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _note = "The scenario stopped: " + ex.Message; }
        if (!_disposed) Refresh();
    }

    /// <summary>The cards Simulated can model, the one in use ticked. Picking one starts Simulated on it.</summary>
    void OpenGpuMenu()
    {
        if (_gpuMenu is { IsOpen: true } open) { open.Hide(); return; }
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var item in GpuMenuItems()) menu.Items.Add(item);
        menu.Closed += (_, _) => { if (ReferenceEquals(_gpuMenu, menu)) _gpuMenu = null; };
        _gpuMenu = menu;
        menu.ShowAt(_gpuPick);
    }

    /// <summary>What the card menu lists, for tests: "✓ " marks the card in use.</summary>
    public IReadOnlyList<string> GpuChoices() => GpuMenuItems().Select(i => i.Header as string ?? "").ToList();

    List<MenuItem> GpuMenuItems()
    {
        var current = Controller.SimulatedCard ?? Options.SimulatedCards.FirstOrDefault();
        var cards = Options.SimulatedCards.ToList();
        // Cards are matched by id: the app rebuilds the list when the card in the PC changes. A card in use that the
        // list no longer has (one you designed, or the PC's previous card) is listed after the rest, no longer "yours".
        if (current is not null && !cards.Any(c => c.Id == current.Id)) cards.Add(current with { Yours = false });
        var items = cards.Select(card =>
        {
            var mi = new MenuItem { Header = (card.Id == current?.Id ? "✓ " : "") + card.MenuLabel };
            ToolTip.SetTip(mi, card.Note);
            mi.Click += (_, _) => PickGpu(card);
            return mi;
        }).ToList();
        var design = new MenuItem { Header = "Design an imaginary card…" };
        ToolTip.SetTip(design, "Set a card's bandwidth, memory and compute, see what the simulator predicts, and run the agents on it.");
        design.Click += (_, _) => Dispatcher.UIThread.Post(() => OpenCardDesigner());
        items.Add(design);
        return items;
    }

    Flyout? _designer;

    /// <summary>Opens the imaginary-card designer under the card button, starting from the card in use.</summary>
    public ImaginaryCardPanel? OpenCardDesigner()
    {
        if (_disposed) return null;
        var start = (Controller.SimulatedCard ?? Options.SimulatedCards.FirstOrDefault())?.Spec ?? new SimSpec();
        var panel = new ImaginaryCardPanel(start, Options.SimulatedCards.FirstOrDefault()?.Spec ?? new SimSpec());
        var flyout = new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedLeft };
        panel.Chosen += card =>
        {
            if (PickGpu(card)) flyout.Hide();
            else panel.ShowNote("Stop the agents first: the card changes only while nothing runs.");
        };
        panel.Cancelled += () => flyout.Hide();
        flyout.Closed += (_, _) => { if (ReferenceEquals(_designer, flyout)) _designer = null; };
        _designer = flyout;
        flyout.ShowAt(_gpuPick);
        return panel;
    }

    /// <summary>
    /// Model <paramref name="card"/>: Simulated starts again on it (a replay ends). False, and nothing changes, while
    /// agents run or a Connect is under way.
    /// </summary>
    public bool PickGpu(SimCard card)
    {
        if (_disposed || _connecting || Controller.AgentsRunning) return false;
        Controller.SelectSimulatedCard(card);
        Connect(ObservatoryMode.Simulated);
        return true;
    }

    const string ReplicasTip = "Simulated only: one engine, or two replicas behind a router, as in Lab 7. Round-robin sends each request to the next replica in turn; KV-aware routing sends it to the replica whose cache already holds the start of its prompt. Picking one starts Simulated again.";

    /// <summary>One replica, or two behind a router: the replicas menu, the one in use ticked.</summary>
    void OpenReplicaMenu()
    {
        if (_replicaMenu is { IsOpen: true } open) { open.Hide(); return; }
        var menu = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedLeft };
        foreach (var item in ReplicaMenuItems()) menu.Items.Add(item);
        menu.Closed += (_, _) => { if (ReferenceEquals(_replicaMenu, menu)) _replicaMenu = null; };
        _replicaMenu = menu;
        menu.ShowAt(_replicas);
    }

    /// <summary>What the replicas menu lists, for tests: "✓ " marks the choice in use.</summary>
    public IReadOnlyList<string> ReplicaChoices() => ReplicaMenuItems().Select(i => i.Header as string ?? "").ToList();

    static readonly (int Replicas, SimRouting Routing, string Label, string Tip)[] ReplicaOptions =
    [
        (1, SimRouting.RoundRobin, "One replica", "One engine on one card: every request shares its batch and its KV cache."),
        (2, SimRouting.RoundRobin, "Two replicas · round-robin", "Two engines, each on its own card with its own KV cache. The router sends each request to the next replica in turn, whatever their caches hold."),
        (2, SimRouting.KvAware, "Two replicas · KV-aware routing", "Two engines, each on its own card with its own KV cache. The router sends each request to the replica that already caches the longest start of its prompt (the less busy one on a tie), unless that one is far busier."),
    ];

    /// <summary>The replicas and policy in use: the simulator's while Simulated runs, else the next start's.</summary>
    (int Replicas, SimRouting Routing) ReplicasInUse() =>
        Controller.Simulator is { } sim && Hub.Server.Mode == ObservatoryMode.Simulated
            ? (sim.Replicas, sim.Routing)
            : (Controller.SimulatedReplicas, Controller.SimulatedRouting);

    List<MenuItem> ReplicaMenuItems()
    {
        var (n, routing) = ReplicasInUse();
        return ReplicaOptions.Select(o =>
        {
            bool on = o.Replicas == n && (n == 1 || o.Routing == routing);
            var mi = new MenuItem { Header = (on ? "✓ " : "") + o.Label };
            ToolTip.SetTip(mi, o.Tip);
            mi.Click += (_, _) => PickReplicas(o.Replicas, o.Routing);
            return mi;
        }).ToList();
    }

    /// <summary>
    /// Simulate one replica, or two behind a router with <paramref name="routing"/>: Simulated starts again with them
    /// (a scenario or a replay ends). False, and nothing changes, while agents run or a Connect is under way.
    /// </summary>
    public bool PickReplicas(int replicas, SimRouting routing)
    {
        if (_disposed || _connecting || Controller.AgentsRunning) return false;
        Controller.SelectSimulatedReplicas(replicas, routing);
        Connect(ObservatoryMode.Simulated);
        return true;
    }

    static string ReplicasLabel(int replicas, SimRouting routing) =>
        replicas <= 1 ? "1 replica ▾" : routing == SimRouting.KvAware ? "2 replicas · KV-aware ▾" : "2 replicas · round-robin ▾";

    static string ShortGpu(string name) => System.Text.RegularExpressions.Regex.Replace(name, @"^(NVIDIA\s+)?(GeForce\s+)?", "");

    /// <summary>The card button's name for a card: an imaginary one briefly, with its numbers in the tooltip, so the
    /// header keeps its rows at 1280×800.</summary>
    static string ButtonGpu(SimSpec s) => s.Imaginary ? "Imaginary" : ShortGpu(s.GpuName);

    static string SimulatedTip(SimSpec s, int replicas = 1) => string.Create(System.Globalization.CultureInfo.InvariantCulture,
        $"No server: a model of {(replicas > 1 ? "two vLLM replicas, behind a router, each" : "one vLLM replica")} of {s.Model.Split('/')[^1]} on {(s.Imaginary ? "" : "the ")}{ShortGpu(s.GpuName)} ({s.WeightsBytes / 1e9:0.0} GB weights, {s.BandwidthBytesPerSecond / 1e9:#,0} GB/s, {s.KvCapacityTokens:#,0} KV tokens).");

    /// <summary>What Replay ▾ lists: this session again (in a replay), the bundled sample, then the recordings, newest first.</summary>
    public IReadOnlyList<string> ReplayChoices() =>
        ReplayMenuItems().Select(i => i.Header as string ?? "").ToList();

    List<MenuItem> ReplayMenuItems()
    {
        var items = new List<MenuItem>();
        if (Controller.Player?.Session.Path is { } current) Add("↻ This session again, from the start", current);
        var list = Controller.ListSessions(15);
        foreach (var s in list) Add(s.Label, s.Path);
        if (list.Count == 0)
            items.Add(new MenuItem
            {
                Header = Controller.SessionsFolder is null ? "No sessions: recording is off on this page" : "No sessions yet: press ● Record, then Run agents",
                IsEnabled = false,
            });
        var compare = new MenuItem { Header = "Compare two runs…", IsEnabled = list.Count >= 2 };
        ToolTip.SetTip(compare, list.Count >= 2
            ? "Two recordings on the same charts, with what differs in plain words: one user against sixteen, prefix caching off against on."
            : "Record a second run first: comparing needs two sessions.");
        compare.Click += (_, _) => Dispatcher.UIThread.Post(() => OpenCompare());
        items.Add(compare);
        return items;

        void Add(string header, string path)
        {
            var mi = new MenuItem { Header = header };
            mi.Click += (_, _) => Guard(() => StartReplayAsync(path, _speed), "play the session");
            items.Add(mi);
        }
    }

    /// <summary>Opens "Compare two runs" in its own window: A is the first session listed (the sample), B your newest
    /// recording (the next one listed, a story, when you have none).</summary>
    public CompareRunsView? OpenCompare()
    {
        var list = Controller.ListSessions(30);
        if (list.Count < 2 || _disposed) return null;
        int b = 1;
        while (b < list.Count - 1 && list[b].Bundled) b++;
        if (list[b].Bundled) b = 1;
        var view = new CompareRunsView(list, 0, b);
        var window = new Window { Title = "Compare two runs", Width = 1180, Height = 900, Content = view };
        if (TopLevel.GetTopLevel(this) is Window owner) window.Show(owner); else window.Show();
        return view;
    }

    public ObservatoryOptions Options { get; }

    /// <summary>The state the page draws: server info, metrics, lanes, spans. Thread-safe to read.</summary>
    public ObservatoryHub Hub { get; }

    /// <summary>Connect, switch Live/Simulated, run and stop the agents from code (the header buttons call these).</summary>
    public ObservatoryController Controller { get; }

    /// <summary>The Skia scene (render-thread state); exposed for headless snapshots.</summary>
    public ObservatoryScene Scene { get; }

    /// <summary>Where the scene draws its parts, in this view's coordinates: the docs' screenshots mark them (the scene
    /// is drawn in Skia, so its parts aren't controls with bounds of their own).</summary>
    public IReadOnlyList<(string Name, Rect Box)> TourRegions()
    {
        var list = new List<(string, Rect)>();
        if (Scene.Layout is not { } L || _host.TranslatePoint(new Point(0, 0), this) is not Point o) return list;
        void Add(string name, SKRect r) { if (r.Width > 0 && r.Height > 0) list.Add((name, new Rect(o.X + r.Left, o.Y + r.Top, r.Width, r.Height))); }
        Add("TourBanner", L.Banner);
        Add("TourAgentPane", L.Left);
        Add("TourStack", L.Stack);
        Add("TourEngine", L.EngineArea);
        Add("TourGpuMemory", L.MemoryBar);
        Add("TourMetrics", L.Strip);
        // Finer parts, for narration cards and walkthrough stops that point at one thing. The names are written out
        // (they are ObserveRegions' names; a test checks they agree) so the app's walkthrough check finds them here.
        Add("TourLanes", L.LanesArea);
        Add("TourTranscript", L.TextBox);           // empty (so absent) when the window is too small for it
        Add("TourSpans", L.Waterfall);
        Add("TourSplit", L.Split);
        // With two replicas a card about "the queue" or "the KV cache" speaks of both (its numbers are sums, or the
        // fuller cache), so it frames the engine, not replica 1's part alone.
        bool two = L.Replicas > 1;
        Add("TourQueue", two ? L.EngineArea : L.QueueBox);
        Add("TourBatch", two ? L.EngineArea : L.SlotGrid);
        Add("TourKvMeter", two ? L.EngineArea : new SKRect(L.KvMeter.Left, L.KvMeter.Top - 3, L.KvMeter.Right, MathF.Min(L.KvMeter.Bottom + 16, L.Slabs[3].Bottom)));
        Add("TourEngineNumbers", L.LabelZones[3]);
        Add("TourGpu", L.Slabs[7]);
        Add("TourCardTokens", L.Cards[0]);
        Add("TourCardRequests", L.Cards[1]);
        Add("TourCardKv", L.Cards[2]);
        Add("TourCardTtft", L.Cards[3]);
        Add("TourCardPrefix", L.Cards[4]);
        return list;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_disposed) return;
        _attached = true;
        _timer.Start();
        // Coming back: resume what was paused (a run, or a replay, kept its place); connect only if nothing is up.
        if (!_connecting && !((_connected || Controller.ReplayActive) && Controller.Resume()))
        {
            _connected = false;
            Connect(_mode ?? Options.Mode);
        }
        if (Options.LocalServer is { State: LocalServerState.Checking or LocalServerState.Stopped or LocalServerState.NotInstalled or LocalServerState.ModelMissing } ls)
            Guard(ls.CheckAsync, "check the local server");
    }

    /// <summary>
    /// Runs a button's async work and turns any failure into a note on the status line: an exception thrown from an
    /// async void handler would otherwise take the app down.
    /// </summary>
    async void Guard(Func<Task> action, string what)
    {
        try
        {
            Refresh();
            await action();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _note = $"Couldn't {what}: {ex.Message}"; }
        if (!_disposed) Refresh();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        _timer.Stop();
        _replayMenu?.Hide();
        // Pause the poller and nvidia-smi; the backend and a running batch stay, so coming back resumes them.
        if (!_disposed) Controller.Suspend();
        base.OnDetachedFromVisualTree(e);
    }

    async void Connect(ObservatoryMode? mode, string? afterNote = null)
    {
        if (_disposed || _connecting) return;
        if (mode == ObservatoryMode.Replay) mode = null;     // a replay is started with a session, not connected to
        _connecting = true;
        _mode = mode;
        _note = mode == ObservatoryMode.Simulated ? "Starting the simulator…" : $"Looking for a server at {_endpoint.Text}…";
        _externalOn = false;
        Refresh();
        try
        {
            await Controller.ConnectAsync(_endpoint.Text, mode);
            // A Connect overtaken by leaving the page returns without a backend: attaching again connects,
            // or, if the page is already back, connect again now.
            _connected = Controller.HasBackend;
            if (!_connected && !_disposed && _attached && !Controller.ReplayActive)
                Dispatcher.UIThread.Post(() => Connect(mode, afterNote));
            if (_connected) _endpoint.Text = Controller.Endpoint;
            _note = afterNote ?? "";
            // Asked for Live, got the simulator: say what to do instead of leaving a quiet badge.
            if (mode == ObservatoryMode.Live && Hub.Server.Mode == ObservatoryMode.Simulated)
                _note = Options.LocalServer is null
                    ? $"Nothing answered at {_endpoint.Text}: start a vLLM or NIM server there, then press Live."
                    : $"Nothing answered at {_endpoint.Text}. Follow the Road to Live above to start vLLM: Observe switches to Live by itself once it answers.";
        }
        catch (ArgumentException ex)
        {
            // Not an address (nothing changed): keep what is running and say what to type.
            _note = ex.Message.Split(" (Parameter", 2)[0];
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _connected = Controller.HasBackend;
            _note = "Could not connect: " + ex.Message;
        }
        finally
        {
            _connecting = false;
            if (!_disposed) Refresh();
        }
    }

    async void RunSelected()
    {
        if (_disposed || Controller.AgentsRunning || !_connected || Controller.ReplayActive) return;
        Scene.SelectedAgent = 0;
        _note = "";
        var task = Controller.RunAgentsAsync(_agents);
        Refresh();
        try { await task; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _note = "The run failed: " + ex.Message; }
        if (!_disposed) Refresh();
    }

    void Refresh()
    {
        if (_disposed) return;
        var server = Hub.Server;
        var player = Controller.Player;
        bool replay = player is not null;
        bool sim = server.Mode == ObservatoryMode.Simulated && _connected && !replay;
        bool live = server.Mode == ObservatoryMode.Live && _connected && !replay;
        bool running = Controller.AgentsRunning;
        bool recording = Controller.IsRecording;
        // A Live server that stopped answering (the poller saw it): no new runs until it answers again.
        bool offline = live && !server.Connected && !server.Connecting;
        SetAccent(_live, live);
        SetAccent(_sim, sim);
        // A replay shows the run it plays (16 agents), not the choice for the next run.
        int lit = replay && player!.Session.Header.Agents > 0 ? player.Session.Header.Agents : _agents;
        for (int i = 0; i < _agentButtons.Length; i++) SetAccent(_agentButtons[i], AgentChoices[i] == lit);
        // Live, Simulated and Connect also leave a replay.
        _connect.IsEnabled = !_connecting && !running;
        _live.IsEnabled = !_connecting && !running;
        _sim.IsEnabled = !_connecting && !running;
        ToolTip.SetTip(_sim, SimulatedTip(Controller.SimulatedSpec, Controller.SimulatedReplicas));
        _gpuPick.IsVisible = Options.SimulatedCards.Count > 1;
        _gpuPick.IsEnabled = !_connecting && !running;
        _gpuPick.Content = "on " + ButtonGpu(Controller.SimulatedSpec) + " ▾";
        // Replicas belong to the simulator: shown in Simulated, where a scenario may have set them.
        var (replicas, routing) = ReplicasInUse();
        _replicas.IsVisible = sim;
        _replicas.IsEnabled = !_connecting && !running && !_scenarioPending;
        _replicas.Content = ReplicasLabel(replicas, routing);
        ToolTip.SetTip(_gpuPick, "The card Simulated models: " + Controller.SimulatedSpec.GpuName + ". Pick another, or design an imaginary one.");
        _run.IsEnabled = _connected && !offline && !_connecting && !running && !replay && !_scenarioPending;
        ToolTip.SetTip(_run, replay
            ? "A replay only plays back what was recorded: press Live or Simulated to run agents."
            : offline
            ? "The server is not answering: start it again (Observe goes back to Live by itself), or press Simulated."
            : "Start the scripted agents: plan → tool → answer, every call with the same long system prompt.");
        _stop.IsEnabled = running;
        _scenario.IsVisible = Controller.Scenarios.Count > 0;
        _scenario.IsEnabled = !_connecting && !running && !_scenarioPending;
        SetAccent(_scenario, sim && Controller.ActiveScenario is not null);
        _external.IsVisible = sim;
        _external.IsEnabled = !_scenarioPending && !(Controller.ActiveScenario is { OtherClient: > 0 } && running);
        _external.Content = Controller.ActiveScenario is { OtherClient: > 0 } sc && running ? $"Other client: {sc.OtherClient} (scenario)"
            : _externalOn ? "Other client: 8 in flight" : "Other client: off";
        SetAccent(_external, _externalOn);

        // Record: in Live or Simulated, once connected; it saves when pressed again, or by itself after the run.
        if (_autoStopRecording && recording && Hub.Recorder is { Batches: > 0 } && !Hub.BatchRunning && !running
            && Hub.BatchFinishedAt is double ended && Hub.Now - ended > 2.0)
        {
            SaveRecordingFromButton();
            recording = Controller.IsRecording;
        }
        _record.IsVisible = !replay;
        _record.IsEnabled = recording || ((live || sim) && !offline && !_connecting && Controller.SessionsFolder is not null);
        _record.Content = recording && Hub.RecordingSince is double since
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"■ Stop recording · {Math.Max(0, Hub.Now - since):0} s")
            : "● Record";
        _record.Classes.Set("stop", recording);
        _record.Classes.Set("ghost", !recording);
        if (Controller.SessionsFolder is null) ToolTip.SetTip(_record, "Recording is off: this page has no sessions folder.");

        _replay.IsEnabled = !_connecting && !running;
        // GIF: only while a replay is on screen; it stops by itself when the replay ends or the page leaves it.
        if (_gif is { Running: true } && (!replay || player!.Ended || !ReferenceEquals(player, _gifPlayer))) StopGif();
        _gifButton.IsVisible = replay && Controller.SessionsFolder is not null;
        _gifButton.Content = _gif is { Running: true } g
            ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"■ Stop GIF · {g.Seconds:0} s")
            : "● GIF";
        _gifButton.Classes.Set("stop", _gif is { Running: true });
        _gifButton.Classes.Set("ghost", _gif is not { Running: true });
        // Speed: a replay's pace, or slow time for the simulator. A live server runs in real time.
        double shownSpeed = player?.Speed ?? (sim ? Controller.SimulatedSpeed : _speed);
        for (int i = 0; i < _speedButtons.Length; i++)
        {
            double v = SpeedChoices[i];
            _speedButtons[i].IsVisible = replay || sim;
            SetAccent(_speedButtons[i], Math.Abs(shownSpeed - v) < 1e-6);
            ToolTip.SetTip(_speedButtons[i], replay
                ? (v == 1 ? "Play at the recorded pace." : $"Play at {SpeedWords(v)} of the recorded pace: every duration shown stays the recorded one.")
                : (v == 1 ? "The simulator in real time." : $"Slow time: the simulator runs at {SpeedWords(v)} of real time. Every duration and rate shown is in simulated seconds."));
        }
        _assist.IsVisible = replay || sim;
        _assist.Content = Controller.Assist ? "Assist: on" : "Assist: off";
        SetAccent(_assist, Controller.Assist);
        string? now = Controller.Assist && (replay || sim) ? Controller.AssistText : null;
        _assistLine.IsVisible = now is not null;
        if (now is not null) _assistLine.Text = "Now: " + now;
        _pause.IsVisible = replay;
        if (player is not null)
        {
            _pause.Content = player.Ended ? "↻ Replay again" : player.CuePaused || player.UserPaused ? "Continue ▸" : "Pause";
            SetAccent(_pause, player.Ended || player.CuePaused);
        }
        var script = Controller.Narration;
        _narrate.IsEnabled = script is not null;
        _narrate.Content = Controller.Narrate && script is not null ? "Narrate: on" : "Narrate: off";
        SetAccent(_narrate, Controller.Narrate && script is not null);
        if (script is null) ToolTip.SetTip(_narrate, Controller.NarrationError ?? "No narration file.");
        if (_road is not null) _road.IsVisible = !replay;

        RefreshServer(live);

        string text = _note;
        if (offline && !running) text = server.Message;
        // The card's words, for a host that draws no card of its own.
        if (text.Length == 0 && CueInStatusLine && Controller.CurrentCue is { } cue) text = $"▸ {cue.Title}: {cue.Text}";
        if (text.Length == 0 && player is not null)
            text = player.Ended
                ? "End of the recording. ↻ Replay again, pick another session under Replay ▾, or press Live or Simulated to leave the replay."
                : Controller.Story is { } story
                    ? $"Story: {story.Title}, at {ObservatoryPainter.SpeedText(player.Speed)}. {story.About}"
                    : $"Replaying {player.Session.Header.Describe()} at {ObservatoryPainter.SpeedText(player.Speed)}. Click a lane to follow that agent; Pause holds the frame.";
        if (text.Length == 0)
        {
            if (running) text = $"Running {Hub.Lanes.Count} scripted agent{(Hub.Lanes.Count == 1 ? "" : "s")}: watch the requests go down, wait or join the batch, and the tokens come back up. Click a lane to follow that agent.";
            else if (Hub.LastTracePath is { } p) text = p.StartsWith("trace not written", StringComparison.Ordinal) ? p : "Trace of the last run: " + p;
            else if (Options.TraceFolder is null) text = "No trace folder set: runs are kept in memory only.";
            else text = "Pick 1, 4 or 16 agents and press Run agents. Hover a layer or a chart to see what it does.";
        }
        _status.Text = text;
    }

    void RefreshServer(bool live)
    {
        if (Options.LocalServer is not { } ls) return;
        var st = ls.State;
        _road?.Refresh();

        var before = _lastServer;
        _lastServer = st;
        // A replay stays until the user leaves it: a server coming up or going away doesn't switch the page.
        if (before is null || before == st || _connecting || Controller.ReplayActive) return;
        // The server just came up (ours or another lab's): switch to it.
        if (st is LocalServerState.Ready or LocalServerState.OtherRunning && !live)
        {
            if (st == LocalServerState.Ready) _endpoint.Text = ls.Endpoint;
            Connect(ObservatoryMode.Live);
        }
        // It went away while we were watching it: say so, and fall back to the simulator.
        else if (before is LocalServerState.Ready or LocalServerState.OtherRunning && st is not (LocalServerState.Ready or LocalServerState.OtherRunning) && live)
        {
            Controller.StopAgents();
            Connect(null, "The server stopped, so Observe is showing the simulator. Start it again to go back to Live.");
        }
    }

    /// <summary>The Road to Live's last step, which only this page knows: is it watching the server live?</summary>
    SetupStep LiveStep()
    {
        if (Controller.ReplayActive)
            return new("live", "Live", SetupState.Waiting, "Showing a recorded session (a replay). Press Live to watch the server again.");
        var server = Hub.Server;
        bool live = server.Mode == ObservatoryMode.Live && _connected;
        if (_connecting || (live && server.Connecting))
            return new("live", "Live", SetupState.Checking, $"Connecting to {_endpoint.Text}…");
        if (live && server.Connected)
            return new("live", "Live", SetupState.Done, $"Watching {server.Endpoint} live. Run 16 agents to see the queue form.");
        if (live)
            return new("live", "Live", SetupState.Problem, server.Message) { Action = "Watch live" };
        if (Options.LocalServer?.State is LocalServerState.Ready or LocalServerState.OtherRunning)
            return new("live", "Live", SetupState.ToDo, "The server is answering, but Observe is showing the simulator.") { Action = "Watch live" };
        return new("live", "Live", SetupState.Waiting, "After the server: Observe switches to Live by itself when it answers. Until then it shows the simulator.");
    }

    void OnRoad(ILocalServer ls, string id)
    {
        switch (id)
        {
            case "live":
                if (ls.State == LocalServerState.Ready) _endpoint.Text = ls.Endpoint;
                Connect(ObservatoryMode.Live);
                break;
            case "stop": Guard(ls.StopAsync, "stop the server"); break;
            case "check" or "wsl" or "boot" or "gpu": Guard(ls.CheckAsync, "check again"); break;
            default: _note = ""; ls.Act(id); Refresh(); break;
        }
    }

    void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        var p = e.GetPosition(_host);
        var layout = Scene.Layout;
        if (layout is null) return;
        float x = (float)p.X, y = (float)p.Y;
        int layer = layout.LayerAt(x, y);
        int card = layer >= 0 ? -1 : layout.CardAt(x, y);
        int lane = layout.LaneAt(x, y);
        Scene.HoverLayer = layer;
        Scene.HoverCard = card;
        Scene.HoverPoint = layer >= 0 || card >= 0 ? new Vector2(x, y) : new Vector2(-1, -1);
        _host.Cursor = lane >= 0 && lane < Hub.Lanes.Count ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
        _host.Poke();
    }

    void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var p = e.GetPosition(_host);
        if (Scene.Layout?.LaneAt((float)p.X, (float)p.Y) is int lane and >= 0 && lane < Hub.Lanes.Count)
        {
            Scene.SelectedAgent = lane;
            _host.Poke();
        }
    }

    /// <summary>The GIF being recorded, if any.</summary>
    public GifCapture? GifRecording => _gif;

    /// <summary>Starts recording the replay on screen as a GIF in the sessions folder's gifs/, or stops and saves it.</summary>
    public async Task ToggleGifAsync()
    {
        if (_gif is { Running: true }) { StopGif(); await _gifSaving; return; }
        if (Controller.Player is not { } player || Controller.SessionsFolder is not { } folder) return;
        // After the end there's nothing left to record: play it again from the start, at the same speed.
        if (player.Ended && player.Session.Path is { Length: > 0 } again)
        {
            await StartReplayAsync(again, player.Speed);
            if (Controller.Player is not { Ended: false } fresh) return;
            player = fresh;
        }
        string name = player.Session.Path is { Length: > 0 } sp ? System.IO.Path.GetFileNameWithoutExtension(sp) : "replay";
        string path = GifCapture.NewPath(System.IO.Path.Combine(folder, "gifs"), name, DateTime.Now);
        var gif = new GifCapture(_host, path);     // the scene, without the toolbar
        gif.LimitReached += StopGif;
        gif.Failed += StopGif;
        try
        {
            gif.Start();
            _gif = gif;
            _gifPlayer = player;
            _note = "Recording a GIF of the replay: it stops by itself at the end.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            gif.Dispose();
            _note = "Couldn't record a GIF: " + ex.Message;
        }
        Refresh();
    }

    /// <summary>Finishing the last GIF: done when its file is written (or its error shown).</summary>
    public Task GifSaving => _gifSaving;

    void StopGif()
    {
        if (_gif is not { } gif) return;
        _gif = null;
        _gifPlayer = null;
        _note = "Saving the GIF…";
        _gifSaving = SaveGifAsync(gif);
        if (!_disposed) Refresh();
    }

    async Task SaveGifAsync(GifCapture gif)
    {
        try
        {
            var saved = await gif.StopAsync();
            _note = saved is { } s
                ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"GIF saved to {s.Path} ({s.Frames} frames, {gif.Seconds:0} s).")
                : "The GIF had no frames, so nothing was saved.";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { _note = "Couldn't save the GIF: " + ex.Message; }
        if (!_disposed) Refresh();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _gif?.Dispose();
        _timer.Stop();
        Controller.Dispose();
        _host.DisposeScene();
    }

    // ---- small UI helpers --------------------------------------------------------------------------

    static Button Btn(string text, string cls, string tip)
    {
        var b = new Button { Content = text, VerticalAlignment = VerticalAlignment.Center };
        b.Classes.Add(cls);
        ToolTip.SetTip(b, tip);
        return b;
    }

    static void SetAccent(Button b, bool on)
    {
        b.Classes.Set("nv", on);
        b.Classes.Set("ghost", !on);
    }

    static TextBlock Label(string text, SKColor color, double size, FontWeight weight = FontWeight.Normal, Thickness? margin = null) => new()
    {
        Text = text,
        Foreground = Brush(color),
        FontSize = size,
        FontWeight = weight,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = margin ?? new Thickness(4, 0, 0, 0),
    };

    static Control Gap() => new Border { Width = 1, Height = 22, Background = Brush(Palette.Line), Margin = new Thickness(6, 0), VerticalAlignment = VerticalAlignment.Center };

    static IBrush Brush(SKColor c) => new SolidColorBrush(Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue));
}
