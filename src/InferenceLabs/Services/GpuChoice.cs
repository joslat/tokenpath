using System.Globalization;
using System.Text.Json;
using InferenceSizer.Core;

namespace InferenceLabs;

/// <summary>The card picked by hand on the Setup page, saved in runs/gpu.json. Null means "use what Setup found".</summary>
public static class GpuPick
{
    static string File => Path.Combine(Paths.Runs, "gpu.json");

    public static string? Load()
    {
        try
        {
            if (!System.IO.File.Exists(File)) return null;
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(File));
            return doc.RootElement.TryGetProperty("card", out var c) && c.GetString() is { Length: > 0 } id ? id : null;
        }
        catch { return null; }
    }

    public static void Save(string? id)
    {
        if (Notebook.ReadOnly) return;
        try
        {
            if (id == null) { if (System.IO.File.Exists(File)) System.IO.File.Delete(File); return; }
            Directory.CreateDirectory(Paths.Runs);
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(new { card = id }));
        }
        catch { }
    }
}

/// <summary>A card picked by hand on the Setup page: when Setup got the card in this PC wrong, or nvidia-smi can't see it.</summary>
public sealed class PickedGpuProbe : IGpuProbe
{
    public int Priority => 100;
    public string Describe => "picked on the Setup page";
    public GpuProfile? Find(GpuRegistry cards) => cards.ById(GpuPick.Load());
}

/// <summary>The card nvidia-smi reported in Setup's last check: one of the described cards, or a bare reading.</summary>
public sealed class SetupGpuProbe(Func<ReadyReport> report) : IGpuProbe
{
    public int Priority => 50;
    public string Describe => "found by Setup";
    public GpuProfile? Find(GpuRegistry cards) =>
        GpuReading.Parse(report().Gpu) is { } r ? cards.Match(r) ?? GpuProfile.FromReading(r) : null;
}

public static class GpuText
{
    static string N(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>"8 GB · 256-bit bus · 448 GB/s · compute 8.6", leaving out what isn't known.</summary>
    public static string Specs(GpuProfile g) => string.Join(" · ", new[]
    {
        g.MemoryGb > 0 ? $"{N(g.MemoryGb)} GB" : null,
        g.BusBits > 0 ? $"{g.BusBits}-bit bus" : null,
        g.BandwidthGbs > 0 ? $"{N(g.BandwidthGbs)} GB/s" : null,
        g.ComputeCapability.Length > 0 ? $"compute {g.ComputeCapability}" : null,
    }.Where(s => s != null));

    /// <summary>The value a lab parameter takes from the card ("busBits", "bandwidthGbs", "memoryGb"), or null when
    /// the card doesn't know it.</summary>
    public static string? Value(GpuProfile? g, string? field) => (g, field) switch
    {
        (null, _) or (_, null) => null,
        (_, "busBits") => g.BusBits > 0 ? g.BusBits.ToString(CultureInfo.InvariantCulture) : null,
        (_, "bandwidthGbs") => g.BandwidthGbs > 0 ? N(g.BandwidthGbs) : null,
        (_, "memoryGb") => g.MemoryGb > 0 ? N(g.MemoryGb) : null,
        _ => null,
    };
}
