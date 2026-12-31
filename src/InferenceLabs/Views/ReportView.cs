using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Input.Platform;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace InferenceLabs;

/// <summary>
/// The lab report: calibration against the mock's known physics, the numbers derived from the hosted
/// runs (prefill speed, fixed cost, RTT, noise, concurrency), charts, every run with its checks,
/// predicted against measured, and what you can't conclude. Exportable as Markdown.
/// </summary>
public sealed partial class ReportView : ScrollViewer
{
    // Without this a class derived from ScrollViewer gets no theme, so no template: nothing scrolls.
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    readonly LabContext _ctx;
    readonly StackPanel _root = new() { Spacing = 20, Margin = new Thickness(28, 18, 28, 60) };
    readonly StringBuilder _md = new();
    int _mdLeadAt;
    int _sec;

    /// <summary>Numbers the report's sections in order: "3 · Title".</summary>
    string H(string title) => $"{++_sec} · {title}";

    /// <summary>While a server is pinned (a lab that shares a result): it's read at the start that answered the measurements.</summary>
    string ServerNote => _ctx.Pinned is { } p && _noteServer is { } s && p.ContainsKey(s)
        ? " (for a server the measurements ran against: the start that answered them, even if it was started again since)" : "";
    static string MdH(string numbered) => numbered.Replace(" · ", ". ");

    public ReportView(LabContext ctx)
    {
        _ctx = ctx;
        Content = _root;
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        ctx.RunCompleted += _ => Dispatcher.UIThread.Post(Refresh);
        Refresh();
    }

    /// <summary>Shown first, under the header, on every refresh (the explain-it-back panel). Changing it takes the old
    /// one out of the report at once, so it can be shown somewhere else.</summary>
    public Control? Lead
    {
        get => _lead;
        set
        {
            if (ReferenceEquals(_lead, value)) return;
            if (_lead != null) _root.Children.Remove(_lead);
            _lead = value;
        }
    }
    Control? _lead;
    /// <summary>The lead's part of report.md (your explain-it-back answers).</summary>
    public Func<string>? LeadMarkdown { get; set; }

    sealed record Pt(string Step, string Label, AiperfResult R, RunRecord Rec);

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public void Refresh()
    {
        RefreshCore();
        // Names for the docs' screenshots: the header, then each section in order (TourSection_0 is the first after it).
        int k = 0;
        foreach (var c in _root.Children)
        {
            if (ReferenceEquals(c, Lead)) continue;
            Ui.Tour(c, ReferenceEquals(c, _root.Children[0]) ? "TourReportHead" : $"TourSection_{k++}");
        }
    }

    void RefreshCore()
    {
        PinAnsweringStarts();
        try { BuildReport(); }
        finally { Unpin(); }
    }

    void BuildReport()
    {
        // Keep the lead in place: detaching it would take the focus from an answer you're typing.
        for (int i = _root.Children.Count - 1; i >= 0; i--)
            if (!ReferenceEquals(_root.Children[i], Lead)) _root.Children.RemoveAt(i);
        _md.Clear();
        _sec = 0;
        var lab = _ctx.Lab;
        _md.AppendLine($"# Lab {lab.Number} report: {lab.Title}").AppendLine();
        _md.AppendLine($"Generated {DateTime.Now:d MMM yyyy HH:mm} from the latest successful run of each step{ServerNote}.").AppendLine();

        // Latest successful result per step; runs with failed requests stay out of fits.
        var res = new Dictionary<string, Pt>();
        var sweeps = new Dictionary<string, (List<AiperfResult> pts, RunRecord rec)>();
        foreach (var s in lab.AllSteps.Where(s => s.Aiperf))
            if (_ctx.Notebook.Latest(s.Id) is RunRecord rec)
            {
                var dir = Paths.ResolveRunDir(rec.RunDir);
                if (AiperfResult.Load(dir) is AiperfResult r) res[s.Id] = new Pt(s.Id, s.Title, r, rec);
                else if (AiperfResult.LoadSweep(dir) is { Count: > 0 } pts) sweeps[s.Id] = (pts, rec);
            }
        bool Clean(string id) => res.TryGetValue(id, out var p) && p.R.ErrorCount == 0;
        AiperfResult? R(string id) => res.TryGetValue(id, out var p) ? p.R : null;

        // Header
        var copy = Ui.Btn("Copy as Markdown", () => _ = TopLevel.GetTopLevel(this)?.Clipboard?.SetTextAsync(Markdown()));
        // Saving is the main action only once there's something to save.
        var save = Ui.Btn("Save report.md", SaveMarkdown, res.Count + sweeps.Count > 0 ? "nv" : "ghost");
        var refresh = Ui.Btn("Refresh", Refresh);
        var head = new DockPanel();
        var tools = Ui.H(8, refresh, copy, save);
        tools.VerticalAlignment = VerticalAlignment.Top; // stays by the title when the dashboard bar shows what it runs
        DockPanel.SetDock(tools, Dock.Right);
        head.Children.Add(tools);
        var intro = Ui.V(4,
            Ui.T("Your lab report", 26, Skin.Ink, FontWeight.SemiBold),
            Ui.T($"Built from the latest successful run of each step{ServerNote}. Runs with failed requests are shown but left out of the fits.", 14, Skin.Soft));
        // AIPerf's own web dashboard over the same runs, for labs that benchmark with it.
        if (lab.AllSteps.Any(s => s.Aiperf))
            intro.Children.Add(Ui.Tour(new AiperfDashboardBar(lab.Id, () => AiperfDashboard.RunsFor(_ctx.Lab, _ctx.Notebook)), "TourAiperfDashboard"));
        head.Children.Add(intro);
        _root.Children.Insert(0, head);
        if (Lead != null && !_root.Children.Contains(Lead)) _root.Children.Insert(1, Lead);
        _mdLeadAt = _md.Length;
        // Labs with no benchmark steps (Lab 6 only predicts) send no tokens: leave out the token card and the run table.
        bool benches = lab.AllSteps.Any(s => s.Aiperf || s.Kind == "hosted");
        if (benches) _root.Children.Add(TokenUsage());

        if (_ctx.Notebook.Runs.Count == 0)
        {
            _root.Children.Add(Ui.Card(Ui.T(lab.Id == "lab1"
                ? "No AIPerf runs yet. Start with the calibration section on the Run tab: it's free and takes a minute."
                : "No runs yet. Start with step 1 on the Run tab.", 15.5, Skin.Soft)));
            return;
        }

        string say;
        if (lab.Id == "lab2") say = Lab2Sections(res.ToDictionary(kv => kv.Key, kv => kv.Value.R), sweeps.ToDictionary(kv => kv.Key, kv => kv.Value.pts));
        else if (lab.Report.Count > 0) say = GenericSections();
        else
        {

        // ---------------------------------------------------------- 1. calibration
        var mockCmd = _ctx.CommandFor(lab.Step("mock") ?? new StepDef());
        double baseMs = Arg(mockCmd, "--base-ms", 40), tps = Arg(mockCmd, "--prefill-tok-per-s", 20000), itlMs = Arg(mockCmd, "--itl-ms", 8), slope = Arg(mockCmd, "--batch-slope", 0.08);
        var calPts = new[] { "cal-500", "cal-4000" }.Where(Clean).Select(id => (x: R(id)!.Get("input_sequence_length") ?? 0, y: R(id)!.Get("time_to_first_token", "p50") ?? 0)).ToList();
        var calFit = Fit(calPts);
        var calItl = new[] { "cal-500", "cal-4000" }.Where(Clean).Select(id => R(id)!.Get("inter_token_latency", "p50")).OfType<double>().ToList();
        var rows = new List<string[]>();
        void CalRow(string what, double truth, double? measured, string unit)
        {
            string off = "–", verdict = "run the step";
            if (measured is double m)
            {
                var d = (m - truth) / truth;
                off = $"{(d >= 0 ? "+" : "")}{d * 100:0.0}%";
                verdict = Math.Abs(d) <= 0.10 ? "✓ recovered" : Math.Abs(d) <= 0.25 ? "⚠ close" : "✕ off";
            }
            rows.Add(new[] { what, Ui.Fmt(truth, unit), Ui.Fmt(measured, unit), off, verdict });
        }
        CalRow("Fixed overhead (intercept)", baseMs, calFit?.a, "ms");
        CalRow("Prefill speed (1000 ÷ slope)", tps, calFit is { b: > 0 } f ? 1000 / f.b : null, "tok/s");
        CalRow("ITL at 1 user", itlMs, calItl.Count > 0 ? calItl.Average() : null, "ms");
        CalRow("ITL at 4 users", itlMs * (1 + slope * 3), Clean("cal-c4") ? R("cal-c4")!.Get("inter_token_latency", "p50") : null, "ms");
        var faults = R("cal-faults");
        rows.Add(new[]
        {
            "Bad run detected", "429s + early stops",
            faults == null ? "–" : $"{faults.ErrorCount} failed, {Ui.Fmt(faults.Get("output_sequence_length"), "", 0)} of {faults.RequestedOsl} tokens",
            "", faults == null ? "run the step" : faults.ErrorCount > 0 ? "✓ caught by the checks" : "⚠ no errors seen",
        });
        var t1 = H("Calibration: did AIPerf recover the truth?");
        _root.Children.Add(Section(t1,
            "The mock server's physics are known, so these rows say how far your instrument is off before you trust it on the real endpoint.",
            Table(new[] { "Quantity", "Truth", "Measured", "Off by", "Verdict" }, rows, "2.2*,1.3*,1.6*,0.8*,1.4*")));
        MdTable(MdH(t1), new[] { "Quantity", "Truth", "Measured", "Off by", "Verdict" }, rows);

        // ---------------------------------------------------------- 2. hosted numbers
        var hostedIds = new[] { "floor", "baseline", "middle", "long" };
        var hostedPts = hostedIds.Where(Clean).Select(id => (x: R(id)!.Get("input_sequence_length") ?? 0, y: R(id)!.Get("time_to_first_token", "p50") ?? 0)).ToList();
        var hFit = Fit(hostedPts);
        var baseR = Clean("baseline") ? R("baseline") : null;
        var rtt = R("floor")?.Get("network_rtt");
        double? baseItl = baseR?.Get("inter_token_latency", "p50");
        double? noiseTtft = null, noiseItl = null;
        if (Clean("repeat") && baseR != null)
        {
            var rep = R("repeat")!;
            noiseTtft = Pct(rep.Get("time_to_first_token", "p50"), baseR.Get("time_to_first_token", "p50"));
            noiseItl = Pct(rep.Get("inter_token_latency", "p50"), baseItl);
        }
        // The noise floor is the larger of the two moves: a quiet TTFT doesn't make a 28% ITL swing noise-free.
        double? noise = noiseTtft is double nzT && noiseItl is double nzI ? Math.Max(Math.Abs(nzT), Math.Abs(nzI)) : noiseTtft is double nzT1 ? Math.Abs(nzT1) : null;
        string noiseOf = noiseTtft is double nzT2 && noiseItl is double nzI2 ? (Math.Abs(nzI2) > Math.Abs(nzT2) ? "ITL" : "TTFT") : "TTFT";
        // ITL across prompt lengths, to say whether it really stayed flat.
        // The floor run is left out: with 5 output tokens its ITL rests on 4 gaps per request.
        var itls = new[] { "baseline", "middle", "long" }.Where(Clean).Select(id => R(id)!.Get("inter_token_latency", "p50")).OfType<double>().ToList();
        double? itlMin = itls.Count > 0 ? itls.Min() : null, itlMax = itls.Count > 0 ? itls.Max() : null;
        double? itlSpread = itlMin is double lo && itlMax is double hi && lo > 0 ? (hi - lo) / lo * 100 : null;
        double? gain = Clean("conc4") && baseR != null ? R("conc4")!.Get("output_token_throughput") / baseR.Get("output_token_throughput") : null;
        double? userDrop = Clean("conc4") && baseR != null ? Pct(R("conc4")!.Get("output_token_throughput_per_user", "p50"), baseR.Get("output_token_throughput_per_user", "p50")) : null;

        var tiles = new WrapPanel();
        void Tile(string label, string value, string sub)
        {
            var t = Ui.Card(Ui.V(2, Ui.T(label, 13, Skin.Soft), Ui.T(value, 28, Skin.Ink, FontWeight.SemiBold, wrap: false), Ui.T(sub, 12.5, Skin.Dim)), 16, Skin.Panel);
            t.Width = 262;
            t.Margin = new Thickness(0, 0, 12, 12);
            tiles.Children.Add(t);
        }
        Tile("Prefill speed", hFit is { b: > 0 } hf ? Ui.Fmt(1000 / hf.b, "tok/s", 0) : "–", hFit != null ? $"slope of TTFT vs prompt length, {hostedPts.Count} runs, R² {hFit.Value.r2:0.00}" : "needs 2+ of: floor, baseline, middle, long");
        Tile("Fixed cost per request", Ui.Fmt(hFit?.a, "ms"), "the line's intercept: network + gateway + queue");
        Tile("Network round trip", Ui.Fmt(rtt, "ms"), "one TCP handshake, from the floor run");
        Tile("ITL at one user", Ui.Fmt(baseItl, "ms"), baseItl is double bi && bi > 0 ? $"≈ {1000 / bi:0} tokens/s per user (baseline)" : "from the baseline run");
        Tile("Noise floor", noise is double nf ? $"{nf:0.0}%" : "–", noiseTtft is double ? $"the larger move, {noiseOf}: TTFT {noiseTtft:+0.0;-0.0}%, ITL {noiseItl:+0.0;-0.0}% between baselines" : "run the baseline again later");
        Tile("Four users", gain is double gg ? $"×{gg:0.00}" : "–", userDrop is double ud ? $"total throughput vs one user; per-user speed {ud:+0;-0}%" : "total throughput vs one user");
        var t2 = H("The hosted endpoint, in numbers you derived");
        _root.Children.Add(Section(t2, "Each tile comes from comparing runs that differ in one thing.", tiles));
        _md.AppendLine($"## {MdH(t2)}").AppendLine();
        _md.AppendLine($"- Prefill speed: {(hFit is { b: > 0 } h2 ? Ui.Fmt(1000 / h2.b, "tokens/s", 0) : "–")} (slope of TTFT vs ISL over {hostedPts.Count} runs)");
        _md.AppendLine($"- Fixed cost per request (intercept): {Ui.Fmt(hFit?.a, "ms")}");
        _md.AppendLine($"- Network RTT: {Ui.Fmt(rtt, "ms")}");
        _md.AppendLine($"- ITL at one user: {Ui.Fmt(baseItl, "ms")}");
        _md.AppendLine($"- Noise floor (baseline repeat): {(noise is double n0 ? $"{n0:0.0}% ({noiseOf})" : "–")}; TTFT {(noiseTtft is double n1 ? $"{n1:+0.0;-0.0}%" : "–")}, ITL {(noiseItl is double n2 ? $"{n2:+0.0;-0.0}%" : "–")}");
        _md.AppendLine($"- Four users: total throughput ×{(gain is double g2 ? g2.ToString("0.00", Inv) : "–")}, per-user {(userDrop is double u2 ? $"{u2:+0;-0}%" : "–")}").AppendLine();

        // ---------------------------------------------------------- 3. charts
        ChartSeries Series(string name, IBrush brush, IEnumerable<string> ids, string metric, bool fit, bool connect = false, string xMetric = "input_sequence_length")
        {
            var s = new ChartSeries { Name = name, Brush = brush, Connect = connect };
            foreach (var id in ids.Where(Clean))
            {
                var r = R(id)!;
                double x = xMetric == "concurrency" ? r.Concurrency ?? 1 : r.Get(xMetric) ?? 0;
                if (r.GetPath(metric) is double y)
                    s.Points.Add(new ChartPoint(x, y, $"{lab.Step(id)?.Title}\n{Ui.Fmt(y)} at {Ui.Fmt(x, "", 0)}{(xMetric == "concurrency" ? " users" : " prompt tokens")}"));
            }
            if (fit && s.Points.Count >= 2 && Fit(s.Points.Select(p => (p.X, p.Y)).ToList()) is { } ff) s.Fit = (ff.a, ff.b);
            return s;
        }
        var ttft = new ScatterChart { Title = "TTFT grows with the prompt (prefill)", XTitle = "prompt length (input tokens)", YTitle = "TTFT p50 (ms)", EmptyText = "Run the calibration or hosted prompt-length steps." };
        ttft.Series.Add(Series("hosted", Skin.S1, hostedIds, "time_to_first_token.p50", fit: true));
        ttft.Series.Add(Series("mock", Skin.S2, new[] { "cal-500", "cal-4000" }, "time_to_first_token.p50", fit: true));
        var itl = new ScatterChart { Title = "ITL doesn't (decode)", XTitle = "prompt length (input tokens)", YTitle = "ITL p50 (ms)", EmptyText = "Run the calibration or hosted prompt-length steps." };
        itl.Series.Add(Series("hosted", Skin.S1, hostedIds, "inter_token_latency.p50", fit: false));
        itl.Series.Add(Series("mock", Skin.S2, new[] { "cal-500", "cal-4000" }, "inter_token_latency.p50", fit: false));
        var tput = new ScatterChart { Title = "Total throughput: more users, more tokens per second", XTitle = "concurrent users", YTitle = "output tokens/s, all users", EmptyText = "Run the one-user and four-user steps." };
        tput.Series.Add(Series("hosted", Skin.S1, new[] { "baseline", "conc4" }, "output_token_throughput.avg", false, true, "concurrency"));
        tput.Series.Add(Series("mock", Skin.S2, new[] { "cal-500", "cal-c4" }, "output_token_throughput.avg", false, true, "concurrency"));
        var user = new ScatterChart { Title = "Per-user speed: each user pays a little", XTitle = "concurrent users", YTitle = "tokens/s per user (p50)", EmptyText = "Run the one-user and four-user steps." };
        user.Series.Add(Series("hosted", Skin.S1, new[] { "baseline", "conc4" }, "output_token_throughput_per_user.p50", false, true, "concurrency"));
        user.Series.Add(Series("mock", Skin.S2, new[] { "cal-500", "cal-c4" }, "output_token_throughput_per_user.p50", false, true, "concurrency"));
        _root.Children.Add(Section(H("Prefill versus decode, and what batching costs"), "Hover a point for its run. The dashed lines are the fits behind the numbers above; the mock is your reference.",
            Ui.V(14, TwoUp(ttft, itl), TwoUp(tput, user))));

        string N(double? v, string fmt = "0") => v is double d ? d.ToString(fmt, Inv) : "X";
        var ttft500 = R("baseline")?.Get("time_to_first_token", "p50");
        var ttft4000 = R("long")?.Get("time_to_first_token", "p50");
        var model = res.TryGetValue("baseline", out var bp) && bp.Rec.Model.Length > 0 ? bp.Rec.Model : _ctx.Param("model");
        say = $"\"I benchmarked {model} on build.nvidia.com with AIPerf, from my laptop. TTFT went from {N(ttft500)} ms at 500 prompt tokens to {N(ttft4000)} ms at 4,000. " +
                  $"The slope says the endpoint prefills about {N(hFit is { b: > 0 } q ? 1000 / q.b : null, "#,0")} tokens a second. The intercept, about {N(hFit?.a)} ms, is the fixed cost per request: about {N(rtt)} ms of it is the network round trip, the rest is gateway, queueing and overhead at the provider. " +
                  (itlSpread is not double sp ? ""
                      : sp < 15 && (noise is not double nz0 || sp <= nz0)
                          ? $"ITL stayed near {N(baseItl, "0.0")} ms whatever the prompt length, which is prefill versus decode in one picture. "
                      : noise is double nz1 && sp <= nz1 * 1.5
                          ? $"ITL ranged from {N(itlMin, "0.0")} to {N(itlMax, "0.0")} ms across prompt lengths, about as much as the baseline moved between two identical runs, so I don't read a prompt-length effect into it. "
                      : noise is double
                          ? $"ITL ranged from {N(itlMin, "0.0")} to {N(itlMax, "0.0")} ms across prompt lengths, more than the baseline moved between two identical runs; I'd repeat those runs before reading a prompt-length effect into it. "
                          : $"ITL ranged from {N(itlMin, "0.0")} to {N(itlMax, "0.0")} ms across prompt lengths; the baseline repeat would tell me how much of that is noise. ") +
                  $"My baseline moved up to {N(noise, "0.0")}% on its own ({noiseOf}), so I treat smaller differences as noise. " +
                  "I calibrated AIPerf against a mock with known physics first. I wouldn't size from a shared endpoint, but it's the same tool and the same metrics I'd use on a customer's cluster.\"";
        }

        // ---------------------------------------------------------- energy, when the runs recorded GPU readings
        var energyRuns = new List<(string Label, AiperfResult R)>();
        foreach (var s in lab.AllSteps.Where(s => s.Aiperf))
            if (res.TryGetValue(s.Id, out var ep)) energyRuns.Add(($"{_ctx.StepNumber(s.Id)}. {s.Title}", ep.R));
        var energySweeps = new List<(string Label, List<AiperfResult> Points)>();
        foreach (var (id, (pts, _)) in sweeps)
        {
            foreach (var r in pts) energyRuns.Add(($"{_ctx.StepNumber(id)}. {lab.Step(id)?.Title} · {r.Concurrency} user{(r.Concurrency == 1 ? "" : "s")}", r));
            energySweeps.Add(($"{_ctx.StepNumber(id)}. {lab.Step(id)?.Title}", pts));
        }
        EnergySection(energyRuns, energySweeps);

        // ---------------------------------------------------------- 4. runs
        var runRows = new List<string[]>();
        foreach (var s in lab.AllSteps.Where(s => s.Aiperf))
        {
            if (!res.TryGetValue(s.Id, out var p)) continue;
            var r = p.R;
            var checks = Checks.Evaluate(r);
            var marks = string.Join(" ", checks.Select(c => Checks.Look(c.Level).icon));
            runRows.Add(new[]
            {
                $"{_ctx.StepNumber(s.Id)}. {s.Title}",
                p.Rec.StartedUtc.ToLocalTime().ToString("d MMM HH:mm", Inv),
                Ui.Fmt(r.Get("input_sequence_length"), "", 0),
                $"{Ui.Fmt(r.Get("output_sequence_length"), "", 0)}/{r.RequestedOsl?.ToString() ?? "?"}",
                (r.Concurrency ?? 1).ToString(Inv),
                $"{r.SuccessCount}{(r.ErrorCount > 0 ? $" (+{r.ErrorCount} ✕)" : "")}",
                Ui.Fmt(r.Get("time_to_first_token", "p50")),
                Ui.Fmt(r.Get("inter_token_latency", "p50")),
                Ui.Fmt(r.Get("output_token_throughput"), "", 0),
                marks,
            });
        }
        foreach (var (id, (pts, prec)) in sweeps)
            foreach (var r in pts)
                runRows.Add(new[]
                {
                    $"{_ctx.StepNumber(id)}. {lab.Step(id)?.Title} · {r.Concurrency} user{(r.Concurrency == 1 ? "" : "s")}",
                    prec.StartedUtc.ToLocalTime().ToString("d MMM HH:mm", Inv),
                    Ui.Fmt(r.Get("input_sequence_length"), "", 0),
                    $"{Ui.Fmt(r.Get("output_sequence_length"), "", 0)}/{r.RequestedOsl?.ToString() ?? "?"}",
                    (r.Concurrency ?? 1).ToString(Inv),
                    $"{r.SuccessCount}{(r.ErrorCount > 0 ? $" (+{r.ErrorCount} ✕)" : "")}",
                    Ui.Fmt(r.Get("time_to_first_token", "p50")),
                    Ui.Fmt(r.Get("inter_token_latency", "p50")),
                    Ui.Fmt(r.Get("output_token_throughput"), "", 0),
                    string.Join(" ", Checks.Evaluate(r).Select(c => Checks.Look(c.Level).icon)),
                });
        var runHead = new[] { "Step", "When", "ISL", "Output", "Users", "Requests", "TTFT p50 ms", "ITL p50 ms", "Total tok/s", "Checks" };
        if (benches)
        {
            var t4 = H("Every run");
            _root.Children.Add(Section(t4, "Checks: ✓ fine · ⓘ worth knowing · ⚠ read before quoting · ✕ don't quote. Details are under each step on the Run tab.",
                Table(runHead, runRows, "3*,1.2*,0.7*,0.9*,0.7*,1.1*,1*,1*,1*,1*")));
            MdTable(MdH(t4), runHead, runRows);
        }

        // ---------------------------------------------------------- 5. predictions
        var predRows = new List<string[]>();
        foreach (var pd in lab.Predictions)
        {
            var pv = _ctx.Notebook.Predictions.GetValueOrDefault(pd.Id, "");
            var mv = _ctx.Measure(pd.Metric, pd.Step);
            if (pv.Length == 0 && mv == null) continue;
            var cmp = mv is double m ? StepView.Compare(pv, m, pd.Unit).text.Replace("measured: ", "") : "–";
            predRows.Add(new[] { $"{_ctx.StepNumber(pd.Step)}. {_ctx.Prose(pd.Label)}", pv.Length > 0 ? pv : "–", cmp, _ctx.Notebook.Gaps.GetValueOrDefault(pd.Id, "") });
        }
        var predHead = new[] { "Prediction", "You said", "Measured", "Why the gap" };
        var t5 = H("Predicted versus measured");
        _root.Children.Add(Section(t5, "The habit being tested: predict, measure, explain the gap. Write the gap notes on the Run tab, next to each prediction.",
            predRows.Count == 0 ? Ui.T("No predictions yet.", 14.5, Skin.Soft) : Table(predHead, predRows, "2*,1*,2.2*,3*")));
        MdTable(MdH(t5), predHead, predRows);

        // ---------------------------------------------------------- 6. say it
        var sayCard = new Border
        {
            BorderBrush = Skin.Nv,
            BorderThickness = new Thickness(5, 0, 0, 0),
            Padding = new Thickness(16, 8),
            Child = Ui.T(say, 16, Skin.Ink),
        };
        var t6 = H("Say it in one sentence");
        _root.Children.Add(Section(t6, "Filled with your numbers; an X means that run is still missing.", sayCard));
        _md.AppendLine($"## {MdH(t6)}").AppendLine().AppendLine("> " + say).AppendLine();

        // ---------------------------------------------------------- 7. cannot conclude
        var cc = new StackPanel { Spacing = 6 };
        foreach (var c in lab.CannotConclude) cc.Children.Add(Ui.Bullet(Ui.T("✕", 14, Skin.Critical, FontWeight.Bold, wrap: false), Ui.T(_ctx.Prose(c), 15, Skin.Ink)));
        var t7 = H("What you can't conclude from this lab");
        _root.Children.Add(Section(t7, "Saying this unprompted is part of a good answer.", cc));
        _md.AppendLine($"## {MdH(t7)}").AppendLine();
        foreach (var c in lab.CannotConclude) _md.AppendLine("- " + _ctx.Prose(c));
    }

    /// <summary>report.md as it stands now: the lead's part (your answers) is read at export time, so an answer you
    /// edited after the report was built is the one saved.</summary>
    public string Markdown()
    {
        var md = _md.ToString().Replace(EnergyMdMarker, _energyMd?.Invoke() ?? "");
        var lead = LeadMarkdown?.Invoke() is { Length: > 0 } l ? l + Environment.NewLine : "";
        return lead.Length == 0 ? md : md.Insert(Math.Min(_mdLeadAt, md.Length), lead);
    }

    void SaveMarkdown()
    {
        try
        {
            var file = Path.Combine(Paths.Runs, _ctx.Lab.Id, "report.md");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, Markdown());
            _root.Children.Insert(1, Ui.T($"Saved {file}", 13.5, Skin.GoodText));
        }
        catch (Exception ex)
        {
            _root.Children.Insert(1, Ui.T("Couldn't save: " + ex.Message, 13.5, Skin.CriticalText));
        }
    }

    static Control TwoUp(Control a, Control b)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        g.Children.Add(Ui.Card(a, 14));
        var cb = Ui.Card(b, 14);
        cb.Margin = new Thickness(14, 0, 0, 0);
        Grid.SetColumn(cb, 1);
        g.Children.Add(cb);
        return g;
    }

    static Control Section(string title, string sub, Control body) =>
        Ui.V(8, Ui.T(title, 20, Skin.Ink, FontWeight.SemiBold), Ui.T(sub, 14, Skin.Soft), body);

    internal static Control Table(string[] head, List<string[]> rows, string widths)
    {
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions(widths) };
        int r = 0;
        void Row(string[] cells, bool header)
        {
            g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            for (int c = 0; c < cells.Length && c < g.ColumnDefinitions.Count; c++)
            {
                var text = cells[c];
                IBrush fg = header ? Skin.Soft : text.StartsWith("✓") ? Skin.GoodText : text.StartsWith("⚠") ? Skin.Warn : text.StartsWith("✕") ? Skin.CriticalText : Skin.Ink;
                var tb = Ui.T(text, header ? 13 : 14, fg, header ? FontWeight.SemiBold : FontWeight.Normal);
                tb.Margin = new Thickness(0, 7, 12, 7);
                Grid.SetRow(tb, r);
                Grid.SetColumn(tb, c);
                g.Children.Add(tb);
            }
            var line = new Border { Height = 1, Background = Skin.Line, VerticalAlignment = VerticalAlignment.Bottom };
            Grid.SetRow(line, r);
            Grid.SetColumnSpan(line, g.ColumnDefinitions.Count);
            g.Children.Add(line);
            r++;
        }
        Row(head, true);
        foreach (var row in rows) Row(row, false);
        if (rows.Count == 0)
        {
            g.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var tb = Ui.T("Nothing yet.", 14, Skin.Soft);
            tb.Margin = new Thickness(0, 8);
            Grid.SetRow(tb, r);
            Grid.SetColumnSpan(tb, g.ColumnDefinitions.Count);
            g.Children.Add(tb);
        }
        return Ui.Card(g, 16);
    }

    void MdTable(string title, string[] head, List<string[]> rows)
    {
        _md.AppendLine($"## {title}").AppendLine();
        _md.AppendLine("| " + string.Join(" | ", head) + " |");
        _md.AppendLine("|" + string.Concat(head.Select(_ => " --- |")));
        // A cell is one line of the table: a note you typed with Return in it would break the row.
        foreach (var r in rows) _md.AppendLine("| " + string.Join(" | ", r.Select(c => Regex.Replace(c.Replace("|", "\\|"), @"\r\n?|\n", "<br>"))) + " |");
        _md.AppendLine();
    }

    static double Arg(string cmd, string flag, double def)
    {
        var m = Regex.Match(cmd, Regex.Escape(flag) + @"\s+([\d.]+)");
        return m.Success && double.TryParse(m.Groups[1].Value, NumberStyles.Float, Inv, out var v) ? v : def;
    }

    static double? Pct(double? now, double? before) =>
        now is double n && before is double b && b != 0 ? (n - b) / b * 100 : null;

    /// <summary>Least squares y = a + b·x, with R².</summary>
    public static (double a, double b, double r2)? Fit(List<(double x, double y)> pts)
    {
        if (pts.Count < 2) return null;
        double n = pts.Count, sx = pts.Sum(p => p.x), sy = pts.Sum(p => p.y), sxx = pts.Sum(p => p.x * p.x), sxy = pts.Sum(p => p.x * p.y);
        double den = n * sxx - sx * sx;
        if (Math.Abs(den) < 1e-9) return null;
        double b = (n * sxy - sx * sy) / den, a = (sy - b * sx) / n;
        double my = sy / n, ssTot = pts.Sum(p => (p.y - my) * (p.y - my)), ssRes = pts.Sum(p => Math.Pow(p.y - (a + b * p.x), 2));
        return (a, b, ssTot > 0 ? 1 - ssRes / ssTot : 1);
    }
}
