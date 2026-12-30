using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>Lab text that quotes the model a parameter names ({{model_big.weights_gb}}) follows the model you set.</summary>
public class ModelFactsTests
{
    static ModelFacts Facts => ModelFacts.Load(Paths.Content);

    [Theory]
    [InlineData("Qwen/Qwen3-0.6B", "0.6B", "0.6B", "1.2", "1.1", "112", "28")]
    [InlineData("Qwen/Qwen3-1.7B", "1.7B", "1.7B", "3.4", "3.2", "112", "28")]
    [InlineData("Qwen/Qwen3-4B", "4B", "4B", "8.0", "7.5", "144", "36")]
    [InlineData("Qwen/Qwen3-8B", "8B", "8.2B", "16.4", "15.3", "144", "36")]
    [InlineData("Qwen/Qwen3-4B-AWQ", "4-bit 4B", "4B", "2.7", "2.5", "144", "36")]   // vLLM loaded 2.5 GiB
    public void Each_model_gives_its_size_and_its_KV_cache_per_token(string id, string name, string parameters, string gb, string gib, string kvKib, string layers)
    {
        var f = Facts;
        Assert.Equal([name, parameters, gb, gib, kvKib, layers],
            new[] { "name", "params", "weights_gb", "weights_gib", "kv_kib", "layers" }.Select(x => f.Fact(id, x)));
    }

    [Fact]
    public void The_floor_divides_the_weights_by_the_bandwidth_and_an_unknown_model_says_so()
    {
        var f = Facts;
        Assert.Equal("7.7", f.Fact("Qwen/Qwen3-1.7B", "floor_ms", 448));            // 1.72B parameters: vLLM's 3.2 GiB
        Assert.Equal("3.4", f.Fact("qwen/qwen3-1.7b", "weights_gb"));               // ids match whatever their case
        Assert.Equal("2.7", f.Fact("Qwen/Qwen3-0.6B", "floor_ms", 448));
        Assert.Equal(ModelFacts.Unknown, f.Fact("Qwen/Qwen3-1.7B", "floor_ms", null));
        Assert.Equal("Qwen3-14B", f.Fact("Qwen/Qwen3-14B", "name"));
        Assert.Equal(ModelFacts.Unknown, f.Fact("Qwen/Qwen3-14B", "weights_gb"));
        // What an unlisted id says: its size and its format.
        Assert.Equal(["14B", "4"], new[] { "params", "bits" }.Select(x => f.Fact("Qwen/Qwen3-14B-AWQ", x)));
        Assert.Equal(["235B", "8"], new[] { "params", "bits" }.Select(x => f.Fact("Qwen/Qwen3-235B-A22B-FP8", x)));
        Assert.Equal(["30B", ModelFacts.Unknown], new[] { "params", "bits" }.Select(x => f.Fact("nvidia/nemotron-3.5-lightning-30b-a3b", x)));
        Assert.Equal(["8B", ModelFacts.Unknown], new[] { "params", "bits" }.Select(x => f.Fact("meta-llama/Llama-3.1-8B-Instruct", x)));
        Assert.Equal(["1.7B", "4"], new[] { "params", "bits" }.Select(x => f.Fact("RedHatAI/Qwen3-1.7B-quantized.w4a16", x)));
        Assert.Equal(["120B", "4"], new[] { "params", "bits" }.Select(x => f.Fact("openai/gpt-oss-120b-mxfp4", x)));
        Assert.Equal("4", f.Fact("nvidia/Llama-3.1-8B-Instruct-NVFP4", "bits"));
        // Not what they seem: a BF16 checkpoint of a 4-bit-trained model, and a mixture of experts' active size.
        Assert.Equal(ModelFacts.Unknown, f.Fact("google/gemma-3-1b-it-qat-int4-unquantized", "bits"));
        Assert.Equal(ModelFacts.Unknown, f.Fact("meta-llama/Llama-4-Scout-17B-16E-Instruct", "params"));
        Assert.Equal("4", f.Fact("Qwen/Qwen3-4B-AWQ", "bits"));
    }

    [Fact]
    public void A_model_whose_architecture_the_Calculator_lacks_fails_to_load()
    {
        string dir = Path.Combine(Path.GetTempPath(), "model-facts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "calculator"));
        File.Copy(Path.Combine(Paths.Content, "calculator", "catalog.json"), Path.Combine(dir, "calculator", "catalog.json"));
        File.WriteAllText(Path.Combine(dir, "models.json"), """{"models": {"Qwen/Qwen3-9B": {"name": "9B", "arch": "Qwen3 9B"}}}""");
        var ex = Assert.Throws<InvalidDataException>(() => ModelFacts.Load(dir));
        Assert.Contains("Qwen3 9B", ex.Message);
    }

    /// <summary>Every {{p.fact}} in a lab names one of its parameters and a known fact, and the parameter's default (and
    /// any model a card's plan puts there) is in models.json, so the shipped text never shows "?".</summary>
    [Fact]
    public void Every_model_fact_the_labs_quote_is_known_for_every_model_they_ship()
    {
        var facts = Facts;
        var re = new Regex(@"\{\{(\w+)\.(\w+)\}\}");
        var plans = JsonDocument.Parse(File.ReadAllText(Path.Combine(Paths.Content, "plans", "tiers.json")));
        var problems = new List<string>();
        int quoted = 0;
        foreach (var lab in ContentLoader.LoadLabs())
        {
            string json = JsonSerializer.Serialize(lab);
            var ps = lab.Params.ToDictionary(p => p.Id);
            var used = new HashSet<string>();
            foreach (Match m in re.Matches(Regex.Unescape(json)))
            {
                quoted++;
                string p = m.Groups[1].Value, fact = m.Groups[2].Value;
                if (!ps.ContainsKey(p)) problems.Add($"{lab.Id}: {m.Value} names no parameter");
                if (!ModelFacts.Names.Contains(fact)) problems.Add($"{lab.Id}: {m.Value} asks for an unknown fact");
                used.Add(p);
            }
            foreach (var p in used.Where(ps.ContainsKey))
            {
                if (!facts.Knows(ps[p].Default)) problems.Add($"{lab.Id}: {p}'s default {ps[p].Default} isn't in models.json");
                foreach (var tier in plans.RootElement.GetProperty("tiers").EnumerateArray())
                {
                    if (!tier.GetProperty("labs").TryGetProperty(lab.Id, out var lp)) continue;
                    var models = new List<string>();
                    if (lp.TryGetProperty("values", out var vs) && vs.TryGetProperty(p, out var v)) models.Add(v.GetProperty("value").GetString()!);
                    if (lp.TryGetProperty("ideas", out var ideas))
                        foreach (var idea in ideas.EnumerateArray())
                            if (idea.TryGetProperty("values", out var iv) && iv.TryGetProperty(p, out var x)) models.Add(x.GetString()!);
                    problems.AddRange(models.Where(mid => !facts.Knows(mid)).Select(mid => $"{lab.Id}: the {tier.GetProperty("id")} plan puts {mid} in {p}, which models.json doesn't list"));
                }
            }
        }
        Assert.True(quoted > 20, $"only {quoted} model facts found: is the pattern right?");
        Assert.Empty(problems);
    }

    [Fact]
    public void Lab_2s_text_follows_the_8B_a_24_GB_cards_plan_offers()
    {
        using var tmp = new TempRuns();
        File.WriteAllText(Path.Combine(tmp.Dir, "setup.json"), JsonSerializer.Serialize(new ReadyReport { Gpu = "NVIDIA GeForce RTX 4090, 24564 MiB, 572.16, 8.9" }));
        var app = new AppState(new Glossary());
        var lab = ContentLoader.LoadLabs().Single(l => l.Id == "lab2");
        var ctx = new LabContext(lab, app);
        var steps = lab.Sections.SelectMany(s => s.Steps).ToDictionary(s => s.Id);
        var section = lab.Sections.Single(s => s.Steps.Any(x => x.Id == "serve-big"));
        string Hint(string id) => ctx.Prose(lab.Predictions.Single(p => p.Id == id).Hint);
        string Following() => string.Join("\n", ctx.Prose(section.Intro), ctx.Prose(steps["serve-big"].Explain), Hint("kv_big"), Hint("itl_big"),
            ctx.Prose(lab.Params.Single(p => p.Id == "max_len_big").Help), ctx.Prose(steps["q4"].Explain), ctx.Prose(steps["weights"].Watch),
            string.Join("\n", lab.CannotConclude.Select(ctx.Prose)));

        // The default model, on the 4090's bandwidth.
        Assert.Contains("The 1.7B stores 112 KiB of KV per token (28 layers", ctx.Prose(steps["serve-big"].Explain));
        Assert.Equal("3.4 GB ÷ 1,008 GB/s = 3.4 ms, plus step 5's overhead", Hint("itl_big"));

        ctx.ApplyIdea(ctx.Plan.Ideas.Single(i => i.Values.TryGetValue("model_big", out var m) && m == "Qwen/Qwen3-8B"));
        Assert.Equal("Qwen/Qwen3-8B", ctx.Param("model_big"));
        Assert.Contains("The 8B stores 144 KiB of KV per token (36 layers, 8 KV heads, 128 dimensions), and its weights take about 15.3 GiB", ctx.Prose(steps["serve-big"].Explain));
        Assert.Equal("16.4 GB ÷ 1,008 GB/s = 16.3 ms, plus step 5's overhead", Hint("itl_big"));
        Assert.Contains("The 8B has 16.4 GB of weights to the 0.6B's 1.2", ctx.Prose(section.Intro));
        Assert.DoesNotContain("1.7B", Following());
        Assert.DoesNotContain(ModelFacts.Unknown, Following());
        Assert.DoesNotContain("{{", Following());
    }

    /// <summary>Labs 3, 5, 10 and 11 quote the model in their parameters too: set a bigger model and every text that
    /// quotes one gives its sizes, with none of the defaults' left.</summary>
    [Theory]
    [InlineData("lab3")]
    [InlineData("lab5")]
    [InlineData("lab10")]
    [InlineData("lab11")]
    public void The_other_labs_text_follows_the_model_you_set(string labId)
    {
        using var tmp = new TempRuns();
        var lab = ContentLoader.LoadLabs().Single(l => l.Id == labId);
        var ctx = new LabContext(lab, new AppState(new Glossary()));
        var texts = new List<string>();
        void Walk(JsonElement e)
        {
            if (e.ValueKind == JsonValueKind.String && Regex.IsMatch(e.GetString()!, @"\{\{model(_small)?\.\w+\}\}")) texts.Add(e.GetString()!);
            else if (e.ValueKind == JsonValueKind.Object) foreach (var p in e.EnumerateObject()) Walk(p.Value);
            else if (e.ValueKind == JsonValueKind.Array) foreach (var x in e.EnumerateArray()) Walk(x);
        }
        Walk(JsonDocument.Parse(JsonSerializer.Serialize(lab)).RootElement);
        Assert.True(texts.Count >= 2, $"{labId}: only {texts.Count} texts quote the model");
        bool hasSmall = lab.Params.Any(p => p.Id == "model_small");
        bool kv = texts.Any(t => t.Contains(".kv_kib}}"));

        string before = string.Join("\n", texts.Select(ctx.Prose));
        if (kv) Assert.Contains("112 KiB", before);   // both defaults store 112 KiB of KV per token

        ctx.SetParam("model", "Qwen/Qwen3-8B");
        if (hasSmall) ctx.SetParam("model_small", "Qwen/Qwen3-4B");
        string after = string.Join("\n", texts.Select(ctx.Prose));
        Assert.Contains("8B", after);
        if (kv) Assert.Contains("144 KiB", after);     // the 8B's and the 4B's: 36 layers × 8 KV heads × 128
        foreach (var old in new[] { "0.6B", "1.7B", "1.2 GB", "1.1 GiB", "3.4 GB", "112 KiB", "28 layers" })
            Assert.DoesNotContain(old, after);
        Assert.DoesNotContain("{{", after);
        Assert.DoesNotContain(" ? ", after);
    }

    /// <summary>Clicking a chip shows its annotation or its parameter's help: every one, in every lab, reads with its
    /// values filled in, as the page shows it.</summary>
    [Fact]
    public void Every_chip_explanation_in_every_lab_has_its_placeholders_filled()
    {
        using var tmp = new TempRuns();
        var app = new AppState(new Glossary());
        var raw = new List<string>();
        int chips = 0;
        foreach (var lab in ContentLoader.LoadLabs())
        {
            var ctx = new LabContext(lab, app);
            foreach (var step in lab.AllSteps.Where(s => s.Command is { Length: > 0 }))
                foreach (var chip in CommandTokenizer.Tokenize(step.Command).SelectMany(l => l))
                {
                    chips++;
                    var (_, shown) = CommandView.Explanation(ctx, step, chip);
                    if (Regex.IsMatch(shown, @"\{\{\w+(\.\w+)?\}\}")) raw.Add($"{lab.Id}/{step.Id} {chip.Raw}: {shown}");
                }
        }
        Assert.True(chips > 500, $"only {chips} chips");
        Assert.Empty(raw);
    }

    [Fact]
    public void A_model_the_facts_dont_list_shows_its_name_and_a_question_mark()
    {
        using var tmp = new TempRuns();
        var lab = ContentLoader.LoadLabs().Single(l => l.Id == "lab2");
        var ctx = new LabContext(lab, new AppState(new Glossary()));
        ctx.SetParam("model_big", "Qwen/Qwen3-14B");
        Assert.Equal("? GB ÷ 448 GB/s = ? ms, plus step 5's overhead", ctx.Prose(lab.Predictions.Single(p => p.Id == "itl_big").Hint));
        Assert.Contains("The Qwen3-14B stores ? KiB", ctx.Prose(lab.Sections.SelectMany(s => s.Steps).Single(s => s.Id == "serve-big").Explain));
    }
}
