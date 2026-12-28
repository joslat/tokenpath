using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Text;

namespace InferenceLabs;

/// <summary>
/// Runs a bash script inside WSL and streams stdout/stderr as it arrives.
///
/// The script goes in on stdin (no quoting problems, and secrets never appear on a command line).
/// It runs under <c>setsid</c>, so it gets its own process group: Stop signals the whole group,
/// which also stops everything AIPerf spawned (it is a set of Python services, not one process).
/// </summary>
public sealed class WslRunner
{
    const string Marker = "\u001eIL_PGID=";
    static readonly UTF8Encoding Utf8NoBom = new(false);

    readonly string _distro;
    Process? _p;

    public WslRunner(string distro) => _distro = distro;

    public int? Pgid { get; private set; }
    public bool IsRunning => _p is { HasExited: false };
    public bool StopRequested { get; private set; }

    /// <summary>A chunk of text and whether it came from stderr. Raised on a background thread.</summary>
    public event Action<string, bool>? Output;

    public async Task<int> RunAsync(string script)
    {
        var psi = NewPsi("--exec", "setsid", "-w", "bash", "-l", "-s");
        _p = new Process { StartInfo = psi };
        _p.Start();
        var pumpOut = Pump(_p.StandardOutput, isErr: false);
        var pumpErr = Pump(_p.StandardError, isErr: true);
        await _p.StandardInput.WriteAsync(script.Replace("\r\n", "\n"));
        _p.StandardInput.Close();
        await _p.WaitForExitAsync();
        await Task.WhenAll(pumpOut, pumpErr);
        return _p.ExitCode;
    }

    ProcessStartInfo NewPsi(params string[] args)
    {
        var psi = new ProcessStartInfo("wsl.exe")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
            StandardInputEncoding = Utf8NoBom,
        };
        psi.ArgumentList.Add("-d");
        psi.ArgumentList.Add(_distro);
        foreach (var a in args) psi.ArgumentList.Add(a);
        WindowsKeys.PassInto(psi);
        return psi;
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
                await Quick($"kill -{sig} -- -{pg} 2>/dev/null || true");
                if (await WaitExit(waitMs)) return;
            }
        }
        try { _p.Kill(entireProcessTree: true); } catch { }
    }

    /// <summary>For app shutdown: best effort, bounded time.</summary>
    public void StopBlocking()
    {
        StopRequested = true;
        if (_p == null || _p.HasExited) return;
        if (Pgid is int pg)
        {
            try { Quick($"kill -TERM -- -{pg} 2>/dev/null || true").Wait(3000); } catch { }
            try { _p.WaitForExit(2000); } catch { }
        }
        try { if (!_p.HasExited) _p.Kill(entireProcessTree: true); } catch { }
    }

    async Task<bool> WaitExit(int ms)
    {
        var t = _p!.WaitForExitAsync();
        return await Task.WhenAny(t, Task.Delay(ms)) == t;
    }

    Task Quick(string bash) => Capture(_distro, bash, 8000);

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
    public static async Task<(int code, string stdout)> Capture(string distro, string script, int timeoutMs = 20000)
    {
        await CaptureGate.WaitAsync();
        try
        {
            int allowed = timeoutMs + (DateTime.UtcNow - _lastAnswer > TimeSpan.FromMinutes(1) ? 60000 : 0);
            var sw = Stopwatch.StartNew();
            var r = new WslRunner(distro);
            var psi = r.NewPsi("--exec", "bash", "-s");
            using var p = new Process { StartInfo = psi };
            p.Start();
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            await p.StandardInput.WriteAsync(script.Replace("\r\n", "\n"));
            p.StandardInput.Close();
            var exit = p.WaitForExitAsync();
            if (await Task.WhenAny(exit, Task.Delay(allowed)) != exit)
            {
                try { p.Kill(true); } catch { }
                LastSeconds = sw.Elapsed.TotalSeconds;
                LastFailure = $"WSL didn't answer within {allowed / 1000} s. If this repeats, run wsl --shutdown in a Windows terminal (it closes open Ubuntu windows), then try again.";
                return (-1, "");
            }
            LastSeconds = sw.Elapsed.TotalSeconds;
            var stdout = await outTask;
            var stderr = (await errTask).Replace("\0", "");
            if (Explain(stderr) is { } why && (p.ExitCode != 0 || stdout.Length == 0))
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

    /// <summary>A failure of WSL itself (not of the script), from wsl.exe's own message, in plain words.</summary>
    public static string? Explain(string stderr)
    {
        if (stderr.Contains("E_UNEXPECTED", StringComparison.Ordinal) || stderr.Contains("Catastrophic failure", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("0x80072746", StringComparison.Ordinal) || stderr.Contains("forcibly closed", StringComparison.OrdinalIgnoreCase))
            return "WSL's service has failed (" + (Regex.Match(stderr, @"Wsl/[\w/]+").Value is { Length: > 0 } code ? code : "WSL error") + "). Run wsl --shutdown in a Windows terminal (it closes open Ubuntu windows), then try again.";
        if (stderr.Contains("no distribution", StringComparison.OrdinalIgnoreCase) || stderr.Contains("WSL_E_DISTRO_NOT_FOUND", StringComparison.Ordinal))
            return $"WSL has no distribution named {Paths.Distro}. Install Ubuntu 24.04 (wsl --install -d Ubuntu-24.04), or set INFERENCELABS_WSL_DISTRO to yours.";
        if (Regex.Match(stderr, @"Wsl/[\w/]+|Error code: \S+") is { Success: true } m)
            return $"WSL reported an error ({m.Value}). Run wsl --shutdown in a Windows terminal, then try again.";
        return null;
    }
}

/// <summary>
/// Keys set as Windows environment variables (user or process scope). WSL doesn't inherit Windows
/// variables, so each wsl.exe gets them under private names listed in WSLENV, and the preamble
/// exports them under their real names. They win over ~/.inferencelabs.env. Values never appear on a
/// command line, in the console or in a file.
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

    public static void PassInto(ProcessStartInfo psi)
    {
        var shared = new List<string>();
        foreach (var n in Names)
            if (Get(n) is string v)
            {
                psi.Environment["IL_WIN_" + n] = v;
                shared.Add($"IL_WIN_{n}/u");
            }
        if (shared.Count == 0) return;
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
