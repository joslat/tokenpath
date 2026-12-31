using System.Globalization;
using System.Text.RegularExpressions;

namespace InferenceLabs;

/// <summary>
/// The numbers a vLLM server prints while it starts, read from the server.log a lab step tees into its run folder:
/// the memory budget it was given, what the weights took, and what was left for the KV cache.
/// </summary>
public sealed class ServerLog
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>key → pattern; group 1 is the value (thousands separators allowed).</summary>
    static readonly (string key, Regex rx)[] Patterns =
    {
        ("free_mib", new(@"free at start: (\d+) MiB of \d+ MiB")),
        ("total_mib", new(@"free at start: \d+ MiB of (\d+) MiB")),
        ("util", new(@"--gpu-memory-utilization ([\d.]+)")),
        ("util", new(@"'gpu_memory_utilization': ([\d.]+)")),
        ("weights_gib", new(@"Model loading took ([\d.]+) ?GiB")),
        ("load_s", new(@"Model loading took [\d.]+ ?GiB (?:memory )?and ([\d.]+) ?s")),
        ("compile_s", new(@"torch\.compile (?:takes|took) ([\d.]+) ?s in total")),
        ("graph_pool_gib", new(@"CUDA graph pool memory: ([\d.]+) ?GiB \(actual\)")),
        ("graph_est_gib", new(@"Estimated CUDA graph memory: ([\d.]+) ?GiB")),
        ("kv_gib", new(@"Available KV cache memory: ([\d.]+) ?GiB")),
        ("kv_tokens", new(@"GPU KV cache size: ([\d,]+) tokens")),
        ("max_len", new(@"Maximum concurrency for ([\d,]+) tokens per request")),
        ("max_conc", new(@"Maximum concurrency for [\d,]+ tokens per request: ([\d.]+)x")),
        ("graphs_s", new(@"Graph capturing finished in ([\d.]+) secs?")),
        ("graphs_gib", new(@"Graph capturing finished in [\d.]+ secs?, took ([\d.]+) GiB")),
        ("startup_s", new(@"init engine \(profile, create kv cache, warmup model\) took ([\d.]+) seconds")),
    };

    public Dictionary<string, double> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string Model { get; private set; } = "";
    public bool Eager { get; private set; }
    public string File { get; private set; } = "";

    public double? Get(string key) => Values.TryGetValue(key, out var v) ? v : null;

    /// <summary>Budget vLLM was allowed to use, in GiB (utilisation × total memory).</summary>
    public double? BudgetGib => Get("util") is double u && Get("total_mib") is double t ? u * t / 1024 : null;

    public static ServerLog? Load(string file)
    {
        if (!System.IO.File.Exists(file)) return null;
        var log = new ServerLog { File = file };
        try
        {
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs);
            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                foreach (var (key, rx) in Patterns)
                {
                    if (log.Values.ContainsKey(key)) continue;
                    var m = rx.Match(line);
                    if (m.Success && double.TryParse(m.Groups[1].Value.Replace(",", ""), NumberStyles.Float, Inv, out var v))
                        log.Values[key] = v;
                }
                if (log.Model.Length == 0 && ModelIn(line) is string found) log.Model = found;
                if (line.Contains("enforce_eager=True") || line.Contains("'enforce_eager': True")) log.Eager = true;
            }
        }
        catch (IOException) { }
        return log;
    }

    // In order of preference. With HF_HUB_OFFLINE=1 vLLM logs model='<cache>/models--Org--Name/snapshots/<hash>', so a
    // cache path is mapped back to Org/Name; 'model_tag' (the name given to vllm serve) comes first.
    static readonly Regex[] ModelPatterns =
    {
        new(@"'model_tag': '([^']+)'"),
        new(@"vllm serve (\S+)"),
        new(@"non-default args: \{.*'model': '([^']+)'"),
        new(@"model='([^']+)'"),
    };

    static string? ModelIn(string line)
    {
        foreach (var rx in ModelPatterns)
        {
            var m = rx.Match(line);
            if (!m.Success) continue;
            var v = m.Groups[1].Value;
            var cache = Regex.Match(v, @"models--([^/]+)--([^/]+)/snapshots/");
            return cache.Success ? $"{cache.Groups[1].Value}/{cache.Groups[2].Value}" : v;
        }
        return null;
    }

    /// <summary>The server log of a step's latest successful run (a service step, or a step that starts its own server),
    /// or of the run pinned for it while a shared result is built.</summary>
    public static ServerLog? ForStep(LabContext ctx, string stepId) =>
        ctx.RunOf(stepId) is RunRecord rec ? Load(Path.Combine(Paths.ResolveRunDir(rec.RunDir), "server.log")) : null;
}
