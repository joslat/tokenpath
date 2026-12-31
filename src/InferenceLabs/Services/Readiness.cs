using System.Diagnostics;
using System.Text;
using System.Text.Json;
using InferenceSizer.Core;

namespace InferenceLabs;

/// <summary>One line of the setup page.</summary>
public sealed record ReadyCheck(
    string Id, string Group, string Title, Level Level, string Summary,
    string Detail = "", string? FixLabel = null, string? FixAction = null);

/// <summary>Everything the setup page knows, saved to runs/setup.json (statuses only, never key values).</summary>
public sealed class ReadyReport
{
    public DateTime? LocalAt { get; set; }
    public DateTime? OnlineAt { get; set; }
    public List<ReadyCheck> Rows { get; set; } = new();
    /// <summary>nvidia-smi's line for the card (name, memory, driver, compute capability), or empty.</summary>
    public string Gpu { get; set; } = "";

    /// <summary>Setup's groups, in order: the first is the machine's ("Windows & WSL", or "This Linux machine").</summary>
    public static string[] GroupOrder => new[] { ShellHost.Current.SetupGroup, "Python tools", "Keys", "Online services", "For later labs" };

    /// <summary>Must be fine before Lab 1 can run end to end.</summary>
    static readonly HashSet<string> Blocking = new() { "wsl", "python", "curl", "key-nv", "hf-tokenizer", "nv-endpoint" };
    static readonly HashSet<string> Bench = new() { "uv", "aiperf" };

    /// <summary>The verdict for the header chip, the Setup page and the lab banners. It talks about Lab 1 only while
    /// Lab 1 is still to do: once it's done, the same checks are about the labs after it.</summary>
    public (Level level, string headline, string chip) Headline(bool lab1Done = false)
    {
        if (Rows.Count == 0) return (Level.Info, "Not checked yet", "Not checked");
        var bad = Rows.Where(r => r.Level == Level.Bad && r.Group != "For later labs").ToList();
        if (bad.Count > 0) return (Level.Bad, $"{bad.Count} thing{(bad.Count == 1 ? "" : "s")} to fix{(lab1Done ? "" : " before Lab 1")}", $"{bad.Count} to fix");
        // Lab 1 installs the bench, so after it a missing bench is an old check's word, not a step to take.
        if (!lab1Done && Rows.Any(r => Bench.Contains(r.Id) && r.Level != Level.Good))
            return (Level.Warn, "Ready to start Lab 1: its steps 2–3 install uv and AIPerf", "Install the bench");
        if (OnlineAt == null) return (Level.Info, "Ready locally. Run the online checks to test your keys and the endpoint", "Check online");
        if (Rows.Any(r => Blocking.Contains(r.Id) && r.Level == Level.Warn))
            return (Level.Warn, lab1Done ? "Ready, with warnings below" : "Ready for Lab 1, with warnings below", "Ready, see warnings");
        return lab1Done ? (Level.Good, "Ready", "Ready") : (Level.Good, "Ready for Lab 1", "Ready for Lab 1");
    }

    public static ReadyReport Load()
    {
        try
        {
            var f = Path.Combine(Paths.Runs, "setup.json");
            if (File.Exists(f)) return JsonSerializer.Deserialize<ReadyReport>(File.ReadAllText(f)) ?? new();
        }
        catch { }
        return new();
    }

    public void Save()
    {
        if (Notebook.ReadOnly) return; // a snapshot shows the checks, it doesn't keep them
        try
        {
            Directory.CreateDirectory(Paths.Runs);
            var f = Path.Combine(Paths.Runs, "setup.json");
            File.WriteAllText(f + ".tmp", JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(f + ".tmp", f, overwrite: true);
        }
        catch { }
    }
}

/// <summary>
/// The checks behind the setup page. Local checks read Windows variables and run one batch script
/// in WSL (plus one simulated new terminal). Online checks run curl inside WSL, the same network path
/// AIPerf uses. Keys reach curl as a config line on stdin, never as an argument, and only status codes
/// come back.
/// </summary>
public static class Readiness
{
    const string Marker = ">>> inference-labs keys >>>";

    // ------------------------------------------------------------------ local

    /// <summary>The local checks, and nvidia-smi's line for the card (empty when it didn't answer, null when Ubuntu
    /// didn't run at all, so the last reading still stands).</summary>
    public static async Task<(List<ReadyCheck> Rows, string? Gpu)> LocalAsync(string distro, GpuRegistry cards)
    {
        var (rows, kv) = await LocalRowsAsync(distro, cards);
        return (rows, kv == null ? null : Get(kv, "gpu"));
    }

    static async Task<(List<ReadyCheck>, Dictionary<string, string>?)> LocalRowsAsync(string distro, GpuRegistry cards)
    {
        // One after the other: the first call may have to boot Ubuntu, and two at once only slows that down.
        var (code, stdout) = await ShellRunner.Capture(LocalScript, 45000);
        double startSeconds = ShellRunner.LastSeconds;
        var kv = Parse(stdout);
        var tv = code == 0 ? Parse(await TerminalAsync()) : new Dictionary<string, string>();
        var rows = new List<ReadyCheck>();
        var host = ShellHost.Current;
        string W = host.SetupGroup;
        const string P = "Python tools", K = "Keys", L = "For later labs";

        // The row keeps the id "wsl" on every host: the rest of the app reads it as "the labs' shell answered".
        if (code != 0 || !kv.ContainsKey("os"))
        {
            rows.Add(new("wsl", W, host.SetupTitle, Level.Bad, "Couldn't run a command in it.",
                ShellRunner.LastFailure.Length > 0 ? ShellRunner.LastFailure : host.CantRunHint));
            return (rows, null);
        }
        rows.Add(new("wsl", W, host.SetupTitle, Level.Good, kv["os"], $"kernel {Get(kv, "kernel")}"));
        // systemd waiting forever on a service (snapd and landscape-client on stock Ubuntu WSL images) makes every
        // WSL start after a pause slow, and wsl.exe then prints "Failed to start the systemd user session".
        if (host.IsWsl && StuckBoot(Get(kv, "boot"), Get(kv, "stuck"), Get(kv, "snaps")) is { } sb)
            rows.Add(new("boot", W, "Ubuntu's start-up", Level.Warn,
                $"never finishes: waiting on {string.Join(", ", sb.Units)} (this check took {startSeconds:0} s)",
                "WSL waits for those services each time Ubuntu starts after a pause, so the first command takes 20 s or more, and many print \"Failed to start the systemd user session\"." +
                (sb.Fix is { } fix
                    ? $" They aren't needed here{(sb.NoSnaps ? " (no snaps are installed)" : "")}. To switch them off, run this in an Ubuntu terminal, then wsl --shutdown in Windows: {fix}"
                    : " Check them with: systemctl list-jobs")));
        rows.Add(new("machine", W, "CPU and memory", Level.Info, $"{Get(kv, "nproc")} cores, {Get(kv, "mem_gb")} GB RAM{host.MemoryNote}",
            "AIPerf starts up to 0.75 × cores − 1 worker processes; plenty for these labs."));
        if (double.TryParse(Get(kv, "disk_gb"), out var disk))
            rows.Add(new("disk", W, host.IsWsl ? "Free disk in your Ubuntu home" : "Free disk in your home folder", disk >= 60 ? Level.Good : disk >= 20 ? Level.Info : Level.Warn,
                $"{disk:0} GB free", "Lab 1 needs little. vLLM takes about 11 GB here (Labs 2 to 5 and 10 to 12) and the models a few GB more. " +
                (host.IsWsl ? "Lab 5's NIM image goes on C:, where Docker keeps its images, so it doesn't count here."
                            : "Lab 5's NIM image goes where Docker keeps its images, usually /var/lib/docker.")));
        rows.Add(Get(kv, "curl") == "1"
            ? new("curl", W, "curl", Level.Good, "installed", "The smoke test and the online checks use it.")
            : new("curl", W, "curl", Level.Bad, "not installed", "sudo apt install curl"));

        var py = Get(kv, "python");
        bool pyOk = Version.TryParse(py, out var pv) && pv.Major == 3 && pv.Minor is >= 11 and <= 13;
        rows.Add(new("python", P, "Python 3.11–3.13", pyOk ? Level.Good : Level.Bad,
            py.Length > 0 ? $"Python {py}{(Get(kv, "ensurepip") == "1" ? "" : " (no ensurepip: fine, uv doesn't need it)")}" : "python3 not found",
            pyOk ? "" : "AIPerf needs 3.11 to 3.13. uv can install one: uv python install 3.12"));
        var uv = Get(kv, "uv");
        rows.Add(uv.Length > 0
            ? new("uv", P, "uv", Level.Good, $"uv {uv}")
            : new("uv", P, "uv", Level.Warn, "not installed yet", "Lab 1 step 2 installs it into ~/.local/bin.", "Lab 1 · step 2", "lab1:uv"));
        var ai = Get(kv, "aiperf");
        rows.Add(ai.Length > 0
            ? new("aiperf", P, "AIPerf in ~/.venvs/inferencelabs", Level.Good, $"AIPerf {ai}")
            : new("aiperf", P, "AIPerf in ~/.venvs/inferencelabs", Level.Warn,
                Get(kv, "venv") == "1" ? "the venv exists but AIPerf isn't in it" : "not installed yet",
                "Lab 1 step 3 creates the venv and installs AIPerf.", "Lab 1 · step 3", "lab1:venv"));

        rows.Add(KeyRow("key-nv", "NVIDIA API key", "NVIDIA_API_KEY", Get(kv, "app_NVIDIA_API_KEY"), "nvapi-", Level.Bad,
            "Needed for the hosted endpoint (Lab 1 section 3)."));
        rows.Add(KeyRow("key-hf", "Hugging Face token", "HF_TOKEN", Get(kv, "app_HF_TOKEN"), "hf_", Level.Warn,
            "Needed for gated tokenizers (Meta's Llama, for example) and model downloads in later labs. Lab 1's Nemotron tokenizer is public, so Lab 1 works without it."));
        var ngc = Info(Get(kv, "app_NGC_API_KEY"));
        rows.Add(ngc.len > 0
            ? new("key-ngc", K, "NGC_API_KEY for Docker and NIM", Level.Good, $"set from the NVIDIA key ({ngc.len} characters)", "docker login nvcr.io and the NIM containers read this name (Lab 5).")
            : new("key-ngc", K, "NGC_API_KEY for Docker and NIM", Level.Info, "not set", "The app derives it from the NVIDIA key once that's set. Needed from Lab 5."));
        rows.Add(TerminalRow(tv, Get(kv, "bashrc_block") == "1"));

        rows.Add(GpuRow(Get(kv, "gpu"), cards));
        var docker = Get(kv, "docker");
        rows.Add(docker.Length > 0
            ? new("docker", L, host.IsWsl ? "Docker in Ubuntu" : "Docker", Level.Good, $"Docker Engine {docker}")
            : new("docker", L, host.IsWsl ? "Docker in Ubuntu" : "Docker", Level.Info, "not available", host.DockerHint));
        return (rows, kv);
    }

    static ReadyCheck KeyRow(string id, string title, string name, string info, string prefix, Level missing, string why)
    {
        var (len, pre) = Info(info);
        if (len == 0)
            return new(id, "Keys", title, missing, "not set", why + $" Set {ShellHost.Current.KeySource(name)}, or use the Set keys button.", "Set keys…", "keys");
        var src = KeyStore.Source(name);
        return pre == prefix
            ? new(id, "Keys", title, Level.Good, $"reaches the app's runs · {len} characters, {prefix}… · from {src}", why)
            : new(id, "Keys", title, Level.Warn, $"set ({len} characters) but doesn't start with {prefix}", "Check that you copied the whole key. " + why, "Set keys…", "keys");
    }

    static ReadyCheck TerminalRow(Dictionary<string, string> tv, bool block)
    {
        bool wsl = ShellHost.Current.IsWsl;
        string title = wsl ? "Keys in your own Ubuntu terminals" : "Keys in your own terminals";
        var names = new[] { "NVIDIA_API_KEY", "NGC_API_KEY", "HF_TOKEN" };
        var seen = names.Where(n => Info(Get(tv, n)).len > 0).ToList();
        var missing = names.Except(seen).ToList();
        var nvSrc = WindowsKeys.SourceName("NVIDIA_API_KEY");
        var hfSrc = WindowsKeys.SourceName("HF_TOKEN");
        // WSLENV only means something in WSL; on Linux a terminal has the same environment the app started in.
        var wslenv = wsl ? (Environment.GetEnvironmentVariable("WSLENV", EnvironmentVariableTarget.User) ?? "").Split(':').Select(s => s.Split('/')[0]).ToHashSet() : null;
        var notShared = wslenv is null ? new List<string>() : new[] { nvSrc, hfSrc }.OfType<string>().Where(n => !wslenv.Contains(n)).ToList();
        var detail = $"A new terminal sees: {(seen.Count > 0 ? string.Join(", ", seen) : "none of them")}. " +
                     "The app passes keys to its own runs either way; this matters when you type commands yourself and for Docker/NIM in Lab 5.";
        if (missing.Count == 0) return new("terminal-keys", "Keys", title, Level.Good, "NVIDIA_API_KEY, NGC_API_KEY and HF_TOKEN are all there", detail);
        var fixes = new List<string>();
        if (notShared.Count > 0) fixes.Add($"add {string.Join(" and ", notShared)} to your Windows WSLENV variable");
        if (!block) fixes.Add("add a block to ~/.bashrc that exports the standard names (no values stored)");
        return new("terminal-keys", "Keys", title, Level.Warn, $"missing: {string.Join(", ", missing)}",
            detail + (fixes.Count > 0 ? " Fix it will " + string.Join(", and ", fixes) + ". Open terminals need reopening afterwards."
                                      : wsl ? " Reopen your terminals (or run wsl --shutdown once)." : " Reopen your terminals, or set the keys in ~/.inferencelabs.env."),
            fixes.Count > 0 ? "Fix it" : null, fixes.Count > 0 ? "fix-terminal" : null);
    }

    /// <summary>The services Ubuntu's start-up is stuck on, and the command that switches off the ones these labs don't need.</summary>
    public sealed record Boot(IReadOnlyList<string> Units, string? Fix, bool NoSnaps);

    /// <summary>
    /// From `systemctl is-system-running`, the running jobs of `systemctl list-jobs` and the number of installed snaps:
    /// null when start-up finished. snapd is only offered for switching off when no snaps are installed.
    /// </summary>
    public static Boot? StuckBoot(string boot, string stuck, string snaps)
    {
        var units = stuck.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (boot != "starting" || units.Length == 0) return null;
        bool noSnaps = snaps == "0";
        var off = units.Where(u => u.StartsWith("landscape", StringComparison.Ordinal) || (noSnaps && u.StartsWith("snapd", StringComparison.Ordinal))).ToList();
        if (off.Any(u => u.StartsWith("snapd", StringComparison.Ordinal))) off = off.Union(new[] { "snapd.service", "snapd.socket", "snapd.seeded.service" }).ToList();
        return new Boot(units, off.Count > 0 ? "sudo systemctl disable --now " + string.Join(" ", off.Distinct()) : null, noSnaps);
    }

    /// <summary>The keys as a lab's run sees them: ~/.inferencelabs.env, then the app's environment over it.</summary>
    const string RunKeys = "if [ -f \"$HOME/.inferencelabs.env\" ]; then . \"$HOME/.inferencelabs.env\"; fi\n" + WindowsKeys.Import;

    static string LocalScript =>
        "export PATH=\"$HOME/.local/bin:$PATH\"\n" + RunKeys + """
        kv() { printf '%s=%s\n' "$1" "$2"; }
        keyinfo() { local x="${!1:-}" p=other; case "$x" in nvapi-*) p=nvapi- ;; hf_*) p=hf_ ;; "") p=- ;; esac; printf '%s:%s' "${#x}" "$p"; }
        if [ -r /etc/os-release ]; then . /etc/os-release; fi
        kv os "${PRETTY_NAME:-Linux}"
        kv kernel "$(uname -r)"
        kv nproc "$(nproc)"
        kv mem_gb "$(awk '/MemTotal/ {printf "%.0f", $2/1048576}' /proc/meminfo)"
        kv disk_gb "$(df -BG --output=avail "$HOME" | tail -1 | tr -dc 0-9)"
        kv curl "$(command -v curl >/dev/null && echo 1 || echo 0)"
        kv python "$(python3 --version 2>&1 | awk '{print $2}')"
        kv ensurepip "$(python3 -c 'import ensurepip' 2>/dev/null && echo 1 || echo 0)"
        kv uv "$(uv --version 2>/dev/null | awk '{print $2}')"
        kv venv "$([ -x "$HOME/.venvs/inferencelabs/bin/python" ] && echo 1 || echo 0)"
        kv aiperf "$("$HOME/.venvs/inferencelabs/bin/python" -c 'import importlib.metadata as m; print(m.version("aiperf"))' 2>/dev/null)"
        kv app_NVIDIA_API_KEY "$(keyinfo NVIDIA_API_KEY)"
        kv app_HF_TOKEN "$(keyinfo HF_TOKEN)"
        kv app_NGC_API_KEY "$(keyinfo NGC_API_KEY)"
        kv bashrc_block "$(grep -q '>>> inference-labs keys >>>' "$HOME/.bashrc" 2>/dev/null && echo 1 || echo 0)"
        # compute_cap needs a recent driver: without it, ask again for the other three.
        g=$(timeout 8 nvidia-smi --query-gpu=name,memory.total,driver_version,compute_cap --format=csv,noheader 2>/dev/null) || g=$(timeout 8 nvidia-smi --query-gpu=name,memory.total,driver_version --format=csv,noheader 2>/dev/null)
        kv gpu "$(printf '%s\n' "$g" | head -1)"
        kv docker "$(timeout 8 docker version --format '{{.Server.Version}}' 2>/dev/null)"
        kv boot "$(systemctl is-system-running 2>/dev/null)"
        kv stuck "$(systemctl list-jobs --no-legend 2>/dev/null | awk '$4 == "running" { printf "%s ", $2 }')"
        kv snaps "$(snap list 2>/dev/null | tail -n +2 | wc -l | tr -dc 0-9)"
        """ + "\n";

    /// <summary>What a newly opened terminal sees (in WSL: WSLENV and the Windows user variables, then ~/.bashrc).</summary>
    static async Task<string> TerminalAsync()
    {
        var psi = ShellHost.Current.NewTerminal("for v in NVIDIA_API_KEY NGC_API_KEY HF_TOKEN; do x=\"${!v:-}\"; printf '%s=%s:\\n' \"$v\" \"${#x}\"; done");
        try
        {
            using var p = Process.Start(psi)!;
            p.StandardInput.Close();
            var outTask = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            var exit = p.WaitForExitAsync();
            if (await Task.WhenAny(exit, Task.Delay(15000)) != exit) { try { p.Kill(true); } catch { } return ""; }
            return await outTask;
        }
        catch { return ""; }
    }

    /// <summary>Adds the key variables to WSLENV and the name-mapping block to ~/.bashrc (only what's missing).</summary>
    public static async Task<string?> FixTerminalAsync(string distro)
    {
        var nvSrc = WindowsKeys.SourceName("NVIDIA_API_KEY");
        var hfSrc = WindowsKeys.SourceName("HF_TOKEN");
        bool wsl = ShellHost.Current.IsWsl;
        if (wsl)
        {
            var cur = Environment.GetEnvironmentVariable("WSLENV", EnvironmentVariableTarget.User) ?? "";
            var parts = cur.Split(':', StringSplitOptions.RemoveEmptyEntries).ToList();
            foreach (var n in new[] { nvSrc, hfSrc }.OfType<string>())
                if (!parts.Any(p => p.Split('/')[0] == n)) parts.Add(n + "/u");
            var next = string.Join(":", parts);
            if (next != cur) Environment.SetEnvironmentVariable("WSLENV", next, EnvironmentVariableTarget.User);
        }

        var lines = BashrcBlock(wsl, nvSrc, hfSrc);
        var script =
            "f=\"$HOME/.bashrc\"\n" +
            $"if grep -q {ScriptBuilder.Quote(Marker)} \"$f\" 2>/dev/null; then echo present; exit 0; fi\n" +
            "if [ -f \"$f\" ] && [ ! -f \"$f.bak-inferencelabs\" ]; then cp \"$f\" \"$f.bak-inferencelabs\"; fi\n" +
            $"printf '\\n%s' {ScriptBuilder.Quote(lines.ToString().Replace("\r\n", "\n"))} >> \"$f\"\n" +
            "echo added\n";
        var (code, stdout) = await ShellRunner.Capture(script, 15000);
        return code == 0 && (stdout.Contains("added") || stdout.Contains("present")) ? null : wsl ? "Couldn't update ~/.bashrc in WSL." : "Couldn't update ~/.bashrc.";
    }

    /// <summary>The block Fix it appends to ~/.bashrc: the standard names from aliases, on Linux the key file for what's
    /// still missing (a key the environment has wins, as in the app's runs), then NGC_API_KEY. It holds no key values.</summary>
    public static string BashrcBlock(bool wsl, string? nvSrc, string? hfSrc)
    {
        var lines = new StringBuilder();
        lines.AppendLine("# " + Marker);
        lines.AppendLine(wsl ? "# The keys live in Windows user environment variables and reach WSL through WSLENV."
                             : "# The keys come from your environment, else from ~/.inferencelabs.env (what Set keys... saves).");
        lines.AppendLine("# Here they also get the standard names the tools look for. No key values are stored in this file.");
        if (hfSrc != null && hfSrc != "HF_TOKEN")
            lines.AppendLine($"if [ -z \"${{HF_TOKEN:-}}\" ] && [ -n \"${{{hfSrc}:-}}\" ]; then export HF_TOKEN=\"${hfSrc}\"; fi");
        if (nvSrc != null && nvSrc != "NVIDIA_API_KEY")
            lines.AppendLine($"if [ -z \"${{NVIDIA_API_KEY:-}}\" ] && [ -n \"${{{nvSrc}:-}}\" ]; then export NVIDIA_API_KEY=\"${nvSrc}\"; fi");
        if (!wsl)   // a key your environment already has (under its name or an alias, above) wins, as in the app's runs
            lines.AppendLine("if [ -f \"$HOME/.inferencelabs.env\" ]; then __il_nv=\"${NVIDIA_API_KEY:-}\"; __il_hf=\"${HF_TOKEN:-}\"; . \"$HOME/.inferencelabs.env\"; "
                + "if [ -n \"$__il_nv\" ]; then export NVIDIA_API_KEY=\"$__il_nv\"; fi; if [ -n \"$__il_hf\" ]; then export HF_TOKEN=\"$__il_hf\"; fi; unset __il_nv __il_hf; fi");
        lines.AppendLine("if [ -z \"${NGC_API_KEY:-}\" ] && [ -n \"${NVIDIA_API_KEY:-}\" ]; then export NGC_API_KEY=\"$NVIDIA_API_KEY\"; fi");
        lines.AppendLine("# <<< inference-labs keys <<<");
        return lines.ToString().Replace("\r\n", "\n");
    }

    // ------------------------------------------------------------------ online

    public static async Task<List<ReadyCheck>> OnlineAsync(string distro, string model, string tokenizer, string url)
    {
        const string O = "Online services";
        var q = ScriptBuilder.Quote;
        var script = RunKeys + $"tok={q(tokenizer)}; model={q(model)}; url={q(url.TrimEnd('/'))}\n" + """
            kv() { printf '%s=%s\n' "$1" "$2"; }
            auth() { printf 'header = "Authorization: Bearer %s"\n' "$1"; }
            hfhead() { if [ -n "${HF_TOKEN:-}" ]; then auth "$HF_TOKEN" | curl -s -o /dev/null -I -w '%{http_code}' --max-time 20 -K - "$1"; else curl -s -o /dev/null -I -w '%{http_code}' --max-time 20 "$1"; fi; }
            if [ -n "${HF_TOKEN:-}" ]; then kv hf_whoami "$(auth "$HF_TOKEN" | curl -s -o /dev/null -w '%{http_code}' --max-time 20 -K - https://huggingface.co/api/whoami-v2)"; else kv hf_whoami none; fi
            if [ -z "$tok" ] || [ "$tok" = builtin ]; then kv hf_tok builtin; else kv hf_tok "$(hfhead "https://huggingface.co/$tok/resolve/main/tokenizer.json")"; fi
            kv hf_meta "$(hfhead https://huggingface.co/meta-llama/Llama-3.1-8B-Instruct/resolve/main/tokenizer.json)"
            kv nv_listed "$(curl -s --max-time 20 "$url/v1/models" | grep -cE "\"id\": ?\"$model\"")"
            if [ -n "${NVIDIA_API_KEY:-}" ]; then
              out=$(mktemp)
              kv nv_chat "$(auth "$NVIDIA_API_KEY" | curl -s -o "$out" -w '%{http_code}' --max-time 40 -K - -H 'Content-Type: application/json' \
                -d "{\"model\":\"$model\",\"messages\":[{\"role\":\"user\",\"content\":\"Say OK\"}],\"max_tokens\":1}" "$url/v1/chat/completions")"
              kv nv_body "$(head -c 240 "$out" | tr -d '\r\n')"
              [ -n "$out" ] && rm -f -- "$out"
            else kv nv_chat nokey; fi
            """ + "\n";
        var (code, stdout) = await ShellRunner.Capture(script, 90000);
        var kv = Parse(stdout);
        var rows = new List<ReadyCheck>();
        if (code != 0 && kv.Count == 0)
        {
            rows.Add(ShellHost.Current.IsWsl
                ? new("online", O, "Online checks", Level.Bad, "Couldn't run them in WSL.", "Is WSL running and does it have network access?")
                : new("online", O, "Online checks", Level.Bad, "Couldn't run them.", "Does this machine have network access?"));
            return rows;
        }

        rows.Add(Get(kv, "hf_whoami") switch
        {
            "none" => new("hf-token", O, "Hugging Face accepts your token", Level.Info, "no token set", "Fine while Lab 1's tokenizer is public (the Nemotron default is)."),
            "200" => new("hf-token", O, "Hugging Face accepts your token", Level.Good, "HTTP 200"),
            "401" => new("hf-token", O, "Hugging Face accepts your token", Level.Bad, "HTTP 401: token rejected", "Create a new read token on huggingface.co and update your variable.", "Set keys…", "keys"),
            var c => new("hf-token", O, "Hugging Face accepts your token", Level.Warn, $"HTTP {Code(c)}", "Network trouble, or Hugging Face is down. Try again."),
        });
        var t = Get(kv, "hf_tok");
        rows.Add(t switch
        {
            "builtin" => new("hf-tokenizer", O, "Tokenizer for Lab 1", Level.Good, "builtin (no download)", "Only right for the mock. Hosted runs should count with the model's own tokenizer."),
            "200" or "302" or "307" => new("hf-tokenizer", O, "Tokenizer for Lab 1", Level.Good, $"{tokenizer} downloads (HTTP {t})"),
            "401" or "403" => new("hf-tokenizer", O, "Tokenizer for Lab 1", Level.Bad, $"{tokenizer} is gated for you (HTTP {t})",
                "Request access on its Hugging Face page, or use an ungated copy of the same tokenizer.", "Lab 1 parameters", "lab1:params"),
            "404" => new("hf-tokenizer", O, "Tokenizer for Lab 1", Level.Bad, $"{tokenizer} not found (HTTP 404)", "Check the repo name in Lab 1's Tokenizer parameter.", "Lab 1 parameters", "lab1:params"),
            var c => new("hf-tokenizer", O, "Tokenizer for Lab 1", Level.Warn, $"{tokenizer}: HTTP {Code(c)}", "Network trouble? Try again."),
        });
        var m = Get(kv, "hf_meta");
        rows.Add(m switch
        {
            "200" or "302" or "307" => new("hf-meta", O, "Meta Llama 3.1 access (gated, later labs)", Level.Good, "approved"),
            "403" => new("hf-meta", O, "Meta Llama 3.1 access (gated, later labs)", Level.Info, "pending (HTTP 403)", "Meta approves requests by hand. Not needed for Lab 1, which uses a public Nemotron tokenizer."),
            "401" => new("hf-meta", O, "Meta Llama 3.1 access (gated, later labs)", Level.Info, "needs a token (HTTP 401)", "Set HF_TOKEN, then request access on the model page."),
            var c => new("hf-meta", O, "Meta Llama 3.1 access (gated, later labs)", Level.Info, $"HTTP {Code(c)}"),
        });
        var listed = Get(kv, "nv_listed") is var l && l.Length > 0 && l != "0";
        var listNote = listed ? $"{model} is in the endpoint's public model list." : $"{model} isn't in the endpoint's public model list (which may be incomplete).";
        var body = ApiMessage(Get(kv, "nv_body"));
        var c2 = Get(kv, "nv_chat");
        const string nt = "NVIDIA endpoint answers (1 hosted request)";
        rows.Add(c2 switch
        {
            "nokey" => new("nv-endpoint", O, nt, Level.Bad, "no NVIDIA key", "Set NVIDIA_API_KEY first.", "Set keys…", "keys"),
            "200" => new("nv-endpoint", O, nt, Level.Good, $"key accepted, {model} answered", listNote),
            "401" or "403" => new("nv-endpoint", O, nt, Level.Bad, $"key rejected (HTTP {c2})", Trim(body), "Set keys…", "keys"),
            "410" => new("nv-endpoint", O, nt, Level.Bad, $"{model} is retired (HTTP 410 Gone)",
                Trim(body) + " Pick a current model from build.nvidia.com and set it, with its tokenizer, in Lab 1's parameters.", "Lab 1 parameters", "lab1:params"),
            "404" when System.Text.RegularExpressions.Regex.IsMatch(body, "not found for (your )?account", System.Text.RegularExpressions.RegexOptions.IgnoreCase) =>
                new("nv-endpoint", O, nt, Level.Bad, $"{model} isn't enabled for your account (HTTP 404)",
                    listNote + " Open the model's page on build.nvidia.com (it may ask you to accept its terms) and check again, or pick another model in Lab 1's parameters. " + Trim(body),
                    "Lab 1 parameters", "lab1:params"),
            "404" or "422" => new("nv-endpoint", O, nt, Level.Bad, $"{model} isn't served (HTTP {c2})",
                listNote + " Pick a model from build.nvidia.com and set it, with its tokenizer, in Lab 1's parameters. " + Trim(body), "Lab 1 parameters", "lab1:params"),
            "429" => new("nv-endpoint", O, nt, Level.Warn, "rate-limited right now (HTTP 429)", "Wait a minute and check again."),
            "000" or "" => new("nv-endpoint", O, nt, Level.Bad, "no answer (timeout or no network)", url),
            var c => new("nv-endpoint", O, nt, Level.Warn, $"HTTP {c}", Trim(body)),
        });
        return rows;
    }

    // ------------------------------------------------------------------ helpers

    static Dictionary<string, string> Parse(string stdout)
    {
        var d = new Dictionary<string, string>();
        foreach (var raw in stdout.Replace("\r", "").Split('\n'))
        {
            int i = raw.IndexOf('=');
            if (i > 0 && raw[..i].All(ch => char.IsLetterOrDigit(ch) || ch == '_')) d[raw[..i]] = raw[(i + 1)..].Trim();
        }
        return d;
    }

    /// <summary>Setup's GPU row: what nvidia-smi said, and whether Tokenpath knows the card's bus width and bandwidth.</summary>
    public static ReadyCheck GpuRow(string line, GpuRegistry cards)
    {
        const string L = "For later labs";
        string T = ShellHost.Current.IsWsl ? "NVIDIA GPU in Ubuntu" : "NVIDIA GPU";
        if (GpuReading.Parse(line) is not { } r)
            return new("gpu", L, T, Level.Info, "nvidia-smi didn't answer", ShellHost.Current.GpuDriverHint);
        var summary = string.Join(" · ", new[]
        {
            GpuProfile.ShortName(r.Name),
            $"{r.MemoryMiB / 1024:0.#} GB",
            r.Driver is { } d ? $"driver {d}" : null,
            r.ComputeCapability is { } c ? $"compute {c}" : null,
        }.Where(x => x != null));
        if (cards.Match(r) is { } g)
            return new("gpu", L, T, Level.Good, summary,
                $"Recognised as the {g.Name}: {GpuText.Specs(g)}. Labs 2, 11 and 12 take its bandwidth from here, and Labs 2 and 5 its bus width. " +
                "Labs 2 to 5 and 10 to 12 serve small models with vLLM (Qwen3 0.6B to 4B), chosen to fit in 8 GB.");
        return new("gpu", L, T, Level.Warn, summary,
            "Not in Tokenpath's card list (content/gpus), so its bus width and bandwidth are unknown. Type the bus width into Labs 2 " +
            "and 5 and the bandwidth into Labs 2, 11 and 12 (each value's help says where to look). Adding your card's file is a welcome contribution.");
    }

    static string Get(Dictionary<string, string> d, string k) => d.TryGetValue(k, out var v) ? v : "";

    /// <summary>"70:nvapi-" → (70, "nvapi-"). The terminal check prints "70:" (length only).</summary>
    static (int len, string prefix) Info(string s)
    {
        var parts = s.Split(':', 2);
        return (int.TryParse(parts[0], out var n) ? n : 0, parts.Length > 1 ? parts[1] : "");
    }

    /// <summary>The human sentence out of an API error body ("detail", "message" or "error.message"), else the raw text.</summary>
    static string ApiMessage(string body) =>
        System.Text.RegularExpressions.Regex.Replace(ApiMessageRaw(body), @"account '[^']*'", "your account");

    static string ApiMessageRaw(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var r = doc.RootElement;
            foreach (var k in new[] { "detail", "message" })
                if (r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String) return v.GetString()!;
            if (r.TryGetProperty("error", out var e))
            {
                if (e.ValueKind == JsonValueKind.String) return e.GetString()!;
                if (e.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String) return m.GetString()!;
            }
        }
        catch { }
        return body;
    }

    static string Code(string c) => c is "" or "000" ? "no answer" : c;
    static string Trim(string body) => body.Length > 200 ? body[..200] + "…" : body;
}
