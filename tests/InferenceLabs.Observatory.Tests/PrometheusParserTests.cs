using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Sources;

namespace InferenceLabs.Observatory.Tests;

public class PrometheusParserTests
{
    const string Model = "Qwen/Qwen3-0.6B";

    // Shaped like vLLM 0.19's V1 engine output (names, label order, _created series, finished_reason labels,
    // histogram buckets, cache_config_info), plus some unrelated Python process metrics around it.
    const string V1 = """
        # HELP python_gc_objects_collected_total Objects collected during gc
        # TYPE python_gc_objects_collected_total counter
        python_gc_objects_collected_total{generation="0"} 14872.0
        # HELP vllm:num_requests_running Number of requests in model execution batches.
        # TYPE vllm:num_requests_running gauge
        vllm:num_requests_running{engine="0",model_name="Qwen/Qwen3-0.6B"} 3.0
        # HELP vllm:num_requests_waiting Number of requests waiting to be processed.
        # TYPE vllm:num_requests_waiting gauge
        vllm:num_requests_waiting{engine="0",model_name="Qwen/Qwen3-0.6B"} 2.0
        # HELP vllm:kv_cache_usage_perc KV-cache usage. 1 means 100 percent usage.
        # TYPE vllm:kv_cache_usage_perc gauge
        vllm:kv_cache_usage_perc{engine="0",model_name="Qwen/Qwen3-0.6B"} 0.4375
        # HELP vllm:prefix_cache_queries_total Prefix cache queries, in terms of number of queried tokens.
        # TYPE vllm:prefix_cache_queries_total counter
        vllm:prefix_cache_queries_total{engine="0",model_name="Qwen/Qwen3-0.6B"} 12000.0
        vllm:prefix_cache_queries_created{engine="0",model_name="Qwen/Qwen3-0.6B"} 1.7351e+09
        # HELP vllm:prefix_cache_hits_total Prefix cache hits, in terms of number of cached tokens.
        # TYPE vllm:prefix_cache_hits_total counter
        vllm:prefix_cache_hits_total{engine="0",model_name="Qwen/Qwen3-0.6B"} 9000.0
        # TYPE vllm:num_preemptions_total counter
        vllm:num_preemptions_total{engine="0",model_name="Qwen/Qwen3-0.6B"} 1.0
        # TYPE vllm:prompt_tokens_total counter
        vllm:prompt_tokens_total{engine="0",model_name="Qwen/Qwen3-0.6B"} 15000.0
        # TYPE vllm:generation_tokens_total counter
        vllm:generation_tokens_total{engine="0",model_name="Qwen/Qwen3-0.6B"} 4200.0
        # TYPE vllm:request_success_total counter
        vllm:request_success_total{engine="0",finished_reason="stop",model_name="Qwen/Qwen3-0.6B"} 10.0
        vllm:request_success_total{engine="0",finished_reason="length",model_name="Qwen/Qwen3-0.6B"} 5.0
        vllm:request_success_total{engine="0",finished_reason="abort",model_name="Qwen/Qwen3-0.6B"} 1.0
        # HELP vllm:time_to_first_token_seconds Histogram of time to first token in seconds.
        # TYPE vllm:time_to_first_token_seconds histogram
        vllm:time_to_first_token_seconds_bucket{engine="0",le="0.001",model_name="Qwen/Qwen3-0.6B"} 0.0
        vllm:time_to_first_token_seconds_bucket{engine="0",le="0.05",model_name="Qwen/Qwen3-0.6B"} 0.0
        vllm:time_to_first_token_seconds_bucket{engine="0",le="0.1",model_name="Qwen/Qwen3-0.6B"} 8.0
        vllm:time_to_first_token_seconds_bucket{engine="0",le="0.25",model_name="Qwen/Qwen3-0.6B"} 16.0
        vllm:time_to_first_token_seconds_bucket{engine="0",le="+Inf",model_name="Qwen/Qwen3-0.6B"} 16.0
        vllm:time_to_first_token_seconds_count{engine="0",model_name="Qwen/Qwen3-0.6B"} 16.0
        vllm:time_to_first_token_seconds_sum{engine="0",model_name="Qwen/Qwen3-0.6B"} 1.6
        vllm:time_to_first_token_seconds_created{engine="0",model_name="Qwen/Qwen3-0.6B"} 1.7351e+09
        # TYPE vllm:inter_token_latency_seconds histogram
        vllm:inter_token_latency_seconds_bucket{engine="0",le="0.01",model_name="Qwen/Qwen3-0.6B"} 4000.0
        vllm:inter_token_latency_seconds_bucket{engine="0",le="0.025",model_name="Qwen/Qwen3-0.6B"} 4184.0
        vllm:inter_token_latency_seconds_bucket{engine="0",le="+Inf",model_name="Qwen/Qwen3-0.6B"} 4184.0
        vllm:inter_token_latency_seconds_count{engine="0",model_name="Qwen/Qwen3-0.6B"} 4184.0
        vllm:inter_token_latency_seconds_sum{engine="0",model_name="Qwen/Qwen3-0.6B"} 20.92
        # TYPE vllm:e2e_request_latency_seconds histogram
        vllm:e2e_request_latency_seconds_bucket{engine="0",le="1.0",model_name="Qwen/Qwen3-0.6B"} 12.0
        vllm:e2e_request_latency_seconds_bucket{engine="0",le="+Inf",model_name="Qwen/Qwen3-0.6B"} 16.0
        vllm:e2e_request_latency_seconds_count{engine="0",model_name="Qwen/Qwen3-0.6B"} 16.0
        vllm:e2e_request_latency_seconds_sum{engine="0",model_name="Qwen/Qwen3-0.6B"} 14.0
        # HELP vllm:cache_config_info Information of the LLMEngine CacheConfig
        # TYPE vllm:cache_config_info gauge
        vllm:cache_config_info{block_size="16",cache_dtype="auto",enable_prefix_caching="True",engine="0",gpu_memory_utilization="0.9",num_gpu_blocks="1250",num_gpu_blocks_override="None"} 1.0
        """;

    // vLLM V0 (0.6 to 0.8 era): old KV and ITL names, a hit-rate gauge, no prefix counters.
    const string V0 = """
        # TYPE vllm:num_requests_running gauge
        vllm:num_requests_running{model_name="Qwen/Qwen3-0.6B"} 1.0
        vllm:num_requests_waiting{model_name="Qwen/Qwen3-0.6B"} 0.0
        vllm:gpu_cache_usage_perc{model_name="Qwen/Qwen3-0.6B"} 0.25
        vllm:gpu_prefix_cache_hit_rate{device="GPU",model_name="Qwen/Qwen3-0.6B"} 0.5
        vllm:time_per_output_token_seconds_bucket{le="0.01",model_name="Qwen/Qwen3-0.6B"} 90.0
        vllm:time_per_output_token_seconds_bucket{le="+Inf",model_name="Qwen/Qwen3-0.6B"} 100.0
        vllm:time_per_output_token_seconds_count{model_name="Qwen/Qwen3-0.6B"} 100.0
        vllm:time_per_output_token_seconds_sum{model_name="Qwen/Qwen3-0.6B"} 0.6
        vllm:generation_tokens_total{model_name="Qwen/Qwen3-0.6B"} 101.0
        """;

    static MetricsSnapshot Read(string text, double at = 0, string? model = Model) => VllmMetrics.Read(PrometheusText.Parse(text), at, "/metrics", model);

    // vLLM 0.19.1 started offline (HF_HUB_OFFLINE=1, as the labs do), checked on an RTX 3070 on 28 Dec 2026:
    // /v1/models says "Qwen/Qwen3-0.6B" but every series carries the cache folder as model_name.
    const string OfflineLabel = "/home/user/.cache/huggingface/hub/models--Qwen--Qwen3-0.6B/snapshots/c1899de289a04d12100db370d81485cdf75e47ca";

    [Fact]
    public void ReadsAnOfflineServerWhoseLabelIsTheCacheFolder()
    {
        var m = Read($$"""
            vllm:num_requests_running{engine="0",model_name="{{OfflineLabel}}"} 3.0
            vllm:kv_cache_usage_perc{engine="0",model_name="{{OfflineLabel}}"} 0.42
            vllm:prefix_cache_queries_total{engine="0",model_name="{{OfflineLabel}}"} 2226.0
            vllm:prefix_cache_hits_total{engine="0",model_name="{{OfflineLabel}}"} 1440.0
            """);
        Assert.Equal(3, m.Running);
        Assert.Equal(0.42, m.KvUsage!.Value, 6);
        Assert.Equal(1440, m.PrefixHits);
        Assert.True(VllmMetrics.ModelMatches(OfflineLabel, "qwen/qwen3-0.6b"));
        Assert.False(VllmMetrics.ModelMatches(OfflineLabel, "Qwen/Qwen3-1.7B"));
    }

    [Fact]
    public void ReadsEverySeriesWhenNoLabelNamesTheModel()
    {
        // A --served-model-name alias: /v1/models and model_name disagree, but one server means one model.
        var m = Read("""
            vllm:num_requests_running{model_name="my-alias"} 2.0
            """, model: "Qwen/Qwen3-0.6B");
        Assert.Equal(2, m.Running);
    }

    [Fact]
    public void ParsesSamplesLabelsAndSpecialValues()
    {
        var s = PrometheusText.Parse("""
            # HELP x A help line with "quotes"
            plain 1
            with_labels{a="1",b="two words",c="esc \"q\" \\ \n"} 2.5e3 1700000000000
            inf_value{le="+Inf"} +Inf
            nan_value NaN
            negative -4
            this line is not a sample
            """);
        Assert.Equal(5, s.Count);
        Assert.Equal(1, s[0].Value);
        Assert.Equal(2500, s[1].Value);
        Assert.Equal("two words", s[1].Label("b"));
        Assert.Equal("esc \"q\" \\ \n", s[1].Label("c"));
        Assert.True(double.IsPositiveInfinity(s[2].Value));
        Assert.Equal("+Inf", s[2].Label("le"));
        Assert.True(double.IsNaN(s[3].Value));
        Assert.Equal(-4, s[4].Value);
    }

    [Fact]
    public void ReadsTheVllmV1Names()
    {
        var m = Read(V1);
        Assert.Equal(3, m.Running);
        Assert.Equal(2, m.Waiting);
        Assert.Equal(0.4375, m.KvUsage);
        Assert.Equal(12000, m.PrefixQueries);
        Assert.Equal(9000, m.PrefixHits);
        Assert.Equal(1, m.Preemptions);
        Assert.Equal(15000, m.PromptTokens);
        Assert.Equal(4200, m.GenerationTokens);
        Assert.Equal(16, m.RequestSuccess);          // summed over finished_reason
        Assert.Equal(1250, m.NumGpuBlocks);
        Assert.Equal(16, m.BlockSize);
        Assert.Equal(20000, m.KvCapacityTokens);
        Assert.NotNull(m.Ttft);
        Assert.Equal(16, m.Ttft!.Count);
        Assert.Equal(1.6, m.Ttft.Sum, 6);
        Assert.Equal(0.1, m.Ttft.Mean!.Value, 6);
        // 8 of 16 are at or below 0.1 s: the median sits on that bound; the quarter halfway up the (0.05, 0.1] bucket.
        Assert.Equal(0.1, m.Ttft.Quantile(0.5)!.Value, 6);
        Assert.Equal(0.075, m.Ttft.Quantile(0.25)!.Value, 6);
        Assert.Equal(0.005, m.Itl!.Mean!.Value, 6);
        Assert.Equal(16, m.E2e!.Count);
        Assert.Contains("kv_cache_usage_perc", m.Found);
        Assert.DoesNotContain("prefix_cache_queries_created", m.Found);
    }

    [Fact]
    public void FallsBackToTheV0Names()
    {
        var m = Read(V0);
        Assert.Equal(0.25, m.KvUsage);
        Assert.Equal(0.5, m.PrefixHitRateGauge);
        Assert.Null(m.PrefixQueries);
        Assert.NotNull(m.Itl);                        // time_per_output_token_seconds
        Assert.Equal(0.006, m.Itl!.Mean!.Value, 6);
        Assert.Null(m.Ttft);                          // missing stays unknown
        Assert.Null(m.NumGpuBlocks);
        Assert.Null(m.KvCapacityTokens);
    }

    [Fact]
    public void ReadsNimStyleNamesWithoutThePrefix()
    {
        var m = Read("""
            num_requests_running{model_name="meta/llama-3.1-8b-instruct"} 4
            num_requests_waiting{model_name="meta/llama-3.1-8b-instruct"} 1
            gpu_cache_usage_perc{model_name="meta/llama-3.1-8b-instruct"} 0.6
            generation_tokens_total{model_name="meta/llama-3.1-8b-instruct"} 99
            """, model: null);
        Assert.Equal(4, m.Running);
        Assert.Equal(1, m.Waiting);
        Assert.Equal(0.6, m.KvUsage);
        Assert.Equal(99, m.GenerationTokens);
    }

    [Fact]
    public void KeepsOnlyOurModelAndTreatsPercentAsPercent()
    {
        var m = Read("""
            vllm:num_requests_running{model_name="Qwen/Qwen3-0.6B"} 2
            vllm:num_requests_running{model_name="someone/else"} 7
            vllm:kv_cache_usage_perc{model_name="Qwen/Qwen3-0.6B"} 43.75
            """);
        Assert.Equal(2, m.Running);
        Assert.Equal(0.4375, m.KvUsage!.Value, 6);
    }

    [Fact]
    public void EmptyOrGarbageGivesUnknowns()
    {
        var m = Read("<html>not metrics</html>");
        Assert.Null(m.Running);
        Assert.Null(m.KvUsage);
        Assert.Null(m.Ttft);
        Assert.Empty(m.Found);
    }

    [Fact]
    public void WindowRatesComeFromCounterDeltas()
    {
        var a = Read(V1, at: 10);
        var b = Read(V1.Replace("vllm:generation_tokens_total{engine=\"0\",model_name=\"Qwen/Qwen3-0.6B\"} 4200.0", "vllm:generation_tokens_total{engine=\"0\",model_name=\"Qwen/Qwen3-0.6B\"} 4500.0")
                       .Replace("prefix_cache_queries_total{engine=\"0\",model_name=\"Qwen/Qwen3-0.6B\"} 12000.0", "prefix_cache_queries_total{engine=\"0\",model_name=\"Qwen/Qwen3-0.6B\"} 14000.0")
                       .Replace("prefix_cache_hits_total{engine=\"0\",model_name=\"Qwen/Qwen3-0.6B\"} 9000.0", "prefix_cache_hits_total{engine=\"0\",model_name=\"Qwen/Qwen3-0.6B\"} 10500.0"), at: 10.5);
        var w = MetricsWindow.Between(a, b)!;
        Assert.Equal(600, w.GenerationTokensPerSecond!.Value, 6);
        Assert.Equal(0.75, w.PrefixHitRate!.Value, 6);
        Assert.Equal(0, w.RequestsPerSecond);
        Assert.Equal(0, w.TtftCount);                 // no new first tokens in this window
        Assert.Null(w.TtftP50);

        // A server restart resets the counters: no negative rates.
        var reset = Read(V1.Replace("4200.0", "10.0"), at: 11);
        Assert.Null(MetricsWindow.Between(b, reset)!.GenerationTokensPerSecond);
    }
}
