using System.Globalization;
using System.Text;
using InferenceLabs.Observatory.Model;

namespace InferenceLabs.Observatory.Replay;

/// <summary>
/// Records every input the hub receives (server info, metrics snapshots, GPU samples, the agents' calls, tokens and
/// tools), each with the hub time it arrived at, and writes them as a session file on <see cref="Save"/>. It starts
/// with the hub's current state (server, GPU, the last metrics snapshot), so a replay begins from the same picture.
/// Nothing beyond what the hub keeps is recorded: no prompts, headers, keys, environment or file paths
/// (see <see cref="Scrub"/>). Lines are kept in memory until saved; a recording stops growing at <see cref="MaxEvents"/>.
/// </summary>
public sealed class SessionRecorder
{
    /// <summary>About an hour of metrics, or a few hundred runs of 16 agents.</summary>
    public const int MaxEvents = 500_000;

    readonly Lock _lock = new();
    readonly List<string> _lines = new(4096);
    readonly double _t0;
    readonly ObservatoryHub _hub;
    string? _gpu;
    double? _bandwidthGbs;
    string _model;
    int _agents, _batches;
    double _last;

    /// <param name="hub">The hub to record; call <see cref="ObservatoryHub.StartRecording"/> rather than this directly.</param>
    internal SessionRecorder(ObservatoryHub hub, string? app = null)
    {
        _hub = hub;
        _t0 = hub.Now;
        StartedAt = DateTimeOffset.UtcNow;
        App = app ?? SessionJson.AppVersion();
        var server = hub.Server;
        Mode = server.Mode == ObservatoryMode.Replay ? server.RecordedMode ?? ObservatoryMode.Live : server.Mode;
        _model = server.Model;
        Server = server.Kind + (server.Version is null ? "" : " " + server.Version);
        _gpu = hub.Gpu?.Name;
        _bandwidthGbs = hub.ServingBandwidth > 0 ? hub.ServingBandwidth / 1e9 : null;

        // The state the replay starts from.
        Record(new ServerEvent(_t0, server));
        Record(new GpuStatusEvent(_t0, hub.GpuStatus));
        Record(new DriverEvent(_t0, hub.DriverVersion));
        Record(new ToolPauseEvent(_t0, hub.ToolPause));
        if (hub.Gpu is { } g) Record(new GpuEvent(_t0, g));
        if (hub.Metrics is { } m) Record(new MetricsEvent(_t0, m, hub.External));
        if (hub.Aiperf is { } a) Record(new AiperfEvent(_t0, a));
    }

    public DateTimeOffset StartedAt { get; }
    public string App { get; }
    public ObservatoryMode Mode { get; }
    public string Model { get { lock (_lock) return _model; } }
    public string Server { get; }
    /// <summary>Hub time the recording started at.</summary>
    public double StartedAtHub => _t0;
    public int Count { get { lock (_lock) return _lines.Count; } }
    /// <summary>Seconds of hub time recorded so far.</summary>
    public double Duration => Math.Max(0, _hub.Now - _t0);
    /// <summary>The recording reached <see cref="MaxEvents"/> and dropped what came after.</summary>
    public bool Full { get; private set; }
    public int Batches { get { lock (_lock) return _batches; } }

    /// <summary>Called by the hub for every input, with the hub time it used.</summary>
    internal void Record(SessionEvent e)
    {
        string line = SessionJson.WriteEvent(e, _t0);
        lock (_lock)
        {
            if (_lines.Count >= MaxEvents) { Full = true; return; }
            _lines.Add(line);
            _last = Math.Max(_last, e.T - _t0);
            switch (e)
            {
                case BatchStartEvent b:
                    if (_batches++ == 0) _agents = b.Agents;
                    break;
                case GpuEvent { Sample: { } s }:
                    _gpu ??= s.Name;
                    break;
                case ServerEvent s when _model.Length == 0:
                    _model = s.Server.Model;
                    break;
            }
        }
    }

    public SessionHeader Header()
    {
        lock (_lock)
            return new SessionHeader
            {
                App = App,
                RecordedAt = StartedAt,
                Mode = Mode,
                Model = _model,
                Server = Server,
                Gpu = _gpu,
                BandwidthGbs = _bandwidthGbs,
                Agents = _agents,
                Batches = _batches,
                DurationSeconds = Math.Max(_last, Duration),
                Events = _lines.Count,
            };
    }

    /// <summary>Writes the session to <c>&lt;folder&gt;/&lt;yyyyMMdd-HHmmss&gt;.jsonl</c> (local time of the start) and returns its path.</summary>
    public string Save(string folder)
    {
        Directory.CreateDirectory(folder);
        string stem = StartedAt.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string path = Path.Combine(folder, stem + ".jsonl");
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(folder, $"{stem}-{i}.jsonl");
        var header = Header();
        List<string> lines;
        lock (_lock) lines = [.. _lines];
        using (var w = new StreamWriter(path, false, new UTF8Encoding(false)))
        {
            w.NewLine = "\n";
            w.WriteLine(SessionJson.WriteHeader(header));
            foreach (var l in lines) w.WriteLine(l);
        }
        return path;
    }
}
