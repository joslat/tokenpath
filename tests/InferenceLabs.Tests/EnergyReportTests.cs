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
}
