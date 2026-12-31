namespace InferenceLabs;

/// <summary>Where things live: the repo root (content, tools, runs) and how its paths look from the labs' shell
/// (in WSL, C:\ is /mnt/c; on Linux, a path is itself).</summary>
public static class Paths
{
    static string? _runsOverride;

    public static string Root { get; private set; } = FindRoot();

    public static string Content => Path.Combine(Root, "content");
    public static string Runs => _runsOverride ?? Path.Combine(Root, "runs");

    public static string Distro =>
        Environment.GetEnvironmentVariable("INFERENCELABS_WSL_DISTRO") is { Length: > 0 } d ? d : "Ubuntu-24.04";

    public static void SetRoot(string root) => Root = Path.GetFullPath(root);
    public static void SetRuns(string runs) => _runsOverride = Path.GetFullPath(runs);

    static string FindRoot()
    {
        var env = Environment.GetEnvironmentVariable("INFERENCELABS_ROOT");
        if (!string.IsNullOrEmpty(env) && Directory.Exists(env)) return Path.GetFullPath(env);
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "content", "labs", "catalog.json")))
                return d.FullName;
        return Directory.GetCurrentDirectory();
    }

    /// <summary>A path as the labs' shell sees it: C:\a\b → /mnt/c/a/b in WSL, unchanged on Linux.</summary>
    public static string ToShell(string path) => ShellHost.Current.ToShellPath(path);

    /// <summary>How a run folder appears in a command: relative to the repo root when possible (shorter to read).</summary>
    public static string RunDirArg(string absRunDir)
    {
        var rel = Path.GetRelativePath(Root, absRunDir);
        return rel.StartsWith("..") || Path.IsPathRooted(rel) ? ToShell(absRunDir) : rel.Replace('\\', '/');
    }

    /// <summary>Back from a run folder as stored (relative, or absolute as the shell saw it) to this machine's path.</summary>
    public static string ResolveRunDir(string stored)
    {
        if (stored.StartsWith('/')) stored = ShellHost.Current.FromShellPath(stored);
        return Path.IsPathRooted(stored) ? stored : Path.Combine(Root, stored.Replace('/', Path.DirectorySeparatorChar));
    }
}
