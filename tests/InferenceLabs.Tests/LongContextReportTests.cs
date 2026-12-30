using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>
/// Lab 11's report from its client's output and vLLM's log, in their exact formats: TTFT rows keyed by prompt length
/// (the last one by "long", whatever its length), the stall table across four servers, and values computed from the log.
/// </summary>
public class LongContextReportTests
{
    static readonly (int N, double Ms)[] Ttft = [(512, 50.2), (1024, 88.0), (2048, 173.0), (4096, 366.8), (8192, 838.1)];

    /// <summary>The client's result lines for a long prompt of <paramref name="len"/> tokens: lengths up to it, then it.</summary>
    static string Longctx(int len, double tLong, int gap, int slow, int lost, double ttftLong, bool decode) => string.Join("\n",
        new[] { $"result long: {len} tokens", "warm-up done; prompts are random token ids, so the prefix cache can't help",
                "kv per token: 28 layers x 8 KV heads x 128 dims x 2 (K and V) x 2 bytes = 114,688 bytes (112.0 KiB)",
                $"result kv: 112.0 KiB per token, {len * 114688 / 1e9:0.00} GB at {len} tokens" }
        .Concat(Ttft.Where(t => t.N < len).Select(t => $"result ttft {t.N}: {t.Ms:0.0} ms"))
        .Concat([$"result ttft {len}: {tLong:0.0} ms", $"result ttft long: {tLong:0.0} ms",
                 "result fit: a 11.9 ms, b 71.6 ms, c 3.577 ms, attention 43%, line 1334 ms"])
        .Concat(decode ? ["result itl: short 9.52 ms, 4096 10.88 ms, long 13.60 ms, plus 4.09 ms, read 3.84 ms"] : [])
        .Append($"result stall: itl 9.5 ms, max gap {gap} ms, slow steps {slow}, extra {lost} ms, long ttft {ttftLong:0} ms"));

    static string Log(double gib, int tokens, double conc) => string.Join("\n",
        "free memory: 7363 MiB says nvidia-smi, 7100 MiB says CUDA",
        "free at start: 7100 MiB of 8192 MiB -> --gpu-memory-utilization 0.80",
        $"(EngineCore pid=1) INFO 12-30 02:16:25 [gpu_worker.py:1] Available KV cache memory: {gib:0.00} GiB",
        $"(EngineCore pid=1) INFO 12-30 02:16:25 [kv_cache_utils.py:1] GPU KV cache size: {tokens:#,0} tokens",
        $"(EngineCore pid=1) INFO 12-30 02:16:25 [kv_cache_utils.py:1] Maximum concurrency for 16,384 tokens per request: {conc:0.00}x");

    static string Run(string root, string step, string longctx, string log)
    {
        var dir = Path.Combine(root, "lab11", step, "20261230-0300");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "longctx.txt"), longctx + "\n");
        File.WriteAllText(Path.Combine(dir, "server.log"), log + "\n");
        return dir;
    }

    [AvaloniaFact]
    public void The_report_reads_prompt_lengths_servers_and_the_log()
    {
        using var tmp = new TempRuns();
        var lab = ContentLoader.LoadLabs().Single(l => l.Id == "lab11");
        var ctx = new LabContext(lab, new AppState(new Glossary()));
        ctx.Notebook.ReportOpened = true;
        foreach (var (step, text, log) in new[]
                 {
                     ("chunked", Longctx(15000, 1891.4, 328, 8, 1784, 1904, true), Log(2.56, 23984, 1.46)),
                     ("whole", Longctx(15000, 1789.7, 1765, 1, 1755, 1804, false), Log(2.35, 22016, 1.34)),
                     ("chunk512", Longctx(15000, 2034.1, 92, 30, 1759, 2072, false), Log(2.53, 23680, 1.45)),
                 })
            ctx.Notebook.Runs.Add(new RunRecord { StepId = step, StartedUtc = DateTime.UtcNow, RunDir = Run(tmp.Dir, step, text, log) });

        var view = new ReportView(ctx);
        var w = new Window { Width = 1400, Height = 1000, Content = view };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        string md = view.Markdown();
        if (Environment.GetEnvironmentVariable("TOKENPATH_DUMP") is { Length: > 0 } dump) File.WriteAllText(dump, md);

        // Tiles: the long prompt is the last "result ttft" line; KV per token from the log, 2.56 GiB / 23,984 tokens.
        Assert.Contains("TTFT, the long prompt: 1,891 ms", md);
        Assert.Contains("a straight line through the short prompts predicts 1,334 ms", md);
        Assert.Contains("+4.1 ms, where reading its KV cache takes 3.8 ms", md);
        Assert.Contains("KV cache per token: 111.9 KiB", md);
        Assert.Contains("1.46 requests of 16,384 tokens fit at once", md);
        // TTFT rows: keys 512 ... and the long prompt, labelled with the length the client measured.
        Assert.Contains("| 2. 512 tokens | 50 ms |", md);
        Assert.Contains("| 2. 15,000 tokens | 1,891 ms |", md);
        // The stall table: one row per server; the optional step not run shows dashes.
        Assert.Contains("| 3. No chunking | 1,765 ms | 1 | 1,755 ms | 1,790 ms | 22,016 tokens |", md);
        Assert.Contains("| 2. 2,048-token chunks (vLLM's default here) | 328 ms | 8 | 1,784 ms | 1,891 ms | 23,984 tokens |", md);
        Assert.Contains("| 4. 512-token chunks | 92 ms | 30 | 1,759 ms | 2,034 ms | 23,680 tokens |", md);
        Assert.Contains("| 5. Qwen3-0.6B, 2,048-token chunks | – | – | – | – | – |", md);
        // Text and say-it: values and parameters filled; 2,034 against 1,790 ms is 14% more.
        Assert.Contains("at 15,000 tokens it was 43% of the TTFT", md);
        Assert.Contains("1,765 ms with chunking off, 328 ms with vLLM's 2,048-token chunks and 92 ms with 512-token chunks", md);
        Assert.Contains("costs the long prompt 14% more TTFT at 512-token chunks", md);
        Assert.DoesNotContain("{=", md);
        Assert.DoesNotContain("{{", md);
        Assert.DoesNotContain("{key}", md);
        w.Close();
    }

    /// <summary>
    /// A learner lowers the max model length to 8,192, so the client keeps the long prompt to 7,192 tokens: the report says
    /// 7,192 wherever it names the long prompt, and the 8,192 row is empty, not the long prompt's.
    /// </summary>
    [AvaloniaFact]
    public void A_shortened_long_prompt_is_labelled_with_its_real_length()
    {
        using var tmp = new TempRuns();
        var lab = ContentLoader.LoadLabs().Single(l => l.Id == "lab11");
        var ctx = new LabContext(lab, new AppState(new Glossary()));
        ctx.Notebook.ReportOpened = true;
        ctx.Notebook.Runs.Add(new RunRecord { StepId = "chunked", StartedUtc = DateTime.UtcNow,
            RunDir = Run(tmp.Dir, "chunked", Longctx(7192, 702.5, 160, 4, 610, 715, true), Log(2.56, 23984, 2.91)) });

        var view = new ReportView(ctx);
        var w = new Window { Width = 1400, Height = 1000, Content = view };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        string md = view.Markdown();

        Assert.Contains("TTFT, the long prompt: 703 ms", md);
        Assert.Contains("| 2. 8,192 tokens | – |", md);
        Assert.Contains("| 2. 7,192 tokens | 703 ms |", md);
        Assert.Contains("at 7,192 tokens it was 43% of the TTFT", md);
        Assert.Contains("to the first token of a 7,192-token prompt", md);
        Assert.DoesNotContain("15,000 tokens |", md);
        w.Close();
    }
}
