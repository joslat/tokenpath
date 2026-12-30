using InferenceLabs.Observatory.Model;

namespace InferenceLabs.Observatory.Replay;

/// <summary>
/// Feeds a recorded session back into a hub at a chosen speed. The hub's clock runs at that speed, so every span,
/// duration and rate keeps its recorded value while things happen more slowly on screen; each event is applied at its
/// recorded time (request ids remapped to the hub's own). An idle lead-in before the first run is skipped. At the end
/// the clock stops and the page holds the last frame. Nothing else may write to the hub meanwhile (it is sealed).
/// </summary>
public sealed class SessionPlayer : IDisposable
{
    /// <summary>Seconds of the recording kept before the first run starts and after the last one ends.</summary>
    public const double LeadIn = 1.0, Tail = 2.5;

    readonly ObservatoryHub _hub;
    readonly Dictionary<long, long> _ids = new();
    readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Lock _lock = new();
    Thread? _thread;
    volatile bool _stop;
    bool _userPaused, _cuePaused, _hostPaused, _ended;
    double _base;
    int _applied, _ignored;

    public SessionPlayer(ObservatoryHub hub, ObserveSession session, double speed = 0.25)
    {
        _hub = hub;
        Session = session;
        Speed = speed;
        var events = session.Events;
        double first = events.Count > 0 ? events.Min(e => e.T) : 0;
        double last = events.Count > 0 ? events.Max(e => e.T) : 0;
        // Skip the quiet time before the first run (the recording may have started well before Run agents).
        var firstBatch = events.OfType<BatchStartEvent>().FirstOrDefault();
        Start = firstBatch is null ? Math.Min(0, first) : Math.Max(Math.Min(0, first), firstBatch.T - LeadIn);
        // And after the last run: a little of the tail shows the last metrics polls.
        var lastEnd = events.OfType<BatchEndEvent>().LastOrDefault();
        double end = lastEnd is null ? last : Math.Min(last, lastEnd.T + Tail);
        if (lastEnd is not null && events.OfType<BatchStartEvent>().LastOrDefault() is { } lb && lb.T > lastEnd.T) end = last;   // a run still going when it stopped
        End = Math.Max(Start, end);
    }

    public ObserveSession Session { get; }
    /// <summary>Recorded time (session seconds) the replay starts at, after the skipped lead-in.</summary>
    public double Start { get; }
    /// <summary>Recorded time it ends at.</summary>
    public double End { get; }
    public double Duration => End - Start;

    /// <summary>Recorded seconds per wall second (0.25 = a quarter of the recorded pace).</summary>
    public double Speed
    {
        get;
        set
        {
            field = Math.Clamp(double.IsFinite(value) ? value : 1, HubClock.MinSpeed, HubClock.MaxSpeed);
            if (_thread is not null) _hub.Clock.Speed = field;
        }
    }

    /// <summary>Events applied, and events skipped because they named a request the replay never saw start.</summary>
    public int Applied => Volatile.Read(ref _applied);
    public int Ignored => Volatile.Read(ref _ignored);

    public bool Started => _thread is not null;
    public bool Ended { get { lock (_lock) return _ended; } }
    /// <summary>Started, not stopped and not at the end yet (it may be paused).</summary>
    public bool IsPlaying => _thread is not null && !_stop && !Ended;

    /// <summary>Completes when the replay reaches its end or is stopped.</summary>
    public Task Completion => _done.Task;

    /// <summary>Raised on the player's thread when the last event has played.</summary>
    public event Action? Finished;

    /// <summary>Called on the player's thread after each group of events it applied (narration reads the hub then).</summary>
    public Action? AfterApply { get; set; }

    /// <summary>Recorded seconds played so far.</summary>
    public double Position => Math.Clamp(_hub.Now - _base, 0, Duration);

    public bool UserPaused { get { lock (_lock) return _userPaused; } set { lock (_lock) { _userPaused = value; Apply(); } } }
    /// <summary>A narration card holds the replay until the user continues.</summary>
    public bool CuePaused { get { lock (_lock) return _cuePaused; } set { lock (_lock) { _cuePaused = value; Apply(); } } }
    /// <summary>The page is not shown (the host pauses the replay meanwhile).</summary>
    public bool HostPaused { get { lock (_lock) return _hostPaused; } set { lock (_lock) { _hostPaused = value; Apply(); } } }

    // Under _lock.
    void Apply()
    {
        if (_thread is null) return;
        _hub.Clock.Paused = _userPaused || _cuePaused || _hostPaused || _ended;
        if (_hub.Replay is { } info)
            _hub.SetReplayInfo(info with { Ended = _ended, UserPaused = _userPaused, WaitingForCue = _cuePaused });
    }

    /// <summary>
    /// Resets the hub for the replay, shows the recorded server and starts playing. <paramref name="ready"/> runs once
    /// the hub is reset and before the first recorded event plays: Observe resets its narration there, so a run that
    /// starts at once in the recording can't already be behind it.
    /// </summary>
    public void Begin(Action? ready = null)
    {
        if (_thread is not null) throw new InvalidOperationException("This replay already started.");
        var h = Session.Header;
        _hub.Clock.Speed = Speed;
        _hub.Clock.Paused = false;
        _base = _hub.Now;
        var first = Session.Events.OfType<ServerEvent>().FirstOrDefault()?.Server;
        var server = AsReplay(first ?? new ServerInfo { Model = h.Model, Kind = h.Server, Connected = true, Mode = h.Mode });
        _hub.BeginReplay(server, new ReplayInfo
        {
            Title = h.Describe(),
            Path = Session.Path,
            RecordedMode = h.Mode,
            RecordedAt = h.RecordedAt,
            Gpu = h.Gpu,
            Base = _base,
            Duration = Duration,
            RecordedStart = Start,
        });
        ready?.Invoke();
        _thread = new Thread(Run) { IsBackground = true, Name = "Observatory replay" };
        _thread.Start();
    }

    ServerInfo AsReplay(ServerInfo s) => s with
    {
        Mode = ObservatoryMode.Replay,
        RecordedMode = s.Mode == ObservatoryMode.Replay ? s.RecordedMode : s.Mode,
    };

    double At(double t) => _base + (t - Start);

    void Run()
    {
        _hub.EnterReplayWriter();
        try
        {
            var events = Session.Events;
            int i = 0;
            while (!_stop)
            {
                double pos = _hub.Now - _base;
                bool any = false;
                while (i < events.Count && events[i].T - Start <= pos)
                {
                    if (events[i].T <= End) { Play(events[i]); any = true; }
                    i++;
                }
                if (any) AfterApply?.Invoke();
                if (i >= events.Count && pos >= Duration) break;
                double next = i < events.Count ? Math.Min(events[i].T - Start, Duration) : Duration;
                double rate = _hub.Clock.Rate;
                double wait = rate > 0 ? (next - pos) / rate : 0.02;
                Thread.Sleep(TimeSpan.FromSeconds(Math.Clamp(wait, 0.001, 0.01)));
            }
            if (!_stop)
            {
                lock (_lock) { _ended = true; Apply(); }
                AfterApply?.Invoke();
                Finished?.Invoke();
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // A broken event must not take the app down: the replay just stops where it was.
            System.Diagnostics.Trace.TraceError("Observatory replay stopped: " + e);
            lock (_lock) { _ended = true; Apply(); }
        }
        finally
        {
            ObservatoryHub.LeaveReplayWriter();
            _done.TrySetResult();
        }
    }

    void Play(SessionEvent e)
    {
        double at = At(e.T);
        switch (e)
        {
            case ServerEvent s: _hub.Server = AsReplay(s.Server); break;
            case GpuEvent g: _hub.SetGpu(g.Sample is { } x ? x with { At = At(x.At) } : null); break;
            case GpuStatusEvent gs: _hub.GpuStatus = gs.Text; break;
            case DriverEvent d: _hub.DriverVersion = d.Version; break;
            case ToolPauseEvent tp: _hub.ToolPause = tp.Pause; break;
            case MetricsEvent m: _hub.OnMetrics(m.Snapshot with { At = At(m.Snapshot.At) }, m.External); break;
            case MetricsMissingEvent: _hub.OnMetricsMissing(); break;
            case AiperfEvent a: _hub.OnAiperf(a.Snapshot is { } snap ? snap with { At = At(snap.At) } : null); break;
            case SeriesResetEvent: _hub.ResetServerSeries(); break;
            case BatchStartEvent b: _ids.Clear(); _hub.BeginBatch(b.Agents, at); break;
            case BatchEndEvent: _hub.EndBatch(at); break;
            case CallStartEvent c: _ids[c.Id] = _hub.CallStarted(c.Agent, c.Step, c.PromptTokens, c.MaxTokens, at); break;
            case TokensEvent t:
                if (_ids.TryGetValue(t.Id, out long id)) _hub.Tokens(id, t.Text, t.Count, at); else { Interlocked.Increment(ref _ignored); return; }
                break;
            case CallEndEvent d:
                if (_ids.Remove(d.Id, out id)) _hub.CallFinished(id, d.Usage, d.Text, at); else { Interlocked.Increment(ref _ignored); return; }
                break;
            case CallFailEvent f:
                if (_ids.Remove(f.Id, out id)) _hub.CallFailed(id, f.Error, f.Cancelled, at); else { Interlocked.Increment(ref _ignored); return; }
                break;
            case RouteEvent ro:
                if (_ids.TryGetValue(ro.Id, out id)) _hub.RequestRouted(id, ro.Replica, at); else { Interlocked.Increment(ref _ignored); return; }
                break;
            case ToolStartEvent ts: _hub.ToolStarted(ts.Agent, at); break;
            case ToolEndEvent te: _hub.ToolFinished(te.Agent, te.Result, at); break;
            case AgentEndEvent ae: _hub.AgentFinished(ae.Agent, ae.Status, ae.Error, at); break;
        }
        Interlocked.Increment(ref _applied);
    }

    /// <summary>Stops playing (the hub keeps what it shows; the host ends the replay mode itself).</summary>
    public void Stop()
    {
        _stop = true;
        if (_thread is { } t && t != Thread.CurrentThread) t.Join(TimeSpan.FromSeconds(2));
        _done.TrySetResult();
    }

    public void Dispose() => Stop();
}
