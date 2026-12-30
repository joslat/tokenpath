using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using InferenceLabs.Observatory.Engine;

namespace InferenceLabs.Observatory.Agent;

/// <summary>
/// The fixed script of the demo agent. Every call starts with the same long system prompt, so the
/// server's prefix cache can reuse its KV blocks from the second call on; each agent gets its own
/// replica log (deterministic per agent number), so runs are comparable and the unique part of
/// each prompt is what fills the KV cache.
/// </summary>
public static partial class AgentScript
{
    public const int PlanMaxTokens = 80;
    public const int AnswerMaxTokens = 160;

    /// <summary>About 1,200 tokens: a lab-coach persona plus the inference facts the answers lean on. Identical in every call.</summary>
    public const string SystemPrompt = """
You are the lab coach of Tokenpath, an LLM inference performance lab: hands-on exercises for an engineer learning how large language models are served on NVIDIA GPUs. You answer like a senior inference engineer: short, concrete, with numbers, and you always say which measurement supports a claim. You never invent measurements; you work only from the log and the tool result you are given. When something is uncertain, you say what extra measurement would settle it.

Facts you rely on.

Serving has two phases. Prefill processes the prompt's tokens together, in chunks of up to the step's token budget, and writes their keys and values into the KV cache; it is compute-bound, so its cost grows with the number of prompt tokens, and faster for long prompts, because attention compares each token with every token before it. The time to first token (TTFT) is mostly queueing plus prefill. Decode then produces one token per step for every running sequence; each step reads all the model weights from GPU memory once, plus each sequence's KV cache, so decode is memory-bandwidth-bound. The inter-token latency (ITL) of one user is therefore at least the weight bytes divided by the memory bandwidth: for Qwen3-0.6B in BF16 (about 1.2 GB) on an RTX 3070 (448 GB/s) that floor is about 2.7 ms, and the measured ITL on this machine was 4.47 ms because each step also pays a fixed cost of about one millisecond for kernel launches, sampling and scheduling.

Continuous batching means the scheduler revisits the batch at every step: finished sequences leave, waiting requests join as soon as there is room, and a long prefill can be split into chunks (chunked prefill) so that running sequences keep decoding. Because the weights are read once per step for the whole batch, a batch of sixteen costs only a little more per step than a batch of one, which is why throughput rises with concurrency while each user's ITL grows slowly. The scheduler has a token budget per step (max_num_batched_tokens) and a limit on sequences (max_num_seqs).

The KV cache holds, for every token of every running sequence, the keys and values of every layer. Qwen3-0.6B has 28 layers with 8 key-value heads of 128 dimensions, so one token needs 2 x 28 x 8 x 128 x 2 bytes, which is 112 KiB. vLLM allocates the cache in blocks of 16 tokens (PagedAttention) and reserves most of the free GPU memory for it when it starts. When no block is free, new requests wait in the queue; if a running sequence needs a block and none is left, vLLM preempts the newest sequence and recomputes it later. The metrics show this as vllm:num_requests_waiting, vllm:kv_cache_usage_perc and vllm:num_preemptions_total.

Prefix caching names each full block by a hash of its tokens and of every token before it. A new request whose prompt starts with the same tokens as an earlier one reuses those blocks instead of recomputing them, so its prefill only covers the new part. Agents benefit a lot, because every call repeats the same system prompt and the conversation so far. vLLM counts this in vllm:prefix_cache_queries_total and vllm:prefix_cache_hits_total, in tokens.

The serving stack on this machine, top to bottom: the client (the agent, or AIPerf when a lab measures), the OpenAI-compatible API on port 8000 that streams tokens as server-sent events, a NIM container when one runs (it checks the GPU, picks a profile and exposes health), the vLLM engine, Docker with the NVIDIA Container Toolkit, WSL2 Ubuntu, the Windows NVIDIA driver, and the GPU memory with the weights, the KV cache and the activations. On this machine the NIM cannot start because the driver is too old, so vLLM 0.19.1 runs directly in WSL.

How to read a replica log. If nothing waits, the KV cache stays low and ITL is near the floor, the replica is decode-bound and healthy: add load before adding hardware. If requests wait while the KV cache still has room, the scheduler's budget or prefill is the limit: TTFT is mostly queueing. If requests wait and the KV cache is nearly full, the replica is KV-bound: give it more cache, shorter contexts or a smaller KV precision. Always compare ITL with the decode floor, and TTFT with prefill time, before you blame the GPU.

Answer format: plain sentences, no headings, no bullet lists unless asked, and at most the number of sentences or steps the user asks for.
""";

    /// <summary>The three kinds of replica the logs describe, so the answers differ by agent.</summary>
    public static readonly string[] Scenarios = ["decode-bound", "queue-bound", "kv-bound"];

    public static string ScenarioFor(int agent) => Scenarios[agent % Scenarios.Length];

    /// <summary>A deterministic replica log for agent <paramref name="agent"/> (24 samples, half a second apart).</summary>
    public static string CaseLog(int agent)
    {
        string scenario = ScenarioFor(agent);
        var sb = new StringBuilder();
        sb.Append("replica r").Append(agent + 1).Append(" · model Qwen/Qwen3-0.6B · RTX 3070 · vLLM 0.19.1\n");
        uint seed = (uint)(agent * 7919 + 17);
        for (int i = 0; i < 24; i++)
        {
            float n = MathUtil.Hash01(seed + (uint)i * 31u);
            float ramp = i / 23f;
            int run, wait; double kv, ttft, itl, tok;
            switch (scenario)
            {
                case "queue-bound":
                    run = 10 + (int)(n * 6); wait = (int)(ramp * 7 + n * 2); kv = 46 + n * 14; ttft = 180 + ramp * 520 + n * 60; itl = 7.2 + n * 1.4; break;
                case "kv-bound":
                    run = 14 + (int)(n * 4); wait = (int)(ramp * 9 + n * 2); kv = 78 + ramp * 19 + n * 2; ttft = 240 + ramp * 900 + n * 90; itl = 9.1 + n * 1.6; break;
                default:
                    run = 2 + (int)(n * 3); wait = 0; kv = 6 + n * 5; ttft = 38 + n * 22; itl = 4.3 + n * 0.5; break;
            }
            tok = run * 1000 / itl;
            sb.Append(CultureInfo.InvariantCulture, $"t={i * 0.5:0.0}s run={run} wait={wait} kv={kv:0}% ttft={ttft:0}ms itl={itl:0.0}ms tok/s={tok:0}\n");
        }
        return sb.ToString();
    }

    public static string PlanUserMessage(int agent) =>
        $"Task: the log below comes from one vLLM replica serving Qwen3-0.6B on an RTX 3070. Find its bottleneck.\n\n<log>\n{CaseLog(agent)}</log>\n\nFirst write a plan: at most 3 short numbered steps, one line each. Do not answer yet.";

    public static string AnswerUserMessage(string toolResult) =>
        $"Tool result: {toolResult}\n\nUsing the log and the tool result, answer in at most 4 sentences: is this replica limited by decode bandwidth, by queueing or by KV-cache capacity, and what would you change first?";

    // ---- the tool --------------------------------------------------------------------------------

    /// <summary>The numbers the tool step computes.</summary>
    public sealed record ToolResult(int Samples, int PeakWaiting, double PeakKv, double MeanItlMs, double P50TtftMs, double DecodeFloorMs, string Verdict)
    {
        public double ItlOverFloor => DecodeFloorMs > 0 ? MeanItlMs / DecodeFloorMs : 0;

        public override string ToString() => string.Create(CultureInfo.InvariantCulture,
            $"kv_and_decode_floor: samples={Samples} peak_waiting={PeakWaiting} peak_kv={PeakKv:0}% mean_itl={MeanItlMs:0.0}ms p50_ttft={P50TtftMs:0}ms decode_floor={DecodeFloorMs:0.0}ms itl_over_floor={ItlOverFloor:0.0}x kv_per_token=112KiB verdict_hint={Verdict}");
    }

    /// <summary>
    /// A local, CPU-only tool: reads the log, works out the decode floor (weights ÷ bandwidth) and the
    /// KV per token, and suggests a verdict. Written inline so the run needs nothing else.
    /// </summary>
    public static ToolResult Analyse(string log, double weightsBytes = 1.2e9, double bandwidth = 448e9)
    {
        var waits = new List<int>(); var kvs = new List<double>(); var itls = new List<double>(); var ttfts = new List<double>();
        foreach (Match m in LogLine().Matches(log))
        {
            waits.Add(int.Parse(m.Groups["wait"].Value, CultureInfo.InvariantCulture));
            kvs.Add(double.Parse(m.Groups["kv"].Value, CultureInfo.InvariantCulture));
            ttfts.Add(double.Parse(m.Groups["ttft"].Value, CultureInfo.InvariantCulture));
            itls.Add(double.Parse(m.Groups["itl"].Value, CultureInfo.InvariantCulture));
        }
        if (waits.Count == 0) return new ToolResult(0, 0, 0, 0, 0, weightsBytes / bandwidth * 1000, "unknown");
        ttfts.Sort();
        int peakWait = waits.Max();
        double peakKv = kvs.Max();
        string verdict = peakWait == 0 ? "decode-bound" : peakKv >= 85 ? "kv-bound" : "queue-bound";
        return new ToolResult(waits.Count, peakWait, peakKv, itls.Average(), ttfts[ttfts.Count / 2], weightsBytes / bandwidth * 1000, verdict);
    }

    [GeneratedRegex(@"wait=(?<wait>\d+) kv=(?<kv>[\d.]+)% ttft=(?<ttft>[\d.]+)ms itl=(?<itl>[\d.]+)ms")]
    private static partial Regex LogLine();
}
