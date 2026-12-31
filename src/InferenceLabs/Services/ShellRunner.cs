using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Text;

namespace InferenceLabs;

/// <summary>
/// Runs a bash script where the labs run (<see cref="ShellHost"/>: WSL on Windows, the machine's bash on Linux) and
/// streams stdout/stderr as it arrives.
///
/// The script goes in on stdin (no quoting problems, and secrets never appear on a command line).
/// It runs under <c>setsid</c>, so it gets its own process group: Stop signals the whole group,
/// which also stops everything AIPerf spawned (it is a set of Python services, not one process).
/// </summary>
public sealed class ShellRunner
{
    const string Marker = "\u001eIL_PGID=";

    readonly ShellHost _host;
    Process? _p;

    public ShellRunner() : this(ShellHost.Current) { }
    public ShellRunner(ShellHost host) => _host = host;

    public int? Pgid { get; private set; }
    /// <summary>Set only once the shell has started, so a start that failed never reads as running.</summary>
    public bool IsRunning { get { try { return _p is { HasExited: false }; } catch (InvalidOperationException) { return false; } } }
    public bool StopRequested { get; private set; }

    /// <summary>A chunk of text and whether it came from stderr. Raised on a background thread.</summary>
    public event Action<string, bool>? Output;

    public async Task<int> RunAsync(string script)
    {
        var p = new Process { StartInfo = _host.ScriptProcess(login: true, ownGroup: true) };
        try { p.Start(); }
        catch (System.ComponentModel.Win32Exception)
        {
            p.Dispose();
            Output?.Invoke(_host.Unavailable + "\n", true);
            return -1;
        }
        _p = p;
        var pumpOut = Pump(p.StandardOutput, isErr: false);
        var pumpErr = Pump(p.StandardError, isErr: true);
        await p.StandardInput.WriteAsync(script.Replace("\r\n", "\n"));
        p.StandardInput.Close();
        await p.WaitForExitAsync();
        await Task.WhenAll(pumpOut, pumpErr);
        return p.ExitCode;
    }

    async Task Pump(StreamReader reader, bool isErr)
    {
        var buf = new char[4096];
        var pending = new StringBuilder();
        bool markerSeen = isErr; // the process-group marker only ever comes on stdout
        int n;
        while ((n = await reader.ReadAsync(buf, 0, buf.Length)) > 0)
        {
            var s = new string(buf, 0, n);
            if (!markerSeen)
            {
                pending.Append(s);
                var text = pending.ToString();
                int i = text.IndexOf(Marker, StringComparison.Ordinal);
                if (i >= 0)
                {
                    int nl = text.IndexOf('\n', i);
                    if (nl < 0) continue;
                    if (int.TryParse(text[(i + Marker.Length)..nl].Trim(), out var pg)) Pgid = pg;
                    s = text[..i] + text[(nl + 1)..];
                }
                else if (text.Length < 16384) continue;
                else s = text;
                markerSeen = true;
                pending.Clear();
            }
            if (s.Length > 0) Output?.Invoke(s, isErr);
        }
        // No marker: the script never started, and what came is wsl.exe's own message (in UTF-16, so drop the NULs).
        if (!markerSeen && pending.Length > 0) Output?.Invoke(pending.ToString().Replace("\0", ""), isErr);
    }

    /// <summary>Ctrl-C first (AIPerf shuts down cleanly on SIGINT), then TERM, then KILL.</summary>
    public async Task StopAsync()
    {
        StopRequested = true;
        if (_p == null || _p.HasExited) return;
        if (Pgid is int pg)
        {
            foreach (var (sig, waitMs) in new[] { ("INT", 5000), ("TERM", 2500), ("KILL", 1500) })
            {
                await Signal(_host, $"kill -{sig} -- -{pg} 2>/dev/null || true", 8000).ConfigureAwait(false);
                if (await WaitExit(waitMs).ConfigureAwait(false)) return;
            }
        }
        try { _p.Kill(entireProcessTree: true); } catch { }
    }

    /// <summary>For app shutdown: best effort, bounded time.</summary>
    public void StopBlocking() => StopAllBlocking([this]);

    /// <summary>
    /// For app shutdown: stops every runner given, with one shell per host. TERM to each process group, up to 4 s
    /// for them to go, then KILL to what's left, so no server keeps the GPU or its port after the window closes.
    /// Synchronous and outside the gate: it runs on the UI thread as the window closes, where an await would never come back.
    /// Killing wsl.exe alone isn't enough: that ends the Windows side, while the Linux processes run on.
    /// </summary>
    public static void StopAllBlocking(IEnumerable<ShellRunner?> runners)
    {
        var live = runners.OfType<ShellRunner>().Distinct().Where(r => r.IsRunning).ToList();
        foreach (var r in live) r.StopRequested = true;
        foreach (var byDistro in live.Where(r => r.Pgid != null).GroupBy(r => r._host))
        {
            var groups = string.Join(" ", byDistro.Select(r => r.Pgid!.Value).Distinct());
            var script = $"G='{groups}'; for g in $G; do kill -TERM -- -$g 2>/dev/null; done; "
                + "for i in $(seq 20); do a=0; for g in $G; do kill -0 -- -$g 2>/dev/null && a=1; done; [ $a = 0 ] && exit 0; sleep 0.2; done; "
                + "for g in $G; do kill -KILL -- -$g 2>/dev/null; done; exit 0";
            try
            {
                using var p = new Process { StartInfo = byDistro.Key.OneLine(script) };
                p.Start();
                if (!p.WaitForExit(7000)) try { p.Kill(true); } catch { }
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            foreach (var r in byDistro) try { r._p!.WaitForExit(1000); } catch (InvalidOperationException) { }
        }
        foreach (var r in live) try { if (!r._p!.HasExited) r._p.Kill(entireProcessTree: true); } catch { }
    }

    /// <summary>Send a signal now, not behind Setup's checks in the gate: Stop must not wait a minute and a half.</summary>
    static async Task Signal(ShellHost host, string bash, int timeoutMs)
    {
        try
        {
            using var p = new Process { StartInfo = host.OneLine(bash) };
            p.Start();
            var exit = p.WaitForExitAsync();
            if (await Task.WhenAny(exit, Task.Delay(timeoutMs)).ConfigureAwait(false) != exit) try { p.Kill(true); } catch { }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    async Task<bool> WaitExit(int ms)
    {
        var t = _p!.WaitForExitAsync();
        return await Task.WhenAny(t, Task.Delay(ms)) == t;
    }

    // Short scripts run one at a time: several wsl.exe starting together while Ubuntu boots is slow, and on
    // this kind of machine it has also coincided with WSL's service failing (Wsl/Service/E_UNEXPECTED).
    static readonly SemaphoreSlim CaptureGate = new(1, 1);
    static DateTime _lastAnswer = DateTime.MinValue;

    /// <summary>Why the last short script failed, in plain words, or "" after a success.</summary>
    public static string LastFailure { get; private set; } = "";

    /// <summary>How long the last short script took, including any WSL start-up (seconds).</summary>
    public static double LastSeconds { get; private set; }

    /// <summary>
    /// Run a short script and collect its stdout. Nothing is shown anywhere. When WSL may have shut down (no answer
    /// in the last minute), the timeout gets a minute more: a cold start takes 20 s or more on some machines.
    /// </summary>
    public static async Task<(int code, string stdout)> Capture(string script, int timeoutMs = 20000)
    {
        var host = ShellHost.Current;
        // ConfigureAwait(false) throughout: a caller that blocks the UI thread on this must not stop the gate's release.
        await CaptureGate.WaitAsync().ConfigureAwait(false);
        try
        {
            int allowed = timeoutMs + (host.IsWsl && DateTime.UtcNow - _lastAnswer > TimeSpan.FromMinutes(1) ? 60000 : 0);
            var sw = Stopwatch.StartNew();
            using var p = new Process { StartInfo = host.ScriptProcess(login: false, ownGroup: false) };
            try { p.Start(); }
            catch (System.ComponentModel.Win32Exception)
            {
                LastSeconds = sw.Elapsed.TotalSeconds;
                LastFailure = host.Unavailable;
                return (-1, "");
            }
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            await p.StandardInput.WriteAsync(script.Replace("\r\n", "\n")).ConfigureAwait(false);
            p.StandardInput.Close();
            var exit = p.WaitForExitAsync();
            if (await Task.WhenAny(exit, Task.Delay(allowed)).ConfigureAwait(false) != exit)
            {
                try { p.Kill(true); } catch { }
                LastSeconds = sw.Elapsed.TotalSeconds;
                LastFailure = host.NoAnswer(allowed / 1000);
                return (-1, "");
            }
            LastSeconds = sw.Elapsed.TotalSeconds;
            var stdout = await outTask.ConfigureAwait(false);
            var stderr = (await errTask.ConfigureAwait(false)).Replace("\0", "");
            // wsl.exe writes its own errors (no such distribution, say) to stdout, in UTF-16, so with NULs read as UTF-8.
            // A script's own output has none, and is never read as a WSL failure.
            if (host.Explain(p.ExitCode != 0 && stdout.Contains('\0') ? stderr + "\n" + stdout.Replace("\0", "") : stderr) is { } why && (p.ExitCode != 0 || stdout.Length == 0))
            {
                LastFailure = why;
                return (p.ExitCode == 0 ? -1 : p.ExitCode, stdout);
            }
            _lastAnswer = DateTime.UtcNow;
            LastFailure = "";
            return (p.ExitCode, stdout);
        }
        finally { CaptureGate.Release(); }
    }

    /// <summary>A failure of the shell's host itself (not of the script), in plain words: WSL's own message on Windows.</summary>
    public static string? Explain(string stderr) => ShellHost.Current.Explain(stderr);
}

/// <summary>
/// Keys from the environment the app was started from: on Windows, Windows environment variables (user or process
/// scope). WSL doesn't inherit Windows variables, so each wsl.exe gets them under private names listed in WSLENV; on
/// Linux the run inherits them under the same private names. The preamble exports them under their real names, so
/// they win over ~/.inferencelabs.env on both. Values never appear on a command line, in the console or in a file.
/// </summary>
public static class WindowsKeys
{
    public static readonly string[] Names = { "NVIDIA_API_KEY", "HF_TOKEN" };

    /// <summary>Other Windows variable names accepted for a key, checked in order after the real name.</summary>
    static readonly Dictionary<string, string[]> Aliases = new()
    {
        ["NVIDIA_API_KEY"] = new[] { "NGC_API_KEY" },
        ["HF_TOKEN"] = new[] { "HUGGING_FACE_INFERENCE_LABS_READ", "HUGGING_FACE_HUB_TOKEN" },
    };

    /// <summary>The Windows variable that supplies a key, or null.</summary>
    public static string? SourceName(string name)
    {
        foreach (var n in Aliases.TryGetValue(name, out var a) ? a.Prepend(name) : new[] { name })
            if (Read(n) != null) return n;
        return null;
    }

    public static string? Get(string name) => SourceName(name) is string n ? Read(n) : null;

    static string? Read(string n)
    {
        var v = Environment.GetEnvironmentVariable(n);
        if (string.IsNullOrWhiteSpace(v))
            try { v = Environment.GetEnvironmentVariable(n, EnvironmentVariableTarget.User); } catch { v = null; }
        return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
    }

    public static bool Has(string name) => Get(name) != null;

    /// <summary>Sets the keys under their private names (and, for WSL, lists them in WSLENV so they cross into it).</summary>
    public static void PassInto(ProcessStartInfo psi, bool viaWslenv = true)
    {
        var shared = new List<string>();
        foreach (var n in Names)
            if (Get(n) is string v)
            {
                psi.Environment["IL_WIN_" + n] = v;
                shared.Add($"IL_WIN_{n}/u");
            }
        if (shared.Count == 0 || !viaWslenv) return;
        var existing = Environment.GetEnvironmentVariable("WSLENV");
        if (!string.IsNullOrEmpty(existing)) shared.Insert(0, existing);
        psi.Environment["WSLENV"] = string.Join(":", shared);
    }

    /// <summary>Bash: export the Windows-provided values under their real names; NGC_API_KEY (Docker, NIM) defaults to the NVIDIA key.</summary>
    public const string Import =
        "for __v in NVIDIA_API_KEY HF_TOKEN; do __w=\"IL_WIN_$__v\"; if [ -n \"${!__w:-}\" ]; then export \"$__v=${!__w}\"; fi; unset \"$__w\"; done; unset __v __w\n" +
        "if [ -z \"${NGC_API_KEY:-}\" ] && [ -n \"${NVIDIA_API_KEY:-}\" ]; then export NGC_API_KEY=\"$NVIDIA_API_KEY\"; fi\n";
}

public static class ScriptBuilder
{
    /// <summary>
    /// Wraps a step's command. Everything is inside a function so bash reads the whole script
    /// before running any of it (a child process can then never swallow the rest of stdin).
    /// The function runs in a subshell so the step's own exit code reaches the app: a login shell runs
    /// ~/.bash_logout as it exits, and with set -e still on, Ubuntu's default one turns any code into 1.
    /// </summary>
    public static string Build(string command, string wslRoot) =>
        "__il_main() {\n" +
        "printf '\\036IL_PGID=%s\\n' \"$$\"\n" +
        Preamble(wslRoot) +
        command.Replace("\r\n", "\n").TrimEnd() + "\n" +
        "}\n" +
        "( __il_main ) < /dev/null\n";

    /// <summary>What the app adds before every command (shown in the UI under "What the app adds").</summary>
    public static string Preamble(string wslRoot) =>
        "set -e -o pipefail\n" +
        "export PYTHONUNBUFFERED=1 PYTHONIOENCODING=utf-8 COLUMNS=150\n" +
        "export PATH=\"$HOME/.local/bin:$PATH\"\n" +
        "if [ -f \"$HOME/.inferencelabs.env\" ]; then . \"$HOME/.inferencelabs.env\"; fi\n" +
        WindowsKeys.Import +
        "if [ -f \"$HOME/.venvs/inferencelabs/bin/activate\" ]; then . \"$HOME/.venvs/inferencelabs/bin/activate\"; fi\n" +
        $"cd {Quote(wslRoot)}\n";

    public static string Quote(string s) => "'" + s.Replace("'", "'\"'\"'") + "'";
}
