using System.Globalization;
using System.Text.RegularExpressions;

using InferenceLabs.Observatory;


namespace InferenceLabs;

/// <summary>
/// Observe's local server, run through the labs' own steps so there is only ever one of it and its runs are
/// recorded where they belong: Lab 2's "Install vLLM" step installs, Lab 5's check step downloads the model,
/// and Lab 5's "Serve the model with vLLM" step serves it (port and model are Lab 5's parameters).
/// </summary>
public sealed class LabServer : ILocalServer
{
    readonly Func<string, LabView?> _lab;
    readonly Func<IEnumerable<LabView>> _open;
    readonly Action<string, string?> _navigate;
    string? _version;
    bool? _uv, _installed, _model;
    Task? _check;
    bool _checking => _check is { IsCompleted: false };
    StepView? _ran;      // the step this page started last
    string _blocked = ""; // why the last start couldn't happen
    string _blockedId = ""; // the setup step it belongs to
    // From the last check: WSL itself, Ubuntu's start-up, the GPU, the disk, and a vLLM started outside this app.
    string _wslError = "";
    bool? _wslOk;
    double _wslSeconds;
    Readiness.Boot? _boot;
    string _gpuName = "", _driver = "";
    double? _gpuTotalGb, _gpuFreeGb;
    int? _diskGb;
    bool _ext;

    public LabServer(Func<string, LabView?> lab, Func<IEnumerable<LabView>> open, Action<string, string?> navigate)
    {
        _lab = lab;
        _open = open;
        _navigate = navigate;
    }

    StepView? Step(string lab, string id) => _lab(lab)?.Ctx.Steps.FirstOrDefault(s => s.Id == id);
    StepView? Uv => Step("lab1", "uv");
    StepView? InstallStep => Step("lab2", "vllm");
    StepView? CheckStep => Step("lab5", "check");
    StepView? Serve => Step("lab5", "vllm");

    /// <summary>Where Lab 2 installs vLLM. INFERENCELABS_VLLM_VENV points the check elsewhere (tests use a stand-in).</summary>
    static string Venv => Environment.GetEnvironmentVariable("INFERENCELABS_VLLM_VENV") is { Length: > 0 } v ? v : "$HOME/.venvs/vllm";

    string Model => _lab("lab5")?.Ctx.Param("model") is { Length: > 0 } m ? m : "Qwen/Qwen3-0.6B";
    string Port => _lab("lab5")?.Ctx.Param("port") is { Length: > 0 } p ? p : "8000";

    public string Endpoint => $"http://127.0.0.1:{Port}";
    public string Name => $"vLLM{(_version is { } v ? " " + v : "")} · {Model} · port {Port}";

    /// <summary>A server step of any open lab, other than Lab 5's vLLM, that is running (Lab 2's, say).</summary>
    (LabView lab, StepView step)? Other()
    {
        var serve = Serve;
        foreach (var lv in _open())
            foreach (var s in lv.Ctx.Steps)
                if (s.Kind == "service" && s.IsRunning && !ReferenceEquals(s, serve)) return (lv, s);
        return null;
    }

    public LocalServerState State
    {
        get
        {
            if (Uv is { IsRunning: true } || InstallStep is { IsRunning: true }) return LocalServerState.Installing;
            if (CheckStep is { IsRunning: true }) return LocalServerState.Downloading;
            if (Serve is { IsRunning: true } s) return s.ServiceReady ? LocalServerState.Ready : LocalServerState.Starting;
            if (Other() is not null) return LocalServerState.OtherRunning;
            if (_wslError.Length > 0 || _blocked.Length > 0 || _ran is { LastExit: int c and not 0, LastStopped: false }) return LocalServerState.Failed;
            if (_checking || _installed is null) return LocalServerState.Checking;
            if (_installed == false) return LocalServerState.NotInstalled;
            if (_model == false) return LocalServerState.ModelMissing;
            return LocalServerState.Stopped;
        }
    }

    public string Detail => State switch
    {
        LocalServerState.Checking => ShellHost.Current.IsWsl
            ? "Checking your Ubuntu for vLLM and the model. The first WSL call after a pause can take 20 s."
            : "Checking for vLLM and the model.",
        LocalServerState.NotInstalled => _uv == false
            ? "vLLM isn't installed yet, and neither is uv, which installs it. Install does both: uv (seconds), then vLLM 0.19.1 in ~/.venvs/vllm (a few minutes, about 11 GB)."
            : $"vLLM isn't installed yet. Install puts vLLM 0.19.1 in ~/.venvs/vllm, as Lab 2 does: a few minutes, about 11 GB in your {(ShellHost.Current.IsWsl ? "Ubuntu " : "")}home folder.",
        LocalServerState.ModelMissing => $"vLLM {_version} is installed, but {Model} isn't downloaded yet. Download fetches it into the Hugging Face cache (about 1.5 GB).",
        LocalServerState.Installing => Line(InstallStep is { IsRunning: true } i ? i : Uv, "Installing…"),
        LocalServerState.Downloading => Line(CheckStep, "Checking and downloading…"),
        LocalServerState.Starting => Line(Serve, "Starting: loading the weights, then capturing CUDA graphs. About a minute."),
        LocalServerState.Ready => $"Ready: answering at {Endpoint}.",
        LocalServerState.OtherRunning => Other() is { } o ? $"Lab {o.lab.Ctx.Lab.Number}'s \"{o.step.Title}\" is running: press Live to watch it (only one model fits in 8 GB)." : "",
        LocalServerState.Failed => _wslError.Length > 0 ? _wslError : _blocked.Length > 0 ? _blocked
            : $"{_ran?.Title} ended with exit {_ran?.LastExit}: {Clip(_ran?.LastLine)}. Full output shows the rest.",
        _ => "Not running. Start loads the model in about a minute; Observe then connects by itself.",
    };

    static string Line(StepView? s, string fallback) => s?.LastLine is { Length: > 0 } l ? Clip(l) : fallback;

    static string Clip(string? s)
    {
        s = Regex.Replace(s ?? "", @"\x1b\[[0-9;]*m", "").Trim();
        return s.Length > 150 ? s[..147] + "…" : s;
    }

    /// <summary>A check already running is shared: everyone who asks waits for the same answer.</summary>
    public Task CheckAsync() => _check is { IsCompleted: false } running ? running : (_check = CheckCoreAsync());

    async Task CheckCoreAsync()
    {
        await Task.Yield();
        {
            string model = Regex.IsMatch(Model, @"^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$") ? Model.Replace("/", "--") : "none";
            string script =
                $"VENV=\"{Venv}\"\n" +
                "V=$(ls -d \"$VENV\"/lib/python3*/site-packages/vllm-*.dist-info 2>/dev/null | head -n 1)\n" +
                "if [ -x \"$VENV/bin/vllm\" ] && [ -n \"$V\" ]; then V=${V##*/vllm-}; echo \"vllm=${V%.dist-info}\"; else echo vllm=; fi\n" +
                "if command -v uv >/dev/null 2>&1 || [ -x ~/.local/bin/uv ]; then echo uv=1; else echo uv=0; fi\n" +
                $"if ls \"${{HF_HOME:-$HOME/.cache/huggingface}}/hub/models--{model}/snapshots\"/*/config.json >/dev/null 2>&1; then echo model=1; else echo model=0; fi\n" +
                "echo \"boot=$(systemctl is-system-running 2>/dev/null)\"\n" +
                "echo \"stuck=$(systemctl list-jobs --no-legend 2>/dev/null | awk '$4 == \"running\" { printf \"%s \", $2 }')\"\n" +
                "echo \"snaps=$(snap list 2>/dev/null | tail -n +2 | wc -l | tr -dc 0-9)\"\n" +
                "NS=$(command -v nvidia-smi || echo /usr/lib/wsl/lib/nvidia-smi)\n" +
                "echo \"gpu=$(timeout 8 \"$NS\" --query-gpu=name,memory.total,memory.free,driver_version --format=csv,noheader,nounits 2>/dev/null | head -n 1)\"\n" +
                "echo \"disk=$(df -BG --output=avail \"$HOME\" 2>/dev/null | tail -n 1 | tr -dc 0-9)\"\n" +
                "if pgrep -f 'vllm serve' >/dev/null 2>&1; then echo ext=1; else echo ext=0; fi\n";
            _wslError = "";
            _wslOk = null;
            int code; string stdout;
            try { (code, stdout) = await ShellRunner.Capture(script, 30000); }
            catch (Exception e) { (code, stdout) = (-1, ""); _wslError = $"Couldn't start {(ShellHost.Current.IsWsl ? "wsl.exe" : "bash")}: {e.Message}"; }
            _wslSeconds = ShellRunner.LastSeconds;
            if (code != 0)
            {
                if (_wslError.Length == 0) _wslError = ShellRunner.LastFailure.Length > 0 ? ShellRunner.LastFailure : $"Couldn't run a command in {ShellHost.Current.Name}.";
                _wslOk = false;
                return;
            }
            _wslOk = true;
            var kv = stdout.Split('\n').Select(l => l.Trim().Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);
            _version = kv.GetValueOrDefault("vllm") is { Length: > 0 } v ? v : null;
            _installed = _version != null;
            _uv = kv.GetValueOrDefault("uv") == "1";
            _model = kv.GetValueOrDefault("model") == "1";
            // A start-up stuck on a service slows only WSL, which boots Ubuntu on demand.
            _boot = ShellHost.Current.IsWsl ? Readiness.StuckBoot(kv.GetValueOrDefault("boot", ""), kv.GetValueOrDefault("stuck", ""), kv.GetValueOrDefault("snaps", "")) : null;
            var g = kv.GetValueOrDefault("gpu", "").Split(',', StringSplitOptions.TrimEntries);
            _gpuName = g.Length >= 4 ? g[0] : "";
            _gpuTotalGb = g.Length >= 4 && double.TryParse(g[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t / 1024 : null;
            _gpuFreeGb = g.Length >= 4 && double.TryParse(g[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f / 1024 : null;
            _driver = g.Length >= 4 ? g[3] : "";
            _diskGb = int.TryParse(kv.GetValueOrDefault("disk"), out var d) ? d : null;
            _ext = kv.GetValueOrDefault("ext") == "1";
            _blocked = "";
            _blockedId = "";
        }
    }

    async Task RunAsync(params StepView?[] steps)
    {
        _blocked = "";
        foreach (var s in steps)
        {
            if (s is null) { _blocked = "That lab step isn't available: is the lab content complete?"; _blockedId = "vllm"; return; }
            if (s.WhyNot(fromElsewhere: true) is { } why) { _blocked = $"{s.Title}: {why}"; _blockedId = SetupId(s); return; }
            _ran = s;
            await s.RunAsync(fromElsewhere: true);
            if (s.LastExit is not 0) return;
        }
        await CheckAsync();
    }

    public void Install() => _ = _uv == false ? RunAsync(Uv, InstallStep) : RunAsync(InstallStep);

    public void Download() => _ = RunAsync(CheckStep);

    public void Start()
    {
        _blocked = "";
        _blockedId = "server";
        if (Serve is not { } s) { _blocked = "Lab 5's server step isn't available."; return; }
        if (s.IsRunning) return;
        if (s.WhyNot(fromElsewhere: true) is { } why) { _blocked = $"{s.Title}: {why}"; return; }
        _ran = s;
        _ = s.RunAsync(fromElsewhere: true); // returns when the server stops
    }

    public async Task StopAsync()
    {
        if (Serve is { IsRunning: true } s) await s.StopAsync();
    }

    public void ShowOutput()
    {
        var st = State;
        if (st is LocalServerState.Installing or LocalServerState.NotInstalled) _navigate(Uv is { IsRunning: true } ? "lab1" : "lab2", Uv is { IsRunning: true } ? "uv" : "vllm");
        else if (st is LocalServerState.Downloading or LocalServerState.ModelMissing) _navigate("lab5", "check");
        else if (st is LocalServerState.OtherRunning && Other() is { } o) _navigate(o.lab.Ctx.Lab.Id, o.step.Id);
        else if (_ran is { } r && st is LocalServerState.Failed) _navigate(r == Uv ? "lab1" : r == InstallStep ? "lab2" : "lab5", r.Id);
        else _navigate("lab5", "vllm");
    }

    string SetupId(StepView? s) => ReferenceEquals(s, Uv) ? "uv" : ReferenceEquals(s, InstallStep) ? "vllm" : ReferenceEquals(s, CheckStep) ? "model" : "server";

    /// <summary>Why the step for this setup id failed last, or null: a run that ended badly, or a start that couldn't happen.</summary>
    string? FailureOf(string id)
    {
        if (_blocked.Length > 0 && _blockedId == id) return _blocked;
        if (_ran is { LastExit: int c and not 0, LastStopped: false } r && SetupId(r) == id)
            return $"\"{r.Title}\" ended with exit {c}: {Clip(r.LastLine)}";
        return null;
    }

    static SetupStep Wait(string id, string title, string why) => new(id, title, SetupState.Waiting, why);

    public IReadOnlyList<SetupStep> Steps
    {
        get
        {
            var st = State;
            var list = new List<SetupStep>();
            bool up = _wslOk == true && _wslError.Length == 0;
            var host = ShellHost.Current;
            string shell = host.IsWsl ? "WSL" : "bash";
            string after = _wslError.Length > 0 ? $"after {shell} answers" : "checking…";

            if (_wslError.Length > 0)
                list.Add(new("wsl", shell, SetupState.Problem, _wslError)
                {
                    Action = "Check again",
                    Fix = _wslError.Contains("wsl --shutdown", StringComparison.Ordinal) ? "wsl --shutdown" : null,
                    FixWhere = "a Windows terminal (it closes open Ubuntu windows)",
                });
            else if (!up)
                list.Add(new("wsl", shell, SetupState.Checking, host.IsWsl ? $"Asking {Paths.Distro}… the first WSL call after a pause can take 20 s or more." : "Asking bash…"));
            else
                list.Add(new("wsl", shell, SetupState.Done, $"{(host.IsWsl ? Paths.Distro : "bash")} answered in {_wslSeconds:0.0} s"));

            if (!up) list.Add(Wait("boot", "Start-up", after));
            else if (_boot is { } b)
                list.Add(new("boot", "Start-up", SetupState.Warning,
                    $"Ubuntu's start-up never finishes: it waits on {string.Join(", ", b.Units)}. So the first command after a pause takes 20 s or more. Everything still works."
                    + (b.Fix is null ? " See which with: systemctl list-jobs" : b.NoSnaps ? " No snaps are installed, so you can switch them off." : ""))
                {
                    Fix = b.Fix,
                    FixWhere = "an Ubuntu terminal, then wsl --shutdown in a Windows terminal",
                });
            else list.Add(new("boot", "Start-up", SetupState.Done, ShellHost.Current.IsWsl ? "Ubuntu finished starting" : "nothing to wait for"));

            bool serving = st is LocalServerState.Starting or LocalServerState.Ready or LocalServerState.OtherRunning;
            if (!up) list.Add(Wait("gpu", "GPU", after));
            else if (_gpuName.Length == 0)
                list.Add(ShellHost.Current.IsWsl
                    ? new("gpu", "GPU", SetupState.Problem,
                        "nvidia-smi in Ubuntu doesn't see a GPU. WSL gets the GPU through the Windows NVIDIA driver: install or update it from nvidia.com, then run wsl --update.")
                      { Action = "Check again", Fix = "wsl --update", FixWhere = "a Windows terminal, after updating the NVIDIA driver" }
                    : new("gpu", "GPU", SetupState.Problem,
                        "nvidia-smi doesn't see a GPU. Install NVIDIA's Linux driver (your distribution's driver package, or nvidia.com), restart, and check that nvidia-smi lists the card.")
                      { Action = "Check again" });
            else
            {
                string name = _gpuName.Replace("NVIDIA GeForce ", "", StringComparison.Ordinal);
                string mem = _gpuFreeGb is double fr && _gpuTotalGb is double to ? $"{fr:0.0} of {to:0} GB free" : "memory unknown";
                if (!serving && _gpuFreeGb is < 3.0)
                    list.Add(new("gpu", "GPU", SetupState.Warning,
                        $"{name} · {mem}. vLLM gets only the memory {(ShellHost.Current.IsWsl ? "Windows leaves" : "other programs leave")} free, and {Model} needs about 3 GB with its cache. Close games, video and other GPU-heavy apps, then Check again.")
                    { Action = "Check again" });
                else
                    list.Add(new("gpu", "GPU", SetupState.Done, $"{name} · driver {_driver} · " + (serving ? "in use by the server" : mem)));
            }

            if (!up) list.Add(Wait("uv", "uv", after));
            else if (Uv is { IsRunning: true }) list.Add(new("uv", "uv", SetupState.Running, "Installing uv into ~/.local/bin: a few seconds. vLLM comes next."));
            else if (FailureOf("uv") is { } fu) list.Add(new("uv", "uv", SetupState.Problem, fu) { Action = "Try again" });
            else if (_uv == true) list.Add(new("uv", "uv", SetupState.Done, "installed: it sets up vLLM's Python"));
            else list.Add(new("uv", "uv", SetupState.ToDo, "uv installs vLLM and its Python. Install sets up uv first (seconds), then vLLM.") { Action = "Install" });

            bool vllmOk = _installed == true;
            if (!up) list.Add(Wait("vllm", "vLLM", after));
            else if (InstallStep is { IsRunning: true }) list.Add(new("vllm", "vLLM", SetupState.Running, "Installing vLLM 0.19.1 into ~/.venvs/vllm, as Lab 2 does: a few minutes, about 11 GB. PyTorch and the CUDA libraries are most of it."));
            else if (FailureOf("vllm") is { } fv) list.Add(new("vllm", "vLLM", SetupState.Problem, fv) { Action = "Try again" });
            else if (vllmOk) list.Add(new("vllm", "vLLM", SetupState.Done, $"{_version} in ~/.venvs/vllm"));
            else if (_diskGb is < 12)
                list.Add(new("vllm", "vLLM", SetupState.Warning,
                    $"Not installed, and only {_diskGb} GB is free in your {(ShellHost.Current.IsWsl ? "Ubuntu " : "")}home folder: vLLM takes about 11 GB, and the models more. Free some space, then Install.")
                { Action = "Install vLLM" });
            else list.Add(new("vllm", "vLLM", SetupState.ToDo, "Not installed. Install vLLM puts 0.19.1 in ~/.venvs/vllm, as Lab 2 does: a few minutes, about 11 GB.") { Action = "Install vLLM" });

            if (!up || !vllmOk) list.Add(Wait("model", "Model", up ? "after vLLM: the download uses vLLM's own hf tool" : after));
            else if (CheckStep is { IsRunning: true }) list.Add(new("model", "Model", SetupState.Running, $"Downloading {Model} into the Hugging Face cache (Lab 5's check step). Files already there are skipped."));
            else if (FailureOf("model") is { } fm) list.Add(new("model", "Model", SetupState.Problem, fm) { Action = "Try again" });
            else if (_model == true) list.Add(new("model", "Model", SetupState.Done, $"{Model} is in the Hugging Face cache"));
            else list.Add(new("model", "Model", SetupState.ToDo, $"{Model} isn't downloaded yet. Download fetches it into the Hugging Face cache.") { Action = "Download" });

            if (st == LocalServerState.OtherRunning)
                list.Add(new("server", "Server", SetupState.Done, Detail));
            else if (!up || !vllmOk || _model != true) list.Add(Wait("server", "Server", "after the model"));
            else if (st == LocalServerState.Starting) list.Add(new("server", "Server", SetupState.Running, $"Starting vLLM on port {Port}: it loads {Model}, sizes the KV cache from the free GPU memory, then captures CUDA graphs. About a minute."));
            else if (st == LocalServerState.Ready) list.Add(new("server", "Server", SetupState.Done, $"{Model} answering at {Endpoint}"));
            else if (FailureOf("server") is { } fs) list.Add(new("server", "Server", SetupState.Problem, fs) { Action = "Start vLLM" });
            else if (_ext)
                list.Add(new("server", "Server", SetupState.Warning,
                    $"A vLLM started outside this app seems to be running{(ShellHost.Current.IsWsl ? " in Ubuntu" : "")}. Press Live to watch it, or stop it before starting this one: only one model fits in 8 GB.")
                { Action = "Start vLLM" });
            else list.Add(new("server", "Server", SetupState.ToDo, $"Not running. Start loads {Model} on port {Port}: about a minute. Observe then connects by itself.") { Action = "Start vLLM" });
            return list;
        }
    }

    public IReadOnlyList<string> RecentLines
    {
        get
        {
            var s = new[] { Uv, InstallStep, CheckStep, Serve }.FirstOrDefault(x => x is { IsRunning: true })
                ?? (_ran is { LastExit: int c and not 0, LastStopped: false } ? _ran : null);
            return s is null ? Array.Empty<string>() : s.RecentLines.Select(l => Regex.Replace(l, @"\x1b\[[0-9;?]*[A-Za-z]", "")).ToList();
        }
    }

    public void Act(string stepId)
    {
        switch (stepId)
        {
            case "uv" or "vllm": Install(); break;
            case "model": Download(); break;
            case "server": Start(); break;
            default: _ = CheckAsync(); break;
        }
    }
}
