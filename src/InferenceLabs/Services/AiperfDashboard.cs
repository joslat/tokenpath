using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace InferenceLabs;

/// <summary>A run to show in AIPerf's dashboard: the name it appears under (a step id, with -cN for one level of a
/// sweep) and its folder (a Windows path).</summary>
public sealed record DashboardRun(string Name, string Dir);

public enum DashboardState { Off, Starting, Running, Failed }

/// <summary>
/// AIPerf's own web dashboard (<c>aiperf plot --dashboard</c>) over one lab's runs: started in WSL, opened in the
/// browser, stopped with Stop or with the app. One at a time: opening it for another lab restarts it.
/// <para>
/// The runs are linked into a temporary folder under their step names, because AIPerf names a run after its folder
/// (otherwise every point would be a timestamp). The plot configuration is Tokenpath's (content/aiperf), with the
/// lab's first charts filled in. Nothing is written into the run folders.
/// </para>
/// </summary>
public sealed class AiperfDashboard
{
    public static AiperfDashboard Shared { get; } = new();

    public const int FirstPort = 8050;
    const string PortMarker = "\u001eIL_DASH_PORT=";
    const string ConfigEnd = "TOKENPATH_PLOT_CONFIG";
    const string MultiMark = "# tokenpath:multi_run_defaults";
    const string SingleMark = "# tokenpath:single_run_defaults";
    static readonly TimeSpan ReadyTimeout = TimeSpan.FromSeconds(120);

    readonly object _gate = new();
    readonly List<string> _recent = new();
    readonly StringBuilder _partial = new();
    WslRunner? _runner;
    int _generation;

    public DashboardState State { get; private set; }
    /// <summary>The lab whose runs are shown (or being started).</summary>
    public string? LabId { get; private set; }
    public int? Port { get; private set; }
    public int RunCount { get; private set; }
    /// <summary>True while a start waits for the dashboard before it to stop.</summary>
    public bool Switching { get; private set; }
    /// <summary>The runs the dashboard was started over: a later run makes it stale.</summary>
    public IReadOnlyList<DashboardRun> Runs { get; private set; } = Array.Empty<DashboardRun>();

    /// <summary>True when these runs differ from the ones the dashboard shows (a run finished since it started).</summary>
    public bool IsStale(IReadOnlyList<DashboardRun> runs) => !runs.SequenceEqual(Runs);
    public string Url => Port is int p ? $"http://127.0.0.1:{p}" : "";
    /// <summary>Why it failed, in a line.</summary>
    public string Detail { get; private set; } = "";
    /// <summary>The script last started, for "What it runs".</summary>
    public string Command { get; private set; } = "";

    /// <summary>Raised on any thread when the state, port or output changes.</summary>
    public event Action? Changed;

    /// <summary>Opens a URL in the browser. Tests replace it.</summary>
    public Action<string> OpenBrowser { get; set; } = url =>
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    };

    public IReadOnlyList<string> RecentLines { get { lock (_gate) return _recent.ToList(); } }

    public bool IsRunningFor(string labId) => State == DashboardState.Running && LabId == labId;

    // ---- the runs

    /// <summary>
    /// The runs of a lab to show: for each AIPerf step that has a latest successful run, that run, or each level of
    /// it when it's a sweep (one concurrency_N folder per level). Folders without AIPerf's summary are skipped.
    /// </summary>
    public static List<DashboardRun> RunsFor(IEnumerable<(string StepId, string Dir)> latest)
    {
        var list = new List<DashboardRun>();
        foreach (var (step, dir) in latest)
        {
            var name = SafeName(step);
            if (File.Exists(Path.Combine(dir, "profile_export_aiperf.json")))
            {
                list.Add(new DashboardRun(name, dir));
                continue;
            }
            if (!Directory.Exists(dir)) continue;
            var levels = Directory.GetDirectories(dir, "concurrency_*")
                .Select(d => (d, n: int.TryParse(Path.GetFileName(d)["concurrency_".Length..], out var c) ? c : int.MaxValue))
                .Where(x => File.Exists(Path.Combine(x.d, "profile_export_aiperf.json")))
                .OrderBy(x => x.n);
            foreach (var (d, n) in levels)
                list.Add(new DashboardRun(n == int.MaxValue ? $"{name}-{Path.GetFileName(d)}" : $"{name}-c{n}", d));
        }
        return list;
    }

    /// <summary>The runs of a lab, from its notebook.</summary>
    public static List<DashboardRun> RunsFor(LabDef lab, Notebook notebook) =>
        RunsFor(lab.AllSteps.Where(s => s.Aiperf)
            .Select(s => notebook.Latest(s.Id) is RunRecord r ? (s.Id, Paths.ResolveRunDir(r.RunDir)) : (s.Id, ""))
            .Where(x => x.Item2 != ""));

    /// <summary>Whether any run recorded GPU readings (aiperf profile --gpu-telemetry).</summary>
    public static bool HasGpuReadings(IEnumerable<DashboardRun> runs) =>
        runs.Any(r => new FileInfo(Path.Combine(r.Dir, "gpu_telemetry_export.jsonl")) is { Exists: true, Length: > 0 });

    static string SafeName(string s)
    {
        var n = Regex.Replace(s, "[^A-Za-z0-9._-]", "-").Trim('.', '-');
        return n.Length > 0 ? n : "run";
    }

    // ---- the configuration and the script

    /// <summary>
    /// Tokenpath's plot configuration for one lab: the template with its two marker lines replaced by the lab's first
    /// charts (from plots.json, or its default entry), leaving out the per-GPU charts when no run has GPU readings.
    /// tools/aiperf/check_plot_config.py composes it the same way.
    /// </summary>
    public static string ComposeConfig(string template, string plotsJson, string labId, bool gpu)
    {
        using var doc = JsonDocument.Parse(plotsJson);
        var root = doc.RootElement;
        var gpuOnly = root.GetProperty("gpu").EnumerateArray().Select(e => e.GetString()!).ToHashSet();
        var pick = root.GetProperty("labs").TryGetProperty(labId, out var lab) ? lab : root.GetProperty("default");
        List<string> Names(string key) => pick.GetProperty(key).EnumerateArray().Select(e => e.GetString()!)
            .Where(n => gpu || !gpuOnly.Contains(n)).ToList();
        var multi = Names("multi");
        var single = Names("single");
        var sb = new StringBuilder();
        foreach (var raw in template.Replace("\r\n", "\n").Split('\n'))
        {
            var t = raw.Trim();
            if (t == MultiMark) foreach (var n in multi) sb.Append("    - ").Append(n).Append('\n');
            else if (t == SingleMark) foreach (var n in single) sb.Append("    - ").Append(n).Append('\n');
            else sb.Append(raw).Append('\n');
        }
        return sb.ToString().TrimEnd('\n') + "\n";
    }

    /// <summary>The config for a lab from the files in content/aiperf.</summary>
    public static string ComposeConfig(string labId, bool gpu) =>
        ComposeConfig(File.ReadAllText(Path.Combine(Paths.Content, "aiperf", "plot_config.yaml")),
            File.ReadAllText(Path.Combine(Paths.Content, "aiperf", "plots.json")), labId, gpu);

    /// <summary>
    /// The bash that starts the dashboard: links the runs under their names in a temporary folder, writes the config
    /// there, finds a free port from <paramref name="startPort"/>, reports it, and runs aiperf plot. The folder goes
    /// when the script ends; leftovers older than 12 hours are cleared first.
    /// </summary>
    public static string BuildCommand(IReadOnlyList<DashboardRun> runs, string config, int startPort = FirstPort)
    {
        if (config.Split('\n').Any(l => l.Trim() == ConfigEnd)) throw new ArgumentException("config contains the heredoc terminator");
        var q = ScriptBuilder.Quote;
        var sb = new StringBuilder();
        sb.Append("# AIPerf's dashboard over this lab's runs. Each run is linked under its step's name, because AIPerf names a run after its folder.\n");
        sb.Append("find /tmp -maxdepth 1 -name 'tokenpath-aiperf.*' -mmin +720 -exec rm -rf {} + 2>/dev/null || true\n");
        sb.Append("V=$(mktemp -d /tmp/tokenpath-aiperf.XXXXXX)\n");
        sb.Append("trap 'rm -rf \"$V\"' EXIT\n");
        foreach (var r in runs)
            sb.Append("ln -s ").Append(q(Paths.ToWsl(r.Dir))).Append(" \"$V\"/").Append(q(r.Name)).Append('\n');
        sb.Append("cat > \"$V/plot_config.yaml\" <<'").Append(ConfigEnd).Append("'\n");
        sb.Append(config.Replace("\r\n", "\n").TrimEnd('\n')).Append('\n');
        sb.Append(ConfigEnd).Append('\n');
        sb.Append("PORT=").Append(startPort).Append('\n');
        sb.Append("while (: > /dev/tcp/127.0.0.1/$PORT) 2>/dev/null; do PORT=$((PORT + 1)); done\n");
        sb.Append("printf '\\036IL_DASH_PORT=%s\\n' \"$PORT\"\n");
        sb.Append("aiperf plot");
        foreach (var r in runs) sb.Append(" \"$V\"/").Append(q(r.Name));
        sb.Append(" --dashboard --theme dark --host 127.0.0.1 --port \"$PORT\" --config \"$V/plot_config.yaml\" --output \"$V/out\"\n");
        return sb.ToString();
    }

    /// <summary>The port the script reported, from one line of its output.</summary>
    public static int? ParsePort(string line)
    {
        int i = line.IndexOf(PortMarker, StringComparison.Ordinal);
        return i >= 0 && int.TryParse(line[(i + PortMarker.Length)..].Trim(), out var p) ? p : null;
    }

    /// <summary>The first port from <paramref name="start"/> that nothing on Windows listens on.</summary>
    public static int FreeWindowsPort(int start = FirstPort)
    {
        for (int p = start; p < start + 50; p++)
        {
            try
            {
                var l = new TcpListener(IPAddress.Loopback, p);
                l.Start();
                l.Stop();
                return p;
            }
            catch (SocketException) { }
        }
        return start;
    }

    // ---- running it

    /// <summary>Starts the dashboard over these runs (stopping one already open) and opens it once it answers.</summary>
    public async Task StartAsync(string labId, IReadOnlyList<DashboardRun> runs)
    {
        // One start at a time: a second click while the old dashboard stops would start a runner nobody tracks.
        if (Switching) return;
        Switching = true;
        Changed?.Invoke();
        try { await StopAsync(); }
        finally { Switching = false; }
        int gen;
        lock (_gate)
        {
            gen = Interlocked.Increment(ref _generation);
            _recent.Clear();
            _partial.Clear();
        }
        LabId = labId;
        Port = null;
        RunCount = runs.Count;
        Runs = runs.ToList();
        Detail = "";
        if (runs.Count == 0)
        {
            Set(DashboardState.Failed, "No AIPerf runs in this lab yet: run a benchmark step first.");
            return;
        }
        string config;
        try { config = ComposeConfig(labId, HasGpuReadings(runs)); }
        catch (Exception e) { Set(DashboardState.Failed, "Couldn't read content/aiperf: " + e.Message); return; }
        Command = BuildCommand(runs, config, FreeWindowsPort());
        var runner = new WslRunner(Paths.Distro);
        runner.Output += (text, _) => OnOutput(text, gen);
        _runner = runner;
        Set(DashboardState.Starting);

        var run = runner.RunAsync(ScriptBuilder.Build(Command, Paths.ToWsl(Paths.Root)));
        _ = WatchReadyAsync(gen, run);
        int code;
        try { code = await run; }
        catch (Exception e) { code = -1; Remember(e.Message); }
        if (gen != _generation) return;
        if (runner.StopRequested) Set(DashboardState.Off);
        else Set(DashboardState.Failed, LastMeaningfulLine() is string l ? l : $"aiperf plot ended (exit code {code}).");
    }

    async Task WatchReadyAsync(int gen, Task run)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var until = DateTime.UtcNow + ReadyTimeout;
        while (gen == _generation && !run.IsCompleted && DateTime.UtcNow < until)
        {
            if (Port is int p)
            {
                try
                {
                    using var r = await http.GetAsync($"http://127.0.0.1:{p}/");
                    if (r.StatusCode == HttpStatusCode.OK)
                    {
                        if (gen != _generation) return;
                        Set(DashboardState.Running);
                        OpenBrowser(Url);
                        return;
                    }
                }
                catch { }
            }
            await Task.Delay(500);
        }
        if (gen == _generation && !run.IsCompleted && State == DashboardState.Starting)
        {
            var msg = $"The dashboard didn't answer within {ReadyTimeout.TotalSeconds:0} s.";
            Remember(msg);
            int mine = Interlocked.Increment(ref _generation); // StartAsync's ending is no longer this run's to report
            var r = _runner;
            _runner = null;
            if (r != null) await r.StopAsync();
            // Another dashboard may have started during the stop: its state isn't this one's to overwrite.
            if (mine == _generation) Set(DashboardState.Failed, msg);
        }
    }

    void OnOutput(string text, int gen)
    {
        if (gen != _generation) return;
        bool changed = false;
        lock (_gate)
        {
            _partial.Append(text.Replace("\r\n", "\n").Replace('\r', '\n'));
            var all = _partial.ToString();
            int nl;
            while ((nl = all.IndexOf('\n')) >= 0)
            {
                var line = all[..nl];
                all = all[(nl + 1)..];
                if (ParsePort(line) is int p) { Port = p; changed = true; continue; }
                if (string.IsNullOrWhiteSpace(line)) continue;
                _recent.Add(line.TrimEnd());
                if (_recent.Count > 40) _recent.RemoveAt(0);
                changed = true;
            }
            _partial.Clear().Append(all);
        }
        if (changed) Changed?.Invoke();
    }

    void Remember(string line)
    {
        lock (_gate)
        {
            _recent.Add(line);
            if (_recent.Count > 40) _recent.RemoveAt(0);
        }
    }

    string? LastMeaningfulLine()
    {
        lock (_gate)
            return _recent.LastOrDefault(l => Regex.IsMatch(l, "error|failed|not found|No such|Traceback|denied|refused", RegexOptions.IgnoreCase))
                ?? _recent.LastOrDefault();
    }

    void Set(DashboardState s, string? detail = null)
    {
        State = s;
        if (detail != null) Detail = detail;
        Changed?.Invoke();
    }

    public async Task StopAsync()
    {
        // The run being stopped may still answer between the stop signal and its exit: it mustn't open the browser.
        Interlocked.Increment(ref _generation);
        var r = _runner;
        _runner = null;
        if (r != null && r.IsRunning) await r.StopAsync();
        if (State is DashboardState.Starting or DashboardState.Running) Set(DashboardState.Off);
    }

    /// <summary>The runner of the dashboard's server, while there is one.</summary>
    public WslRunner? Runner => _runner;

    /// <summary>For app shutdown.</summary>
    public void StopBlocking()
    {
        Interlocked.Increment(ref _generation);
        try { _runner?.StopBlocking(); } catch { }
        _runner = null;
    }
}
