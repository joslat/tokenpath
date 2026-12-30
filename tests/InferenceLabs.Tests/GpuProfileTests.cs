using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using InferenceSizer.Core;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>Cards as data (content/gpus), recognising nvidia-smi's card, and the lab values that follow the card.</summary>
public class GpuProfileTests
{
    static GpuRegistry Cards => GpuRegistry.Load(Path.Combine(Paths.Content, "gpus"));

    [Fact]
    public void Every_card_file_is_valid_and_its_bandwidth_is_data_rate_times_bus_width()
    {
        var cards = Cards;
        Assert.Empty(cards.Problems);
        Assert.True(cards.All.Count >= 20);
        foreach (var g in cards.All)
        {
            Assert.True(g.MemoryGbps > 0, $"{g.Id}: give memoryGbps, so the bandwidth can be checked");
            Assert.Equal(g.MemoryGbps * g.BusBits / 8, g.BandwidthGbs, 1);
        }
        var r3070 = cards.ById("rtx-3070")!;
        Assert.Equal((8.0, 256, 448.0, "8.6"), (r3070.MemoryGb, r3070.BusBits, r3070.BandwidthGbs, r3070.ComputeCapability));
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 3070, 8192 MiB, 566.36, 8.6", "rtx-3070")]
    [InlineData("NVIDIA GeForce RTX 3070 Ti, 8192 MiB, 566.36", "rtx-3070-ti")]
    [InlineData("NVIDIA GeForce RTX 3080, 10240 MiB, 566.36", "rtx-3080")]
    [InlineData("NVIDIA GeForce RTX 3080, 12288 MiB, 566.36", "rtx-3080-12gb")]
    [InlineData("NVIDIA GeForce RTX 3060, 8192 MiB, 566.36", "rtx-3060-8gb")]
    [InlineData("NVIDIA GeForce RTX 3060, 12288 MiB, 566.36", "rtx-3060")]
    [InlineData("NVIDIA GeForce RTX 4060 Ti, 16380 MiB, 572.16, 8.9", "rtx-4060-ti-16gb")]
    [InlineData("NVIDIA GeForce RTX 4070 SUPER, 12282 MiB, 572.16, 8.9", "rtx-4070-super")]
    [InlineData("NVIDIA GeForce RTX 5090, 32607 MiB, 576.02, 12.0", "rtx-5090")]
    // Same model number, different chip: never matched to the desktop card.
    [InlineData("NVIDIA GeForce RTX 3070 Laptop GPU, 8192 MiB, 566.36", null)]
    [InlineData("NVIDIA GeForce RTX 3060 Ti, 8192 MiB, 566.36", null)]
    [InlineData("NVIDIA RTX A6000, 49140 MiB, 566.36, 8.6", null)]
    public void nvidia_smi_names_match_the_card_exactly_with_memory_telling_versions_apart(string line, string? id)
    {
        var r = GpuReading.Parse(line)!;
        Assert.Equal(id, Cards.Match(r)?.Id);
    }

    [Fact]
    public void A_reading_parses_with_or_without_the_compute_capability()
    {
        var r = GpuReading.Parse("NVIDIA GeForce RTX 3070, 8192 MiB, 566.36, 8.6")!;
        Assert.Equal(("NVIDIA GeForce RTX 3070", 8192.0, "8.6", "566.36"), (r.Name, r.MemoryMiB, r.ComputeCapability, r.Driver));
        Assert.Null(GpuReading.Parse("NVIDIA GeForce RTX 3070, 8192 MiB, 566.36")!.ComputeCapability);
        Assert.Null(GpuReading.Parse(""));
        Assert.Null(GpuReading.Parse("NVIDIA-SMI has failed because it couldn't communicate with the NVIDIA driver."));
        var unknown = GpuProfile.FromReading(GpuReading.Parse("NVIDIA RTX A6000, 49140 MiB, 566.36, 8.6")!);
        Assert.Equal(("RTX A6000", 48.0, 0, 0.0, true), (unknown.Name, unknown.MemoryGb, unknown.BusBits, unknown.BandwidthGbs, unknown.Detected));
    }

    [Fact]
    public void A_card_file_with_a_wrong_bandwidth_or_no_source_is_refused()
    {
        var ok = Cards.ById("rtx-3070")!;
        Assert.Null(GpuRegistry.Validate(ok));
        Assert.Contains("doesn't match", GpuRegistry.Validate(ok with { BandwidthGbs = 500 }));
        Assert.Contains("source", GpuRegistry.Validate(ok with { Source = "" }));
        Assert.Contains("match string", GpuRegistry.Validate(ok with { Match = [] }));
    }

    [Fact]
    public void Setups_GPU_row_names_the_card_or_says_it_is_unknown()
    {
        var known = Readiness.GpuRow("NVIDIA GeForce RTX 3070, 8192 MiB, 566.36, 8.6", Cards);
        Assert.Equal(Level.Good, known.Level);
        Assert.Equal("RTX 3070 · 8 GB · driver 566.36 · compute 8.6", known.Summary);
        Assert.Contains("Recognised as the RTX 3070: 8 GB · 256-bit bus · 448 GB/s", known.Detail);
        Assert.Equal(Level.Warn, Readiness.GpuRow("NVIDIA RTX A6000, 49140 MiB, 566.36", Cards).Level);
        Assert.Equal("nvidia-smi didn't answer", Readiness.GpuRow("", Cards).Summary);
    }

    static void SetupSaw(TempRuns tmp, string gpuLine) =>
        File.WriteAllText(Path.Combine(tmp.Dir, "setup.json"), System.Text.Json.JsonSerializer.Serialize(new ReadyReport { Gpu = gpuLine }));

    static LabDef Lab2 => ContentLoader.LoadLabs().Single(l => l.Id == "lab2");

    [Fact]
    public void Lab_values_follow_the_card_unless_you_typed_your_own()
    {
        using var tmp = new TempRuns();
        SetupSaw(tmp, "NVIDIA GeForce RTX 4090, 24564 MiB, 572.16, 8.9");
        var app = new AppState(new Glossary());
        Assert.Equal("rtx-4090", app.Gpu?.Id);
        Assert.IsType<SetupGpuProbe>(app.GpuFrom);

        var ctx = new LabContext(Lab2, app);
        Assert.Equal(("384", "1008"), (ctx.Param("bus_bits"), ctx.Param("bandwidth")));
        Assert.True(ctx.FromCard("bandwidth"));
        Assert.Contains("1008", ctx.Expand("{{bandwidth}}", ""));

        // A card picked by hand outranks the one Setup found, and the values follow it.
        int changes = 0;
        ctx.ParamsChanged += () => changes++;
        app.PickGpu("rtx-4060");
        Assert.IsType<PickedGpuProbe>(app.GpuFrom);
        Assert.Equal(("128", "272"), (ctx.Param("bus_bits"), ctx.Param("bandwidth")));
        Assert.True(changes > 0);

        // Your own value stays, whatever the card; setting it back to the card's removes it from the notebook.
        ctx.SetParam("bandwidth", "300");
        app.PickGpu(null);
        Assert.Equal("300", ctx.Param("bandwidth"));
        Assert.False(ctx.FromCard("bandwidth"));
        ctx.SetParam("bandwidth", "1008");
        Assert.False(ctx.Notebook.Params.ContainsKey("bandwidth"));
        Assert.Equal("rtx-4090", app.Gpu?.Id);
    }

    [Fact]
    public void A_picked_card_warns_only_when_it_cannot_be_the_card_Setup_found()
    {
        using var tmp = new TempRuns();
        SetupSaw(tmp, "NVIDIA GeForce RTX 4070, 12282 MiB, 572.16, 8.9");
        var app = new AppState(new Glossary());
        Assert.Null(app.GpuWarning);                 // found by Setup
        app.PickGpu("rtx-4070-super");               // same memory: Setup may simply have guessed the version wrong
        Assert.Null(app.GpuWarning);
        app.PickGpu("rtx-4090");
        Assert.Contains("the RTX 4090 has 24 GB", app.GpuWarning);
        app.PickGpu(null);
        Assert.Null(app.GpuWarning);
    }

    [Fact]
    public void With_no_card_found_the_values_are_the_RTX_3070s()
    {
        using var tmp = new TempRuns();
        var app = new AppState(new Glossary());
        Assert.Null(app.Gpu);
        var ctx = new LabContext(Lab2, app);
        Assert.Equal(("256", "448"), (ctx.Param("bus_bits"), ctx.Param("bandwidth")));

        // An unknown card: its memory is known, its bus width isn't, so the lab keeps its default.
        SetupSaw(tmp, "NVIDIA RTX A6000, 49140 MiB, 566.36, 8.6");
        var app2 = new AppState(new Glossary());
        Assert.True(app2.Gpu!.Detected);
        Assert.Equal("256", new LabContext(Lab2, app2).Param("bus_bits"));
    }

    [AvaloniaFact]
    public void A_card_picked_before_the_lab_page_shows_is_not_saved_as_your_own_value()
    {
        // TextBox raises TextChanged later, on the dispatcher: the old card's value must not be saved as yours.
        using var tmp = new TempRuns();
        SetupSaw(tmp, "NVIDIA GeForce RTX 3070, 8192 MiB, 566.36, 8.6");
        var app = new AppState(new Glossary());
        var lab = new LabView(Lab2, app);
        app.PickGpu("rtx-4090");
        var w = new Window { Width = 1300, Height = 900, Content = lab };
        w.Show();
        for (int i = 0; i < 5; i++) Dispatcher.UIThread.RunJobs();
        Assert.Empty(lab.Ctx.Notebook.Params);
        Assert.Equal(("384", "1008"), (lab.Ctx.Param("bus_bits"), lab.Ctx.Param("bandwidth")));
        Assert.Contains(lab.GetVisualDescendants().OfType<TextBox>(), t => t.Text == "1008");
        w.Close();
    }

    static string Texts(Control c) => string.Join(" | ", c.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    [AvaloniaFact]
    public void Picking_a_card_on_Setup_refills_Lab_2s_values_and_says_where_they_come_from()
    {
        using var tmp = new TempRuns();
        SetupSaw(tmp, "NVIDIA GeForce RTX 3070, 8192 MiB, 566.36, 8.6");
        var app = new AppState(new Glossary());
        var setup = new SetupView(app);
        var lab = new LabView(Lab2, app);
        var w = new Window { Width = 1300, Height = 900, Content = new Grid { Children = { setup, lab } } };
        lab.IsVisible = false;
        w.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Your GPU", Texts(setup));
        Assert.Contains("found by Setup", Texts(setup));

        var pick = setup.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "SetupGpuPick");
        int i = app.Gpus.All.ToList().FindIndex(c => c.Id == "rtx-4090") + 1;
        pick.SelectedIndex = i;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("rtx-4090", app.Gpu?.Id);
        Assert.Contains("picked on the Setup page", Texts(setup));
        Assert.Contains("Setup found a card with 8 GB (RTX 3070); the RTX 4090 has 24 GB", Texts(setup));

        setup.IsVisible = false;
        lab.IsVisible = true;
        Dispatcher.UIThread.RunJobs();
        var box = lab.GetVisualDescendants().OfType<TextBox>().First(t => t.Text == "1008");
        Assert.NotNull(box);
        var from = lab.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "ParamFrom_bandwidth");
        // A 4090 picked on a PC whose card has 8 GB: the labs would measure one card with the other's numbers.
        Assert.Equal("From your RTX 4090, picked on the Setup page. Setup found a different card: see Setup's Your GPU.", from.Text);

        // Back to the card Setup found: the box you didn't touch follows.
        app.PickGpu(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("448", box.Text);
        Assert.Equal("From your RTX 3070, found by Setup.", from.Text);
        w.Close();
    }
}
