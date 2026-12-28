using InferenceLabs.Observatory.Model;

namespace InferenceLabs.Observatory.Sources;

/// <summary>
/// Polls Prometheus text about every 500 ms, parses it tolerantly and hands snapshots to the hub. It is also what
/// notices a Live server going away (ours, one started in a terminal, a NIM): after <see cref="OfflineAfter"/> polls in
/// a row that get no answer at all, the hub says the server is not connected; the next answer connects it again.
/// </summary>
public sealed class MetricsPoller : IDisposable
{
    /// <summary>Polls in a row with no answer before the server counts as gone (about 1–4 s on Windows).</summary>
    public const int OfflineAfter = 2;

    readonly ObservatoryHub _hub;
    readonly IMetricsSource _source;
    readonly string? _model;
    readonly TimeSpan _interval;
    CancellationTokenSource? _cts;
    Task? _loop;
    int _misses;

    public MetricsPoller(ObservatoryHub hub, IMetricsSource source, string? model, TimeSpan? interval = null)
    {
        _hub = hub; _source = source; _model = model;
        _interval = interval ?? TimeSpan.FromMilliseconds(500);
    }

    public void Start()
    {
        if (_loop is not null) return;
        _misses = 0;
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => Loop(_cts.Token));
    }

    /// <summary>One poll, now (tests and the first frame use it).</summary>
    public async Task PollOnceAsync(CancellationToken ct)
    {
        (string Text, string Path)? got;
        bool answered = true;
        try { got = await _source.FetchAsync(ct).ConfigureAwait(false); }
        catch (Exception e) when (e is HttpRequestException or IOException) { got = null; answered = false; }

        var server = _hub.Server;
        if (!answered)
        {
            _misses++;
            _hub.OnMetricsMissing();
            if (_misses >= OfflineAfter && server.Connected && server.Mode == ObservatoryMode.Live)
                _hub.Server = server with
                {
                    Connected = false, MetricsPath = null,
                    MetricsStatus = "no answer from the server",
                    Message = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"The server at {server.Endpoint} stopped answering at {DateTime.Now:HH:mm:ss}. Start it again: Observe goes back to Live when it answers."),
                };
            else if (server.Connected)
                _hub.Server = server with { MetricsPath = null, MetricsStatus = "no answer from the server (trying again)" };
            return;
        }

        bool back = !server.Connected && server.Mode == ObservatoryMode.Live && _misses >= OfflineAfter;
        _misses = 0;
        if (back)
            server = _hub.Server = server with
            {
                Connected = true,
                Message = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"The server at {server.Endpoint} is answering again ({DateTime.Now:HH:mm:ss})."),
            };
        if (got is not { } r)
        {
            _hub.OnMetricsMissing();
            _hub.Server = server with { MetricsPath = null, MetricsStatus = "/metrics and /v1/metrics not found: server metrics not reported" };
            return;
        }
        var snapshot = VllmMetrics.Read(PrometheusText.Parse(r.Text), _hub.Now, r.Path, _model);
        _hub.OnMetrics(snapshot);
        server = _hub.Server;
        if (server.MetricsPath != r.Path || !server.MetricsStatus.StartsWith("polling", StringComparison.Ordinal))
            _hub.Server = server with { MetricsPath = r.Path, MetricsStatus = $"polling {r.Path} every {_interval.TotalMilliseconds:0} ms" };
    }

    async Task Loop(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(_interval);
        try
        {
            do { await PollOnceAsync(ct).ConfigureAwait(false); }
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException) { }
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        _cts?.Dispose();
        _cts = null;
        _loop = null;
    }

    public void Dispose() => Stop();
}
