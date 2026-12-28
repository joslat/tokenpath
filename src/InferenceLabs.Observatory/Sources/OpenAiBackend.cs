using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace InferenceLabs.Observatory.Sources;

/// <summary>
/// The real server: an OpenAI-compatible endpoint (vLLM or a NIM) streaming over SSE, plus its
/// Prometheus metrics at /metrics (vLLM) or /v1/metrics (NIM).
/// </summary>
public sealed class OpenAiBackend : IChatBackend, IMetricsSource, IDisposable
{
    readonly HttpClient _http;
    readonly bool _ownsHttp;
    string? _metricsPath;

    public OpenAiBackend(string endpoint, HttpClient? http = null)
    {
        Endpoint = NormaliseEndpoint(endpoint);
        _ownsHttp = http is null;
        _http = http ?? ObserveHttp.CreateClient();
    }

    /// <summary>How long a metrics GET may take once connected (a new connection has its own <see cref="ObserveHttp.ConnectTimeout"/>).</summary>
    public static readonly TimeSpan MetricsReadTimeout = TimeSpan.FromSeconds(2);

    public string Endpoint { get; }

    /// <summary>When true, requests ask Qwen3-style models not to think (chat_template_kwargs.enable_thinking=false).</summary>
    public bool DisableThinking { get; init; } = true;

    /// <summary>
    /// "http://host:8000/v1/" → "http://host:8000", and "localhost" → "127.0.0.1": .NET tries ::1 first, and on Windows a
    /// refused connect takes about 2 s before it falls back to IPv4, which every new connection to an IPv4-only server
    /// (WSL's relay, the fake server) would pay. WSL2's NAT forwarding and mirrored mode both answer on 127.0.0.1.
    /// </summary>
    public static string NormaliseEndpoint(string endpoint)
    {
        var e = (endpoint ?? "").Trim().TrimEnd('/');
        if (e.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) e = e[..^3];
        if (e.Length > 0 && !e.Contains("://", StringComparison.Ordinal)) e = "http://" + e;
        if (Uri.TryCreate(e, UriKind.Absolute, out var u) && string.Equals(u.Host, "localhost", StringComparison.OrdinalIgnoreCase))
            e = $"{u.Scheme}://127.0.0.1{(u.IsDefaultPort ? "" : ":" + u.Port.ToString(System.Globalization.CultureInfo.InvariantCulture))}{u.AbsolutePath.TrimEnd('/')}";
        return e;
    }

    /// <summary>Null when <paramref name="endpoint"/> (normalised) is an http(s) address; otherwise what is wrong with it.</summary>
    public static string? CheckEndpoint(string endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint)) return "The endpoint is empty: type a server address like http://127.0.0.1:8000.";
        return Uri.TryCreate(endpoint, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host.Length > 0
            ? null
            : $"'{endpoint}' is not an http(s) address like http://127.0.0.1:8000.";
    }

    public static byte[] BuildRequestBody(ChatRequest request, bool disableThinking)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("model", request.Model);
            w.WriteStartArray("messages");
            foreach (var m in request.Messages)
            {
                w.WriteStartObject();
                w.WriteString("role", m.Role);
                w.WriteString("content", m.Content);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteNumber("max_tokens", request.MaxTokens);
            w.WriteNumber("temperature", 0);
            w.WriteBoolean("stream", true);
            w.WriteStartObject("stream_options");
            w.WriteBoolean("include_usage", true);
            w.WriteEndObject();
            if (disableThinking)
            {
                w.WriteStartObject("chat_template_kwargs");
                w.WriteBoolean("enable_thinking", false);
                w.WriteEndObject();
            }
            w.WriteEndObject();
        }
        return ms.ToArray();
    }

    public async IAsyncEnumerable<StreamEvent> StreamAsync(ChatRequest request, [EnumeratorCancellation] CancellationToken ct)
    {
        using var msg = new HttpRequestMessage(HttpMethod.Post, Endpoint + "/v1/chat/completions")
        {
            Content = new ByteArrayContent(BuildRequestBody(request, DisableThinking)),
        };
        msg.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        msg.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        using var resp = await _http.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            throw new ChatBackendException($"HTTP {(int)resp.StatusCode} from {Endpoint}: {Trim(body, 300)}");
        }
        await using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var sse = new SseParser();
        while (!sse.IsDone)
        {
            string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            string? data = line is null ? sse.Flush() : sse.Feed(line);
            if (data is not null)
            {
                var chunk = ChatChunkParser.Parse(data);
                if (chunk.Error is not null) throw new ChatBackendException($"Server error: {Trim(chunk.Error, 300)}");
                if (!string.IsNullOrEmpty(chunk.Reasoning)) yield return new ContentDelta(chunk.Reasoning, Reasoning: true);
                if (!string.IsNullOrEmpty(chunk.Content)) yield return new ContentDelta(chunk.Content);
                if (chunk.FinishReason is not null) yield return new Finished(chunk.FinishReason);
                if (chunk.Usage is not null) yield return new UsageReport(chunk.Usage);
            }
            if (line is null) break;
        }
    }

    /// <summary>
    /// GET /metrics, falling back to /v1/metrics (NIM). Remembers the path that worked. Null: the server answered but
    /// has no metrics. Throws <see cref="HttpRequestException"/> when nothing answered at all (refused, timed out), so
    /// the poller can tell "no metrics" from "the server is gone".
    /// </summary>
    public async Task<(string Text, string Path)?> FetchAsync(CancellationToken ct)
    {
        bool answered = false;
        Exception? failure = null;
        foreach (var path in _metricsPath is null ? ["/metrics", "/v1/metrics"] : new[] { _metricsPath })
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(MetricsReadTimeout);
                using var msg = ObserveHttp.Get(Endpoint + path, cts, MetricsReadTimeout);
                using var resp = await _http.SendAsync(msg, cts.Token).ConfigureAwait(false);
                answered = true;
                if (!resp.IsSuccessStatusCode) continue;
                string text = await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
                if (!text.Contains("# TYPE", StringComparison.Ordinal) && !text.Contains("num_requests", StringComparison.Ordinal)) continue;
                _metricsPath = path;
                return (text, path);
            }
            catch (HttpRequestException e) { failure ??= e; }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                failure ??= new TimeoutException($"{Endpoint}{path} did not answer within {MetricsReadTimeout.TotalSeconds:0} s.");
            }
        }
        _metricsPath = null;
        if (!answered && failure is not null) throw new HttpRequestException($"The server at {Endpoint} is not answering.", failure);
        return null;
    }

    static string Trim(string s, int max) => s.Length <= max ? s.Trim() : s[..max].Trim() + "…";

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}

/// <summary>What /v1/models (and a few cheap GETs) tell us about the server.</summary>
public sealed record ProbeResult(bool Ok, string? Model, string Kind, string? Version, bool IsNim, string Message);

public static class ServerProbe
{
    /// <summary>
    /// GET /v1/models picks the model. vLLM answers GET /version and lists owned_by "vllm"; a NIM answers
    /// GET /v1/metadata. Short timeouts: a missing server must not stall the page.
    /// </summary>
    /// <summary>How long each probe GET may take once connected.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(2.5);

    public static async Task<ProbeResult> ProbeAsync(HttpClient http, string endpoint, CancellationToken ct)
    {
        endpoint = OpenAiBackend.NormaliseEndpoint(endpoint);
        if (OpenAiBackend.CheckEndpoint(endpoint) is { } bad) return new ProbeResult(false, null, "unknown", null, false, bad);
        string? model = null, ownedBy = null;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);
            using var msg = ObserveHttp.Get(endpoint + "/v1/models", cts, Timeout);
            using var resp = await http.SendAsync(msg, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return new ProbeResult(false, null, "unknown", null, false, $"{endpoint}/v1/models answered HTTP {(int)resp.StatusCode}.");
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array && data.GetArrayLength() > 0
                && data[0] is { ValueKind: JsonValueKind.Object } first)
            {
                model = first.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
                ownedBy = first.TryGetProperty("owned_by", out var ob) && ob.ValueKind == JsonValueKind.String ? ob.GetString() : null;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new ProbeResult(false, null, "unknown", null, false, $"No server answered at {endpoint} within {Timeout.TotalSeconds:0.#} s.");
        }
        catch (HttpRequestException e)
        {
            return new ProbeResult(false, null, "unknown", null, false, $"No server at {endpoint} ({Reason(e)}).");
        }
        catch (JsonException)
        {
            return new ProbeResult(false, null, "unknown", null, false, $"{endpoint}/v1/models did not return JSON.");
        }
        catch (Exception e) when (e is UriFormatException or InvalidOperationException or ArgumentException)
        {
            return new ProbeResult(false, null, "unknown", null, false, $"{endpoint} is not a valid address ({e.Message}).");
        }
        if (model is null) return new ProbeResult(false, null, "unknown", null, false, $"{endpoint} serves no model yet.");

        string? version = await GetJsonString(http, endpoint + "/version", "version", ct).ConfigureAwait(false);
        bool nim = await GetOk(http, endpoint + "/v1/metadata", ct).ConfigureAwait(false);
        string kind = nim ? "NIM" : version is not null || string.Equals(ownedBy, "vllm", StringComparison.OrdinalIgnoreCase) ? "vLLM" : "unknown";
        return new ProbeResult(true, model, kind, version, nim, $"Connected to {kind}{(version is null ? "" : " " + version)} at {endpoint}, model {model}.");
    }

    static string Reason(HttpRequestException e) =>
        e.InnerException is System.Net.Sockets.SocketException se ? se.SocketErrorCode switch
        {
            System.Net.Sockets.SocketError.ConnectionRefused => "connection refused",
            System.Net.Sockets.SocketError.HostNotFound => "host not found",
            System.Net.Sockets.SocketError.TimedOut => "timed out",
            _ => se.SocketErrorCode.ToString(),
        } : e.Message;

    static async Task<string?> GetJsonString(HttpClient http, string url, string property, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);
            using var msg = ObserveHttp.Get(url, cts, Timeout);
            using var resp = await http.SendAsync(msg, cts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
        {
            if (ct.IsCancellationRequested) throw;
            return null;
        }
    }

    static async Task<bool> GetOk(HttpClient http, string url, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);
            using var msg = ObserveHttp.Get(url, cts, Timeout);
            using var resp = await http.SendAsync(msg, cts.Token).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            if (ct.IsCancellationRequested) throw;
            return false;
        }
    }
}

/// <summary>
/// The HTTP client Observe uses. A new connection has its own limit (<see cref="ConnectTimeout"/>), and a GET made with
/// <see cref="Get"/> starts its answer deadline only once connected, so a slow connect (a name that resolves to a refused
/// IPv6 address first, say) does not eat the time the server has to answer.
/// </summary>
public static class ObserveHttp
{
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);

    sealed record ConnectHooks(Action Connecting, Action Connected);

    static readonly HttpRequestOptionsKey<ConnectHooks> Hooks = new("observe.connect-hooks");

    public static HttpClient CreateClient() => new(new SocketsHttpHandler
    {
        ConnectTimeout = ConnectTimeout,
        // The default connect, plus the hooks of the request that asked for this connection.
        ConnectCallback = async (context, ct) =>
        {
            context.InitialRequestMessage.Options.TryGetValue(Hooks, out var hooks);
            hooks?.Connecting();
            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await socket.ConnectAsync(context.DnsEndPoint, ct).ConfigureAwait(false); }
            catch { socket.Dispose(); throw; }
            hooks?.Connected();
            return new NetworkStream(socket, ownsSocket: true);
        },
    }) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    /// <summary>
    /// A GET whose deadline <paramref name="deadline"/> (already set to <paramref name="answerWithin"/>) pauses while a new
    /// connection is made for it and restarts once connected. On a reused connection it simply runs.
    /// </summary>
    public static HttpRequestMessage Get(string url, CancellationTokenSource deadline, TimeSpan answerWithin)
    {
        var msg = new HttpRequestMessage(HttpMethod.Get, url);
        msg.Options.Set(Hooks, new ConnectHooks(
            () => Reschedule(deadline, System.Threading.Timeout.InfiniteTimeSpan),
            () => Reschedule(deadline, answerWithin)));
        return msg;
    }

    static void Reschedule(CancellationTokenSource cts, TimeSpan after)
    {
        try { cts.CancelAfter(after); }
        catch (ObjectDisposedException) { }   // the request is long gone; the connection may still serve the next one
    }
}
