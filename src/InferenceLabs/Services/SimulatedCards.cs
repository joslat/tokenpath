using System.Globalization;
using InferenceLabs.Observatory.Simulation;
using InferenceSizer.Core;

namespace InferenceLabs;

/// <summary>
/// The cards Observe's simulator can model: the RTX 3070 as measured in the labs, your own card if Setup found another
/// GeForce card, then every data-center card file that gives power and BF16 throughput as well as bandwidth and
/// memory, then one imaginary card. The other GeForce cards stay out of the menu, which would otherwise list 30.
/// </summary>
public static class SimulatedCards
{
    public const string BaselineId = "rtx-3070";
    public const string ImaginaryId = "imaginary-b200-2x";

    public static IReadOnlyList<SimCard> From(GpuRegistry cards, GpuProfile? own = null)
    {
        var list = new List<SimCard>
        {
            new(BaselineId, "RTX 3070 · 8 GB · 448 GB/s (measured in the labs)", new SimSpec(),
                "The labs' card, with the numbers Lab 2, Lab 5 and Lab 11 measured: 1.05 ms fixed per step, 20,000 KV tokens, and prefill as Lab 11 fitted it, about 30 µs a token plus attention, which grows with the square of the prompt."),
        };
        if (own is not null && own.Kind == "consumer" && Simulatable(own))
            list.Add(new(own.Id, Label(own), For(own),
                "Your card's published numbers on the 3070's measurements, not measured on yours: the 3070's 20,000 KV tokens " +
                "plus 90% of each GiB beyond its 8, prefill scaled by BF16 throughput, and power up to 85% of the board's limit " +
                "whatever the model, which overstates a small model's energy per token. " + own.Source + ".", Yours: true));
        foreach (var g in cards.All.Where(g => g.Kind != "consumer" && Simulatable(g)).OrderBy(g => g.BandwidthGbs))
            list.Add(new(g.Id, Label(g), For(g), $"{g.Source}. KV cache: vLLM's default 90% of memory, less the weights. Prefill scales with BF16 throughput."));
        if (cards.ById("b200") is { } b200 && Simulatable(b200))
        {
            string tbs = (b200.BandwidthGbs * 2 / 1000).ToString("0.#", CultureInfo.InvariantCulture);
            var spec = SimSpec.ForCard($"Imaginary card: a B200 at {tbs} TB/s", b200.BandwidthGbs * 2, b200.MemoryGb, b200.PowerW, b200.Bf16Tflops, imaginary: true);
            list.Add(new(ImaginaryId, $"Imaginary: a B200 with twice the bandwidth ({tbs} TB/s)", spec,
                "Made-up numbers: no such card exists. Twice the B200's bandwidth halves the weight-read time, but the fixed cost per step stays: watch how little a small model gains."));
        }
        return list;
    }

    /// <summary>A card file with every number the simulator needs. The 3070 is listed with its measured spec instead.</summary>
    public static bool Simulatable(GpuProfile g) => g.Id != BaselineId && g.PowerW > 0 && g.Bf16Tflops > 0 && g.BandwidthGbs > 0;

    public static SimSpec For(GpuProfile g) =>
        SimSpec.ForCard(g.Name, g.BandwidthGbs, g.MemoryGb, g.PowerW, g.Bf16Tflops, desktop: g.Kind == "consumer");

    static string Label(GpuProfile g) => string.Create(CultureInfo.InvariantCulture,
        $"{g.Name} · {g.MemoryGb:0} GB · {g.BandwidthGbs:#,0} GB/s");
}
