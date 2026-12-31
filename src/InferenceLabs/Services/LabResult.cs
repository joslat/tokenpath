using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace InferenceLabs;

/// <summary>
/// A lab's result for one card, declared by the lab's "share" report block (Labs 3 and 5): the card, driver, engine and
/// model, the settings the numbers depend on, and the numbers. Saved to community/results/&lt;lab&gt;/ for a pull request.
/// Like Lab 2's <see cref="CardResult"/>, it holds no names, paths or keys.
/// </summary>
public sealed record LabResult
{
    public const int CurrentSchema = 1;

    [JsonPropertyName("schema")] public int Schema { get; init; } = CurrentSchema;
    [JsonPropertyName("lab")] public string Lab { get; init; } = "";
    /// <summary>nvidia-smi's name for the card, as Setup read it.</summary>
    [JsonPropertyName("card")] public string Card { get; init; } = "";
    [JsonPropertyName("cardId")] public string? CardId { get; init; }
    [JsonPropertyName("memoryGb")] public double MemoryGb { get; init; }
    [JsonPropertyName("driver")] public string Driver { get; init; } = "";
    [JsonPropertyName("engine")] public string Engine { get; init; } = "";
    [JsonPropertyName("platform")] public string Platform { get; init; } = "wsl2";
    [JsonPropertyName("date")] public string Date { get; init; } = "";
    [JsonPropertyName("model")] public string Model { get; init; } = "";
    [JsonPropertyName("settings")] public SortedDictionary<string, double> Settings { get; init; } = new(StringComparer.Ordinal);
    [JsonPropertyName("results")] public SortedDictionary<string, double> Results { get; init; } = new(StringComparer.Ordinal);

    /// <summary>Why the runs don't make a result yet, found while reading them (a step not run, the wrong server).
    /// Never saved.</summary>
    [JsonIgnore] public string? Missing { get; init; }
    /// <summary>How to get a pinned engine version: "run step 10 (Check Lab 2's vLLM and the model) again". Never saved.</summary>
    [JsonIgnore] public string? EngineHint { get; init; }

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json) + "\n";

    public static LabResult Parse(string json) =>
        JsonSerializer.Deserialize<LabResult>(json, Json) ?? throw new JsonException("empty lab result");

    static readonly Regex LabId = new(@"^lab[0-9]+$");
    static readonly Regex Key = new(@"^[a-z][A-Za-z0-9]*$");

    /// <summary>
    /// What's missing or wrong, or null when the result can be shared: the card and engine as for Lab 2, a Hugging Face
    /// model id, every setting and every required number the share block declares, and no key it doesn't.
    /// </summary>
    public string? Problem(ReportShare share)
    {
        if (Schema != CurrentSchema) return $"schema {Schema} is not {CurrentSchema}";
        if (!LabId.IsMatch(Lab)) return "the lab id is missing";
        if (Card.Length == 0) return "Setup hasn't read the card yet: run its checks";
        if (!CardResult.PlainText.IsMatch(Card)) return "the card's name has unexpected characters";
        if (MemoryGb <= 0) return "the card's memory is missing: run Setup's checks";
        if (Driver.Length == 0) return "Setup hasn't read the driver yet: run its checks";
        if (!CardResult.PlainText.IsMatch(Driver)) return "the driver version has unexpected characters";
        if (Missing is { Length: > 0 } m) return m;
        if (!CardResult.PinnedEngine.IsMatch(Engine)) return $"the engine must be a pinned vLLM release, such as vllm==0.19.1: {EngineHint ?? "run the lab's vLLM check again"}";
        if (!CardResult.Platforms.Contains(Platform)) return $"the platform must be one of {string.Join(", ", CardResult.Platforms)}";
        if (!DateOnly.TryParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return "the date must be yyyy-MM-dd";
        if (!CardResult.ModelId.IsMatch(Model))
            return CardResult.LooksLikePath(Model) ? "the model was served from a local path: only Hugging Face ids (org/name) can be shared"
                : $"\"{Model}\" isn't a Hugging Face model id (org/name)";
        foreach (var f in share.Settings)
            if (!Settings.TryGetValue(f.Key, out var v) || !double.IsFinite(v)) return $"the setting {f.Label} is missing";
        foreach (var f in share.Results.Where(f => !f.Optional))
            if (!Results.TryGetValue(f.Key, out var v) || !double.IsFinite(v)) return $"{f.Label} isn't measured yet";
        var known = share.Settings.Select(f => f.Key).ToHashSet();
        if (Settings.Keys.FirstOrDefault(k => !known.Contains(k)) is { } s) return $"unknown setting {s}";
        known = share.Results.Select(f => f.Key).ToHashSet();
        if (Results.Keys.FirstOrDefault(k => !known.Contains(k)) is { } r) return $"unknown result {r}";
        if (Settings.Keys.Concat(Results.Keys).FirstOrDefault(k => !Key.IsMatch(k)) is { } bad) return $"the key {bad} isn't camelCase";
        if (Results.Values.Any(v => !double.IsFinite(v))) return "a number isn't finite";
        return null;
    }

    /// <summary>Where "Save for a pull request" writes: community/results/&lt;lab&gt; in this clone (tests point it elsewhere).</summary>
    public static Func<string, string> Folder { get; set; } = lab => Path.Combine(Paths.Root, "community", "results", lab);

    /// <summary>The card, the model and the date, e.g. "rtx-3070-qwen3-0.6b-2026-12-30.json": these labs follow the model
    /// you pick, so a second model's result the same day gets its own file.</summary>
    public string FileName()
    {
        static string Slug(string s) => Regex.Replace(s.ToLowerInvariant(), "[^a-z0-9.]+", "-").Trim('-', '.');
        string card = CardId is { Length: > 0 } id ? id : Slug(InferenceSizer.Core.GpuProfile.ShortName(Card));
        string model = Slug(Model[(Model.LastIndexOf('/') + 1)..]);
        return model.Length > 0 ? $"{card}-{model}-{Date}.json" : $"{card}-{Date}.json";
    }
}
