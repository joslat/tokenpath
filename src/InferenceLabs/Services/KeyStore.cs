using System.Text;

namespace InferenceLabs;

/// <summary>
/// Keys come from the environment the app was started from (Windows user variables on Windows; see
/// <see cref="WindowsKeys"/>) or from ~/.inferencelabs.env in the labs' home folder (mode 600). The app writes that
/// file through stdin, checks that the keys are present where the labs run, and never reads their values back.
/// </summary>
public static class KeyStore
{
    public static async Task<(bool nvidia, bool hf, bool wslOk)> CheckAsync(string distro)
    {
        try
        {
            var (code, stdout) = await ShellRunner.Capture(
                "if [ -f \"$HOME/.inferencelabs.env\" ]; then . \"$HOME/.inferencelabs.env\"; fi\n" +
                WindowsKeys.Import +
                "[ -n \"${NVIDIA_API_KEY:-}\" ] && echo nv=1 || echo nv=0\n" +
                "[ -n \"${HF_TOKEN:-}\" ] && echo hf=1 || echo hf=0\n", 15000);
            if (code != 0) return (false, false, false);
            return (stdout.Contains("nv=1"), stdout.Contains("hf=1"), true);
        }
        catch (Exception)
        {
            return (false, false, false);
        }
    }

    /// <summary>Writes the given values (empty = keep the current one). Returns null on success, or an error.</summary>
    public static async Task<string?> SaveAsync(string distro, string? nvidiaKey, string? hfToken)
    {
        var set = new List<(string name, string value)>();
        if (!string.IsNullOrWhiteSpace(nvidiaKey)) set.Add(("NVIDIA_API_KEY", nvidiaKey.Trim()));
        if (!string.IsNullOrWhiteSpace(hfToken)) set.Add(("HF_TOKEN", hfToken.Trim()));
        if (set.Count == 0) return "Nothing to save.";

        var sb = new StringBuilder();
        sb.Append("umask 077\n");
        sb.Append("f=\"$HOME/.inferencelabs.env\"\n");
        sb.Append("touch \"$f\"\n");
        sb.Append($"grep -v -E '^export ({string.Join("|", set.Select(s => s.name))})=' \"$f\" > \"$f.tmp\" || true\n");
        foreach (var (name, value) in set)
            sb.Append($"printf '%s\\n' {ScriptBuilder.Quote($"export {name}={ScriptBuilder.Quote(value)}")} >> \"$f.tmp\"\n");
        sb.Append("mv \"$f.tmp\" \"$f\"\n");
        sb.Append("chmod 600 \"$f\"\n");
        sb.Append("echo saved\n");

        try
        {
            var (code, stdout) = await ShellRunner.Capture(sb.ToString(), 15000);
            return code == 0 && stdout.Contains("saved") ? null : $"{(ShellHost.Current.IsWsl ? "WSL" : "bash")} did not confirm the save.";
        }
        catch (Exception ex)
        {
            return $"Could not reach {(ShellHost.Current.IsWsl ? "WSL" : "bash")}: " + ex.Message;
        }
    }

    /// <summary>Where a key comes from, for the UI.</summary>
    public static string Source(string name)
    {
        bool wsl = ShellHost.Current.IsWsl;
        return WindowsKeys.SourceName(name) switch
        {
            null => wsl ? "WSL file" : "~/.inferencelabs.env",
            var n when n == name => wsl ? "Windows env" : "environment",
            var n => wsl ? $"Windows env {n}" : $"environment {n}",
        };
    }
}
