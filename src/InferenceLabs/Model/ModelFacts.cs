using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace InferenceLabs;

/// <summary>
/// What lab text can say about the model a parameter names: <c>{{model_big.weights_gb}}</c> quotes the model in the
/// lab's model_big parameter, so the text follows a model you typed or a card's plan picked. The facts come from
/// content/models.json (a name and, for a quantized build, its size) and the Calculator's catalog (the architecture).
/// </summary>
public sealed class ModelFacts
{
    /// <summary>The facts a placeholder can ask for.</summary>
    public static readonly IReadOnlyList<string> Names =
        ["name", "params", "weights_gb", "weights_gib", "kv_kib", "layers", "kv_heads", "head_dim", "bits", "floor_ms"];

    public const string Unknown = "?";

    sealed record Entry(string Name, double ParamsB, int Layers, int KvHeads, int HeadDim, int Bits, double WeightsGb);

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    readonly Dictionary<string, Entry> _byId;

    ModelFacts(Dictionary<string, Entry> byId) => _byId = byId;

    public static ModelFacts Empty { get; } = new([]);

    /// <summary>The model ids the file lists.</summary>
    public IEnumerable<string> Ids => _byId.Keys;

    public bool Knows(string modelId) => _byId.ContainsKey(modelId);

    /// <summary>
    /// Reads content/models.json and the Calculator's catalog. Throws <see cref="InvalidDataException"/> for an entry
    /// whose arch the catalog doesn't have, so a typo fails the tests instead of printing "?" in the labs.
    /// </summary>
    public static ModelFacts Load(string contentFolder)
    {
        string facts = Path.Combine(contentFolder, "models.json"), catalog = Path.Combine(contentFolder, "calculator", "catalog.json");
        if (!File.Exists(facts) || !File.Exists(catalog)) return Empty;
        var arch = new Dictionary<string, (double TotalB, int Layers, int KvHeads, int HeadDim)>(StringComparer.Ordinal);
        using (var cat = JsonDocument.Parse(File.ReadAllText(catalog)))
            foreach (var m in cat.RootElement.GetProperty("models").EnumerateArray())
                arch[m.GetProperty("name").GetString() ?? ""] = (m.GetProperty("totalB").GetDouble(), m.GetProperty("layers").GetInt32(),
                    m.GetProperty("kvHeads").GetInt32(), m.GetProperty("headDim").GetInt32());
        var byId = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);   // Hugging Face ids aren't case-sensitive
        using var doc = JsonDocument.Parse(File.ReadAllText(facts));
        foreach (var e in doc.RootElement.GetProperty("models").EnumerateObject())
        {
            string archName = e.Value.GetProperty("arch").GetString() ?? "";
            if (!arch.TryGetValue(archName, out var a))
                throw new InvalidDataException($"models.json: {e.Name}'s arch \"{archName}\" isn't a model in the Calculator's catalog");
            int bits = e.Value.TryGetProperty("bits", out var b) ? b.GetInt32() : 16;
            double weights = e.Value.TryGetProperty("weightsGb", out var w) ? w.GetDouble() : a.TotalB * bits / 8;
            byId[e.Name] = new(e.Value.GetProperty("name").GetString() ?? e.Name, a.TotalB, a.Layers, a.KvHeads, a.HeadDim, bits, weights);
        }
        return new(byId);
    }

    /// <summary>The weights in GB as a number, unrounded (3.44 for Qwen3-1.7B), for a model the file lists; else null.</summary>
    public double? WeightsGb(string modelId) => _byId.TryGetValue(modelId, out var m) && m.WeightsGb > 0 ? m.WeightsGb : null;

    /// <summary>
    /// One fact about a model, as text: "3.4" for weights_gb. A model the file doesn't list gives what its id says: its
    /// last part for its name, the size in it for params ("Qwen3-14B-AWQ": 14B, but not a mixture of experts' active
    /// size such as Llama 4's "17B-16E") and the format for bits (AWQ, GPTQ, w4a16, w4a8, int4 or FP4: 4; FP8, int8 or
    /// w8a8: 8; "unquantized" in the id: neither), and "?" for the rest. floor_ms needs the bandwidth in GB/s.
    /// </summary>
    public string Fact(string modelId, string fact, double? bandwidthGbs = null)
    {
        if (!_byId.TryGetValue(modelId, out var m))
        {
            string last = modelId[(modelId.LastIndexOf('/') + 1)..];
            return fact switch
            {
                "name" => last,
                "params" when !Regex.IsMatch(last, @"(?i)\d+b-\d+e(?![a-z])")
                              && Regex.Match(last, @"(?<![\w.])(\d+(?:\.\d+)?)[Bb](?![A-Za-z0-9])") is { Success: true } p => p.Groups[1].Value + "B",
                "bits" when Regex.IsMatch(last, @"(?i)unquantized") => Unknown,
                "bits" when Regex.IsMatch(last, @"(?i)awq|gptq|w4a16|w4a8|int4|4bit|fp4") => "4",
                "bits" when Regex.IsMatch(last, @"(?i)fp8|int8|w8a8|8bit") => "8",
                _ => Unknown,
            };
        }
        return fact switch
        {
            "name" => m.Name,
            "params" => m.ParamsB.ToString("0.##", Inv) + "B",
            "weights_gb" => m.WeightsGb.ToString("0.0", Inv),
            "weights_gib" => (m.WeightsGb * 1e9 / (1 << 30)).ToString("0.0", Inv),
            "kv_kib" => (2.0 * m.Layers * m.KvHeads * m.HeadDim * 2 / 1024).ToString("0", Inv),
            "layers" => m.Layers.ToString(Inv),
            "kv_heads" => m.KvHeads.ToString(Inv),
            "head_dim" => m.HeadDim.ToString(Inv),
            "bits" => m.Bits.ToString(Inv),
            "floor_ms" => bandwidthGbs is > 0 and double bw ? (m.WeightsGb / bw * 1000).ToString("0.0", Inv) : Unknown,
            _ => Unknown,
        };
    }
}
