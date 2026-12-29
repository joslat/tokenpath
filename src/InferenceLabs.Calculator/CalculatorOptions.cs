namespace InferenceLabs.Calculator;

/// <summary>Where the calculator reads its models and GPUs, and where it remembers the last numbers.</summary>
/// <param name="CatalogPath">The editable catalog.json (content/calculator/catalog.json in Tokenpath).
/// If it is missing or broken, the view falls back to one model and one GPU and shows a warning.</param>
/// <param name="StorePath">The file that keeps the last workload between runs, or null to remember nothing.</param>
public sealed record CalculatorOptions(string CatalogPath, string? StorePath)
{
    /// <summary>More GPUs to list after the catalog's: Tokenpath passes its card files (content/gpus) that have BF16 TFLOPS.</summary>
    public IReadOnlyList<InferenceSizer.Core.GpuSpec> MoreGpus { get; init; } = [];

    /// <summary>
    /// content/calculator/catalog.json in the app folder or the nearest folder above it (the way Tokenpath
    /// finds content/labs), and <see cref="Store.DefaultPath"/> for the last workload.
    /// </summary>
    public static CalculatorOptions Default => new(FindCatalog(AppContext.BaseDirectory), Store.DefaultPath);

    /// <summary>The catalog under <paramref name="start"/> or a folder above it; catalog.json beside the app if there is none.</summary>
    public static string FindCatalog(string start)
    {
        for (var d = new DirectoryInfo(start); d is not null; d = d.Parent)
        {
            var file = Path.Combine(d.FullName, "content", "calculator", "catalog.json");
            if (File.Exists(file)) return file;
        }
        return Path.Combine(AppContext.BaseDirectory, "catalog.json");
    }
}
