using System.Text.Json;

namespace InferenceLabs;

/// <summary>
/// The learning route across the app (content/guide.json): what Tokenpath teaches, a map of the token's path with
/// every lab pinned to the layers it works on, four stages in order, and for each lab its time, what it needs,
/// what you'll be able to explain afterwards, pointers to Observe and the Calculator, and three explain-it-back
/// questions. Checked by tools/labgen/guidecheck.py against the labs and the Setup checks.
/// </summary>
public sealed class GuideDef
{
    /// <summary>The "what you'll learn" paragraph of the Start page. [[term]] links to the glossary.</summary>
    public string Intro { get; set; } = "";
    /// <summary>How every lab teaches: Predict, Measure, Explain (title and one or two sentences each).</summary>
    public List<MethodDef> Method { get; set; } = new();
    /// <summary>The map's rows: the token's path from the client down to the GPU, then what lies beyond one GPU.</summary>
    public List<MapLayerDef> Layers { get; set; } = new();
    /// <summary>The route, in order; each stage lists its labs in the order to do them.</summary>
    public List<StageDef> Stages { get; set; } = new();
    /// <summary>Per lab, by lab id ("lab1"…).</summary>
    public Dictionary<string, LabGuideDef> Labs { get; set; } = new();
    /// <summary>When to use the pages that span the labs (Observe, Calculator).</summary>
    public List<ToolHintDef> Tools { get; set; } = new();

    public LabGuideDef? For(string labId) => Labs.TryGetValue(labId, out var g) ? g : null;

    /// <summary>Every lab id in route order.</summary>
    public IEnumerable<string> Route => Stages.SelectMany(s => s.Labs);

    public StageDef? StageOf(string labId) => Stages.FirstOrDefault(s => s.Labs.Contains(labId));
}

public sealed class MethodDef
{
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
}

public sealed class MapLayerDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Desc { get; set; } = "";
}

public sealed class StageDef
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public List<string> Labs { get; set; } = new();
}

public sealed class ToolHintDef
{
    /// <summary>observe or calculator.</summary>
    public string Page { get; set; } = "";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
}

public sealed class LabGuideDef
{
    /// <summary>About how long the lab takes, downloads included, in minutes.</summary>
    public int Minutes { get; set; }
    /// <summary>hosted (a real hosted server), measured (your own GPU), predicted, simulated, or mixed.</summary>
    public string Realness { get; set; } = "measured";
    /// <summary>Where it runs, in a few words: "your GPU, vLLM", "build.nvidia.com", "CPU".</summary>
    public string Where { get; set; } = "";
    /// <summary>Map layer ids this lab works on.</summary>
    public List<string> Layers { get; set; } = new();
    /// <summary>A few words: "decode floor · batching · the knee".</summary>
    public string Teaches { get; set; } = "";
    /// <summary>What you'll be able to explain afterwards, one or two sentences.</summary>
    public string Outcome { get; set; } = "";
    public List<NeedDef> Needs { get; set; } = new();
    public List<PointerDef> Pointers { get; set; } = new();
    public List<RecallDef> Recall { get; set; } = new();
}

/// <summary>
/// Something a lab needs before it can run end to end. Kind "setup": a Setup check (Check = its id, such as uv,
/// aiperf, gpu or docker) must be green. Kind "step": a step of another lab (Lab, Step) must have run.
/// </summary>
public sealed class NeedDef
{
    public string Kind { get; set; } = "setup";
    public string? Check { get; set; }
    public string? Lab { get; set; }
    public string? Step { get; set; }
    /// <summary>Shown in the list: "vLLM installed (Lab 2, step 2)".</summary>
    public string Label { get; set; } = "";
    /// <summary>Why the lab needs it, on hover.</summary>
    public string Why { get; set; } = "";
}

/// <summary>A pointer to another page at the right moment of a lab: while a step runs, or after it ran.</summary>
public sealed class PointerDef
{
    public string Step { get; set; } = "";
    /// <summary>while (the step is running) or after (it has run).</summary>
    public string When { get; set; } = "while";
    /// <summary>observe or calculator.</summary>
    public string To { get; set; } = "observe";
    public string Text { get; set; } = "";
    /// <summary>Calculator only: a Values id giving the requests per second one copy held, handed to the Calculator.</summary>
    public string? Value { get; set; }
}

/// <summary>An explain-it-back question, answered before the report opens.</summary>
public sealed class RecallDef
{
    public string Id { get; set; } = "";
    public string Question { get; set; } = "";
    /// <summary>What a good answer covers, shown after you've written yours.</summary>
    public string Answer { get; set; } = "";
    /// <summary>Optional Values id: your measured number, shown beside the answer.</summary>
    public string? Value { get; set; }
    /// <summary>The unit of that number ("ms", "tok/s", "%"), shown after it.</summary>
    public string? Unit { get; set; }
}

public static class GuideLoader
{
    /// <summary>content/guide.json, or an empty guide when it's missing or broken (the app runs without it).</summary>
    public static GuideDef Load()
    {
        try
        {
            var f = Path.Combine(Paths.Content, "guide.json");
            if (File.Exists(f)) return Parse(File.ReadAllText(f));
        }
        catch (Exception e) { System.Diagnostics.Trace.WriteLine("guide.json: " + e.Message); }
        return new GuideDef();
    }

    /// <summary>Reads a guide. A JSON null where a list belongs reads as an empty list, so no page meets a null.</summary>
    public static GuideDef Parse(string json)
    {
        var g = JsonSerializer.Deserialize<GuideDef>(json, ContentLoader.Json) ?? new GuideDef();
        g.Intro ??= "";
        g.Method = (g.Method ?? new()).Where(m => m != null).ToList();
        foreach (var m in g.Method) { m.Title ??= ""; m.Text ??= ""; }
        g.Layers = (g.Layers ?? new()).Where(l => l != null).ToList();
        foreach (var l in g.Layers) { l.Id ??= ""; l.Name ??= ""; l.Desc ??= ""; }
        g.Tools = (g.Tools ?? new()).Where(t => t != null).ToList();
        foreach (var t in g.Tools) { t.Page ??= ""; t.Title ??= ""; t.Text ??= ""; }
        g.Stages = (g.Stages ?? new()).Where(s => s != null).ToList();
        foreach (var s in g.Stages)
        {
            s.Id ??= ""; s.Title ??= ""; s.Summary ??= "";
            s.Labs = (s.Labs ?? new()).Where(id => id != null).ToList();
        }
        g.Labs = (g.Labs ?? new()).Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => kv.Value);
        foreach (var l in g.Labs.Values)
        {
            l.Layers = (l.Layers ?? new()).Where(x => x != null).ToList();
            l.Needs = (l.Needs ?? new()).Where(x => x != null).ToList();
            l.Pointers = (l.Pointers ?? new()).Where(x => x != null).ToList();
            l.Recall = (l.Recall ?? new()).Where(x => x != null).ToList();
            l.Outcome ??= ""; l.Teaches ??= ""; l.Where ??= ""; l.Realness ??= "";
            foreach (var n in l.Needs) { n.Kind ??= ""; n.Label ??= ""; n.Why ??= ""; }
            foreach (var p in l.Pointers) { p.Step ??= ""; p.When ??= ""; p.To ??= ""; p.Text ??= ""; }
            foreach (var r in l.Recall) { r.Id ??= ""; r.Question ??= ""; r.Answer ??= ""; }
        }
        return g;
    }
}
