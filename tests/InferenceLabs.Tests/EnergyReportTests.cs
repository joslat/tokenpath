using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>The report's "Energy and cost per token": its arithmetic, and the section with GPU readings and without.</summary>
public class EnergyReportTests
{
    static string Fixture => Path.Combine(Paths.Root, "tests", "InferenceLabs.Tests", "Fixtures", "aiperf-run");

    [Fact]
    public void A_million_tokens_cost_energy_times_price_and_a_GPU_hour_over_an_hours_tokens()
    {
        // 90 mJ per token: a million tokens is 90 kJ = 0.025 kWh; at 0.30 per kWh, 0.0075.
        // 250 tokens/s make 900,000 tokens an hour; at 0.50 an hour, a million cost 0.5556.
        var (e, c) = ReportView.CostPerMillion(90, 250, 0.30, 0.50);
        Assert.Equal(0.0075, e!.Value, 6);
        Assert.Equal(0.5 / 900_000 * 1e6, c!.Value, 6);
        Assert.Equal((null, null), ReportView.CostPerMillion(null, 0, 0.3, 0.5));
    }

    [Fact]
    public void Prices_show_their_first_two_digits()
    {
        Assert.Equal("0.0075", ReportView.Money(0.0075));
        Assert.Equal("0.56", ReportView.Money(0.5556));
        Assert.Equal("0.025", ReportView.Money(0.025));
        Assert.Equal("12.30", ReportView.Money(12.3));
        Assert.Equal("–", ReportView.Money(null));
    }

    /// <summary>A run folder like the fixture, with GPU readings' energy metrics added when asked.</summary>
    static string Run(string root, string name, double? mjPerToken)
    {
        var dir = Path.Combine(root, name);
        Directory.CreateDirectory(dir);
        var json = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixture, "profile_export_aiperf.json")))!.AsObject();
        if (mjPerToken is double mj)
        {
            json["nvidia_energy_per_output_token"] = new JsonObject { ["unit"] = "mJ/token", ["avg"] = mj };
            json["nvidia_average_gpu_power"] = new JsonObject { ["unit"] = "W", ["avg"] = 120.0 };
            json["nvidia_output_tokens_per_joule"] = new JsonObject { ["unit"] = "tokens/J", ["avg"] = 1000 / mj };
        }
        File.WriteAllText(Path.Combine(dir, "profile_export_aiperf.json"), json.ToJsonString());
        return dir;
    }

    static (ReportView view, LabContext ctx, Window w) Open(TempRuns tmp, double? mjA, double? mjB)
    {
        var lab = new LabDef
        {
            Id = "lab3", Number = 3, Title = "Energy test",
            Sections = { new SectionDef { Steps = { new StepDef { Id = "one", Title = "One user", Aiperf = true }, new StepDef { Id = "eight", Title = "Eight users", Aiperf = true } } } },
            Report = { new ReportBlock { Type = "text", Title = "Notes", Text = "A note." } },
        };
        var ctx = new LabContext(lab, new AppState(new Glossary()));
        ctx.Notebook.ReportOpened = true;
        ctx.Notebook.Runs.Add(new RunRecord { StepId = "one", StartedUtc = DateTime.UtcNow, RunDir = Run(tmp.Dir, "one", mjA) });
        ctx.Notebook.Runs.Add(new RunRecord { StepId = "eight", StartedUtc = DateTime.UtcNow, RunDir = Run(tmp.Dir, "eight", mjB) });
        var view = new ReportView(ctx);
        var w = new Window { Width = 1400, Height = 1000, Content = view };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        return (view, ctx, w);
    }

    static string Texts(Control c) => string.Join(" | ", c.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    [AvaloniaFact]
    public void With_GPU_readings_the_report_prices_a_million_tokens_and_follows_your_prices()
    {
        using var tmp = new TempRuns();
        var (view, ctx, w) = Open(tmp, 300, 60);
        var text = Texts(view);
        Assert.Contains("Energy and cost per token", text);
        Assert.Contains("Cheapest per token: 2. Eight users, at 60 mJ", text);
        // 300 mJ at the default 0.30 per kWh: 300/3600*0.3 = 0.025.
        Assert.Contains("0.025", text);

        var kwh = view.GetVisualDescendants().OfType<NumericUpDown>().First(n => n.Name == "EnergyKwhPrice");
        kwh.Value = 0.60m;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("0.050", Texts(view));
        Assert.Equal("0.6", Notebook.Load("lab3").Params["energy.kwh_price"]);
        var md = view.Markdown();
        Assert.Contains("Electricity at 0.6 per kWh", md);
        Assert.Contains("| 1. One user | 120 W | 300 mJ |", md);
        Assert.DoesNotContain("TOKENPATH_ENERGY", md);
        w.Close();
    }

    [AvaloniaFact]
    public void Each_run_can_be_priced_in_the_Calculator_with_its_lengths_and_energy()
    {
        using var tmp = new TempRuns();
        var (view, ctx, w) = Open(tmp, 300, 60);
        InferenceLabs.Calculator.Measurement? got = null;
        ctx.App.PriceInCalculator = m => got = m;
        // The section was built before the hand-off was set: rebuild it, as the app does when the page opens.
        view.Refresh();
        Dispatcher.UIThread.RunJobs();
        var row = view.GetVisualDescendants().OfType<WrapPanel>().Single(p => p.Name == "EnergyToCalculator");
        var buttons = row.GetVisualDescendants().OfType<Button>().ToList();
        Assert.Equal(2, buttons.Count);
        buttons[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.NotNull(got);
        var fixture = AiperfResult.Load(Path.Combine(tmp.Dir, "eight"))!;
        Assert.Equal(fixture.Get("request_throughput"), got!.RequestsPerSecond);
        Assert.Equal(fixture.Get("output_sequence_length"), got.OutputTokens);
        Assert.Equal(fixture.Get("input_sequence_length"), got.InputTokens);
        Assert.Equal(1, got.Gpus);
        Assert.Equal(60, got.MjPerOutputToken);
        Assert.Equal(ReportView.DefaultKwhPrice, got.KwhPrice);
        Assert.StartsWith("Lab 3, 2. Eight users", got.Source);
        w.Close();

        // Without a request throughput there's nothing to hand over.
        var dir = Run(tmp.Dir, "no-rps", 100);
        var file = Path.Combine(dir, "profile_export_aiperf.json");
        var json = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        json.Remove("request_throughput");
        File.WriteAllText(file, json.ToJsonString());
        Assert.Null(ReportView.ForCalculator(AiperfResult.Load(dir)!, "x", null, 0.3));
    }

    [AvaloniaFact]
    public void Without_GPU_readings_there_is_no_energy_section()
    {
        using var tmp = new TempRuns();
        var (view, _, w) = Open(tmp, null, null);
        Assert.DoesNotContain("Energy and cost per token", Texts(view));
        Assert.DoesNotContain("TOKENPATH_ENERGY", view.Markdown());
        w.Close();
    }

    /// <summary>A sweep folder: one concurrency_N run per level, with its throughput, p95 latencies and energy.</summary>
    static string Sweep(string root, params (int Users, double TokS, double ItlP95, double TtftP95, double Mj)[] levels) =>
        Sweep(root, "sweep", new Dictionary<int, int>(), levels);

    static string Sweep(string root, string name, Dictionary<int, int> errors, params (int Users, double TokS, double ItlP95, double TtftP95, double Mj)[] levels)
    {
        var dir = Path.Combine(root, name);
        foreach (var l in levels)
        {
            var sub = Path.Combine(dir, $"concurrency_{l.Users}");
            Directory.CreateDirectory(sub);
            var json = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixture, "profile_export_aiperf.json")))!.AsObject();
            json["output_token_throughput"]!["avg"] = l.TokS;
            json["request_throughput"]!["avg"] = l.TokS / 40;
            json["inter_token_latency"]!["p95"] = l.ItlP95;
            json["time_to_first_token"]!["p95"] = l.TtftP95;
            // p50 well below p95: a lab judged at p50 meets its targets further out.
            json["inter_token_latency"]!["p50"] = l.ItlP95 * 0.7;
            json["time_to_first_token"]!["p50"] = l.TtftP95 * 0.7;
            if (errors.TryGetValue(l.Users, out int n)) json["error_request_count"] = new JsonObject { ["unit"] = "requests", ["avg"] = n };
            json["nvidia_energy_per_output_token"] = new JsonObject { ["unit"] = "mJ/token", ["avg"] = l.Mj };
            json["nvidia_average_gpu_power"] = new JsonObject { ["unit"] = "W", ["avg"] = 150.0 };
            File.WriteAllText(Path.Combine(sub, "profile_export_aiperf.json"), json.ToJsonString());
        }
        return dir;
    }

    // 1 → 16 users: throughput rises, so tokens get cheaper, until 16 users' p95 ITL (31 ms) misses a 25 ms target.
    static readonly (int, double, double, double, double)[] Levels =
    {
        (1, 75, 13.5, 40, 1900), (4, 280, 14.2, 60, 520), (8, 540, 16.0, 90, 270), (16, 900, 31.0, 160, 170),
    };

    [Fact]
    public void A_sweep_is_priced_level_by_level_and_the_cheapest_within_the_targets_is_picked()
    {
        using var tmp = new TempRuns();
        var pts = AiperfResult.LoadSweep(Sweep(tmp.Dir, Levels));
        var sp = SweepPricing.Of(pts, 0.30, 0.50, 25, 500);
        Assert.Equal(new[] { 1, 4, 8, 16 }, sp.Levels.Select(l => l.Users));
        Assert.Equal(8, sp.Best!.Users);
        Assert.Equal(16, sp.Cheapest!.Users);
        // 540 tok/s: 0.50 / (540 × 3600) × 1e6 = 0.257 per million on the cloud GPU; 270 mJ: 0.0225 in electricity.
        Assert.Equal(0.5 / (540 * 3600.0) * 1e6, sp.Best.Cloud!.Value, 6);
        Assert.Equal(270 / 3600.0 * 0.30, sp.Best.Electricity!.Value, 6);
        var said = sp.Describe("6. Sweep");
        Assert.Contains("The cheapest level within your targets (p95 ITL ≤ 25 ms and p95 TTFT ≤ 500 ms) is 8 users: 0.26 on a cloud GPU, 0.022 in electricity, 7.2× cheaper per token than at 1 user.", said);
        Assert.Contains("16 users would cost 40% less, but its p95 ITL of 31 ms misses the target", said);

        // Looser targets: the last level is the pick, and the text says to sweep further.
        Assert.Contains("sweep further", SweepPricing.Of(pts, 0.30, 0.50, 40, 500).Describe("6. Sweep"));
        // Targets nobody meets.
        Assert.Contains("No level meets your targets", SweepPricing.Of(pts, 0.30, 0.50, 10, 500).Describe("6. Sweep"));
        // A lab without targets just names the cheapest.
        var none = SweepPricing.Of(pts, 0.30, 0.50, null, null);
        Assert.Null(none.Best);
        Assert.Contains("Cheapest: 16 users", none.Describe("6. Sweep"));

        // Judged at p50, as Lab 5 does: 16 users' p50 ITL is 21.7 ms, inside 25 ms, so 16 users is the pick.
        var p50 = SweepPricing.Of(pts, 0.30, 0.50, 25, 500, "p50");
        Assert.Equal(16, p50.Best!.Users);
        Assert.Contains("(p50 ITL ≤ 25 ms and p50 TTFT ≤ 500 ms)", p50.Describe("6. Sweep"));

        // A cloud price of 0 is no cloud price: electricity decides, and it still prefers more users.
        var free = SweepPricing.Of(pts, 0.30, 0, 25, 500);
        Assert.Null(free.Best!.Cloud);
        Assert.Equal(8, free.Best.Users);
        Assert.Equal(16, free.Cheapest!.Users);
        Assert.Contains("0.022 in electricity", free.Describe("6. Sweep"));
        Assert.DoesNotContain("on a cloud GPU", free.Describe("6. Sweep"));
    }

    [Fact]
    public void A_level_with_failed_requests_is_named_and_never_picked_and_the_first_level_is_the_comparison()
    {
        using var tmp = new TempRuns();
        var pts = AiperfResult.LoadSweep(Sweep(tmp.Dir, "sweep", new Dictionary<int, int> { [16] = 7 },
            (4, 280, 14.2, 60, 520), (8, 540, 16.0, 90, 270), (16, 900, 20.0, 160, 170)));
        var sp = SweepPricing.Of(pts, 0.30, 0.50, 25, 500);
        Assert.Equal(8, sp.Best!.Users);
        Assert.Equal(8, sp.Cheapest!.Users);
        var said = sp.Describe("6. Sweep");
        Assert.Contains("1.9× cheaper per token than at 4 users", said);
        Assert.Contains("16 users had 7 failed requests: it doesn't count", said);
        Assert.DoesNotContain("sweep further", said);

        // A level where every request failed has no throughput and no energy, but is still named.
        using var tmp2 = new TempRuns();
        var dir = Sweep(tmp2.Dir, "sweep", new Dictionary<int, int> { [16] = 64 }, (4, 280, 14.2, 60, 520), (8, 540, 16.0, 90, 270), (16, 900, 20.0, 160, 170));
        var all16 = Path.Combine(dir, "concurrency_16", "profile_export_aiperf.json");
        var j = JsonNode.Parse(File.ReadAllText(all16))!.AsObject();
        j.Remove("output_token_throughput"); j.Remove("nvidia_energy_per_output_token");
        File.WriteAllText(all16, j.ToJsonString());
        var outright = SweepPricing.Of(AiperfResult.LoadSweep(dir), 0.30, 0.50, 25, 500).Describe("6. Sweep");
        Assert.Contains("16 users had 64 failed requests", outright);
        Assert.DoesNotContain("sweep further", outright);
    }

    [AvaloniaFact]
    public void A_lab_with_a_curve_panel_judges_its_sweep_at_p50_like_the_panel()
    {
        using var tmp = new TempRuns();
        var lab = new LabDef
        {
            Id = "lab5", Number = 5, Title = "Curve lab", Curve = new CurveDef { Step = "sweep", ItlSlo = "itl_slo", TtftSlo = "ttft_slo" },
            Params = { new ParamDef { Id = "itl_slo", Default = "25" }, new ParamDef { Id = "ttft_slo", Default = "500" } },
            Sections = { new SectionDef { Steps = { new StepDef { Id = "sweep", Title = "Sweep", Aiperf = true } } } },
            Report = { new ReportBlock { Type = "text", Title = "Notes", Text = "A note." } },
        };
        var ctx = new LabContext(lab, new AppState(new Glossary()));
        ctx.Notebook.ReportOpened = true;
        ctx.Notebook.Runs.Add(new RunRecord { StepId = "sweep", StartedUtc = DateTime.UtcNow, RunDir = Sweep(tmp.Dir, Levels) });
        var view = new ReportView(ctx);
        var w = new Window { Width = 1400, Height = 1000, Content = view };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        var text = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "SweepCostText").Text!;
        Assert.Contains("(p50 ITL ≤ 25 ms and p50 TTFT ≤ 500 ms) is 16 users", text);
        w.Close();
    }

    [AvaloniaFact]
    public void The_report_prices_a_sweep_and_sends_the_level_within_the_targets_to_the_Calculator()
    {
        using var tmp = new TempRuns();
        var lab = new LabDef
        {
            Id = "lab3", Number = 3, Title = "Sweep cost test",
            Params = { new ParamDef { Id = "itl_slo", Default = "25" }, new ParamDef { Id = "ttft_slo", Default = "500" } },
            Sections = { new SectionDef { Steps = { new StepDef { Id = "sweep", Title = "Sweep", Aiperf = true } } } },
            Report = { new ReportBlock { Type = "text", Title = "Notes", Text = "A note." } },
        };
        var ctx = new LabContext(lab, new AppState(new Glossary()));
        ctx.Notebook.ReportOpened = true;
        ctx.Notebook.Runs.Add(new RunRecord { StepId = "sweep", StartedUtc = DateTime.UtcNow, RunDir = Sweep(tmp.Dir, Levels) });
        InferenceLabs.Calculator.Measurement? got = null;
        ctx.App.PriceInCalculator = m => got = m;
        var view = new ReportView(ctx);
        var w = new Window { Width = 1400, Height = 1000, Content = view };
        w.Show();
        Dispatcher.UIThread.RunJobs();

        var text = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "SweepCostText").Text!;
        Assert.Contains("is 8 users", text);
        if (Environment.GetEnvironmentVariable("TOKENPATH_SHOTS") is { Length: > 0 } shots)
        {
            view.GetVisualDescendants().OfType<StackPanel>().Single(x => x.Name == "SweepCost").BringIntoView();
            Dispatcher.UIThread.RunJobs();
            Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Avalonia.Headless.HeadlessWindowExtensions.CaptureRenderedFrame(w)?.Save(Path.Combine(shots, "report-sweep-cost.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        var go = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SweepToCalculator");
        Assert.Equal("Price 8 users in the Calculator →", go.Content);
        go.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.NotNull(got);
        Assert.Equal(540 / 40.0, got!.RequestsPerSecond, 6);
        Assert.Contains("8 users, the cheapest within the targets", got.Source);

        // A tighter target moves the pick, after the report is opened again.
        ctx.Notebook.Params["itl_slo"] = "15";
        var again = new ReportView(ctx);
        w.Content = again;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("is 4 users", again.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "SweepCostText").Text);
        Assert.Contains("is 4 users", ctx.Notebook.Params.Count > 0 ? again.Markdown() : "");
        w.Close();
    }
}
