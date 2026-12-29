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

    double Price(string key, double fallback) =>
        _ctx.Notebook.Params.TryGetValue(key, out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v >= 0 ? v : fallback;

    /// <summary>The section, when any of these runs recorded GPU readings; nothing otherwise.</summary>
    void EnergySection(List<(string Label, AiperfResult R)> runs)
    {
        _energyMd = null;
        var withEnergy = runs.Where(x => x.R.Get("nvidia_energy_per_output_token") is double).ToList();
        if (withEnergy.Count == 0) return;

        var tableHost = new ContentControl();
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
        var body = Ui.V(12, prices, Ui.Card(Ui.V(10, best, tableHost), 14), note);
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
            return sb.AppendLine().ToString();
        };
        _md.Append(EnergyMdMarker);
    }
}
