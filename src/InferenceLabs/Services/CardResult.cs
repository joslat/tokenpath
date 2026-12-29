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

    /// <summary>What's missing or wrong, or null when the result can be shared.</summary>
    public string? Problem()
    {
        if (Schema != CurrentSchema) return $"schema {Schema} is not {CurrentSchema}";
        if (Card.Length == 0) return "the card's name is missing";
        if (MemoryGb <= 0 || SpecBandwidthGbs <= 0) return "the card's memory or bandwidth is missing";
        if (Driver.Length == 0 || Engine.Length == 0) return "the driver or engine is missing";
        if (!DateOnly.TryParseExact(Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) return "the date must be yyyy-MM-dd";
        if (FixedCostMs <= 0 || EffectiveBandwidthGbs <= 0) return "the fit needs two BF16 models (steps 5 and 8)";
        if (Models.Count(m => m.Variant == "bf16") < 2) return "the fit needs two BF16 models (steps 5 and 8)";
        if (Models.Any(m => m.WeightsGb <= 0 || m.ItlP50Ms <= 0)) return "a model's weights or ITL is missing";
        return null;
    }

    /// <summary>A file name for community/results: the card and the date, e.g. "rtx-3070-2026-12-29.json".</summary>
    public string FileName()
    {
        string card = CardId is { Length: > 0 } id ? id
            : System.Text.RegularExpressions.Regex.Replace(InferenceSizer.Core.GpuProfile.ShortName(Card).ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return $"{card}-{Date}.json";
    }
}
