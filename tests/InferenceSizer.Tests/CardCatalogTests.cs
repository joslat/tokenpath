using InferenceSizer.Core;
using Xunit;

namespace InferenceSizer.Tests;

/// <summary>The Calculator lists the card files too: a card is added in one place for every tool.</summary>
public class CardCatalogTests
{
    static readonly Catalog Base = new(
        [new ModelSpec("M", 8, 8, 32, 8, 128, 4096)],
        [new GpuSpec("H100", 80, 3350, 989, 1979, 0), new GpuSpec("RTX 3070", 8, 448, 40.6, 0, 0)]);

    [Fact]
    public void A_new_card_is_added_and_one_the_catalog_has_is_left_out()
    {
        var c = Base.WithGpus([
            new GpuSpec("H100 SXM", 80, 3349.76, 989, 0, 0),     // the same card under another name: the catalog's wins
            new GpuSpec("RTX 4090", 24, 1008, 165.2, 330.3, 0),   // new
            new GpuSpec("RTX 4080", 16, 716.8, 0, 0, 0),          // no BF16 TFLOPS: the formulas can't use it
        ]);
        Assert.Equal(["H100", "RTX 3070", "RTX 4090"], c.Gpus.Select(g => g.Name));
        Assert.Equal(1979, c.Gpus[0].Fp8Tflops);
        Assert.Same(Base.Models, c.Models);
    }

    [Fact]
    public void A_card_file_becomes_a_calculator_GPU_only_with_BF16_TFLOPS()
    {
        var full = new GpuProfile { Id = "x", Name = "NVIDIA GeForce RTX 3070", MemoryGb = 8, BusBits = 256, BandwidthGbs = 448, Bf16Tflops = 40.6 };
        Assert.Equal(new GpuSpec("RTX 3070", 8, 448, 40.6, 0, 0), full.ToGpuSpec());
        Assert.Null((full with { Bf16Tflops = 0 }).ToGpuSpec());
    }

    [Fact]
    public void Every_shipped_card_with_TFLOPS_is_in_the_calculator_once()
    {
        string root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "content", "gpus"))) root = Path.GetDirectoryName(root)!;
        var cards = GpuRegistry.Load(Path.Combine(root, "content", "gpus"));
        var catalog = Catalog.Parse(File.ReadAllText(Path.Combine(root, "content", "calculator", "catalog.json")));
        var merged = catalog.WithGpus(cards.All.Select(g => g.ToGpuSpec()).OfType<GpuSpec>());
        foreach (var g in cards.All.Where(g => g.Bf16Tflops > 0))
            Assert.Single(merged.Gpus, x => Math.Abs(x.MemoryGb - g.MemoryGb) <= 1 && Math.Abs(x.BandwidthGbs - g.BandwidthGbs) <= 0.015 * x.BandwidthGbs);
    }
}
