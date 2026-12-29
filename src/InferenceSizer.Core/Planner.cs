using System.Globalization;
using System.Text.Json;

namespace InferenceSizer.Core;

/// <summary>A value a planner gives a lab parameter on a card, and why: shown next to the parameter.</summary>
public sealed record PlanValue(string Value, string Why);

/// <summary>A change the user can choose with one click, such as a bigger model: never applied by itself.</summary>
public sealed record PlanIdea(string Title, string Text, IReadOnlyDictionary<string, string> Values);

/// <summary>What a lab runs on one card: parameter values that replace the lab's defaults, and ideas to choose from.</summary>
public sealed record LabPlan(string Source, IReadOnlyDictionary<string, PlanValue> Values, IReadOnlyList<PlanIdea> Ideas)
{
    public static readonly LabPlan None = new("", new Dictionary<string, PlanValue>(), []);
    public bool IsEmpty => Values.Count == 0 && Ideas.Count == 0;
}

/// <summary>
/// Decides what a lab runs on a card: the models, the lengths, the sweep. Several can be registered: the highest
/// priority that can plan for the card wins, so a planner for one card can override the memory tiers.
/// </summary>
public interface ILabPlanner
{
    int Priority { get; }
    bool CanPlan(GpuProfile gpu, string labId);
    LabPlan Plan(GpuProfile gpu, string labId);
}

public static class LabPlanners
{
    /// <summary>The plan of the highest-priority planner that can plan <paramref name="labId"/> on the card.</summary>
    public static LabPlan PlanFor(IEnumerable<ILabPlanner> planners, GpuProfile? gpu, string labId)
    {
        if (gpu is null) return LabPlan.None;
        foreach (var p in planners.OrderByDescending(p => p.Priority))
            if (p.CanPlan(gpu, labId)) return p.Plan(gpu, labId);
        return LabPlan.None;
    }
}

/// <summary>One memory tier of content/plans/tiers.json: the plan for every card with at least this much memory.</summary>
public sealed record MemoryTier(string Id, string Label, double MinMemoryGb, IReadOnlyDictionary<string, LabPlan> Labs);

/// <summary>
/// Plans by memory size: the card gets the plan of the largest tier it reaches. The labs' own defaults are the
/// smallest tier's plan (8 GB), so that tier is normally empty.
/// </summary>
public sealed class TierPlanner(IReadOnlyList<MemoryTier> tiers) : ILabPlanner
{
    public IReadOnlyList<MemoryTier> Tiers { get; } = tiers;
    public int Priority => 10;

    public MemoryTier? TierFor(GpuProfile gpu) =>
        gpu.MemoryGb > 0 ? Tiers.LastOrDefault(t => gpu.MemoryGb >= t.MinMemoryGb) : null;

    public bool CanPlan(GpuProfile gpu, string labId) => TierFor(gpu) is not null;

    public LabPlan Plan(GpuProfile gpu, string labId) =>
        TierFor(gpu) is { } t && t.Labs.TryGetValue(labId, out var plan) ? plan : LabPlan.None;

    /// <summary>Reads content/gpus/tiers.json. A missing file plans nothing; a broken one throws <see cref="FormatException"/>.</summary>
    public static TierPlanner Load(string path) =>
        File.Exists(path) ? Parse(File.ReadAllText(path), Path.GetFileName(path)) : new TierPlanner([]);

    public static TierPlanner Parse(string json, string name = "tiers.json")
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip }); }
        catch (JsonException e) { throw new FormatException($"{name}: not valid JSON ({e.Message})"); }
        using (doc)
        {
            if (!doc.RootElement.TryGetProperty("tiers", out var arr) || arr.ValueKind != JsonValueKind.Array)
                throw new FormatException($"{name}: needs a \"tiers\" array");
            var tiers = new List<MemoryTier>();
            foreach (var t in arr.EnumerateArray())
            {
                string id = Str(t, "id", name, "a tier");
                string where = $"{name}, tier {id}";
                Only(t, where, "id", "label", "minMemoryGb", "labs");
                string label = Str(t, "label", where, "the tier");
                if (!t.TryGetProperty("minMemoryGb", out var m) || m.ValueKind != JsonValueKind.Number || m.GetDouble() < 0)
                    throw new FormatException($"{where}: minMemoryGb must be a number, 0 or more");
                double min = m.GetDouble();
                if (tiers.Count == 0 && min != 0) throw new FormatException($"{where}: the first tier must start at 0 GB");
                if (tiers.Count > 0 && min <= tiers[^1].MinMemoryGb) throw new FormatException($"{where}: tiers must go up in memory");
                if (tiers.Any(x => x.Id == id)) throw new FormatException($"{where}: the id is used twice");
                var labs = new Dictionary<string, LabPlan>();
                if (t.TryGetProperty("labs", out var ls))
                {
                    if (ls.ValueKind != JsonValueKind.Object) throw new FormatException($"{where}: labs must be an object");
                    foreach (var lab in ls.EnumerateObject())
                        labs[lab.Name] = ParseLab(lab.Value, $"{where}, {lab.Name}", $"the plan for {label} cards");
                }
                tiers.Add(new MemoryTier(id, label, min, labs));
            }
            return new TierPlanner(tiers);
        }
    }

    static LabPlan ParseLab(JsonElement e, string where, string source)
    {
        if (e.ValueKind != JsonValueKind.Object) throw new FormatException($"{where}: must be an object");
        Only(e, where, "values", "ideas");
        var values = new Dictionary<string, PlanValue>();
        if (e.TryGetProperty("values", out var vs))
        {
            if (vs.ValueKind != JsonValueKind.Object) throw new FormatException($"{where}: values must be an object");
            foreach (var v in vs.EnumerateObject())
            {
                string at = $"{where}, values.{v.Name}";
                if (v.Value.ValueKind != JsonValueKind.Object) throw new FormatException($"{at}: needs value and why");
                Only(v.Value, at, "value", "why");
                values[v.Name] = new PlanValue(Str(v.Value, "value", at, "the value"), Str(v.Value, "why", at, "the reason"));
            }
        }
        var ideas = new List<PlanIdea>();
        if (e.TryGetProperty("ideas", out var ids))
        {
            if (ids.ValueKind != JsonValueKind.Array) throw new FormatException($"{where}: ideas must be an array");
            foreach (var i in ids.EnumerateArray())
            {
                string at = $"{where}, an idea";
                Only(i, at, "title", "text", "values");
                string title = Str(i, "title", at, "the idea");
                if (!i.TryGetProperty("values", out var iv) || iv.ValueKind != JsonValueKind.Object || !iv.EnumerateObject().Any())
                    throw new FormatException($"{where}, idea \"{title}\": needs the values it sets");
                var set = new Dictionary<string, string>();
                foreach (var p in iv.EnumerateObject())
                    set[p.Name] = p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { Length: > 0 } s
                        ? s : throw new FormatException($"{where}, idea \"{title}\": {p.Name} must be a non-empty string");
                ideas.Add(new PlanIdea(title, Str(i, "text", at, "the idea"), set));
            }
        }
        return new LabPlan(source, values, ideas);
    }

    static string Str(JsonElement e, string key, string where, string what) =>
        e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s
            ? s : throw new FormatException($"{where}: {what} needs a non-empty \"{key}\"");

    static void Only(JsonElement e, string where, params string[] keys)
    {
        foreach (var p in e.EnumerateObject())
            if (!p.Name.StartsWith('_') && !keys.Contains(p.Name))
                throw new FormatException($"{where}: unknown key \"{p.Name}\" (expected {string.Join(", ", keys)})");
    }

    /// <summary>"16 GB" for a tier's threshold, for messages.</summary>
    public static string Gb(double v) => v.ToString("0.#", CultureInfo.InvariantCulture) + " GB";
}
