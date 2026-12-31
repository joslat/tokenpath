using InferenceSizer.Core;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>Where the labs' bash runs: WSL on Windows, the machine's own bash on Linux. Only the host differs.</summary>
public class ShellHostTests
{
    [Fact]
    public void The_bashrc_block_names_aliases_first_then_reads_the_key_file_on_Linux_only()
    {
        var linux = Readiness.BashrcBlock(wsl: false, nvSrc: "NGC_API_KEY", hfSrc: "HUGGING_FACE_HUB_TOKEN");
        int hfAlias = linux.IndexOf("export HF_TOKEN=\"$HUGGING_FACE_HUB_TOKEN\"", StringComparison.Ordinal);
        int nvAlias = linux.IndexOf("export NVIDIA_API_KEY=\"$NGC_API_KEY\"", StringComparison.Ordinal);
        int file = linux.IndexOf(". \"$HOME/.inferencelabs.env\"", StringComparison.Ordinal);
        int ngc = linux.IndexOf("export NGC_API_KEY=", StringComparison.Ordinal);
        // An alias in the environment wins over the file, as in the runs; NGC_API_KEY is filled in last.
        Assert.True(hfAlias >= 0 && nvAlias >= 0 && file > hfAlias && file > nvAlias && ngc > file);
        Assert.DoesNotContain("\r", linux);
        var wsl = Readiness.BashrcBlock(wsl: true, nvSrc: null, hfSrc: "HUGGING_FACE_INFERENCE_LABS_READ");
        Assert.DoesNotContain(". \"$HOME/.inferencelabs.env\"", wsl);     // in WSL the keys come from Windows alone
        Assert.Contains("export HF_TOKEN=\"$HUGGING_FACE_INFERENCE_LABS_READ\"", wsl);
    }

    [Fact]
    public void In_bash_the_block_keeps_an_environment_key_and_fills_a_missing_one_from_the_file()
    {
        if (Environment.GetEnvironmentVariable("TOKENPATH_WSL_TESTS") != "1") { Assert.Skip("set TOKENPATH_WSL_TESTS=1 to run the block in WSL's bash"); return; }
        var block = Readiness.BashrcBlock(wsl: false, nvSrc: null, hfSrc: "HUGGING_FACE_HUB_TOKEN");
        // Stand-in values in a scratch HOME: the file holds an older token and a key the environment lacks.
        var script = "set -u; H=$(mktemp -d); trap 'rm -rf \"$H\"' EXIT; export HOME=$H\n" +
            "printf 'export HF_TOKEN=old\\nexport NVIDIA_API_KEY=fromfile\\n' > \"$H/.inferencelabs.env\"\n" +
            "unset HF_TOKEN NVIDIA_API_KEY NGC_API_KEY; export HUGGING_FACE_HUB_TOKEN=new\n" +
            "eval \"$1\"\n" +
            "echo \"hf=$HF_TOKEN nv=$NVIDIA_API_KEY ngc=$NGC_API_KEY left=${__il_nv-none}\"\n";
        // WSL's bash on Windows (the distro the app uses), this machine's own bash elsewhere.
        bool win = OperatingSystem.IsWindows();
        var psi = new System.Diagnostics.ProcessStartInfo(win ? "wsl.exe" : "bash") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in (win ? new[] { "-d", Paths.Distro, "--exec", "bash" } : []).Concat(["-c", script, "block", block])) psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd(), errors = p.StandardError.ReadToEnd();
        p.WaitForExit(30000);
        Assert.True(p.ExitCode == 0, errors);
        Assert.Equal("hf=new nv=fromfile ngc=fromfile left=none", output.Trim());
    }

    /// <summary>Runs a test with another host, then puts the machine's back (the tests don't run in parallel).</summary>
    static void With(ShellHost host, Action test)
    {
        var was = ShellHost.Current;
        ShellHost.Current = host;
        try { test(); }
        finally { ShellHost.Current = was; }
    }

    [Fact]
    public void The_labs_run_in_WSL_on_Windows_and_in_bash_on_Linux()
    {
        if (OperatingSystem.IsWindows()) Assert.Equal(Paths.Distro, Assert.IsType<WslHost>(ShellHost.Current).Distro);
        else Assert.IsType<LocalBashHost>(ShellHost.Current);
    }

    [Fact]
    public void WSL_starts_a_script_through_wsl_exe_in_its_own_process_group()
    {
        var psi = new WslHost("Ubuntu-24.04").ScriptProcess(login: true, ownGroup: true);
        Assert.Equal("wsl.exe", psi.FileName);
        Assert.Equal(["-d", "Ubuntu-24.04", "--exec", "setsid", "-w", "bash", "-l", "-s"], psi.ArgumentList);
        Assert.True(psi.RedirectStandardInput);
        var quick = new WslHost("Ubuntu-24.04").ScriptProcess(login: false, ownGroup: false);
        Assert.Equal(["-d", "Ubuntu-24.04", "--exec", "bash", "-s"], quick.ArgumentList);
        Assert.Equal(["-d", "Ubuntu-24.04", "--exec", "bash", "-c", "kill -INT -- -42"], new WslHost("Ubuntu-24.04").OneLine("kill -INT -- -42").ArgumentList);
    }

    [Fact]
    public void Linux_starts_the_same_script_with_its_own_bash()
    {
        var host = new LocalBashHost();
        var psi = host.ScriptProcess(login: true, ownGroup: true);
        Assert.Equal("setsid", psi.FileName);
        Assert.Equal(["-w", "bash", "-l", "-s"], psi.ArgumentList);
        Assert.True(psi.RedirectStandardInput);
        // Keys go under their private names, so they win over ~/.inferencelabs.env, but WSLENV is left as it was.
        // A stand-in key in this process only (the real one, if any, is put back; no value is ever printed).
        var real = Environment.GetEnvironmentVariable("NVIDIA_API_KEY");
        Environment.SetEnvironmentVariable("NVIDIA_API_KEY", "nvapi-tokenpath-test");
        try
        {
            var keyed = host.ScriptProcess(login: true, ownGroup: true);
            Assert.True(keyed.Environment.TryGetValue("IL_WIN_NVIDIA_API_KEY", out var k) && k == "nvapi-tokenpath-test");
            Assert.True(Environment.GetEnvironmentVariable("WSLENV") == (keyed.Environment.TryGetValue("WSLENV", out var we) ? we : null));
        }
        finally { Environment.SetEnvironmentVariable("NVIDIA_API_KEY", real); }
        var quick = host.ScriptProcess(login: false, ownGroup: false);
        Assert.Equal("bash", quick.FileName);
        Assert.Equal(["-s"], quick.ArgumentList);
        var sig = host.OneLine("kill -TERM -- -42");
        Assert.Equal("bash", sig.FileName);
        Assert.Equal(["-c", "kill -TERM -- -42"], sig.ArgumentList);
        Assert.True(sig.RedirectStandardInput);                                // never the terminal the app came from
        var realHf = Environment.GetEnvironmentVariable("HF_TOKEN");
        Environment.SetEnvironmentVariable("HF_TOKEN", "hf_tokenpath-test");          // in this process only
        try
        {
            var term = host.NewTerminal("true");
            Assert.Equal("setsid", term.FileName);
            Assert.Equal(["-w", "bash", "-l", "-i", "-c", "true"], term.ArgumentList);
            Assert.False(term.Environment.ContainsKey("HF_TOKEN"));    // a new terminal gets keys only from its own start-up files
            Assert.Equal(Environment.GetEnvironmentVariable("PATH"), term.Environment["PATH"]);   // the rest of the session stays
        }
        finally { Environment.SetEnvironmentVariable("HF_TOKEN", realHf); }
    }

    [Fact]
    public void WSL_maps_drive_paths_both_ways_and_leaves_its_own_paths_alone()
    {
        var wsl = new WslHost("Ubuntu-24.04");
        if (OperatingSystem.IsWindows()) Assert.Equal("/mnt/c/git/tokenpath/runs", wsl.ToShellPath(@"C:\git\tokenpath\runs"));   // a Windows path only means one on Windows
        Assert.Equal(@"C:\git\tokenpath\runs", wsl.FromShellPath("/mnt/c/git/tokenpath/runs"));
        Assert.Equal(@"D:\x", wsl.FromShellPath("/mnt/d/x"));
        Assert.Equal("/mnt/data/runs", wsl.FromShellPath("/mnt/data/runs"));   // a Linux mount, not a drive
        Assert.Equal("/home/me/runs", wsl.FromShellPath("/home/me/runs"));
    }

    [Fact]
    public void On_Linux_a_path_is_itself_and_a_stored_run_folder_resolves_as_is()
    {
        With(new LocalBashHost(), () =>
        {
            Assert.Equal("/mnt/c/x", ShellHost.Current.FromShellPath("/mnt/c/x"));     // no drive letters on Linux
            Assert.Equal("/home/me/tokenpath/runs/lab1/check/1", Paths.ResolveRunDir("/home/me/tokenpath/runs/lab1/check/1").Replace('\\', '/'));
            Assert.Equal(Path.Combine(Paths.Root, "runs", "lab1", "check", "1"), Paths.ResolveRunDir("runs/lab1/check/1"));
        });
        // The same stored path from WSL is a Windows drive.
        if (OperatingSystem.IsWindows()) With(new WslHost("Ubuntu-24.04"), () => Assert.Equal(@"C:\x\y", Paths.ResolveRunDir("/mnt/c/x/y")));
    }

    [Fact]
    public void Setup_names_the_machine_and_its_fixes_for_the_host()
    {
        var cards = GpuRegistry.Load(Path.Combine(Paths.Content, "gpus"));
        With(new WslHost("Ubuntu-24.04"), () =>
        {
            Assert.Equal("Windows & WSL", ReadyReport.GroupOrder[0]);
            Assert.Contains("Windows NVIDIA driver", Readiness.GpuRow("", cards).Detail);
            Assert.Matches("^(WSL file|Windows env( [A-Z_]+)?)$", KeyStore.Source("NVIDIA_API_KEY"));
        });
        With(new LocalBashHost(), () =>
        {
            Assert.Equal("This Linux machine", ReadyReport.GroupOrder[0]);
            var gpu = Readiness.GpuRow("", cards);
            Assert.Equal("NVIDIA GPU", gpu.Title);
            Assert.Contains("NVIDIA's driver for Linux", gpu.Detail);
            Assert.DoesNotContain("WSL", gpu.Detail);
            Assert.Contains("~/.inferencelabs.env", ShellHost.Current.KeySource("NVIDIA_API_KEY"));
            Assert.Matches("^(~/.inferencelabs.env|environment( [A-Z_]+)?)$", KeyStore.Source("NVIDIA_API_KEY"));
        });
    }

    [Fact]
    public void The_runner_reports_a_host_it_cannot_start_in_the_hosts_words()
    {
        var host = new MissingHost();
        var runner = new ShellRunner(host);
        var said = new List<string>();
        runner.Output += (s, _) => said.Add(s);
        var code = runner.RunAsync("echo hi").GetAwaiter().GetResult();
        Assert.Equal(-1, code);
        Assert.Contains(host.Unavailable + "\n", said);
        Assert.False(runner.IsRunning);
    }

    /// <summary>A host whose shell doesn't exist on this machine.</summary>
    sealed class MissingHost : ShellHost
    {
        public override bool IsWsl => false;
        public override string Name => "a missing shell";
        public override string SetupGroup => "Nowhere";
        public override string SetupTitle => "a missing shell";
        public override System.Diagnostics.ProcessStartInfo ScriptProcess(bool login, bool ownGroup) => Psi("no-such-shell-tokenpath", [], stdin: true);
        public override System.Diagnostics.ProcessStartInfo OneLine(string bash) => Psi("no-such-shell-tokenpath", [], stdin: false);
        public override System.Diagnostics.ProcessStartInfo NewTerminal(string bash) => Psi("no-such-shell-tokenpath", [], stdin: true);
        public override string Unavailable => "no such shell here";
        public override string NoAnswer(int seconds) => "no answer";
        public override string CantRunHint => "install it";
        public override string ToShellPath(string path) => path;
        public override string FromShellPath(string path) => path;
        public override string KeySource(string name) => name;
        public override string GpuDriverHint => "";
        public override string DockerHint => "";
        public override string MemoryNote => "";
        public override void OpenFolder(string dir) { }
    }
}
