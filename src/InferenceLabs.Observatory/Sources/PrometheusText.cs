using System.Globalization;
using InferenceLabs.Observatory.Model;

namespace InferenceLabs.Observatory.Sources;

/// <summary>One sample line of the Prometheus text format.</summary>
public sealed record PromSample(string Name, IReadOnlyDictionary<string, string> Labels, double Value)
{
    public string? Label(string key) => Labels.TryGetValue(key, out var v) ? v : null;
}

/// <summary>
/// A tolerant parser for the Prometheus text exposition format (version 0.0.4). Lines it can't
/// read are skipped, never fatal: a server that adds a new metric must not break the page.
/// </summary>
public static class PrometheusText
{
    static readonly IReadOnlyDictionary<string, string> NoLabels = new Dictionary<string, string>();

    public static List<PromSample> Parse(string text)
    {
        var list = new List<PromSample>();
        foreach (var raw in text.AsSpan().EnumerateLines())
        {
            var line = raw.Trim();
            if (line.IsEmpty || line[0] == '#') continue;
            if (TryParseLine(line, out var sample)) list.Add(sample!);
        }
        return list;
    }

    static bool TryParseLine(ReadOnlySpan<char> line, out PromSample? sample)
    {
        sample = null;
        int i = 0;
        while (i < line.Length && line[i] != '{' && !char.IsWhiteSpace(line[i])) i++;
        if (i == 0) return false;
        string name = line[..i].ToString();
        IReadOnlyDictionary<string, string> labels = NoLabels;
        if (i < line.Length && line[i] == '{')
        {
            var dict = new Dictionary<string, string>(StringComparer.Ordinal);
            i++;
            while (true)
            {
                while (i < line.Length && (line[i] == ' ' || line[i] == ',')) i++;
                if (i >= line.Length) return false;
                if (line[i] == '}') { i++; break; }
                int ks = i;
                while (i < line.Length && line[i] != '=' && line[i] != '}') i++;
                if (i >= line.Length || line[i] != '=') return false;
                string key = line[ks..i].Trim().ToString();
                i++;
                if (i >= line.Length || line[i] != '"') return false;
                i++;
                var sb = new System.Text.StringBuilder();
                while (i < line.Length && line[i] != '"')
                {
                    if (line[i] == '\\' && i + 1 < line.Length)
                    {
                        char e = line[i + 1];
                        sb.Append(e switch { 'n' => '\n', '\\' => '\\', '"' => '"', _ => e });
                        i += 2;
                        continue;
                    }
                    sb.Append(line[i]);
                    i++;
                }
                if (i >= line.Length) return false;
                i++; // closing quote
                dict[key] = sb.ToString();
            }
            labels = dict;
        }
        var rest = line[i..].Trim();
        int sp = rest.IndexOfAny(' ', '\t');
        var valueText = sp >= 0 ? rest[..sp] : rest;   // drop the optional timestamp
        if (!TryParseValue(valueText, out double value)) return false;
        sample = new PromSample(name, labels, value);
        return true;
    }

    static bool TryParseValue(ReadOnlySpan<char> s, out double value)
    {
        if (s.Equals("+Inf", StringComparison.OrdinalIgnoreCase) || s.Equals("Inf", StringComparison.OrdinalIgnoreCase)) { value = double.PositiveInfinity; return true; }
        if (s.Equals("-Inf", StringComparison.OrdinalIgnoreCase)) { value = double.NegativeInfinity; return true; }
        if (s.Equals("NaN", StringComparison.OrdinalIgnoreCase)) { value = double.NaN; return true; }
        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}

/// <summary>
/// Maps vLLM's (and NIM's) Prometheus metrics to a <see cref="MetricsSnapshot"/>. Names are matched
/// without their "vllm:" prefix, because NIM's /v1/metrics publishes the same series without it.
/// Values are summed over label sets (one model, maybe several engines); KV usage takes the maximum.
/// </summary>
public static class VllmMetrics
{
    public static string Normalise(string name)
    {
        if (name.StartsWith("vllm:", StringComparison.Ordinal)) return name[5..];
        if (name.StartsWith("vllm_", StringComparison.Ordinal)) return name[5..];
        return name;
    }

    /// <summary>
    /// True when a series' model_name label names <paramref name="model"/>. A vLLM started with HF_HUB_OFFLINE=1
    /// (as the labs do) labels its series with the cache folder, ".../models--Qwen--Qwen3-0.6B/snapshots/<hash>",
    /// while /v1/models still says "Qwen/Qwen3-0.6B": both mean the same model.
    /// </summary>
    public static bool ModelMatches(string label, string model)
    {
        if (string.Equals(label, model, StringComparison.Ordinal)) return true;
        int i = label.LastIndexOf("models--", StringComparison.Ordinal);
        if (i < 0) return false;
        string rest = label[(i + 8)..];
        int slash = rest.IndexOf('/');
        if (slash >= 0) rest = rest[..slash];
        return string.Equals(rest.Replace("--", "/"), model, StringComparison.OrdinalIgnoreCase);
    }

    public static MetricsSnapshot Read(IEnumerable<PromSample> samples, double at, string path = "/metrics", string? model = null)
    {
        var all = samples as IReadOnlyList<PromSample> ?? samples.ToList();
        // Keep only our model's series when the server reports several; if none matches what /v1/models said
        // (a served-model-name alias, say), one server means one model: read them all rather than nothing.
        if (model is not null && !all.Any(x => x.Label("model_name") is { } lm && ModelMatches(lm, model))) model = null;
        samples = all;
        var sums = new Dictionary<string, double>(StringComparer.Ordinal);
        var max = new Dictionary<string, double>(StringComparer.Ordinal);
        var buckets = new Dictionary<string, SortedDictionary<double, double>>(StringComparer.Ordinal);
        var found = new HashSet<string>(StringComparer.Ordinal);
        int? blocks = null, blockSize = null;

        foreach (var s in samples)
        {
            string n = Normalise(s.Name);
            if (n.EndsWith("_created", StringComparison.Ordinal)) continue;
            // Several models on one server: keep only ours when we know it (series without the label still count).
            if (model is not null && s.Label("model_name") is { } m && !ModelMatches(m, model)) continue;
            if (n == "cache_config_info")
            {
                found.Add(n);
                if (int.TryParse(s.Label("num_gpu_blocks"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int b)) blocks = (blocks ?? 0) + b;
                if (int.TryParse(s.Label("block_size"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int bs)) blockSize = bs;
                continue;
            }
            if (n.EndsWith("_bucket", StringComparison.Ordinal))
            {
                string baseName = n[..^7];
                if (!double.TryParse(s.Label("le"), NumberStyles.Float, CultureInfo.InvariantCulture, out double le))
                {
                    if (s.Label("le") is { } t && t.Contains("Inf", StringComparison.OrdinalIgnoreCase)) le = double.PositiveInfinity;
                    else continue;
                }
                if (!buckets.TryGetValue(baseName, out var bd)) buckets[baseName] = bd = new SortedDictionary<double, double>();
                bd[le] = bd.GetValueOrDefault(le) + (double.IsFinite(s.Value) ? s.Value : 0);
                found.Add(baseName);
                continue;
            }
            if (!double.IsFinite(s.Value)) continue;
            found.Add(n);
            sums[n] = sums.GetValueOrDefault(n) + s.Value;
            max[n] = Math.Max(max.GetValueOrDefault(n, double.MinValue), s.Value);
        }

        double? Sum(params string[] names)
        {
            foreach (var x in names) if (sums.TryGetValue(x, out var v)) return v;
            return null;
        }
        double? Max(params string[] names)
        {
            foreach (var x in names) if (max.TryGetValue(x, out var v)) return v;
            return null;
        }
        Histogram? Hist(params string[] names)
        {
            foreach (var x in names)
            {
                if (!buckets.TryGetValue(x, out var bd) || bd.Count == 0) continue;
                double sum = sums.GetValueOrDefault(x + "_sum");
                double count = sums.TryGetValue(x + "_count", out var c) ? c : bd.Values.Last();
                return new Histogram(bd.Keys.ToArray(), bd.Values.ToArray(), sum, count);
            }
            return null;
        }

        var kv = Max("kv_cache_usage_perc", "gpu_cache_usage_perc");
        if (kv is double k && k > 1.0) kv = k / 100.0;   // a server that reports percent instead of a fraction

        return new MetricsSnapshot
        {
            At = at,
            Path = path,
            Running = Sum("num_requests_running"),
            Waiting = Sum("num_requests_waiting"),
            KvUsage = kv,
            PromptTokens = Sum("prompt_tokens_total", "prompt_tokens"),
            GenerationTokens = Sum("generation_tokens_total", "generation_tokens"),
            PrefixQueries = Sum("prefix_cache_queries_total", "prefix_cache_queries"),
            PrefixHits = Sum("prefix_cache_hits_total", "prefix_cache_hits"),
            PrefixHitRateGauge = Max("gpu_prefix_cache_hit_rate"),
            Preemptions = Sum("num_preemptions_total", "num_preemptions"),
            RequestSuccess = Sum("request_success_total", "request_success"),
            Ttft = Hist("time_to_first_token_seconds"),
            Itl = Hist("inter_token_latency_seconds", "time_per_output_token_seconds"),
            E2e = Hist("e2e_request_latency_seconds"),
            QueueTime = Hist("request_queue_time_seconds"),
            PromptLength = Hist("request_prompt_tokens"),
            GenerationLength = Hist("request_generation_tokens"),
            NumGpuBlocks = blocks,
            BlockSize = blockSize,
            Found = found,
        };
    }

    /// <summary>The names the page reads, for the "not reported" hints and the report.</summary>
    public static readonly string[] ReadNames =
    [
        "vllm:num_requests_running", "vllm:num_requests_waiting", "vllm:kv_cache_usage_perc (older: vllm:gpu_cache_usage_perc)",
        "vllm:prompt_tokens_total", "vllm:generation_tokens_total", "vllm:prefix_cache_queries_total", "vllm:prefix_cache_hits_total",
        "vllm:num_preemptions_total", "vllm:request_success_total", "vllm:time_to_first_token_seconds",
        "vllm:inter_token_latency_seconds (older: vllm:time_per_output_token_seconds)", "vllm:e2e_request_latency_seconds",
        "vllm:request_queue_time_seconds", "vllm:request_prompt_tokens", "vllm:request_generation_tokens", "vllm:cache_config_info{num_gpu_blocks,block_size}",
    ];
}
