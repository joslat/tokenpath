using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace InferenceSizer.Core;

/// <summary>
/// One graphics card, as <c>content/gpus/&lt;id&gt;.json</c> describes it. Cards differ in numbers, not in behaviour,
/// so a card is data: adding one is adding a file.
/// </summary>
public sealed record GpuProfile
{
    /// <summary>The file name without .json, e.g. "rtx-3070".</summary>
    public string Id { get; init; } = "";
    /// <summary>The name people use, e.g. "RTX 3070".</summary>
    public string Name { get; init; } = "";
    public string Vendor { get; init; } = "nvidia";
    /// <summary>consumer, workstation or datacenter.</summary>
    public string Kind { get; init; } = "consumer";
    /// <summary>The architecture, e.g. "Ampere".</summary>
    public string Arch { get; init; } = "";
    /// <summary>CUDA compute capability, e.g. "8.6": which number formats the tensor cores have.</summary>
    public string ComputeCapability { get; init; } = "";
    public double MemoryGb { get; init; }
    public string MemoryType { get; init; } = "";
    /// <summary>Memory bus width in bits. nvidia-smi doesn't report it, which is why cards are described here.</summary>
    public int BusBits { get; init; }
    /// <summary>The memory's data rate per pin, in Gbit/s.</summary>
    public double MemoryGbps { get; init; }
    /// <summary>Peak memory bandwidth in GB/s: data rate × bus width ÷ 8.</summary>
    public double BandwidthGbs { get; init; }
    /// <summary>nvidia-smi's name for the card without "NVIDIA" and "GeForce", e.g. "RTX 3070". Matched exactly.</summary>
    public string[] Match { get; init; } = [];
    /// <summary>Board power limit in watts (0: not described). Observe's simulator draws its power from it.</summary>
    public double PowerW { get; init; }
    /// <summary>Dense BF16 tensor throughput in TFLOPS, without sparsity (0: not described). Prefill scales with it.</summary>
    public double Bf16Tflops { get; init; }
    /// <summary>Dense FP8 and FP4 tensor TFLOPS, without sparsity; 0 when the card has no such format or it isn't known.</summary>
    public double Fp8Tflops { get; init; }
    public double Fp4Tflops { get; init; }

    /// <summary>The card as the Calculator sees it, or null without BF16 TFLOPS (its formulas need them).</summary>
    public GpuSpec? ToGpuSpec() =>
        Bf16Tflops > 0 && MemoryGb > 0 && BandwidthGbs > 0 ? new GpuSpec(ShortName(Name), MemoryGb, BandwidthGbs, Bf16Tflops, Fp8Tflops, Fp4Tflops, Kind) : null;
    /// <summary>Where the numbers come from.</summary>
    public string Source { get; init; } = "";
    public string Notes { get; init; } = "";

    /// <summary>True for a card built from nvidia-smi alone, not one of the described cards.</summary>
    [JsonIgnore] public bool Detected => Id == DetectedId;
    public const string DetectedId = "detected";

    [JsonIgnore] public double Cc => double.TryParse(ComputeCapability, NumberStyles.Float, CultureInfo.InvariantCulture, out var c) ? c : 0;
    /// <summary>FP8 tensor cores: Ada (8.9), Hopper (9.0) and later.</summary>
    [JsonIgnore] public bool HasFp8 => Cc >= 8.9;
    /// <summary>BF16: Ampere (8.0) and later. Older cards fall back to FP16.</summary>
    [JsonIgnore] public bool HasBf16 => Cc >= 8.0;

    /// <summary>Milliseconds to read <paramref name="gigabytes"/> once at peak bandwidth: the floor of a decode step.</summary>
    public double ReadMs(double gigabytes) => BandwidthGbs > 0 ? gigabytes / BandwidthGbs * 1000 : double.NaN;

    /// <summary>A card nobody has described yet, from nvidia-smi alone: no bus width or bandwidth, so the labs ask for them.</summary>
    public static GpuProfile FromReading(GpuReading r) => new()
    {
        Id = DetectedId,
        Name = ShortName(r.Name),
        ComputeCapability = r.ComputeCapability ?? "",
        MemoryGb = Math.Round(r.MemoryMiB / 1024.0, 1),
        Source = "nvidia-smi on this PC",
        Notes = "Not in content/gpus yet, so its bus width and bandwidth are unknown.",
    };

    /// <summary>"NVIDIA GeForce RTX 3070" → "RTX 3070"; spaces collapsed.</summary>
    public static string ShortName(string smiName) =>
        Regex.Replace(Regex.Replace(smiName.Trim(), @"^(NVIDIA\s+)?(GeForce\s+)?", "", RegexOptions.IgnoreCase), @"\s+", " ");
}

/// <summary>What nvidia-smi says about the card in this PC.</summary>
public sealed record GpuReading(string Name, double MemoryMiB, string? ComputeCapability = null, string? Driver = null)
{
    /// <summary>
    /// One line of <c>nvidia-smi --query-gpu=name,memory.total,driver_version[,compute_cap] --format=csv,noheader</c>,
    /// e.g. "NVIDIA GeForce RTX 3070, 8192 MiB, 566.36, 8.6". Null when it isn't one.
    /// </summary>
    public static GpuReading? Parse(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        var parts = line.Split(',').Select(p => p.Trim()).ToArray();
        if (parts.Length < 2 || parts[0].Length == 0) return null;
        var mem = Regex.Match(parts[1], @"^(\d+(?:\.\d+)?)");
        if (!mem.Success) return null;
        double mib = double.Parse(mem.Groups[1].Value, CultureInfo.InvariantCulture);
        string? cc = parts.Length > 3 && Regex.IsMatch(parts[3], @"^\d+\.\d+$") ? parts[3] : null;
        return new GpuReading(parts[0], mib, cc, parts.Length > 2 && parts[2].Length > 0 ? parts[2] : null);
    }
}

/// <summary>Finds the card the labs use. Several can be registered: the highest priority with an answer wins.</summary>
public interface IGpuProbe
{
    /// <summary>A card picked by hand outranks one detected.</summary>
    int Priority { get; }
    string Describe { get; }
    GpuProfile? Find(GpuRegistry cards);
}

/// <summary>The cards in content/gpus, and which one a reading is.</summary>
public sealed class GpuRegistry
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };
    public static readonly string[] Kinds = ["consumer", "workstation", "datacenter"];

    public IReadOnlyList<GpuProfile> All { get; }
    /// <summary>Files that couldn't be used, with the reason. The tests fail on any.</summary>
    public IReadOnlyList<string> Problems { get; }

    public GpuRegistry(IEnumerable<GpuProfile> cards, IEnumerable<string>? problems = null)
    {
        All = cards.OrderBy(c => Array.IndexOf(Kinds, c.Kind)).ThenBy(c => c.Cc).ThenBy(c => c.BandwidthGbs).ThenBy(c => c.MemoryGb).ToList();
        Problems = problems?.ToList() ?? [];
    }

    public static GpuRegistry Empty { get; } = new([]);

    /// <summary>Every content/gpus/*.json. A file with a mistake is skipped and reported, never fatal.</summary>
    public static GpuRegistry Load(string folder)
    {
        var cards = new List<GpuProfile>();
        var problems = new List<string>();
        if (Directory.Exists(folder))
            foreach (var f in Directory.EnumerateFiles(folder, "*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                var id = Path.GetFileNameWithoutExtension(f);
                try
                {
                    var g = JsonSerializer.Deserialize<GpuProfile>(File.ReadAllText(f), Json) ?? throw new InvalidDataException("empty file");
                    g = g with { Id = id };
                    if (Validate(g) is { } why) problems.Add($"{id}.json: {why}");
                    else cards.Add(g);
                }
                catch (Exception e) when (e is JsonException or IOException or InvalidDataException)
                {
                    problems.Add($"{id}.json: {e.Message}");
                }
            }
        var dupes = cards.SelectMany(c => c.Match.Select(m => (key: $"{Norm(m)}|{c.MemoryGb}", c.Id)))
            .GroupBy(x => x.key).Where(g => g.Count() > 1);
        foreach (var d in dupes) problems.Add($"{string.Join(" and ", d.Select(x => x.Id))} have the same name and memory: nvidia-smi can't tell them apart");
        return new GpuRegistry(cards, problems);
    }

    /// <summary>Why a card can't be used, or null when it can.</summary>
    public static string? Validate(GpuProfile g)
    {
        if (string.IsNullOrWhiteSpace(g.Name)) return "no name";
        if (g.Id == GpuProfile.DetectedId) return $"'{GpuProfile.DetectedId}' is reserved";
        if (!Kinds.Contains(g.Kind)) return $"kind '{g.Kind}' is not one of {string.Join(", ", Kinds)}";
        if (g.MemoryGb <= 0) return "memoryGb must be above 0";
        if (g.BusBits <= 0) return "busBits must be above 0";
        if (g.BandwidthGbs <= 0) return "bandwidthGbs must be above 0";
        if (g.Cc <= 0) return "computeCapability is missing (e.g. \"8.6\")";
        if (g.Match.Length == 0) return "needs at least one match string: nvidia-smi's name without NVIDIA and GeForce";
        if (string.IsNullOrWhiteSpace(g.Source)) return "needs a source for its numbers";
        if (g.PowerW < 0) return "powerW can't be negative (leave it out when unknown)";
        if (g.Bf16Tflops < 0) return "bf16Tflops can't be negative (leave it out when unknown)";
        if (g.Fp8Tflops < 0 || g.Fp4Tflops < 0) return "fp8Tflops and fp4Tflops can't be negative (leave them out when unknown)";
        if (g.MemoryGbps > 0)
        {
            double derived = g.MemoryGbps * g.BusBits / 8;
            if (Math.Abs(derived - g.BandwidthGbs) > g.BandwidthGbs * 0.01)
                return $"bandwidthGbs {g.BandwidthGbs} doesn't match memoryGbps × busBits ÷ 8 = {derived:0.#}";
        }
        return null;
    }

    public GpuProfile? ById(string? id) => id == null ? null : All.FirstOrDefault(g => g.Id == id);

    static string Norm(string s) => Regex.Replace(s.Trim(), @"\s+", " ").ToUpperInvariant();

    /// <summary>
    /// The card nvidia-smi named, or null. The short name must equal a match string exactly, so "RTX 3060 Ti" never
    /// passes for "RTX 3060" and a laptop chip never passes for the desktop card. When cards share a name (a 3080 with
    /// 10 or 12 GB), the one whose memory is closest wins.
    /// </summary>
    public GpuProfile? Match(GpuReading r)
    {
        var name = Norm(GpuProfile.ShortName(r.Name));
        double gb = r.MemoryMiB / 1024.0;
        return All.Where(g => g.Match.Any(m => Norm(m) == name))
            .OrderBy(g => Math.Abs(g.MemoryGb - gb))
            .FirstOrDefault();
    }
}
