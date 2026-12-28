using System.Text.Json;
using InferenceLabs.Calculator.Guide;
using InferenceSizer.Core;

namespace InferenceLabs.Calculator;

/// <summary>What is remembered between runs: the last workload and how far recall has got on each step.</summary>
/// <param name="Progress">Per step: 0 not yet, 1 formula rebuilt, 2 remembered (rebuilt and estimated within 15%).</param>
public record Remembered(Workload? Workload, Dictionary<StepId, int>? Progress);

/// <summary>Remembers the last workload and the recall progress between runs, and reads the editable catalog.</summary>
public class Store(string path)
{
    /// <summary>%APPDATA%\InferenceLabs\calculator\last-workload.json (or the platform's equivalent).</summary>
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create), "InferenceLabs", "calculator", "last-workload.json");

    Remembered? Read()
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<Remembered>(File.ReadAllText(path)) : null; }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException or NotSupportedException) { return null; }
    }

    public Workload? Load(Catalog catalog)
    {
        var w = Read()?.Workload;
        var model = catalog.Models.FirstOrDefault(m => m.Name == w?.Model?.Name);
        var gpu = catalog.Gpus.FirstOrDefault(g => g.Name == w?.Gpu?.Name);
        // The catalog may have been edited since: its numbers win over the saved ones.
        return w is null || model is null || gpu is null ? null : w with { Model = model, Gpu = gpu };
    }

    public Dictionary<StepId, int> LoadProgress() =>
        (Read()?.Progress ?? []).Where(p => Enum.IsDefined(p.Key) && p.Value is >= 0 and <= 2).ToDictionary();

    public void Save(Workload w, IReadOnlyDictionary<StepId, int>? progress = null)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            File.WriteAllText(path, JsonSerializer.Serialize(new Remembered(w, progress is null ? null : new(progress))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Losing the last inputs must not stop the app from closing. */ }
    }

    public static (Catalog, string? Warning) LoadCatalog(string file)
    {
        try { return (Catalog.Parse(File.ReadAllText(file)), null); }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            return (Presets.FallbackCatalog, $"The calculator catalog ({Path.GetFileName(file)}) was not used: {e.Message} Only Llama 3.1 70B on H100 is available.");
        }
    }
}
