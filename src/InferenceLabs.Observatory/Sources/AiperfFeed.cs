using System.Globalization;
using System.Text.Json;
using InferenceLabs.Observatory.Model;

namespace InferenceLabs.Observatory.Sources;

/// <summary>
/// Finds a running AIPerf benchmark and reads its live numbers (roadmap item 2, stage 3). AIPerf serves an API while it
/// runs when started with <c>--api-port</c>: Tokenpath's "Watch live" switch picks a port from 9300 up, and the docs
/// suggest the same range for a terminal. While Live, the feed looks for one on <see cref="FirstPort"/> to
/// <see cref="FirstPort"/> + <see cref="PortCount"/> − 1 every few seconds; once found it reads <c>/api/metrics</c> and
/// <c>/api/progress</c> every second and hands the hub a snapshot, until AIPerf stops answering (its run ended).
/// </summary>
public sealed class AiperfFeed : IDisposable
{
    public const int FirstPort = 9300;
    public const int PortCount = 10;
    /// <summary>Polls in a row with no answer before the run counts as over.</summary>
    public const int MissesToEnd = 3;
    /// <summary>While no run is found, look every this many polls (a closed port on Windows takes a while to refuse).</summary>
    const int SearchEvery = 3;

    readonly ObservatoryHub _hub;
    readonly HttpClient _http;
    readonly TimeSpan _interval;
    readonly int _first, _count;
    CancellationTokenSource? _cts;
    Task? _loop;
    int _misses, _ticks;
    // The smallest lag seen between the wall clock and AIPerf's progress timestamps, per run: an estimate of how far
    // Ubuntu's clock is from Windows'.
    string? _lagRun;
    double _minLag = double.MaxValue;

    public AiperfFeed(ObservatoryHub hub, TimeSpan? interval = null, int firstPort = FirstPort, int portCount = PortCount)
    {
        _hub = hub;
        _interval = interval ?? TimeSpan.FromSeconds(1);
        _first = firstPort;
        _count = Math.Max(1, portCount);
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false, ConnectTimeout = TimeSpan.FromMilliseconds(700) })
        {
            Timeout = TimeSpan.FromMilliseconds(1500),
        };
    }

    /// <summary>The port of the run being read, or null while none is found.</summary>
    public int? Port { get; private set; }

    public void Start()
    {
        if (_loop is not null) return;
        _ticks = 0;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => Loop(_cts.Token));
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(3)); } catch (AggregateException) { }
        _cts?.Dispose();
        _cts = null;
        _loop = null;
        if (Port is not null) { Port = null; _hub.OnAiperf(null); }
    }

    public void Dispose()
    {
        Stop();
        _http.Dispose();
    }

    async Task Loop(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            do
            {
                try { await PollOnceAsync(ct).ConfigureAwait(false); }
                catch (Exception e) when (e is not OperationCanceledException) { }   // one bad answer never stops the feed
            }
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>One poll: look for a run if none is known, else read it.</summary>
    public async Task PollOnceAsync(CancellationToken ct)
    {
        if (Port is not int port)
        {
            if (_ticks++ % SearchEvery != 0) return;
            var found = await FindAsync(ct).ConfigureAwait(false);
            if (found is not int p) return;
            Port = port = p;
            _misses = 0;
        }
        AiperfSnapshot? snap = null;
        try
        {
            var metrics = await _http.GetStringAsync(Url(port, "/api/metrics"), ct).ConfigureAwait(false);
            string? progress = null;
            try { progress = await _http.GetStringAsync(Url(port, "/api/progress"), ct).ConfigureAwait(false); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { }
            snap = Parse(metrics, progress, _hub.Now, port, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { }
        if (snap is null)
        {
            if (++_misses >= MissesToEnd) { Port = null; _ticks = 0; _hub.OnAiperf(null); }
            return;
        }
        _misses = 0;
        if (snap.ProgressLag is double lag)
        {
            if (_lagRun != snap.BenchmarkId) { _lagRun = snap.BenchmarkId; _minLag = double.MaxValue; }
            _minLag = Math.Min(_minLag, lag);
            snap = snap with { ProgressAge = ProgressAgeFrom(lag, _minLag) };
        }
        _hub.OnAiperf(snap);
    }

    /// <summary>
    /// How old AIPerf's progress is, from its lag behind the wall clock at this poll and the smallest lag of the run. AIPerf
    /// updates its progress every couple of seconds, so a lag that never drops under 3 s, or one below zero, is Ubuntu's
    /// clock running behind or ahead of Windows': that offset is taken off.
    /// </summary>
    public static double ProgressAgeFrom(double lag, double minLag)
    {
        double offset = minLag < 0 ? minLag : minLag > 3 ? minLag - 1 : 0;
        return Math.Clamp(lag - offset, 0, 15);
    }

    /// <summary>The run to read: of the AIPerf runs answering, the lowest port whose run benchmarks this server's model,
    /// else the lowest port (shown as "benchmarking another server").</summary>
    async Task<int?> FindAsync(CancellationToken ct)
    {
        var probes = Enumerable.Range(_first, _count).Select(async p => (Port: p, Run: await ProbeAsync(p, ct).ConfigureAwait(false)));
        var runs = (await Task.WhenAll(probes).ConfigureAwait(false)).Where(r => r.Run is not null).ToList();
        if (runs.Count == 0) return null;
        var model = _hub.Server.Model;
        foreach (var r in runs)
            if (r.Run!.Benchmarks(model)) return r.Port;
        return runs[0].Port;
    }

    async Task<AiperfSnapshot?> ProbeAsync(int port, CancellationToken ct)
    {
        try
        {
            using var r = await _http.GetAsync(Url(port, "/api/metrics"), ct).ConfigureAwait(false);
            if (!r.IsSuccessStatusCode) return null;
            var body = await r.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return body.Contains("\"aiperf_version\"", StringComparison.Ordinal) ? Parse(body, null, 0, port) : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    static string Url(int port, string path) => "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture) + path;

    // ---- parsing -------------------------------------------------------------------------------

    /// <summary>
    /// A snapshot from AIPerf's <c>/api/metrics</c> (and <c>/api/progress</c>, when it answered), or null when the text
    /// isn't AIPerf's. Fields AIPerf leaves out stay null or zero: its metric set changes between versions.
    /// </summary>
    /// <param name="wallNow">The wall clock at the poll (Unix seconds): with it, the progress' timestamps tell how old
    /// AIPerf's numbers are. Without it they're taken as current.</param>
    public static AiperfSnapshot? Parse(string metricsJson, string? progressJson, double now, int port, double? wallNow = null)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(metricsJson); }
        catch (JsonException) { return null; }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("aiperf_version", out _)) return null;
            var m = root.TryGetProperty("metrics", out var mm) && mm.ValueKind == JsonValueKind.Object ? mm : default;

            AiperfStat Stat(string tag)
            {
                if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty(tag, out var s) || s.ValueKind != JsonValueKind.Object) return AiperfStat.None;
                double? avg = Num(s, "avg"), p50 = Num(s, "p50"), count = Num(s, "count"), sum = Num(s, "sum");
                double n = count ?? 0;
                return new AiperfStat(avg, p50, sum ?? (avg is double a ? a * n : 0), n);
            }
            double? Single(string tag) =>
                m.ValueKind == JsonValueKind.Object && m.TryGetProperty(tag, out var s) && s.ValueKind == JsonValueKind.Object ? Num(s, "avg") : null;

            string model = root.TryGetProperty("model", out var mo)
                ? mo.ValueKind == JsonValueKind.String ? mo.GetString() ?? ""
                : mo.ValueKind == JsonValueKind.Array && mo.GetArrayLength() > 0 && mo[0].ValueKind == JsonValueKind.String ? mo[0].GetString() ?? "" : ""
                : "";
            var snap = new AiperfSnapshot
            {
                At = now,
                Port = port,
                BenchmarkId = Str(root, "benchmark_id") ?? "",
                Model = model,
                Concurrency = Num(root, "concurrency") is double c ? (int)c : null,
                RequestRate = Num(root, "request_rate"),
                Ttft = Stat("time_to_first_token"),
                Itl = Stat("inter_token_latency"),
                InputTokens = Stat("input_sequence_length"),
                OutputTokens = Stat("output_sequence_length"),
                UsagePromptTokens = Stat("usage_prompt_tokens"),
                OutputTokensPerSecond = Single("output_token_throughput"),
                Completed = (long)(Single("completed_request_count") ?? Single("request_count") ?? 0),
            };
            return progressJson is null ? snap : WithProgress(snap, progressJson, wallNow);
        }
    }

    static AiperfSnapshot WithProgress(AiperfSnapshot snap, string progressJson, double? wallNow)
    {
        try
        {
            using var doc = JsonDocument.Parse(progressJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return snap;
            string state = Str(root, "system_state") ?? "";
            if (!root.TryGetProperty("phases", out var phases) || phases.ValueKind != JsonValueKind.Object) return snap with { State = state };
            // Only the profiling phase counts. Before it, AIPerf warms the server up: the server counts those requests,
            // AIPerf's metrics don't, so the run is "warmup" and its progress and counts stay empty.
            JsonElement? phase = null;
            string other = "";
            double latest = double.MinValue;
            foreach (var p in phases.EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.Object) continue;
                if (Str(p.Value, "phase_kind") == "profiling" || p.Name == "profiling") { phase = p.Value; break; }
                if ((Num(p.Value, "start_ns") ?? 0) > latest) { latest = Num(p.Value, "start_ns") ?? 0; other = Str(p.Value, "phase_kind") ?? p.Name; }
            }
            if (phase is not { } ph)
                return snap with { State = state, Phase = other.Length > 0 ? other : "warmup", Completed = 0 };
            double? pct = null;
            double? start = Num(ph, "start_ns"), last = Num(ph, "last_update_ns");
            // When the phase began, relative to the progress' last update, and how far that update lags the wall clock.
            // The clocks are the same machine's (WSL keeps Ubuntu's close to Windows'); the feed takes off any steady
            // offset, and a lag over two minutes either way means they aren't comparable at all.
            double? elapsed = start is double st && last is double lu && lu >= st ? (lu - st) / 1e9 : null;
            double? lag = wallNow is double w && last is double l && Math.Abs(w - l / 1e9) <= 120 ? w - l / 1e9 : null;
            if (Num(ph, "expected_duration_sec") is > 0 and double dur && elapsed is double el)
                pct = el / dur * 100;
            else if (Num(ph, "total_expected_requests") is > 0 and double total)
                pct = (Num(ph, "requests_completed") ?? 0) / total * 100;
            return snap with
            {
                State = state,
                Phase = "profiling",
                PhaseElapsed = elapsed,
                ProgressLag = lag,
                ProgressAge = lag is double lg ? Math.Clamp(lg, 0, 15) : 0,
                Percent = pct is double v ? Math.Clamp(v, 0, 100) : null,
                Sent = (long)(Num(ph, "requests_sent") ?? 0),
                Completed = Math.Max(snap.Completed, (long)(Num(ph, "requests_completed") ?? 0)),
                Errors = (long)(Num(ph, "request_errors") ?? 0),
            };
        }
        catch (JsonException) { return snap; }
    }

    static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;

    static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
