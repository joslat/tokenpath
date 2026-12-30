using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InferenceLabs;

/// <summary>One model's decode run in a card result.</summary>
public sealed record CardModelResult(
    [property: JsonPropertyName("model")] string Model,
    [property: JsonPropertyName("weightsGb")] double WeightsGb,
    [property: JsonPropertyName("itlP50Ms")] double ItlP50Ms,
    [property: JsonPropertyName("variant")] string Variant);

/// <summary>
/// Lab 2's result for one card, small enough to send as a pull request to community/results: the card, the driver and
/// engine, and what was measured. No names, paths or keys: only the card and the numbers.
/// </summary>
public sealed record CardResult
{
    public const int CurrentSchema = 1;

    [JsonPropertyName("schema")] public int Schema { get; init; } = CurrentSchema;
    /// <summary>nvidia-smi's name for the card, as step 1 read it.</summary>
    [JsonPropertyName("card")] public string Card { get; init; } = "";
    /// <summary>The card file it matched (content/gpus), or null.</summary>
    [JsonPropertyName("cardId")] public string? CardId { get; init; }
    [JsonPropertyName("memoryGb")] public double MemoryGb { get; init; }
    /// <summary>The spec bandwidth the lab used (the card file's, or the user's own value).</summary>
    [JsonPropertyName("specBandwidthGbs")] public double SpecBandwidthGbs { get; init; }
    [JsonPropertyName("driver")] public string Driver { get; init; } = "";
    /// <summary>The engine as installed by the lab, e.g. "vllm==0.19.1".</summary>
    [JsonPropertyName("engine")] public string Engine { get; init; } = "";
    /// <summary>"wsl2" today; native Linux later.</summary>
    [JsonPropertyName("platform")] public string Platform { get; init; } = "wsl2";
    [JsonPropertyName("date")] public string Date { get; init; } = "";
    /// <summary>The fit's intercept: the per-token cost that doesn't scale with bytes.</summary>
    [JsonPropertyName("fixedCostMs")] public double FixedCostMs { get; init; }
    /// <summary>1 ÷ the fit's slope.</summary>
    [JsonPropertyName("effectiveBandwidthGbs")] public double EffectiveBandwidthGbs { get; init; }
    [JsonPropertyName("models")] public IReadOnlyList<CardModelResult> Models { get; init; } = [];
    [JsonPropertyName("peakThroughputTokS")] public double? PeakThroughputTokS { get; init; }
    [JsonPropertyName("peakUsers")] public int? PeakUsers { get; init; }
    /// <summary>The most users whose p95 ITL and TTFT met the lab's targets, or null when none did.</summary>
    [JsonPropertyName("usersWithinTargets")] public int? UsersWithinTargets { get; init; }
    [JsonPropertyName("itlTargetMs")] public double? ItlTargetMs { get; init; }
    [JsonPropertyName("ttftTargetMs")] public double? TtftTargetMs { get; init; }

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json) + "\n";

    public static CardResult Parse(string json) =>
        JsonSerializer.Deserialize<CardResult>(json, Json) ?? throw new JsonException("empty card result");

    // What may appear in a shared result: a Hugging Face id (org/name, never a path), a pinned vLLM release, plain text.
    internal static readonly System.Text.RegularExpressions.Regex ModelId = new(@"^[A-Za-z0-9][A-Za-z0-9_.-]*/[A-Za-z0-9][A-Za-z0-9_.-]*$");
    internal static readonly System.Text.RegularExpressions.Regex PinnedEngine = new(@"^vllm==\d+\.\d+\.\d+([.+-][A-Za-z0-9.]+)?$");
    internal static readonly System.Text.RegularExpressions.Regex PlainText = new(@"^[A-Za-z0-9 ._()-]+$");
    internal static readonly string[] Platforms = ["wsl2", "linux"];
    static readonly string[] Variants = ["bf16", "bf16-eager", "awq-int4"];

    /// <summary>
    /// What's missing or wrong, or null when the result can be shared. It also refuses anything that could carry a name,
    /// a path or a key: models must be org/name ids and the engine a pinned release.
    /// </summary>
    public string? Problem()
    {
        if (Schema != CurrentSchema) return $"schema {Schema} is not {CurrentSchema}";
        if (Card.Length == 0) return "step 1 hasn't read the card yet";
        if (Mismatch is { Length: > 0 } mm) return mm;
        if (!PlainText.IsMatch(Card)) return "the card's name has unexpected characters";
        if (MemoryGb <= 0 || SpecBandwidthGbs <= 0) return "the card's memory or bandwidth is missing";
        if (Driver.Length == 0) return "step 1 hasn't read the driver yet";
        if (!PlainText.IsMatch(Driver)) return "the driver version has unexpected characters";
        if (!PinnedEngine.IsMatch(Engine)) return "the engine must be a pinned vLLM release, such as vllm==0.19.1 (run step 2 again, or set the vLLM version parameter)";
        if (!Platforms.Contains(Platform)) return $"the platform must be one of {string.Join(", ", Platforms)}";
        if (!DateOnly.TryParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return "the date must be yyyy-MM-dd";
        if (Models.Count(m => m.Variant == "bf16") < 2) return "the fit needs two BF16 models (steps 5 and 8)";
        if (FixedCostMs <= 0 || EffectiveBandwidthGbs <= 0) return "the fit's line doesn't make sense (no fixed cost, or no bandwidth): run steps 5 and 8 again";
        if (Models.Any(m => m.WeightsGb <= 0 || m.ItlP50Ms <= 0)) return "a model's weights or ITL is missing";
        if (Models.FirstOrDefault(m => !ModelId.IsMatch(m.Model)) is { } bad)
            return LooksLikePath(bad.Model) ? "a model was served from a local path: only Hugging Face ids (org/name) can be shared"
                : $"\"{bad.Model}\" isn't a Hugging Face model id (org/name)";
        if (Models.Any(m => !Variants.Contains(m.Variant))) return "a model's variant is unknown";
        return null;
    }

    /// <summary>Set by the report when the card step 1 read isn't the card whose bandwidth the lab used. Never saved.</summary>
    [JsonIgnore] public string? Mismatch { get; init; }

    internal static bool LooksLikePath(string s) => s.StartsWith('/') || s.StartsWith('~') || s.StartsWith('.') || s.Contains('\\') || s.Contains(':') || s.Count(c => c == '/') > 1;

    /// <summary>Where "Save for a pull request" writes: community/results in this clone (tests point it elsewhere).</summary>
    public static Func<string> Folder { get; set; } = () => Path.Combine(Paths.Root, "community", "results");

    /// <summary>A pinned engine from what the install printed ("vllm 0.19.1 | torch …"), else the parameter if pinned.</summary>
    public static string EngineFrom(string? installed, string? param)
    {
        if (installed is { Length: > 0 } v && System.Text.RegularExpressions.Regex.IsMatch(v, @"^\d+\.\d+\.\d+([.+-][A-Za-z0-9.]+)?$")) return "vllm==" + v;
        return param is { Length: > 0 } p && PinnedEngine.IsMatch(p.Trim()) ? p.Trim() : "";
    }

    /// <summary>A file name for community/results: the card and the date, e.g. "rtx-3070-2026-12-29.json".</summary>
    public string FileName()
    {
        string card = CardId is { Length: > 0 } id ? id
            : System.Text.RegularExpressions.Regex.Replace(InferenceSizer.Core.GpuProfile.ShortName(Card).ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return $"{card}-{Date}.json";
    }
}
