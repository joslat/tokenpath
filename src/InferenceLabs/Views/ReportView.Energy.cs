using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace InferenceLabs;

/// <summary>
/// The report's energy and cost section: from the GPU readings AIPerf recorded during each run
/// (<c>--gpu-telemetry pynvml</c>), the GPU's power, energy per output token, tokens per joule, and what a million
/// output tokens cost in electricity and on a cloud GPU at prices you set. Shown only when a run has the readings.
/// </summary>
public sealed partial class ReportView
{
    public const double DefaultKwhPrice = 0.30;
    public const double DefaultGpuHourPrice = 0.50;
    const string EnergyMdMarker = "\u0001TOKENPATH_ENERGY\u0001";
    const string KwhParam = "energy.kwh_price";
    const string GpuHourParam = "energy.gpu_hour_price";

    Func<string>? _energyMd;

    /// <summary>
    /// What a million output tokens cost: in electricity, from the energy per token (mJ) and a price per kWh; and on a
    /// cloud GPU, from the output tokens per second and a price per GPU-hour. Null where an input is missing.
    /// </summary>
    public static (double? Electricity, double? Cloud) CostPerMillion(double? mjPerToken, double? tokensPerSecond, double kwhPrice, double gpuHourPrice)
    {
        // A million tokens at m mJ each is m·1000 J; a kWh is 3.6 MJ: m/3600 kWh.
        double? e = mjPerToken is double mj && mj > 0 ? mj / 3600.0 * kwhPrice : null;
        // A GPU-hour makes t·3600 tokens at t tokens per second.
        double? c = tokensPerSecond is double t && t > 0 ? gpuHourPrice / (t * 3600.0) * 1e6 : null;
        return (e, c);
    }

    /// <summary>A price: whole units from 100, cents from 1, and below that its first two significant digits.</summary>
    public static string Money(double? v)
    {
        if (v is not double d || double.IsNaN(d)) return "–";
        if (d >= 100) return d.ToString("0", CultureInfo.InvariantCulture);
        if (d >= 1 || d <= 0) return d.ToString("0.00", CultureInfo.InvariantCulture);
        int decimals = Math.Min(8, (int)-Math.Floor(Math.Log10(d)) + 1);
        return d.ToString("F" + decimals, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// What a run hands the Calculator: its request throughput as "one copy holds", its mean lengths, one GPU, and its
    /// energy and electricity price. Null without a request throughput.
    /// </summary>
    public static InferenceLabs.Calculator.Measurement? ForCalculator(AiperfResult r, string source, string? gpu, double kwhPrice) =>
        r.Get("request_throughput") is double rps && rps > 0
            ? new(rps, source)
            {
                OutputTokens = r.Get("output_sequence_length") is double o && o > 0 ? o : null,
                InputTokens = r.Get("input_sequence_length") is double i && i > 0 ? i : null,
                Gpus = 1,
                Gpu = gpu,
                MjPerOutputToken = r.Get("nvidia_energy_per_output_token") is double mj && mj > 0 ? mj : null,
                KwhPrice = kwhPrice,
            }
            : null;

    // A button per run that sends it to the Calculator's Cost step.
    Control? CalculatorButtons(List<(string Label, AiperfResult R)> runs)
    {
        if (_ctx.App.PriceInCalculator is not { } price) return null;
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new TextBlock { Text = "Price a run in the Calculator:", FontSize = 13.5, Foreground = Skin.Soft, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 6) });
        foreach (var (label, r) in runs)
        {
            var b = Ui.Btn(label + " →", () =>
            {
                string model = r.Model is { Length: > 0 } md && !label.Contains(md, StringComparison.OrdinalIgnoreCase) ? $", {md}" : "";
                if (ForCalculator(r, $"Lab {_ctx.Lab.Number}, {label}{model}", _ctx.App.Gpu?.Name, Price(KwhParam, DefaultKwhPrice)) is { } m) price(m);
            });
            b.IsEnabled = r.Get("request_throughput") is > 0;
            ToolTip.SetTip(b, "Opens the Calculator's Cost step with this run's requests per second as one copy's load, and its output and " +
                "input tokens, one GPU and its energy per token: its cost per million beside the Calculator's estimate. " +
                "Its throughput is what one copy held at this load, inside your targets or not.");
            b.Margin = new Thickness(0, 0, 8, 6);
            row.Children.Add(b);
        }
        row.Name = "EnergyToCalculator";
        return row;
    }

    // A sweep priced: what it says, the cost per million at each level against users, and the level to price.
    Control SweepCard(string label, SweepPricing sp)
    {
        var said = new TextBlock { Text = sp.Describe(label), FontSize = 14.5, Foreground = Skin.Ink, TextWrapping = TextWrapping.Wrap, Name = "SweepCostText" };
        bool cloud = sp.Levels.First(l => l.Errors == 0).Cloud is not null;   // a level that failed outright has no price
        var chart = new ScatterChart
        {
            Title = "Cost per 1M output tokens, by load",
            XTitle = "concurrent users",
            YTitle = cloud ? "cost per 1M output tokens, cloud GPU" : "cost per 1M output tokens, electricity",
            Height = 260,
            // Sweeps double their users (1, 2, 4 … 64): a log₂ axis spaces the levels evenly.
            Log2X = sp.Levels.All(l => l.Users > 0 && (l.Users & (l.Users - 1)) == 0),
        };
        var line = new ChartSeries { Name = cloud ? "cloud GPU" : "electricity", Brush = Skin.S1, Connect = true };
        // The levels that miss a target (or failed requests) are marked on top of the line, so the chart shows where
        // the targets break without hovering.
        var misses = new ChartSeries { Name = sp.Levels.Any(l => l.Errors > 0) ? "missed or failed" : "misses a target", Brush = Skin.Warn };
        foreach (var l in sp.Levels)
        {
            if (l.Cost is null) continue;                          // failed outright: named in the text, nothing to plot
            string state = l.Errors > 0 ? $"{l.Errors} failed request{(l.Errors == 1 ? "" : "s")} ✕"
                : l.WithinTargets switch { true => "within the targets ✓", false => "misses a target ✕", _ => "" };
            var pt = new ChartPoint(l.Users, l.Cost!.Value, $"{SweepPricing.Users(l.Users)}\n{Money(l.Cost)} per 1M{(state.Length > 0 ? "\n" + state : "")}");
            if (l.Errors == 0) line.Points.Add(pt);
            if (l.Errors > 0 || l.WithinTargets == false) misses.Points.Add(pt);
        }
        chart.Series.Add(line);
        if (misses.Points.Count > 0) chart.Series.Add(misses);
        if (sp.Best is { } b) chart.HLines.Add(($"within targets: {SweepPricing.Users(b.Users)}", b.Cost!.Value));
        var parts = Ui.V(10, said, chart);
        if (sp.Best is { } pick && _ctx.App.PriceInCalculator is { } price)
        {
            var go = Ui.Btn($"Price {SweepPricing.Users(pick.Users)} in the Calculator →", () =>
            {
                string model = pick.Run.Model is { Length: > 0 } md ? $", {md}" : "";
                if (ForCalculator(pick.Run, $"Lab {_ctx.Lab.Number}, {label} · {SweepPricing.Users(pick.Users)}, the cheapest within the targets{model}",
                        _ctx.App.Gpu?.Name, Price(KwhParam, DefaultKwhPrice)) is { } m) price(m);
            });
            go.Name = "SweepToCalculator";
            ToolTip.SetTip(go, "Opens the Calculator's Cost step with this level's requests per second as one copy's load: what one copy holds while still meeting your targets.");
            go.HorizontalAlignment = HorizontalAlignment.Left;
            parts.Children.Add(go);
        }
        return Ui.Card(parts, 14);
    }

    double Price(string key, double fallback) =>
        _ctx.Notebook.Params.TryGetValue(key, out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : fallback;

    /// <summary>The section, when any of these runs recorded GPU readings; nothing otherwise.</summary>
    void EnergySection(List<(string Label, AiperfResult R)> runs, List<(string Label, List<AiperfResult> Points)>? sweeps = null)
    {
        _energyMd = null;
        var withEnergy = runs.Where(x => x.R.Get("nvidia_energy_per_output_token") is double).ToList();
        if (withEnergy.Count == 0) return;

        var tableHost = new ContentControl();
        // Each sweep priced at once: the level to serve at, inside the lab's latency targets when it sets them.
        // The targets as the sweep ran with them (Lab 5's curve step, else a step called "sweep"), like its knee.
        string? sweepStep = _ctx.Lab.Curve is { Step.Length: > 0 } cv ? cv.Step : _ctx.Lab.Step("sweep") is not null ? "sweep" : null;
        double? itlTarget = _ctx.ParamDefs.ContainsKey("itl_slo") ? ParamNum("itl_slo", 25, sweepStep) : null;
        double? ttftTarget = _ctx.ParamDefs.ContainsKey("ttft_slo") ? ParamNum("ttft_slo", 500, sweepStep) : null;
        var sweepList = (sweeps ?? new()).Where(s => s.Points.Any(p => p.Get("nvidia_energy_per_output_token") is double)).ToList();
        var sweepHost = new StackPanel { Spacing = 12, Name = "SweepCost" };
        // The percentile the lab judges its targets at: Lab 5's curve panel and knee use p50, Lab 2's sweep p95.
        string pct = _ctx.Lab.Curve is { Step.Length: > 0 } ? "p50" : "p95";
        SweepPricing PriceSweep(List<AiperfResult> pts) =>
            SweepPricing.Of(pts, Price(KwhParam, DefaultKwhPrice), Price(GpuHourParam, DefaultGpuHourPrice), itlTarget, ttftTarget, pct);
        var best = new TextBlock { FontSize = 14.5, Foreground = Skin.Ink, TextWrapping = TextWrapping.Wrap };
        string[] head = { "Run", "GPU power", "Energy per output token", "Output tokens per joule", "Electricity, 1M output tokens", "Cloud GPU, 1M output tokens" };

        List<string[]> Rows()
        {
            double kwh = Price(KwhParam, DefaultKwhPrice), gpuh = Price(GpuHourParam, DefaultGpuHourPrice);
            return withEnergy.Select(x =>
            {
                var mj = x.R.Get("nvidia_energy_per_output_token");
                var (e, c) = CostPerMillion(mj, x.R.Get("output_token_throughput"), kwh, gpuh);
                return new[]
                {
                    x.Label,
                    Ui.Fmt(x.R.Get("nvidia_average_gpu_power"), "W", 0),
                    Ui.Fmt(mj, "mJ", mj >= 100 ? 0 : 1),
                    Ui.Fmt(x.R.Get("nvidia_output_tokens_per_joule"), "", 1),
                    Money(e),
                    Money(c),
                };
            }).ToList();
        }

        void Fill()
        {
            tableHost.Content = Table(head, Rows(), "2.4*,0.9*,1.3*,1.2*,1.3*,1.3*");
            var low = withEnergy.MinBy(x => x.R.Get("nvidia_energy_per_output_token")!.Value);
            var high = withEnergy.MaxBy(x => x.R.Get("nvidia_energy_per_output_token")!.Value);
            best.Text = withEnergy.Count == 1
                ? $"{low.Label}: {Ui.Fmt(low.R.Get("nvidia_energy_per_output_token"), "mJ", 0)} per output token."
                : $"Cheapest per token: {low.Label}, at {Ui.Fmt(low.R.Get("nvidia_energy_per_output_token"), "mJ", 0)}. " +
                  $"Dearest: {high.Label}, at {Ui.Fmt(high.R.Get("nvidia_energy_per_output_token"), "mJ", 0)}. " +
                  "Batching spreads the GPU's draw over more tokens.";
            sweepHost.Children.Clear();
            foreach (var (label, pts) in sweepList)
            {
                var sp = PriceSweep(pts);
                if (sp.Levels.Count(l => l.Errors == 0) < 2) continue;
                sweepHost.Children.Add(SweepCard(label, sp));
            }
        }

        NumericUpDown PriceBox(string key, double fallback, string tip)
        {
            var box = new NumericUpDown
            {
                Value = (decimal)Price(key, fallback),
                Minimum = 0,
                Maximum = 1000,
                Increment = 0.05m,
                FormatString = "0.00##",
                Width = 150,
                FontSize = 14,
            };
            ToolTip.SetTip(box, tip);
            box.ValueChanged += (_, e) =>
            {
                if (e.NewValue is not decimal v) return;
                _ctx.Notebook.Params[key] = ((double)v).ToString(CultureInfo.InvariantCulture);
                _ctx.Notebook.Save();
                Fill();
            };
            return box;
        }

        var kwhBox = PriceBox(KwhParam, DefaultKwhPrice, "What a kilowatt-hour of electricity costs you, in any currency.");
        kwhBox.Name = "EnergyKwhPrice";
        var gpuBox = PriceBox(GpuHourParam, DefaultGpuHourPrice, "What renting a comparable GPU costs per hour, in the same currency.");
        gpuBox.Name = "EnergyGpuHourPrice";
        Control Labelled(string text, Control c) => Ui.V(4, Ui.T(text, 13, Skin.Soft), c);
        var prices = new WrapPanel { Orientation = Orientation.Horizontal };
        var p1 = Labelled("Electricity, per kWh", kwhBox);
        p1.Margin = new Thickness(0, 0, 24, 0);
        prices.Children.Add(p1);
        prices.Children.Add(Labelled("A cloud GPU, per hour", gpuBox));
        Fill();

        var note = Ui.T(
            "The energy is the whole GPU's while the run lasted, idle draw and your desktop included, so a light run (one user, " +
            "short answers) mostly pays for idle power. The cloud column divides an hour's price by the tokens this throughput " +
            "would make in that hour. No currency is assumed: the prices are yours.", 13.5, Skin.Dim);
        var t = H("Energy and cost per token");
        var body = Ui.V(12, prices, Ui.Card(Ui.V(10, best, tableHost), 14), sweepHost, note);
        if (CalculatorButtons(withEnergy) is { } calc) body.Children.Add(calc);
        _root.Children.Add(Section(t,
            "From the GPU readings AIPerf recorded during each run (--gpu-telemetry pynvml).",
            body));

        _energyMd = () =>
        {
            var sb = new StringBuilder();
            sb.AppendLine($"## {MdH(t)}").AppendLine();
            sb.AppendLine($"Electricity at {Price(KwhParam, DefaultKwhPrice).ToString(CultureInfo.InvariantCulture)} per kWh; a cloud GPU at {Price(GpuHourParam, DefaultGpuHourPrice).ToString(CultureInfo.InvariantCulture)} per hour.").AppendLine();
            sb.AppendLine("| " + string.Join(" | ", head) + " |");
            sb.AppendLine("|" + string.Concat(head.Select(_ => "---|")));
            foreach (var r in Rows()) sb.AppendLine("| " + string.Join(" | ", r) + " |");
            foreach (var (label, pts) in sweepList)
                if (PriceSweep(pts).Describe(label) is { Length: > 0 } said) sb.AppendLine().AppendLine(said);
            return sb.AppendLine().ToString();
        };
        _md.Append(EnergyMdMarker);
    }
}
