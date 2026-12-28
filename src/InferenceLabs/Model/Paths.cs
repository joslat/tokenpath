namespace InferenceLabs;

/// <summary>Where things live: the repo root (content, tools, runs) and how Windows paths look from WSL.</summary>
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

    /// <summary>C:\a\b → /mnt/c/a/b</summary>
    public static string ToWsl(string windowsPath)
    {
        var full = Path.GetFullPath(windowsPath);
        if (full.Length >= 2 && full[1] == ':')
            return "/mnt/" + char.ToLowerInvariant(full[0]) + full[2..].Replace('\\', '/');
        return full.Replace('\\', '/');
    }

    /// <summary>How a run folder appears in a command: relative to the repo root when possible (shorter to read).</summary>
    public static string RunDirArg(string absRunDir)
    {
        var rel = Path.GetRelativePath(Root, absRunDir);
        return rel.StartsWith("..") || Path.IsPathRooted(rel) ? ToWsl(absRunDir) : rel.Replace('\\', '/');
    }

    /// <summary>Back from a run folder as stored (relative or absolute) to a Windows path.</summary>
    public static string ResolveRunDir(string stored)
    {
        if (stored.StartsWith("/mnt/") && stored.Length > 6)
            return $"{char.ToUpperInvariant(stored[5])}:{stored[6..].Replace('/', '\\')}";
        return Path.IsPathRooted(stored) ? stored : Path.Combine(Root, stored.Replace('/', Path.DirectorySeparatorChar));
    }
}
