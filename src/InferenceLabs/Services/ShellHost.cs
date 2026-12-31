using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace InferenceLabs;

/// <summary>
/// Where the labs' bash runs, and the few things that differ with it: how a script is started and signalled, how paths
/// look from the shell, and what Setup says. Picked once at start-up: Ubuntu in WSL on Windows (<see cref="WslHost"/>),
/// the machine's own bash on Linux (<see cref="LocalBashHost"/>). The lab commands are the same bash either way.
/// A new kind of machine is one more subclass; nothing else needs to know which one runs.
/// </summary>
public abstract class ShellHost
{
    static ShellHost? _current;

    /// <summary>The host for this machine. Tests may set another one.</summary>
    public static ShellHost Current
    {
        get => _current ??= Detect();
        set => _current = value;
    }

    static ShellHost Detect() =>
        OperatingSystem.IsWindows() ? new WslHost(Paths.Distro) : new LocalBashHost();

    /// <summary>True for WSL: Windows variables, WSLENV, /mnt/c and wsl --shutdown only mean something there.</summary>
    public abstract bool IsWsl { get; }
    /// <summary>Where the labs run, in two words or fewer: "WSL" or "bash".</summary>
    public string Short => IsWsl ? "WSL" : "bash";

    /// <summary>The shell as a sentence names it: "Ubuntu-24.04 in WSL", "bash on this machine".</summary>
    public abstract string Name { get; }

    /// <summary>Setup's first group: "Windows & WSL", "This Linux machine".</summary>
    public abstract string SetupGroup { get; }

    /// <summary>Setup's row for the shell itself.</summary>
    public abstract string SetupTitle { get; }

    /// <summary>A process that reads a bash script on stdin: a login shell, in its own process group when asked
    /// (setsid -w, so Stop can signal the group and everything the script started).</summary>
    public abstract ProcessStartInfo ScriptProcess(bool login, bool ownGroup);

    /// <summary>A process that runs one short line of bash, with no keys: for signals.</summary>
    public abstract ProcessStartInfo OneLine(string bash);

    /// <summary>A process for "what a newly opened terminal sees": an interactive bash reading ~/.bashrc.</summary>
    public abstract ProcessStartInfo NewTerminal(string bash);

    /// <summary>What the console and Setup say when the shell can't be started at all.</summary>
    public abstract string Unavailable { get; }

    /// <summary>Said when a short script got no answer in time.</summary>
    public abstract string NoAnswer(int seconds);

    /// <summary>A failure of the host itself (WSL's service, a missing distribution) in its own words, or null.</summary>
    public virtual string? Explain(string stderr) => null;

    /// <summary>What to try when the shell ran nothing and gave no reason.</summary>
    public abstract string CantRunHint { get; }

    /// <summary>A path on this machine as the shell sees it (C:\a → /mnt/c/a in WSL).</summary>
    public abstract string ToShellPath(string path);

    /// <summary>An absolute path the shell gave back (or a run folder stored as one) as this machine's path.</summary>
    public abstract string FromShellPath(string path);

    /// <summary>Where a key comes from for the app, for Setup: "the Windows user variable NVIDIA_API_KEY".</summary>
    public abstract string KeySource(string name);

    /// <summary>Setup's GPU row when nvidia-smi didn't answer.</summary>
    public abstract string GpuDriverHint { get; }

    /// <summary>Setup's Docker row when Docker isn't there.</summary>
    public abstract string DockerHint { get; }

    /// <summary>"visible to WSL", or "" on a machine that sees all of its memory.</summary>
    public abstract string MemoryNote { get; }

    /// <summary>Opens a folder in the desktop's file manager.</summary>
    public abstract void OpenFolder(string dir);

    protected static readonly UTF8Encoding Utf8NoBom = new(false);

    protected static ProcessStartInfo Psi(string file, IEnumerable<string> args, bool stdin)
    {
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            RedirectStandardInput = stdin,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
        };
        if (stdin) psi.StandardInputEncoding = Utf8NoBom;
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>bash's arguments for a script on stdin.</summary>
    protected static IEnumerable<string> BashArgs(bool login, bool ownGroup) =>
        (ownGroup ? new[] { "setsid", "-w" } : Array.Empty<string>()).Concat(login ? new[] { "bash", "-l", "-s" } : new[] { "bash", "-s" });
}

/// <summary>Windows: the labs run in a WSL distribution through wsl.exe, with the Windows keys passed in by WSLENV.</summary>
public sealed class WslHost(string distro) : ShellHost
{
    public string Distro { get; } = distro;
    public override bool IsWsl => true;
    public override string Name => $"{Distro} in WSL";
    public override string SetupGroup => "Windows & WSL";
    public override string SetupTitle => $"WSL distribution {Distro}";

    public override ProcessStartInfo ScriptProcess(bool login, bool ownGroup)
    {
        var psi = Psi("wsl.exe", new[] { "-d", Distro, "--exec" }.Concat(BashArgs(login, ownGroup)), stdin: true);
        WindowsKeys.PassInto(psi);
        return psi;
    }

    public override ProcessStartInfo OneLine(string bash) => Psi("wsl.exe", ["-d", Distro, "--exec", "bash", "-c", bash], stdin: false);

    /// <summary>A new Ubuntu terminal: WSLENV and the Windows variables it names, as Windows would give them, not the
    /// app's own copies of the keys.</summary>
    public override ProcessStartInfo NewTerminal(string bash)
    {
        var psi = Psi("wsl.exe", ["-d", Distro, "--exec", "bash", "-i", "-c", bash], stdin: true);
        foreach (var k in psi.Environment.Keys.Where(k => k.StartsWith("IL_WIN_")).ToList()) psi.Environment.Remove(k);
        var wslenv = Environment.GetEnvironmentVariable("WSLENV", EnvironmentVariableTarget.User)
                     ?? Environment.GetEnvironmentVariable("WSLENV", EnvironmentVariableTarget.Machine) ?? "";
        psi.Environment["WSLENV"] = wslenv;
        foreach (var name in wslenv.Split(':', StringSplitOptions.RemoveEmptyEntries).Select(s => s.Split('/')[0]))
        {
            var v = Environment.GetEnvironmentVariable(name)
                    ?? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.User)
                    ?? Environment.GetEnvironmentVariable(name, EnvironmentVariableTarget.Machine);
            if (v != null) psi.Environment[name] = v;
        }
        return psi;
    }

    public override string Unavailable => "wsl.exe isn't available on this PC. Install WSL and Ubuntu 24.04 in a Windows terminal: wsl --install -d Ubuntu-24.04";

    public override string NoAnswer(int seconds) =>
        $"WSL didn't answer within {seconds} s. If this repeats, run wsl --shutdown in a Windows terminal (it closes open Ubuntu windows), then try again.";

    public override string? Explain(string stderr)
    {
        if (stderr.Contains("E_UNEXPECTED", StringComparison.Ordinal) || stderr.Contains("Catastrophic failure", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("0x80072746", StringComparison.Ordinal) || stderr.Contains("forcibly closed", StringComparison.OrdinalIgnoreCase))
            return "WSL's service has failed (" + (Regex.Match(stderr, @"Wsl/[\w/]+").Value is { Length: > 0 } code ? code : "WSL error") + "). Run wsl --shutdown in a Windows terminal (it closes open Ubuntu windows), then try again.";
        if (stderr.Contains("no distribution", StringComparison.OrdinalIgnoreCase) || stderr.Contains("WSL_E_DISTRO_NOT_FOUND", StringComparison.Ordinal))
            return $"WSL has no distribution named {Distro}. Install Ubuntu 24.04 (wsl --install -d Ubuntu-24.04), or set INFERENCELABS_WSL_DISTRO to yours.";
        if (Regex.Match(stderr, @"Wsl/[\w/]+|Error code: \S+") is { Success: true } m)
            return $"WSL reported an error ({m.Value}). Run wsl --shutdown in a Windows terminal, then try again.";
        return null;
    }

    public override string CantRunHint => $"Is it installed and does `wsl -d {Distro}` open? To use another distribution, set INFERENCELABS_WSL_DISTRO.";

    /// <summary>C:\a\b → /mnt/c/a/b</summary>
    public override string ToShellPath(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.Length >= 2 && full[1] == ':')
            return "/mnt/" + char.ToLowerInvariant(full[0]) + full[2..].Replace('\\', '/');
        return full.Replace('\\', '/');
    }

    /// <summary>/mnt/c/a/b → C:\a\b; anything else is taken as it is.</summary>
    public override string FromShellPath(string path) =>
        path.StartsWith("/mnt/") && path.Length > 6 && char.IsAsciiLetter(path[5]) && path[6] == '/'
            ? $"{char.ToUpperInvariant(path[5])}:{path[6..].Replace('/', '\\')}"
            : path;

    public override string KeySource(string name) => $"the Windows user variable {name}";
    public override string GpuDriverHint => "Needed from Lab 2. Install the Windows NVIDIA driver; WSL gets the GPU through it.";
    public override string DockerHint => "Needed for Labs 5 and 9: Docker Desktop with WSL integration for Ubuntu-24.04. Lab 5 also passes the GPU into containers, which Docker Desktop supports on WSL 2.";
    public override string MemoryNote => " visible to WSL";

    public override void OpenFolder(string dir)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { dir }, UseShellExecute = false }); } catch { }
    }
}

/// <summary>Linux: the labs run in the machine's own bash. Keys come from the environment the app started in, or
/// ~/.inferencelabs.env, which every step reads.</summary>
public sealed class LocalBashHost : ShellHost
{
    public override bool IsWsl => false;
    public override string Name => "bash on this machine";
    public override string SetupGroup => "This Linux machine";
    public override string SetupTitle => "bash on this machine";

    public override ProcessStartInfo ScriptProcess(bool login, bool ownGroup)
    {
        var args = BashArgs(login, ownGroup).ToList();
        var psi = Psi(args[0], args.Skip(1), stdin: true);
        WindowsKeys.PassInto(psi, viaWslenv: false);   // so the environment's keys win over ~/.inferencelabs.env, as on Windows
        return psi;
    }

    // stdin is a pipe, never the terminal the app was started from: a child that inherits the terminal makes .NET
    // adjust it, and a process in the background that does so is stopped (SIGTTOU) until it's brought to the front.
    public override ProcessStartInfo OneLine(string bash) => Psi("bash", ["-c", bash], stdin: true);

    // What a terminal opened now would see: this session's environment without the keys, which a login shell then
    // sets again from ~/.profile and ~/.bashrc if they're there (keys exported only in the shell that started the app
    // don't count). An interactive bash takes over the terminal it finds for job control: in its own session (setsid)
    // it has none.
    public override ProcessStartInfo NewTerminal(string bash)
    {
        var psi = Psi("setsid", ["-w", "bash", "-l", "-i", "-c", bash], stdin: true);
        foreach (var n in KeyNames) psi.Environment.Remove(n);
        return psi;
    }

    /// <summary>Every variable a key can come in: the standard names, their aliases, and the private ones.</summary>
    static readonly string[] KeyNames = ["NVIDIA_API_KEY", "NGC_API_KEY", "HF_TOKEN", "HUGGING_FACE_INFERENCE_LABS_READ",
        "HUGGING_FACE_HUB_TOKEN", "IL_WIN_NVIDIA_API_KEY", "IL_WIN_HF_TOKEN"];

    public override string Unavailable => "bash or setsid isn't available on this machine. Install bash and util-linux (setsid) with your package manager.";

    public override string NoAnswer(int seconds) => $"bash didn't answer within {seconds} s. Is the machine very busy?";

    public override string CantRunHint => "Does `bash -l` start in a terminal? A broken ~/.bash_profile or ~/.bashrc can stop it.";

    public override string ToShellPath(string path) => Path.GetFullPath(path);
    public override string FromShellPath(string path) => path;

    public override string KeySource(string name) => $"{name} in the environment you start Tokenpath from, or in ~/.inferencelabs.env";
    public override string GpuDriverHint => "Needed from Lab 2. Install NVIDIA's driver for Linux; nvidia-smi comes with it.";
    public override string DockerHint => "Needed for Labs 5 and 9: Docker Engine, and the NVIDIA Container Toolkit so containers get the GPU.";
    public override string MemoryNote => "";

    public override void OpenFolder(string dir)
    {
        try { Process.Start(new ProcessStartInfo("xdg-open") { ArgumentList = { dir }, UseShellExecute = false }); } catch { }
    }
}
