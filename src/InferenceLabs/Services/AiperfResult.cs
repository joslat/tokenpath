using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace InferenceLabs;

public sealed class Stat
{
    public string Unit { get; init; } = "";
    public Dictionary<string, double> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public double? this[string key] => Values.TryGetValue(key, out var v) ? v : null;
}

public sealed record ErrorGroup(int? Code, string Type, string Message, int Count);

/// <summary>One AIPerf run, read from profile_export_aiperf.json (+ the per-request JSONL for the timeline).</summary>
public sealed class AiperfResult
{
    public string Dir { get; init; } = "";
    public Dictionary<string, Stat> Metrics { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<ErrorGroup> Errors { get; } = new();
    public string CliCommand { get; private set; } = "";
    public bool WasCancelled { get; private set; }
    public bool IsComplete { get; private set; } = true;
    public string AiperfVersion { get; private set; } = "";

    public int? RequestedIsl => CliInt("--isl", "--synthetic-input-tokens-mean", "--prompt-input-tokens-mean");
    public int? RequestedOsl => CliInt("--osl", "--output-tokens-mean", "--prompt-output-tokens-mean")
        ?? (Regex.Match(CliCommand, @"""?max_tokens""?\s*:\s*(\d+)") is { Success: true } mt ? int.Parse(mt.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null);
    /// <summary>For a sweep point, the value AIPerf varied (run_info.variation_values); else the CLI flag.</summary>
    public int? Concurrency => _sweepConcurrency ?? CliInt("--concurrency");
    int? _sweepConcurrency;
    public bool IsSweepPoint => _sweepConcurrency != null;
    public string Model => CliStr("--model", "-m", "--model-names") ?? "";
    public bool IgnoreEos => CliCommand.Contains("ignore_eos:true", StringComparison.OrdinalIgnoreCase);

    public double? Get(string metric, string stat = "avg") =>
        Metrics.TryGetValue(metric, out var s) ? s[stat] : null;

    /// <summary>"time_to_first_token.p50" style lookup.</summary>
    public double? GetPath(string path)
    {
        int dot = path.LastIndexOf('.');
        return dot < 0 ? Get(path) : Get(path[..dot], path[(dot + 1)..]);
    }

    public int ErrorCount => (int)(Get("error_request_count") ?? Errors.Sum(e => e.Count));
    public int SuccessCount => (int)(Get("request_count") ?? 0);

    public static AiperfResult? Load(string dir)
    {
        var file = Path.Combine(dir, "profile_export_aiperf.json");
        if (!File.Exists(file)) return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var r = new AiperfResult { Dir = dir };
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                switch (p.Name)
                {
                    case "run_info" when p.Value.ValueKind == JsonValueKind.Object:
                        if (p.Value.TryGetProperty("cli_command", out var cli)) r.CliCommand = cli.GetString() ?? "";
                        if (p.Value.TryGetProperty("variation_values", out var vv) && vv.ValueKind == JsonValueKind.Object)
                            foreach (var x in vv.EnumerateObject())
                                if (x.Name.EndsWith("concurrency", StringComparison.OrdinalIgnoreCase) && x.Value.ValueKind == JsonValueKind.Number)
                                    r._sweepConcurrency = x.Value.GetInt32();
                        continue;
                    case "was_cancelled": r.WasCancelled = p.Value.ValueKind == JsonValueKind.True; continue;
                    case "is_complete": r.IsComplete = p.Value.ValueKind != JsonValueKind.False; continue;
                    case "aiperf_version": r.AiperfVersion = p.Value.GetString() ?? ""; continue;
                    case "error_summary" when p.Value.ValueKind == JsonValueKind.Array:
                        foreach (var e in p.Value.EnumerateArray())
                        {
                            int? code = null; string type = "", msg = "";
                            if (e.TryGetProperty("error_details", out var d))
                            {
                                if (d.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number) code = c.GetInt32();
                                if (d.TryGetProperty("type", out var t)) type = t.ToString();
                                if (d.TryGetProperty("message", out var m)) msg = m.ToString();
                            }
                            int count = e.TryGetProperty("count", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : 1;
                            r.Errors.Add(new ErrorGroup(code, type, msg, count));
                        }
                        continue;
                }
                if (p.Value.ValueKind != JsonValueKind.Object || !p.Value.TryGetProperty("unit", out var unit)) continue;
                var s = new Stat { Unit = unit.GetString() ?? "" };
                foreach (var v in p.Value.EnumerateObject())
                    if (v.Value.ValueKind == JsonValueKind.Number) s.Values[v.Name] = v.Value.GetDouble();
                r.Metrics[p.Name] = s;
            }
            return r;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// A concurrency sweep (--concurrency 1,4,16) writes one folder per value: concurrency_N/profile_export_aiperf.json.
    /// Returns the points in order, or an empty list when dir holds a single run.
    /// </summary>
    public static List<AiperfResult> LoadSweep(string dir)
    {
        var list = new List<AiperfResult>();
        if (!Directory.Exists(dir)) return list;
        foreach (var sub in Directory.GetDirectories(dir, "concurrency_*"))
        {
            if (Load(sub) is not AiperfResult r) continue;
            if (r._sweepConcurrency == null && int.TryParse(Path.GetFileName(sub)["concurrency_".Length..], out var c)) r._sweepConcurrency = c;
            list.Add(r);
        }
        return list.OrderBy(r => r.Concurrency ?? 0).ToList();
    }

    /// <summary>Every result in a run folder: the single run, or each sweep point.</summary>
    public static List<AiperfResult> LoadAll(string dir) =>
        Load(dir) is AiperfResult one ? new List<AiperfResult> { one } : LoadSweep(dir);

    int? CliInt(params string[] flags) =>
        CliStr(flags) is string s && int.TryParse(s.Split(',')[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    string? CliStr(params string[] flags)
    {
        foreach (var f in flags)
        {
            var m = Regex.Match(CliCommand, $@"(?:^|\s){Regex.Escape(f)}(?:\s+|=)'?([^\s']+)'?");
            if (m.Success) return m.Groups[1].Value;
        }
        return null;
    }
}

/// <summary>One request from profile_export.jsonl, for the timeline.</summary>
public sealed record RequestRec(double StartS, double EndS, double? TtftMs, double? LatencyMs, double? Osl, bool IsError, string Error);

public static class RequestLog
{
    public static List<RequestRec> Load(string dir)
    {
        var file = Path.Combine(dir, "profile_export.jsonl");
        var list = new List<RequestRec>();
        if (!File.Exists(file)) return list;
        var raw = new List<(long start, long end, double? ttft, double? lat, double? osl, string err)>();
        try
        {
            foreach (var line in File.ReadLines(file))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (!root.TryGetProperty("metadata", out var md)) continue;
                if (md.TryGetProperty("benchmark_phase", out var ph) && ph.GetString() is string phase && phase != "profiling") continue;
                long start = md.TryGetProperty("request_start_ns", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
                long end = md.TryGetProperty("request_end_ns", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt64() : start;
                double? M(string name) =>
                    root.TryGetProperty("metrics", out var ms) && ms.TryGetProperty(name, out var m) && m.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Number
                        ? v.GetDouble() : null;
                string err = root.TryGetProperty("error", out var er) && er.ValueKind != JsonValueKind.Null ? er.ToString() : "";
                raw.Add((start, end, M("time_to_first_token"), M("request_latency"), M("output_sequence_length"), err));
            }
        }
        catch (Exception) { }
        if (raw.Count == 0) return list;
        long t0 = raw.Where(r => r.start > 0).Select(r => r.start).DefaultIfEmpty(0).Min();
        foreach (var r in raw.OrderBy(r => r.start))
            list.Add(new RequestRec((r.start - t0) / 1e9, (r.end - t0) / 1e9, r.ttft, r.lat, r.osl, r.err.Length > 0, r.err));
        return list;
    }
}

public enum Level { Good, Info, Warn, Bad }

public sealed record CheckResult(string Name, Level Level, string Text);

/// <summary>The "what to check in every report" list, applied to one run.</summary>
public static class Checks
{
    public static List<CheckResult> Evaluate(AiperfResult r)
    {
        var list = new List<CheckResult>();

        // 1. Errors
        int errs = r.ErrorCount, ok = r.SuccessCount;
        if (errs > 0)
        {
            var groups = string.Join(", ", r.Errors.Select(e => $"{(e.Code?.ToString() ?? "?")} {e.Type} ×{e.Count}"));
            list.Add(new("Errors", Level.Bad,
                $"{errs} of {errs + ok} requests failed ({groups}). AIPerf still exited 0. These numbers describe only the requests that got through: rerun after a minute."));
        }
        else list.Add(new("Errors", Level.Good, $"No errors in {ok} requests."));

        // 2. Output tokens actually received
        var osl = r.Get("output_sequence_length");
        var req = r.RequestedOsl;
        if (osl is double got && req is int want && want > 0)
        {
            var ratio = got / want;
            var mismatch = (int)(r.Get("osl_mismatch_count") ?? 0);
            if (ratio >= 0.95)
                list.Add(new("Output length", Level.Good, $"Got {Ui.Fmt(got)} of {want} requested tokens on average."));
            else
                list.Add(new("Output length", Level.Warn,
                    $"Got {Ui.Fmt(got)} of {want} requested tokens on average ({mismatch} requests stopped early). Request latency and throughput shrink with it: compare TTFT and ITL with other runs, not totals."));
        }

        // 3. Tokenizer: AIPerf's own count vs the server's reported usage
        var isl = r.Get("input_sequence_length");
        var usage = r.Get("usage_prompt_tokens");
        var diffPct = r.Get("usage_prompt_tokens_diff_pct");
        if (usage is double u && isl is double i)
        {
            var diffTok = u - i;
            if (Math.Abs(diffPct ?? 0) <= 2)
                list.Add(new("Tokenizer", Level.Good, $"AIPerf and the server agree on prompt length ({Ui.Fmt(i)} vs {Ui.Fmt(u)} tokens)."));
            else if (Math.Abs(diffTok) <= 40)
                list.Add(new("Tokenizer", Level.Info,
                    $"The server counts {Ui.Fmt(diffTok, "", 0)} more prompt tokens ({Ui.Fmt(u)} vs {Ui.Fmt(i)}). A small fixed difference is the chat template (role headers, special tokens), not a tokenizer mismatch."));
            else
                list.Add(new("Tokenizer", Level.Warn,
                    $"AIPerf counted {Ui.Fmt(i)} prompt tokens, the server {Ui.Fmt(u)} ({Ui.Fmt(diffPct, "%", 1)}). That's more than a chat template: check the tokenizer matches the model."));
        }
        else list.Add(new("Tokenizer", Level.Info, "The server didn't report token usage, so the tokenizer can't be cross-checked."));

        // 4. Streaming granularity: several tokens per chunk (speculative decoding, server-side batching)
        var itl50 = r.Get("inter_token_latency", "p50");
        var icl50 = r.Get("inter_chunk_latency", "p50");
        if (itl50 is double itl && icl50 is double icl && itl > 0 && icl / itl >= 1.3)
            list.Add(new("Chunks", Level.Info,
                $"Tokens arrive about {Ui.Fmt(icl / itl, "", 1)} per chunk (inter-chunk p50 {Ui.Fmt(icl, " ms", 1)}, ITL p50 {Ui.Fmt(itl, " ms", 1)}). The server sends several tokens at once, typically speculative decoding. ITL averages each request's decode time over its tokens, so it stays comparable; only the per-chunk rhythm is bursty."));

        // 5. Sample size
        if (ok > 0 && ok < 30)
            list.Add(new("Sample size", Level.Info, $"n = {ok}: p99 is essentially the slowest request. Quote p50."));

        if (r.WasCancelled || !r.IsComplete)
            list.Add(new("Complete", Level.Warn, "The run was cancelled or is incomplete."));

        return list;
    }

    public static (IBrushPair look, string icon) Look(Level l) => l switch
    {
        Level.Good => (new(Skin.Good, Skin.GoodText), "✓"),
        Level.Warn => (new(Skin.Warn, Skin.Warn), "⚠"),
        Level.Bad => (new(Skin.Critical, Skin.CriticalText), "✕"),
        _ => (new(Skin.Info, Skin.Info), "ⓘ"),
    };
}

public readonly record struct IBrushPair(Avalonia.Media.IBrush Mark, Avalonia.Media.IBrush Text);
