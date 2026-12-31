using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;

namespace InferenceLabs;

/// <summary>
/// The report's shared token header and Lab 2's sections: the GPU, the decode floor (ITL against bytes of weights),
/// where the memory went (from the server logs) and the throughput–latency curve (from the concurrency sweep).
/// </summary>
public sealed partial class ReportView
{
    // ---------------------------------------------------------- tokens this lab has used

    /// <summary>
    /// Every run this lab has recorded, not only the latest per step: requests and tokens, split by where they went.
    /// Prompt and output tokens are the server's own count when it reported usage, otherwise AIPerf's.
    /// </summary>
    Control TokenUsage()
    {
        var groups = new Dictionary<string, (int runs, int req, int err, double pin, double pout, bool server)>();
        foreach (var rec in _ctx.Notebook.Runs)
        {
            var step = _ctx.Lab.Step(rec.StepId);
            if (step is not { Aiperf: true } && rec.Kind != "hosted") continue;
            var dir = Paths.ResolveRunDir(rec.RunDir);
            var pts = AiperfResult.Load(dir) is AiperfResult one ? new List<AiperfResult> { one } : AiperfResult.LoadSweep(dir);
            // A local run against the mock server (its target or its own command names the mock) costs nothing and touches no GPU.
            string where = step?.Where is { Length: > 0 } w ? w : step?.Kind == "hosted" ? "hosted"
                : (step?.Target ?? "").Contains("mock", StringComparison.OrdinalIgnoreCase) || (step?.Command ?? "").Contains("mock", StringComparison.OrdinalIgnoreCase) ? "mock"
                : "local";
            var g = groups.GetValueOrDefault(where);
            g.runs++;
            if (pts.Count == 0) { g.req += rec.Requests; groups[where] = g; continue; }
            foreach (var r in pts)
            {
                g.req += r.SuccessCount + r.ErrorCount;
                g.err += r.ErrorCount;
                var sp = r.Get("total_usage_prompt_tokens");
                var so = r.Get("total_usage_completion_tokens");
                g.server |= sp != null;
                g.pin += sp ?? r.Get("total_isl") ?? (r.Get("input_sequence_length") ?? 0) * r.SuccessCount;
                g.pout += so ?? r.Get("total_osl") ?? (r.Get("output_sequence_length") ?? 0) * r.SuccessCount;
            }
            groups[where] = g;
        }

        var wrap = new WrapPanel();
        _md.AppendLine("## Tokens this lab has used").AppendLine();
        if (groups.Count == 0)
        {
            wrap.Children.Add(Ui.T("No benchmark runs yet.", 13.5, Skin.Soft));
            _md.AppendLine("No benchmark runs yet.").AppendLine();
        }
        foreach (var (where, g) in groups.OrderBy(kv => kv.Key == "hosted" ? 0 : kv.Key == "local" ? 1 : 2))
        {
            string label = where switch
            {
                "hosted" => "build.nvidia.com (your free tier)",
                "mock" => "simulated or mock server (free, on your PC)",
                _ => "your GPU (free)",
            };
            string value = $"{Ui.Fmt(g.pin, "", 0)} in · {Ui.Fmt(g.pout, "", 0)} out";
            string sub = $"{g.req:N0} requests in {g.runs} run{(g.runs == 1 ? "" : "s")}{(g.err > 0 ? $", {g.err} failed" : "")} · counted by {(g.server ? "the server" : "AIPerf's tokenizer")}";
            var card = Ui.Card(Ui.V(2, Ui.T(label, 13, Skin.Soft), Ui.T(value, 19, Skin.Ink, FontWeight.SemiBold, wrap: false), Ui.T(sub, 12.5, Skin.Dim)), 14, Skin.Panel);
            card.Margin = new Thickness(0, 0, 12, 0);
            wrap.Children.Add(card);
            _md.AppendLine($"- {label}: {value} ({sub})");
        }
        _md.AppendLine();
        return Ui.V(6, Ui.T("Tokens this lab has used: every run, including reruns", 14.5, Skin.Ink, FontWeight.SemiBold), wrap);
    }

    // ---------------------------------------------------------- Lab 2

    sealed record FloorRow(string Step, string Label, string ServeStep, double? WeightsGb, double? Itl, bool Eager, bool Quant);

    /// <summary>Lab 2's own sections. Returns the "say it" paragraph.</summary>
    string Lab2Sections(Dictionary<string, AiperfResult> res, Dictionary<string, List<AiperfResult>> sweeps)
    {
        var lab = _ctx.Lab;
        double bw = double.TryParse(_ctx.Param("bandwidth"), System.Globalization.NumberStyles.Float, Inv, out var b0) && b0 > 0 ? b0 : 448;
        bool Clean(string id) => res.TryGetValue(id, out var r) && r.ErrorCount == 0;
        AiperfResult? R(string id) => res.GetValueOrDefault(id);
        ServerLog? Log(string stepId) => ServerLog.ForStep(_ctx, stepId);

        // ------------------------------------------------ the GPU
        var gpu = GpuInfo();
        var tiles = new WrapPanel();
        void Tile(WrapPanel into, string label, string value, string sub)
        {
            var t = Ui.Card(Ui.V(2, Ui.T(label, 13, Skin.Soft), Ui.T(value, 26, Skin.Ink, FontWeight.SemiBold, wrap: false), Ui.T(sub, 12.5, Skin.Dim)), 16, Skin.Panel);
            t.Width = 262;
            t.Margin = new Thickness(0, 0, 12, 12);
            into.Children.Add(t);
        }
        Tile(tiles, "GPU", gpu.GetValueOrDefault("name", "–").Replace("NVIDIA GeForce ", ""), gpu.TryGetValue("driver_version", out var drv) ? $"driver {drv}" : "run step 1");
        Tile(tiles, "Memory", gpu.TryGetValue("memory.total [MiB]", out var tot) ? $"{double.Parse(tot.Split(' ')[0], Inv) / 1024:0.0} GiB" : "–",
            gpu.TryGetValue("memory.free [MiB]", out var fr) ? $"{fr} free when you checked; {(ShellHost.Current.IsWsl ? "Windows holds" : "other programs hold")} the rest" : "total on the card");
        Tile(tiles, "Memory bandwidth", Ui.Fmt(bw, "GB/s", 0), "the decode speed limit: every weight is read once per token");
        var tg = H("Your GPU");
        _root.Children.Add(Section(tg, "From step 1. Bandwidth comes from the memory clock and bus width, not from a measurement.", tiles));
        _md.AppendLine($"## {MdH(tg)}").AppendLine();
        _md.AppendLine($"- {gpu.GetValueOrDefault("name", "–")}, driver {gpu.GetValueOrDefault("driver_version", "–")}, {gpu.GetValueOrDefault("memory.total [MiB]", "–")}");
        _md.AppendLine($"- Memory bandwidth: {bw:0} GB/s").AppendLine();

        // ------------------------------------------------ the decode floor
        var rows = new List<FloorRow>
        {
            new("floor-small", "", "serve-small", null, null, false, false),
            new("floor-big", "", "serve-big", null, null, false, false),
            new("eager", "", "eager", null, null, true, false),
            new("q4", "", "q4", null, null, false, true),
        };
        rows = rows.Select(r =>
        {
            var log = Log(r.ServeStep);
            var model = log?.Model is { Length: > 0 } m ? m : R(r.Step)?.Model ?? "";
            var label = model.Length > 0 ? model.Split('/').Last() : lab.Step(r.Step)?.Title ?? r.Step;
            if (r.Eager) label += " · eager";
            return r with
            {
                Label = label,
                WeightsGb = log?.Get("weights_gib") is double gib ? gib * 1.073741824 : null,
                Itl = Clean(r.Step) ? R(r.Step)!.Get("inter_token_latency", "p50") : null,
            };
        }).ToList();

        var floorRows = new List<string[]>();
        foreach (var r in rows)
        {
            if (r.WeightsGb == null && r.Itl == null) continue;
            double? floor = r.WeightsGb is double w ? w / bw * 1000 : null;
            double? eff = r.WeightsGb is double w2 && r.Itl is double i && i > 0 ? w2 / (i / 1000) : null;
            floorRows.Add(new[]
            {
                $"{_ctx.StepNumber(r.Step)}. {r.Label}",
                Ui.Fmt(r.WeightsGb, "GB"),
                Ui.Fmt(floor, "ms"),
                Ui.Fmt(r.Itl, "ms"),
                floor is double f && r.Itl is double it ? $"×{it / f:0.0}" : "–",
                eff is double e ? $"{e:0} GB/s ({e / bw * 100:0}%)" : "–",
            });
        }
        var graphPts = rows.Where(r => !r.Eager && !r.Quant && r.WeightsGb != null && r.Itl != null).Select(r => (r.WeightsGb!.Value, r.Itl!.Value)).ToList();
        var fit = Fit(graphPts);
        var small = rows[0];
        var eagerRow = rows[2];
        double? graphSave = small.Itl is double si && eagerRow.Itl is double ei ? ei - si : null;

        var ftiles = new WrapPanel();
        Tile(ftiles, "Fixed cost per token", Ui.Fmt(fit?.a, "ms"), fit != null ? "the line's intercept: kernel launches, sampling, Python" : "needs both BF16 models (steps 5 and 8)");
        Tile(ftiles, "Effective bandwidth", fit is { b: > 0 } ff ? Ui.Fmt(1000 / ff.b, "GB/s", 0) : "–",
            fit is { b: > 0 } f2 ? $"1 ÷ slope: {1000 / f2.b / bw * 100:0}% of the {bw:0} GB/s peak" : "1 ÷ the line's slope");
        Tile(ftiles, "Graphs and compile save", graphSave is double gs ? Ui.Fmt(gs, "ms") : "–",
            graphSave is double gs2 && eagerRow.Itl is double e3 ? $"per token: eager {e3:0.0} ms vs {small.Itl:0.0} ms ({gs2 / e3 * 100:0}% of eager); CUDA graphs and torch.compile together" : "eager (step 9) minus the default (step 5)");

        var chart = new ScatterChart { Title = "ITL grows with the bytes read per token", XTitle = "weights read per token (GB)", YTitle = "ITL p50 (ms)", EmptyText = "Run steps 5 and 8." };
        var sGraphs = new ChartSeries { Name = "BF16, CUDA graphs", Brush = Skin.S1 };
        foreach (var r in rows.Where(r => !r.Eager && !r.Quant && r.WeightsGb != null && r.Itl != null))
            sGraphs.Points.Add(new ChartPoint(r.WeightsGb!.Value, r.Itl!.Value, $"{r.Label}\n{r.Itl:0.00} ms at {r.WeightsGb:0.00} GB"));
        if (fit != null) sGraphs.Fit = (fit.Value.a, fit.Value.b);
        var sFloor = new ChartSeries { Name = $"floor at {bw:0} GB/s", Brush = Skin.S2, Fit = (0, 1000 / bw) };
        foreach (var r in rows.Where(r => r.WeightsGb != null && !r.Eager))
            sFloor.Points.Add(new ChartPoint(r.WeightsGb!.Value, r.WeightsGb.Value / bw * 1000, $"{r.Label}: weights ÷ bandwidth\n{r.WeightsGb.Value / bw * 1000:0.00} ms"));
        chart.Series.Add(sGraphs);
        chart.Series.Add(sFloor);
        var sOther = new ChartSeries { Name = "eager / 4-bit", Brush = Skin.S3 };
        foreach (var r in rows.Where(r => (r.Eager || r.Quant) && r.WeightsGb != null && r.Itl != null))
            sOther.Points.Add(new ChartPoint(r.WeightsGb!.Value, r.Itl!.Value, $"{r.Label}\n{r.Itl:0.00} ms at {r.WeightsGb:0.00} GB"));
        chart.Series.Add(sOther);

        var floorHead = new[] { "Run", "Weights", "Floor (÷ bandwidth)", "ITL p50", "Measured ÷ floor", "Effective bandwidth" };
        var tf = H("The decode floor: is one-user decode memory-bound?");
        _root.Children.Add(Section(tf, "One user, so each step reads every weight once. Weights are vLLM's own count from the server log. The line through the BF16 runs splits ITL into a fixed cost and a cost per byte.",
            Ui.V(14, ftiles,
                floorRows.Count == 0 ? Ui.T("Run steps 4 and 5 first.", 14.5, Skin.Soft) : Table(floorHead, floorRows, "2.2*,1*,1.3*,1*,1.2*,1.6*"),
                Ui.Card(chart, 14))));
        MdTable(MdH(tf), floorHead, floorRows);
        _md.AppendLine($"- Fit over BF16 runs: ITL ≈ {Ui.Fmt(fit?.a, "ms")} + bytes ÷ {(fit is { b: > 0 } f3 ? Ui.Fmt(1000 / f3.b, "GB/s", 0) : "–")}");
        _md.AppendLine($"- CUDA graphs and torch.compile together save {Ui.Fmt(graphSave, "ms")} per token").AppendLine();

        // ------------------------------------------------ where the memory went
        var memRows = new List<string[]>();
        int osl = 256, isl = 512;
        foreach (var (stepId, what) in new[] { ("serve-small", "BF16, graphs"), ("serve-big", "BF16, graphs"), ("eager", "BF16, eager"), ("q4", "AWQ 4-bit") })
        {
            if (Log(stepId) is not ServerLog lg || lg.Values.Count == 0) continue;
            var kvTok = lg.Get("kv_tokens");
            var kvGib = lg.Get("kv_gib");
            double? perTok = kvTok is > 0 && kvGib is double kg ? kg * 1024 * 1024 / kvTok : null;
            memRows.Add(new[]
            {
                $"{_ctx.StepNumber(stepId)}. {(lg.Model.Length > 0 ? lg.Model.Split('/').Last() : stepId)} · {what}",
                Ui.Fmt(lg.BudgetGib, "GiB"),
                Ui.Fmt(lg.Get("weights_gib"), "GiB"),
                Ui.Fmt(lg.Get("kv_gib"), "GiB"),
                kvTok is double kt ? $"{kt:N0}" : "–",
                Ui.Fmt(perTok, "KiB", 0),
                kvTok is double kt2 ? $"{kt2 / (isl + osl):0}" : "–",
                Ui.Fmt(lg.Get("graph_pool_gib"), "GiB"),
            });
        }
        var memHead = new[] { "Server", "Budget", "Weights", "KV cache", "KV tokens", "Per token", $"Users at {isl}+{osl}", "Graph pool" };
        var tm = H("Where the memory went");
        _root.Children.Add(Section(tm, "From each server's start-up log. Budget = --gpu-memory-utilization × total memory. The KV cache gets what's left after the weights and the profiling run's working memory. Per token should match 2 × layers × KV heads × head size × 2 bytes. The graph pool is allocated after the budget is split, so the server really uses a bit more than its budget.",
            memRows.Count == 0 ? Ui.T("Start a server (step 4) first.", 14.5, Skin.Soft) : Table(memHead, memRows, "2.4*,0.9*,0.9*,0.9*,1*,0.9*,1*,0.9*")));
        MdTable(MdH(tm), memHead, memRows);

        // ------------------------------------------------ the throughput–latency curve
        var pts = sweeps.GetValueOrDefault("sweep") ?? new List<AiperfResult>();
        // The targets the sweep ran with, as the prediction reads them: change them later and the two still agree.
        double itlSlo = ParamNum("itl_slo", 25, "sweep"), ttftSlo = ParamNum("ttft_slo", 500, "sweep");
        var good = pts.Where(p => p.ErrorCount == 0).ToList();
        var peak = good.OrderByDescending(p => p.Get("output_token_throughput") ?? 0).FirstOrDefault();
        var inSlo = good.Where(p => p.Get("inter_token_latency", "p95") <= itlSlo && p.Get("time_to_first_token", "p95") <= ttftSlo).OrderByDescending(p => p.Concurrency).FirstOrDefault();
        var kvUsers = Log("serve-small")?.Get("kv_tokens") is double kvt ? kvt / (isl + osl) : (double?)null;

        var stiles = new WrapPanel();
        Tile(stiles, "Peak throughput", peak != null ? Ui.Fmt(peak.Get("output_token_throughput"), "tok/s", 0) : "–", peak != null ? $"at {peak.Concurrency} users, all of them together" : "run step 6");
        // Your prediction counted ITL alone: say when TTFT is the tighter limit, so the two numbers don't seem to disagree.
        var itlOnly = good.Where(p => p.Get("inter_token_latency", "p95") <= itlSlo).OrderByDescending(p => p.Concurrency).FirstOrDefault();
        Tile(stiles, "Users within the targets", inSlo != null ? $"{inSlo.Concurrency}" : good.Count > 0 ? "none" : "–",
            $"p95 ITL ≤ {itlSlo:0} ms and p95 TTFT ≤ {ttftSlo:0} ms; {(inSlo != null ? $"{Ui.Fmt(inSlo.Get("output_token_throughput"), "tok/s", 0)} there" : "of the points you swept")}"
            + (itlOnly != null && itlOnly.Concurrency != inSlo?.Concurrency ? $". ITL alone allows {itlOnly.Concurrency}: TTFT is the tighter limit" : ""));
        Tile(stiles, "KV cache fits", kvUsers is double ku ? $"{ku:0} users" : "–", $"KV tokens ÷ {isl + osl} tokens per request; more users wait in the queue");
        if (pts.Count > 0 && pts[0].Get("output_token_throughput") is double t1 && peak?.Get("output_token_throughput") is double tp)
            Tile(stiles, "Batching gain", $"×{tp / t1:0.0}", $"peak vs one user, while per-user speed fell to {Ui.Fmt(peak.Get("output_token_throughput_per_user", "p50"), "tok/s", 0)}");

        ChartSeries Line(string name, IBrush brush, string metric, string unit)
        {
            var s = new ChartSeries { Name = name, Brush = brush, Connect = true };
            foreach (var p in good)
                if (p.GetPath(metric) is double y)
                    s.Points.Add(new ChartPoint(p.Concurrency ?? 1, y, $"{p.Concurrency} users\n{Ui.Fmt(y)} {unit}"));
            return s;
        }
        string empty = "Run step 6 (the sweep).";
        var cTput = new ScatterChart { Title = "Total throughput rises with users…", XTitle = "concurrent users", YTitle = "output tokens/s, all users", EmptyText = empty };
        cTput.Series.Add(Line("total", Skin.S1, "output_token_throughput.avg", "tok/s"));
        var cItl = new ScatterChart { Title = "…while each user's tokens slow down", XTitle = "concurrent users", YTitle = "ITL (ms)", EmptyText = empty };
        cItl.Series.Add(Line("p50", Skin.S1, "inter_token_latency.p50", "ms"));
        cItl.Series.Add(Line("p95", Skin.S2, "inter_token_latency.p95", "ms"));
        cItl.HLines.Add(($"target {itlSlo:0} ms", itlSlo));
        var cTtft = new ScatterChart { Title = "Time to first token: queueing shows up here", XTitle = "concurrent users", YTitle = "TTFT (ms)", EmptyText = empty };
        cTtft.Series.Add(Line("p50", Skin.S1, "time_to_first_token.p50", "ms"));
        cTtft.Series.Add(Line("p95", Skin.S2, "time_to_first_token.p95", "ms"));
        cTtft.HLines.Add(($"target {ttftSlo:0} ms", ttftSlo));
        var cCurve = new ScatterChart { Title = "The trade-off: total throughput vs per-user speed", XTitle = "tokens/s per user (p50)", YTitle = "output tokens/s, all users", EmptyText = empty };
        var curve = new ChartSeries { Name = "sweep", Brush = Skin.S1, Connect = true };
        foreach (var p in good)
            if (p.Get("output_token_throughput_per_user", "p50") is double x && p.Get("output_token_throughput") is double y)
                curve.Points.Add(new ChartPoint(x, y, $"{p.Concurrency} users\n{y:0} tok/s total, {x:0} per user"));
        cCurve.Series.Add(curve);

        var sweepRows = good.Select(p => new[]
        {
            $"{p.Concurrency}",
            Ui.Fmt(p.Get("time_to_first_token", "p50")), Ui.Fmt(p.Get("time_to_first_token", "p95")),
            Ui.Fmt(p.Get("inter_token_latency", "p50")), Ui.Fmt(p.Get("inter_token_latency", "p95")),
            Ui.Fmt(p.Get("output_token_throughput"), "", 0), Ui.Fmt(p.Get("output_token_throughput_per_user", "p50"), "", 0),
            p.Get("inter_token_latency", "p95") <= itlSlo && p.Get("time_to_first_token", "p95") <= ttftSlo ? "✓" : "✕",
        }).ToList();
        var sweepHead = new[] { "Users", "TTFT p50", "TTFT p95", "ITL p50", "ITL p95", "Total tok/s", "Per user tok/s", "Within targets" };
        var ts = H("The throughput–latency curve");
        _root.Children.Add(Section(ts, "From the sweep (step 6): one point per number of users, each run for the same time. Hover a point for its numbers; the dashed lines are your targets.",
            Ui.V(14, stiles, TwoUp(cTput, cItl), TwoUp(cTtft, cCurve),
                sweepRows.Count == 0 ? Ui.T(empty, 14.5, Skin.Soft) : Table(sweepHead, sweepRows, "0.7*,1*,1*,1*,1*,1.1*,1.1*,1*"))));
        MdTable(MdH(ts), sweepHead, sweepRows);

        // ------------------------------------------------ share the card's result
        // The card is the one step 1 read, never only the one picked: a hand-picked card of the same memory would put
        // its name and its bandwidth on this card's numbers.
        double mib = gpu.TryGetValue("memory.total [MiB]", out var memTxt) && double.TryParse(memTxt.Split(' ')[0], System.Globalization.NumberStyles.Float, Inv, out var m0) ? m0 : 0;
        string readName = gpu.GetValueOrDefault("name", "");
        var detected = readName.Length > 0 && mib > 0 ? _ctx.App.Gpus.Match(new InferenceSizer.Core.GpuReading(readName, mib)) : null;
        var picked = _ctx.App.Gpu;
        bool ownBandwidth = _ctx.Notebook.Params.TryGetValue("bandwidth", out var ob) && ob.Length > 0;
        string readShort = InferenceSizer.Core.GpuProfile.ShortName(readName);
        string from = picked is null ? "the lab's default" : "the " + InferenceSizer.Core.GpuProfile.ShortName(picked.Name) + " picked in Setup";
        string? mismatch = readName.Length == 0 || ownBandwidth ? null
            : detected is null ? $"step 1 read {readShort}, which has no card file, so the lab's {bw:0} GB/s may not be its bandwidth: type it in the parameters"
            : Math.Abs(bw - detected.BandwidthGbs) > 0.015 * detected.BandwidthGbs
                ? $"step 1 read {readShort} ({detected.BandwidthGbs:0} GB/s), but the lab used {bw:0} GB/s from {from}: pick your card in Setup, or type its bandwidth in the parameters"
                : null;
        var firstRun = rows.Select(r => _ctx.Notebook.Latest(r.Step)).FirstOrDefault(r => r is not null);
        var result = new CardResult
        {
            Card = readName,
            CardId = detected?.Id,
            MemoryGb = mib > 0 ? Math.Round(mib / 1024, 1) : 0,
            SpecBandwidthGbs = bw,
            Driver = gpu.GetValueOrDefault("driver_version", ""),
            Engine = CardResult.EngineFrom(_ctx.MeasureText(@"out:^vllm (\S+) \|", "vllm"), _ctx.ParamAtRun("vllm_spec", "vllm")),
            Date = (firstRun?.StartedUtc.ToLocalTime() ?? DateTime.Now).ToString("yyyy-MM-dd", Inv),
            Mismatch = mismatch,
            FixedCostMs = fit is { } fr0 ? Math.Round(fr0.a, 3) : 0,
            EffectiveBandwidthGbs = fit is { b: > 0 } fr1 ? Math.Round(1000 / fr1.b, 1) : 0,
            Models = rows.Where(r => r.WeightsGb is > 0 && r.Itl is > 0)
                .Select(r => new CardModelResult(Log(r.ServeStep)?.Model is { Length: > 0 } lm ? lm : R(r.Step)?.Model ?? r.Label,
                    Math.Round(r.WeightsGb!.Value, 3), Math.Round(r.Itl!.Value, 3), r.Eager ? "bf16-eager" : r.Quant ? "awq-int4" : "bf16"))
                .ToList(),
            PeakThroughputTokS = peak?.Get("output_token_throughput") is double pt ? Math.Round(pt, 1) : null,
            PeakUsers = peak?.Concurrency,
            UsersWithinTargets = inSlo?.Concurrency,
            ItlTargetMs = good.Count > 0 ? itlSlo : null,
            TtftTargetMs = good.Count > 0 ? ttftSlo : null,
        };
        _root.Children.Add(ShareSection(result));

        // ------------------------------------------------ say it
        string N(double? v, string fmt = "0") => v is double d ? d.ToString(fmt, Inv) : "X";
        var big = rows[1];
        string cardName = InferenceSizer.Core.GpuProfile.ShortName(gpu.GetValueOrDefault("name", _ctx.App.Gpu?.Name ?? "GPU"));
        return $"\"On my {cardName}, {bw:0} GB/s, I served {small.Label} with vLLM and measured {N(small.Itl, "0.0")} ms per token at one user, " +
               $"against a {N(small.WeightsGb is double sw ? sw / bw * 1000 : null, "0.0")} ms floor for reading its {N(small.WeightsGb, "0.0")} GB of weights. " +
               $"The {big.Label} took {N(big.Itl, "0.0")} ms. A line through the two says each token costs about {N(fit?.a, "0.0")} ms fixed plus the bytes at {N(fit is { b: > 0 } q ? 1000 / q.b : null)} GB/s. " +
               $"Turning off CUDA graphs and torch.compile added {N(graphSave, "0.0")} ms{(graphSave is double gsv && small.WeightsGb is double swb && gsv > swb / bw * 1000 ? ", more than the whole bandwidth floor: at this size, launching kernels costs more than reading the weights" : "")}. " +
               $"Batching is where the throughput is: {N(peak?.Get("output_token_throughput"), "#,0")} tokens a second at {N(peak?.Concurrency)} users against {N(pts.FirstOrDefault()?.Get("output_token_throughput"), "#,0")} at one, " +
               $"and both p95 targets, TTFT and ITL, held up to {N(inSlo?.Concurrency)} user{(inSlo?.Concurrency == 1 ? "" : "s")}. On an H100, at 3.35 TB/s, the floor is {N(3350 / bw, "0.#")} times lower, but the method is the same.\"";
    }

    /// <summary>
    /// Lab 2's result as a small JSON for community/results: save it into this clone for a pull request, or copy it.
    /// Offered once the fit has its two BF16 models; it holds the card and the numbers, nothing personal.
    /// </summary>
    Control ShareSection(CardResult r) =>
        ShareSection(H("Share your card's result"), "The card, its driver and engine, and the numbers above. No names, paths or keys.",
            r.Problem(), r.ToJson(), CardResult.Folder(), "community/results", r.FileName(),
            $"Your {InferenceSizer.Core.GpuProfile.ShortName(r.Card)}: {r.FixedCostMs:0.00} ms fixed per token, {r.EffectiveBandwidthGbs:0} GB/s effective ({r.EffectiveBandwidthGbs / Math.Max(r.SpecBandwidthGbs, 1e-9) * 100:0}% of {r.SpecBandwidthGbs:0}). Added to community/results, it joins a table of decode floors card by card, all measured the same way.");

    /// <summary>A result as a small JSON for community/results: saved into this clone for a pull request, or copied.
    /// Lab 2's card result and the share blocks of the other labs' reports (Labs 3 and 5) both show it this way.</summary>
    Control ShareSection(string h, string sub, string? problem, string json, string folder, string shownFolder, string fileName, string summary)
    {
        var status = Ui.T("", 13, Skin.Soft);
        status.Name = "CardResultStatus";
        Control body;
        if (problem is not null)
            body = Ui.T($"Not yet: {problem}.", 14, Skin.Soft);
        else
        {
            var save = Ui.Btn("Save for a pull request", () =>
            {
                try
                {
                    Directory.CreateDirectory(folder);
                    string file = Path.Combine(folder, fileName);
                    bool replaced = File.Exists(file);
                    File.WriteAllText(file, json);
                    status.Text = (replaced ? $"Replaced the earlier result from the same day: {shownFolder}/{fileName}." : $"Saved {shownFolder}/{fileName}.")
                        + (Path.Exists(Path.Combine(Paths.Root, ".git"))   // a folder, or a file in a worktree
                            ? " Commit it on a branch and open a pull request: community/README.md says how."
                            // A release's zip isn't a git clone: the file goes to the repository on GitHub instead.
                            : $" To share it, add it under {shownFolder}/ in a pull request to github.com/joslat/tokenpath: community/README.md says how.");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { status.Text = "Couldn't save it: " + e.Message; }
            }, "primary");
            save.Name = "CardResultSave";
            save.IsEnabled = !Notebook.ReadOnly;
            var copy = Ui.Btn("Copy the JSON", () => { _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(json); status.Text = "Copied."; });
            var code = new SelectableTextBlock { Text = json, FontFamily = Skin.Mono, FontSize = 12.5, Foreground = Skin.CodeInk, TextWrapping = TextWrapping.Wrap };
            body = Ui.V(10,
                Ui.T(summary, 14, Skin.Ink),
                Ui.H(10, save, copy),
                status,
                new Border { Child = code, Background = Skin.Code, Padding = new Thickness(12, 10), CornerRadius = new CornerRadius(8) });
        }
        _md.AppendLine($"## {MdH(h)}").AppendLine();
        _md.AppendLine(problem is null ? "```json\n" + json + "```" : $"Not yet: {problem}.").AppendLine();
        return Section(h, sub, body);
    }

    /// <summary>A number parameter: as it is now, or as it was at a step's run (a sweep's targets are the ones it ran with).</summary>
    double ParamNum(string id, double def, string? atStep = null) =>
        double.TryParse(atStep is null ? _ctx.Param(id) : _ctx.ParamAtRun(id, atStep), System.Globalization.NumberStyles.Float, Inv, out var v) ? v : def;

    /// <summary>The GPU step's gpu.csv (nvidia-smi --format csv): header → value.</summary>
    Dictionary<string, string> GpuInfo()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (_ctx.Notebook.Latest("gpu") is not RunRecord rec) return d;
        var file = Path.Combine(Paths.ResolveRunDir(rec.RunDir), "gpu.csv");
        if (!File.Exists(file)) return d;
        var lines = File.ReadAllLines(file).Where(l => l.Trim().Length > 0).ToArray();
        if (lines.Length < 2) return d;
        var head = lines[0].Split(',').Select(h => h.Trim()).ToArray();
        var val = lines[1].Split(',').Select(v => v.Trim()).ToArray();
        for (int i = 0; i < Math.Min(head.Length, val.Length); i++) d[head[i]] = val[i];
        return d;
    }
}
