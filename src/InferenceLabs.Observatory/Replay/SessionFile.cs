using System.Buffers;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using InferenceLabs.Observatory.Model;

namespace InferenceLabs.Observatory.Replay;

/// <summary>The first line of a session file: what was recorded, where and when.</summary>
public sealed record SessionHeader
{
    public const string KindName = "inference-labs.observe.session";
    public const int CurrentFormat = 1;

    public int Format { get; init; } = CurrentFormat;
    /// <summary>The app that recorded it, with its version ("InferenceLabs 1.0.0").</summary>
    public string App { get; init; } = "";
    public DateTimeOffset RecordedAt { get; init; }
    /// <summary>Live or Simulated.</summary>
    public ObservatoryMode Mode { get; init; } = ObservatoryMode.Live;
    public string Model { get; init; } = "";
    /// <summary>The server's kind and version ("vLLM 0.19.1", "simulated vLLM").</summary>
    public string Server { get; init; } = "";
    public string? Gpu { get; init; }
    /// <summary>The serving card's peak bandwidth in GB/s, for narration's decode floor. Null in older sessions.</summary>
    public double? BandwidthGbs { get; init; }
    /// <summary>Agents in the first recorded batch (0: no batch was recorded).</summary>
    public int Agents { get; init; }
    public int Batches { get; init; }
    public double DurationSeconds { get; init; }
    public int Events { get; init; }

    /// <summary>"28 Dec 21:10 · live · 16 agents · Qwen3-0.6B · 24 s", for a session picker.</summary>
    public string Describe()
    {
        var inv = CultureInfo.InvariantCulture;
        string when = RecordedAt == default ? "undated" : RecordedAt.ToLocalTime().ToString("d MMM HH:mm", inv);
        string mode = Mode == ObservatoryMode.Simulated ? "simulated" : "live";
        string agents = Agents > 0 ? string.Create(inv, $"{Agents} agent{(Agents == 1 ? "" : "s")}") : "no run";
        string model = ShortModel(Model);
        // A simulated session names its card: the same agents on an H100 or a made-up card aren't the 3070's run.
        string card = Mode == ObservatoryMode.Simulated && Gpu is { Length: > 0 } g ? " on " + ShortGpuName(g, BandwidthGbs) : "";
        return string.Create(inv, $"{when} · {mode}{card} · {agents}{(model.Length > 0 ? " · " + model : "")} · {DurationSeconds:0} s");
    }

    /// <summary>"NVIDIA GeForce RTX 3070" reads as "RTX 3070", an imaginary card as "an imaginary card (16 TB/s)".</summary>
    public static string ShortGpuName(string gpu, double? bandwidthGbs = null) =>
        gpu.StartsWith("Imaginary", StringComparison.Ordinal)
            ? "an imaginary card" + (bandwidthGbs is double bw and > 0 ? string.Create(CultureInfo.InvariantCulture, $" ({bw / 1000:0.#} TB/s)") : "")
            : System.Text.RegularExpressions.Regex.Replace(gpu, @"^(NVIDIA\s+)?(GeForce\s+)?", "");

    /// <summary>"Qwen/Qwen3-0.6B" reads as "Qwen3-0.6B".</summary>
    public static string ShortModel(string model) => model.Contains('/') ? model[(model.LastIndexOf('/') + 1)..] : model;
}

/// <summary>A recorded session, read back: its header, its events in file order, and the lines that were skipped (and why).</summary>
public sealed class ObserveSession
{
    ObserveSession(SessionHeader header, List<SessionEvent> events, List<(int Line, string Reason)> skipped, string? path)
    {
        Header = header; Events = events; Skipped = skipped; Path = path;
    }

    public SessionHeader Header { get; }
    /// <summary>Times relative to the start of the recording (the baseline metrics snapshot may be a little before 0).</summary>
    public IReadOnlyList<SessionEvent> Events { get; }
    /// <summary>Lines that could not be read (1-based line number, reason). The rest of the file still plays.</summary>
    public IReadOnlyList<(int Line, string Reason)> Skipped { get; }
    public string? Path { get; }

    /// <summary>Reads a session file. Throws <see cref="InvalidDataException"/> when it isn't one (or is from a newer format).</summary>
    public static ObserveSession Load(string path)
    {
        using var reader = new StreamReader(path, Encoding.UTF8);
        return Read(reader, path);
    }

    public static ObserveSession Read(TextReader reader, string? path = null)
    {
        var events = new List<SessionEvent>();
        var skipped = new List<(int, string)>();
        SessionHeader? header = null;
        int n = 0;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            n++;
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (header is null)
            {
                header = SessionJson.ReadHeader(line) ?? throw new InvalidDataException($"Not an Observe session: the first line has no \"kind\": \"{SessionHeader.KindName}\".");
                if (header.Format > SessionHeader.CurrentFormat)
                    throw new InvalidDataException($"This session uses format {header.Format}; this version of Observe reads format {SessionHeader.CurrentFormat}. Update the app to play it.");
                continue;
            }
            try { events.Add(SessionJson.ReadEvent(line)); }
            catch (Exception e) when (e is JsonException or FormatException or InvalidOperationException or KeyNotFoundException or OverflowException)
            {
                skipped.Add((n, e.Message));
            }
        }
        if (header is null) throw new InvalidDataException("Not an Observe session: the file is empty.");
        return new ObserveSession(header, events, skipped, path);
    }

    /// <summary>Only the header (the first line), for a picker. Null when the file is not a readable session.</summary>
    public static SessionHeader? ReadHeader(string path)
    {
        try
        {
            using var reader = new StreamReader(path, Encoding.UTF8);
            string? line;
            while ((line = reader.ReadLine()) is not null)
                if (!string.IsNullOrWhiteSpace(line)) return SessionJson.ReadHeader(line);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }
}

/// <summary>
/// The JSON Lines format of a session: one header line, then one line per hub input, e.g.
/// <c>{"t":1.234,"e":"tok","id":17,"text":" the"}</c>. Short keys keep a 16-agent run around a few hundred KB.
/// </summary>
public static class SessionJson
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // ---- writing -------------------------------------------------------------------------------

    public static string WriteHeader(SessionHeader h) => Line(w =>
    {
        w.WriteString("kind", SessionHeader.KindName);
        w.WriteNumber("format", h.Format);
        w.WriteString("app", h.App);
        w.WriteString("recorded_at", h.RecordedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", Inv));
        w.WriteString("mode", h.Mode.ToString());
        w.WriteString("model", Scrub.Model(h.Model));
        w.WriteString("server", h.Server);
        if (h.Gpu is not null) w.WriteString("gpu", h.Gpu);
        if (h.BandwidthGbs is double bw) w.WriteNumber("bandwidth_gbs", Math.Round(bw, 1));
        w.WriteNumber("agents", h.Agents);
        w.WriteNumber("batches", h.Batches);
        w.WriteNumber("duration_s", Math.Round(h.DurationSeconds, 3));
        w.WriteNumber("events", h.Events);
    });

    /// <summary>One event as a line, with its times made relative to <paramref name="t0"/> (the start of the recording).</summary>
    public static string WriteEvent(SessionEvent e, double t0) => Line(w =>
    {
        w.WriteNumber("t", Math.Round(e.T - t0, 6));
        switch (e)
        {
            case ServerEvent s:
                w.WriteString("e", "server");
                WriteServer(w, s.Server);
                break;
            case GpuEvent g:
                w.WriteString("e", "gpu");
                if (g.Sample is { } x)
                {
                    w.WriteStartObject("gpu");
                    w.WriteString("name", x.Name);
                    Opt(w, "util", x.UtilizationPercent);
                    Opt(w, "used", x.MemoryUsedMiB);
                    Opt(w, "total", x.MemoryTotalMiB);
                    Opt(w, "power", x.PowerW);
                    Opt(w, "limit", x.PowerLimitW);
                    w.WriteNumber("at", Math.Round(x.At - t0, 6));
                    if (x.Simulated) w.WriteBoolean("sim", true);
                    w.WriteEndObject();
                }
                else w.WriteNull("gpu");
                break;
            case GpuStatusEvent gs:
                w.WriteString("e", "gpu_status");
                w.WriteString("text", Scrub.Text(gs.Text));
                break;
            case DriverEvent d:
                w.WriteString("e", "driver");
                if (d.Version is null) w.WriteNull("version"); else w.WriteString("version", Scrub.Text(d.Version));
                break;
            case ToolPauseEvent tp:
                w.WriteString("e", "tool_pause");
                w.WriteNumber("ms", Math.Round(tp.Pause.TotalMilliseconds, 3));
                break;
            case MetricsEvent m:
                w.WriteString("e", "metrics");
                WriteMetrics(w, m.Snapshot, t0);
                if (m.External.Active)
                {
                    w.WriteStartObject("ext");
                    w.WriteNumber("in", m.External.InSystem);
                    w.WriteNumber("run", m.External.Running);
                    w.WriteNumber("wait", m.External.Waiting);
                    w.WriteNumber("tokps", Math.Round(m.External.TokensPerSecond, 3));
                    w.WriteNumber("reqps", Math.Round(m.External.RequestsPerSecond, 4));
                    w.WriteEndObject();
                }
                break;
            case MetricsMissingEvent:
                w.WriteString("e", "metrics_missing");
                break;
            case AiperfEvent a:
                w.WriteString("e", "aiperf");
                if (a.Snapshot is { } snap) WriteAiperf(w, snap, t0); else w.WriteNull("a");
                break;
            case SeriesResetEvent:
                w.WriteString("e", "reset_series");
                break;
            case BatchStartEvent b:
                w.WriteString("e", "batch");
                w.WriteNumber("agents", b.Agents);
                break;
            case BatchEndEvent:
                w.WriteString("e", "end_batch");
                break;
            case CallStartEvent c:
                w.WriteString("e", "call");
                w.WriteNumber("id", c.Id);
                w.WriteNumber("agent", c.Agent);
                w.WriteString("step", StepName(c.Step));
                w.WriteNumber("prompt", c.PromptTokens);
                w.WriteNumber("max", c.MaxTokens);
                break;
            case TokensEvent t:
                w.WriteString("e", "tok");
                w.WriteNumber("id", t.Id);
                w.WriteString("text", t.Text);
                if (t.Count != 1) w.WriteNumber("n", t.Count);
                break;
            case CallEndEvent d:
                w.WriteString("e", "done");
                w.WriteNumber("id", d.Id);
                if (d.Usage is { } u)
                {
                    w.WriteStartObject("usage");
                    w.WriteNumber("prompt", u.PromptTokens);
                    w.WriteNumber("completion", u.CompletionTokens);
                    if (u.CachedTokens is int ct) w.WriteNumber("cached", ct); else w.WriteNull("cached");
                    w.WriteEndObject();
                }
                else w.WriteNull("usage");
                w.WriteString("text", d.Text);
                break;
            case CallFailEvent f:
                w.WriteString("e", "fail");
                w.WriteNumber("id", f.Id);
                w.WriteString("error", Scrub.Text(f.Error));
                w.WriteBoolean("cancelled", f.Cancelled);
                break;
            case ToolStartEvent ts:
                w.WriteString("e", "tool");
                w.WriteNumber("agent", ts.Agent);
                break;
            case ToolEndEvent te:
                w.WriteString("e", "tool_done");
                w.WriteNumber("agent", te.Agent);
                w.WriteString("result", te.Result);
                break;
            case RouteEvent ro:
                w.WriteString("e", "route");
                w.WriteNumber("id", ro.Id);
                w.WriteNumber("replica", ro.Replica);
                break;
            case AgentEndEvent ae:
                w.WriteString("e", "agent_done");
                w.WriteNumber("agent", ae.Agent);
                w.WriteString("status", ae.Status.ToString().ToLowerInvariant());
                if (ae.Error is null) w.WriteNull("error"); else w.WriteString("error", Scrub.Text(ae.Error));
                break;
            default:
                throw new ArgumentException($"Unknown session event {e.GetType().Name}.", nameof(e));
        }
    });

    static string StepName(AgentStep s) => s.ToString().ToLowerInvariant();

    static void WriteServer(Utf8JsonWriter w, ServerInfo s)
    {
        var mode = s.Mode == ObservatoryMode.Replay ? s.RecordedMode ?? ObservatoryMode.Live : s.Mode;
        w.WriteString("mode", mode.ToString());
        w.WriteString("endpoint", Scrub.Endpoint(s.Endpoint));
        w.WriteString("model", Scrub.Model(s.Model));
        w.WriteString("kind", s.Kind);
        if (s.Version is null) w.WriteNull("version"); else w.WriteString("version", s.Version);
        w.WriteBoolean("nim", s.IsNim);
        w.WriteBoolean("container", s.InContainer);
        w.WriteBoolean("connected", s.Connected);
        if (s.Connecting) w.WriteBoolean("connecting", true);
        w.WriteString("message", Scrub.Text(s.Message));
        if (s.MetricsPath is null) w.WriteNull("metrics_path"); else w.WriteString("metrics_path", s.MetricsPath);
        w.WriteString("metrics_status", Scrub.Text(s.MetricsStatus));
        // One replica is the default, and what every session recorded before replicas existed means.
        if (s.Replicas > 1) w.WriteNumber("replicas", s.Replicas);
        if (s.Routing is { } routing) w.WriteString("routing", routing);
    }

    // An AIPerf reading: stats as [avg, p50, sum, count], with nulls where AIPerf had none.
    static void WriteAiperf(Utf8JsonWriter w, AiperfSnapshot s, double t0)
    {
        w.WriteStartObject("a");
        w.WriteNumber("at", Math.Round(s.At - t0, 6));
        w.WriteString("id", Scrub.Text(s.BenchmarkId));
        if (s.Port != 0) w.WriteNumber("port", s.Port);
        if (s.Simulated) w.WriteBoolean("sim", true);
        // Scrubbed as the server's model is, so a model served from a folder still matches it in a replay.
        w.WriteString("model", Scrub.Model(s.Model));
        Opt(w, "conc", s.Concurrency);
        Opt(w, "rate", s.RequestRate);
        if (s.State.Length > 0) w.WriteString("state", Scrub.Text(s.State));
        if (s.Phase.Length > 0) w.WriteString("phase", Scrub.Text(s.Phase));
        Opt(w, "pel", s.PhaseElapsed is double pe ? Math.Round(pe, 3) : null);
        Opt(w, "page", s.ProgressAge is double pa ? Math.Round(pa, 3) : null);
        Opt(w, "pct", s.Percent is double p ? Math.Round(p, 2) : null);
        w.WriteNumber("sent", s.Sent);
        w.WriteNumber("done", s.Completed);
        if (s.Errors > 0) w.WriteNumber("err", s.Errors);
        Opt(w, "tokps", s.OutputTokensPerSecond is double t ? Math.Round(t, 3) : null);
        void Stat(string name, AiperfStat st)
        {
            if (st.Count <= 0 && st.Avg is null) return;
            w.WriteStartArray(name);
            if (st.Avg is double a) w.WriteNumberValue(Math.Round(a, 4)); else w.WriteNullValue();
            if (st.P50 is double m) w.WriteNumberValue(Math.Round(m, 4)); else w.WriteNullValue();
            w.WriteNumberValue(Math.Round(st.Sum, 4));
            w.WriteNumberValue(st.Count);
            w.WriteEndArray();
        }
        Stat("ttft", s.Ttft);
        Stat("itl", s.Itl);
        Stat("isl", s.InputTokens);
        Stat("osl", s.OutputTokens);
        Stat("usage_in", s.UsagePromptTokens);
        w.WriteEndObject();
    }

    static AiperfSnapshot ReadAiperf(JsonElement a)
    {
        AiperfStat Stat(string name)
        {
            if (!a.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != 4) return AiperfStat.None;
            static double? N(JsonElement e) => e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out var d) && double.IsFinite(d) ? d : null;
            return new AiperfStat(N(v[0]), N(v[1]), N(v[2]) ?? 0, Math.Max(0, N(v[3]) ?? 0));
        }
        return new AiperfSnapshot
        {
            At = Num(a, "at") ?? 0,
            BenchmarkId = Str(a, "id") ?? "",
            Port = (int)(Num(a, "port") ?? 0),
            Simulated = a.TryGetProperty("sim", out var sim) && sim.ValueKind == JsonValueKind.True,
            Model = Str(a, "model") ?? "",
            Concurrency = Num(a, "conc") is double c ? (int)c : null,
            RequestRate = Num(a, "rate"),
            State = Str(a, "state") ?? "",
            Phase = Str(a, "phase") ?? "",
            PhaseElapsed = Num(a, "pel"),
            // "age" was the progress' age in sessions recorded before "page".
            ProgressAge = (Num(a, "page") ?? Num(a, "age")) is double pa ? Math.Clamp(pa, 0, 60) : null,
            Percent = Num(a, "pct") is double p ? Math.Clamp(p, 0, 100) : null,
            Sent = (long)(Num(a, "sent") ?? 0),
            Completed = (long)(Num(a, "done") ?? 0),
            Errors = (long)(Num(a, "err") ?? 0),
            OutputTokensPerSecond = Num(a, "tokps"),
            Ttft = Stat("ttft"),
            Itl = Stat("itl"),
            InputTokens = Stat("isl"),
            OutputTokens = Stat("osl"),
            UsagePromptTokens = Stat("usage_in"),
        };
    }

    static void WriteMetrics(Utf8JsonWriter w, MetricsSnapshot m, double t0)
    {
        w.WriteStartObject("m");
        w.WriteNumber("at", Math.Round(m.At - t0, 6));
        w.WriteString("path", m.Path);
        Opt(w, "running", m.Running);
        Opt(w, "waiting", m.Waiting);
        Opt(w, "kv", m.KvUsage);
        Opt(w, "prompt", m.PromptTokens);
        Opt(w, "gen", m.GenerationTokens);
        Opt(w, "pq", m.PrefixQueries);
        Opt(w, "ph", m.PrefixHits);
        Opt(w, "phg", m.PrefixHitRateGauge);
        Opt(w, "pre", m.Preemptions);
        Opt(w, "ok", m.RequestSuccess);
        Hist(w, "ttft", m.Ttft);
        Hist(w, "itl", m.Itl);
        Hist(w, "e2e", m.E2e);
        Hist(w, "prompt_len", m.PromptLength);
        Hist(w, "gen_len", m.GenerationLength);
        Hist(w, "queue", m.QueueTime);
        if (m.NumGpuBlocks is int b) w.WriteNumber("blocks", b);
        if (m.BlockSize is int bs) w.WriteNumber("block_size", bs);
        w.WriteStartArray("found");
        foreach (var f in m.Found.Order(StringComparer.Ordinal)) w.WriteStringValue(f);
        w.WriteEndArray();
        // Only with two engines or more (sessions recorded before had none: they read back as one engine).
        if (m.Engines is { Count: > 0 } engines)
        {
            w.WriteStartArray("engines");
            foreach (var e in engines)
            {
                w.WriteStartObject();
                w.WriteString("engine", e.Engine);
                Opt(w, "running", e.Running);
                Opt(w, "waiting", e.Waiting);
                Opt(w, "kv", e.KvUsage);
                Opt(w, "pq", e.PrefixQueries);
                Opt(w, "ph", e.PrefixHits);
                Opt(w, "pre", e.Preemptions);
                if (e.NumGpuBlocks is int eb) w.WriteNumber("blocks", eb);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        }
        w.WriteEndObject();
    }

    static void Hist(Utf8JsonWriter w, string name, Histogram? h)
    {
        if (h is null) return;
        w.WriteStartObject(name);
        w.WriteStartArray("le");
        foreach (var b in h.UpperBounds)
            if (double.IsPositiveInfinity(b)) w.WriteStringValue("+Inf"); else w.WriteNumberValue(b);
        w.WriteEndArray();
        w.WriteStartArray("cum");
        foreach (var c in h.Cumulative) w.WriteNumberValue(c);
        w.WriteEndArray();
        w.WriteNumber("sum", h.Sum);
        w.WriteNumber("count", h.Count);
        w.WriteEndObject();
    }

    static void Opt(Utf8JsonWriter w, string name, double? v)
    {
        if (v is double d && double.IsFinite(d)) w.WriteNumber(name, d);
    }

    static string Line(Action<Utf8JsonWriter> body)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        using (var w = new Utf8JsonWriter(buffer, WriterOptions))
        {
            w.WriteStartObject();
            body(w);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    // ---- reading -------------------------------------------------------------------------------

    /// <summary>The header, or null when the line isn't one.</summary>
    public static SessionHeader? ReadHeader(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || Str(r, "kind") != SessionHeader.KindName) return null;
            return new SessionHeader
            {
                Format = r.TryGetProperty("format", out var f) && f.TryGetInt32(out int fv) ? fv : SessionHeader.CurrentFormat,
                App = Str(r, "app") ?? "",
                RecordedAt = DateTimeOffset.TryParse(Str(r, "recorded_at"), Inv, DateTimeStyles.AssumeUniversal, out var at) ? at : default,
                Mode = Enum.TryParse<ObservatoryMode>(Str(r, "mode"), true, out var m) && m != ObservatoryMode.Replay ? m : ObservatoryMode.Live,
                Model = Str(r, "model") ?? "",
                Server = Str(r, "server") ?? "",
                Gpu = Str(r, "gpu"),
                BandwidthGbs = Num(r, "bandwidth_gbs"),
                Agents = (int)(Num(r, "agents") ?? 0),
                Batches = (int)(Num(r, "batches") ?? 0),
                DurationSeconds = Num(r, "duration_s") ?? 0,
                Events = (int)(Num(r, "events") ?? 0),
            };
        }
        catch (JsonException) { return null; }
    }

    /// <summary>One event line. Throws <see cref="FormatException"/> (or <see cref="JsonException"/>) with the reason when it can't be read.</summary>
    public static SessionEvent ReadEvent(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object) throw new FormatException("not a JSON object");
        double t = Num(r, "t") ?? throw new FormatException("no \"t\" (time)");
        if (!double.IsFinite(t)) throw new FormatException("\"t\" is not a number");
        string kind = Str(r, "e") ?? throw new FormatException("no \"e\" (event kind)");
        return kind switch
        {
            "server" => new ServerEvent(t, ReadServer(r)),
            "gpu" => new GpuEvent(t, r.TryGetProperty("gpu", out var g) && g.ValueKind == JsonValueKind.Object ? ReadGpu(g) : null),
            "gpu_status" => new GpuStatusEvent(t, Req(r, "text")),
            "driver" => new DriverEvent(t, Str(r, "version")),
            "tool_pause" => new ToolPauseEvent(t, TimeSpan.FromMilliseconds(Num(r, "ms") ?? throw new FormatException("tool_pause has no \"ms\""))),
            "metrics" => new MetricsEvent(t, ReadMetrics(r.TryGetProperty("m", out var m) && m.ValueKind == JsonValueKind.Object ? m : throw new FormatException("metrics has no \"m\"")),
                r.TryGetProperty("ext", out var x) && x.ValueKind == JsonValueKind.Object
                    ? new ExternalLoad(true, (int)(Num(x, "in") ?? 0), (int)(Num(x, "run") ?? 0), (int)(Num(x, "wait") ?? 0), Num(x, "tokps") ?? 0, Num(x, "reqps") ?? 0)
                    : ExternalLoad.None),
            "metrics_missing" => new MetricsMissingEvent(t),
            "aiperf" => new AiperfEvent(t, r.TryGetProperty("a", out var ap) && ap.ValueKind == JsonValueKind.Object ? ReadAiperf(ap) : null),
            "reset_series" => new SeriesResetEvent(t),
            "batch" => new BatchStartEvent(t, Math.Clamp(ReqInt(r, "agents"), 1, 64)),
            "end_batch" => new BatchEndEvent(t),
            "call" => new CallStartEvent(t, ReqLong(r, "id"), ReqInt(r, "agent"), Step(Req(r, "step")), (int)(Num(r, "prompt") ?? 0), (int)(Num(r, "max") ?? 0)),
            "tok" => new TokensEvent(t, ReqLong(r, "id"), Req(r, "text"), Math.Max(1, (int)(Num(r, "n") ?? 1))),
            "done" => new CallEndEvent(t, ReqLong(r, "id"),
                r.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object
                    ? new Usage((int)(Num(u, "prompt") ?? 0), (int)(Num(u, "completion") ?? 0), Num(u, "cached") is double c ? (int)c : null)
                    : null,
                Str(r, "text") ?? ""),
            "fail" => new CallFailEvent(t, ReqLong(r, "id"), Str(r, "error") ?? "", r.TryGetProperty("cancelled", out var cn) && cn.ValueKind == JsonValueKind.True),
            "route" => new RouteEvent(t, ReqLong(r, "id"), Math.Clamp(ReqInt(r, "replica"), 0, ServerInfo.MaxReplicas - 1)),
            "tool" => new ToolStartEvent(t, ReqInt(r, "agent")),
            "tool_done" => new ToolEndEvent(t, ReqInt(r, "agent"), Str(r, "result") ?? ""),
            "agent_done" => new AgentEndEvent(t, ReqInt(r, "agent"),
                Enum.TryParse<LaneStatus>(Req(r, "status"), true, out var st) ? st : throw new FormatException($"unknown agent status \"{Str(r, "status")}\""),
                Str(r, "error")),
            _ => throw new FormatException($"unknown event kind \"{kind}\""),
        };
    }

    static AgentStep Step(string s) => Enum.TryParse<AgentStep>(s, true, out var v) ? v : throw new FormatException($"unknown step \"{s}\"");

    static ServerInfo ReadServer(JsonElement r) => new()
    {
        Mode = Enum.TryParse<ObservatoryMode>(Str(r, "mode"), true, out var m) && m != ObservatoryMode.Replay ? m : ObservatoryMode.Live,
        Endpoint = Str(r, "endpoint") ?? "",
        Model = Str(r, "model") ?? "",
        Kind = Str(r, "kind") ?? "unknown",
        Version = Str(r, "version"),
        IsNim = Bool(r, "nim"),
        InContainer = Bool(r, "container"),
        Connected = Bool(r, "connected"),
        Connecting = Bool(r, "connecting"),
        Message = Str(r, "message") ?? "",
        MetricsPath = Str(r, "metrics_path"),
        MetricsStatus = Str(r, "metrics_status") ?? "",
        Replicas = Num(r, "replicas") is double n ? Math.Clamp((int)n, 1, ServerInfo.MaxReplicas) : 1,
        Routing = Str(r, "routing"),
    };

    static GpuSample ReadGpu(JsonElement g) => new(
        Str(g, "name") ?? "GPU", Num(g, "util"), Num(g, "used"), Num(g, "total"), Num(g, "power"), Num(g, "limit"),
        Num(g, "at") ?? 0, Bool(g, "sim"));

    static MetricsSnapshot ReadMetrics(JsonElement m)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        if (m.TryGetProperty("found", out var f) && f.ValueKind == JsonValueKind.Array)
            foreach (var e in f.EnumerateArray()) if (e.GetString() is { } s) found.Add(s);
        return new MetricsSnapshot
        {
            At = Num(m, "at") ?? throw new FormatException("metrics snapshot has no \"at\""),
            Path = Str(m, "path") ?? "/metrics",
            Running = Num(m, "running"),
            Waiting = Num(m, "waiting"),
            KvUsage = Num(m, "kv"),
            PromptTokens = Num(m, "prompt"),
            GenerationTokens = Num(m, "gen"),
            PrefixQueries = Num(m, "pq"),
            PrefixHits = Num(m, "ph"),
            PrefixHitRateGauge = Num(m, "phg"),
            Preemptions = Num(m, "pre"),
            RequestSuccess = Num(m, "ok"),
            Ttft = ReadHist(m, "ttft"),
            Itl = ReadHist(m, "itl"),
            E2e = ReadHist(m, "e2e"),
            PromptLength = ReadHist(m, "prompt_len"),
            GenerationLength = ReadHist(m, "gen_len"),
            QueueTime = ReadHist(m, "queue"),
            NumGpuBlocks = Num(m, "blocks") is double b ? (int)b : null,
            BlockSize = Num(m, "block_size") is double bs ? (int)bs : null,
            Found = found,
            Engines = ReadEngines(m),
        };
    }

    static List<EngineMetrics>? ReadEngines(JsonElement m)
    {
        if (!m.TryGetProperty("engines", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        var engines = new List<EngineMetrics>();
        foreach (var e in list.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object) throw new FormatException("an engine's metrics are not an object");
            engines.Add(new EngineMetrics
            {
                Engine = Str(e, "engine") ?? engines.Count.ToString(Inv),
                Running = Num(e, "running"),
                Waiting = Num(e, "waiting"),
                KvUsage = Num(e, "kv"),
                PrefixQueries = Num(e, "pq"),
                PrefixHits = Num(e, "ph"),
                Preemptions = Num(e, "pre"),
                NumGpuBlocks = Num(e, "blocks") is double b ? (int)b : null,
            });
        }
        return engines.Count >= 2 ? engines : null;
    }

    static Histogram? ReadHist(JsonElement m, string name)
    {
        if (!m.TryGetProperty(name, out var h) || h.ValueKind != JsonValueKind.Object) return null;
        var le = new List<double>();
        foreach (var e in h.GetProperty("le").EnumerateArray())
            le.Add(e.ValueKind == JsonValueKind.String ? (e.GetString() == "+Inf" ? double.PositiveInfinity : throw new FormatException($"{name}: bad bucket bound")) : e.GetDouble());
        var cum = h.GetProperty("cum").EnumerateArray().Select(e => e.GetDouble()).ToArray();
        if (cum.Length != le.Count) throw new FormatException($"{name}: {le.Count} bounds but {cum.Length} counts");
        return new Histogram(le.ToArray(), cum, Num(h, "sum") ?? 0, Num(h, "count") ?? 0);
    }

    static string? Str(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static string Req(JsonElement r, string name) => Str(r, name) ?? throw new FormatException($"no \"{name}\"");
    static double? Num(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    static int ReqInt(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : throw new FormatException($"no whole number \"{name}\"");
    static long ReqLong(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long i) ? i : throw new FormatException($"no whole number \"{name}\"");
    static bool Bool(JsonElement r, string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>"InferenceLabs 1.0.0": the app that hosts the page (the entry assembly), and its version.</summary>
    public static string AppVersion()
    {
        var a = Assembly.GetEntryAssembly() ?? typeof(SessionJson).Assembly;
        string? v = a.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? a.GetName().Version?.ToString();
        return $"{a.GetName().Name} {v?.Split('+')[0]}".Trim();
    }
}

/// <summary>
/// What never goes into a session file: file paths, credentials in URLs, bearer tokens and API keys. Applied to every
/// free-text field the hub keeps from the system (server messages, statuses, errors); agent outputs are the model's
/// own text and are kept as they are.
/// </summary>
public static partial class Scrub
{
    /// <summary>"http://user:pass@host:8000/v1?key=x" → "http://host:8000".</summary>
    public static string Endpoint(string endpoint)
    {
        if (string.IsNullOrEmpty(endpoint)) return "";
        return Uri.TryCreate(endpoint, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps)
            ? u.GetComponents(UriComponents.SchemeAndServer, UriFormat.UriEscaped)
            : "";
    }

    /// <summary>A model served from a local folder is named by that folder: keep the model, not the path.
    /// ".../models--Qwen--Qwen3-0.6B/snapshots/&lt;hash&gt;" → "Qwen/Qwen3-0.6B"; "/home/x/models/mine" → "mine".</summary>
    public static string Model(string model)
    {
        if (string.IsNullOrEmpty(model)) return model;
        if (HfCache().Match(model) is { Success: true } m) return m.Groups[1].Value + "/" + m.Groups[2].Value;
        bool isPath = model.StartsWith('/') || model.StartsWith('\\') || model.StartsWith('~') || (model.Length > 2 && model[1] == ':');
        return isPath ? model.TrimEnd('/', '\\').Split('/', '\\')[^1] : model;
    }

    [GeneratedRegex(@"models--([^/\\]+?)--([^/\\]+)")]
    private static partial Regex HfCache();

    public static string Text(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;
        text = UserInfo().Replace(text, "");
        text = Secret().Replace(text, m => m.Groups["keep"].Success ? m.Groups["keep"].Value + "…" : "…");
        text = FilePath().Replace(text, "…");
        return text;
    }

    [GeneratedRegex(@"(?<=\b[A-Za-z][A-Za-z0-9+.\-]*://)[^/\s@]+@")]
    private static partial Regex UserInfo();

    [GeneratedRegex(@"(?i)(?<keep>\bbearer\s+)[^\s,;""']+|(?<keep>[?&](?:api[_-]?key|key|token|access_token|auth)=)[^&\s""']+|\bnvapi-[A-Za-z0-9_\-]+|\bhf_[A-Za-z0-9]{8,}|\bsk-[A-Za-z0-9_\-]{8,}")]
    private static partial Regex Secret();

    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Za-z]:[\\/][^\s""'<>|]*|\\\\[^\s""'<>|]+|(?<![\w.:/])/(?:home|mnt|Users|root|tmp|var|etc|opt|usr|srv)/[^\s""'<>|]*")]
    private static partial Regex FilePath();
}
