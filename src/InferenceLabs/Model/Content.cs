using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace InferenceLabs;

public sealed class TermDef
{
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
}

public sealed class BubbleRule
{
    public string? Id { get; set; }
    public string Pattern { get; set; } = "";
    public string Kind { get; set; } = "info";
    public string Title { get; set; } = "";
    public string Text { get; set; } = "";
    public bool Once { get; set; } = true;

    Regex? _rx;
    [JsonIgnore] public Regex Rx => _rx ??= new Regex(Pattern, RegexOptions.CultureInvariant | RegexOptions.Compiled);
}

public sealed class Glossary
{
    public Dictionary<string, TermDef> Terms { get; set; } = new();
    public Dictionary<string, string> Flags { get; set; } = new();
    public Dictionary<string, string> Words { get; set; } = new();
    public List<BubbleRule> Bubbles { get; set; } = new();

    public TermDef? Term(string key) => Terms.TryGetValue(key, out var t) ? t : null;

    internal void Normalise() => Terms = new Dictionary<string, TermDef>(Terms, StringComparer.OrdinalIgnoreCase);
}

public sealed class ParamDef
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Default { get; set; } = "";
    public string Help { get; set; } = "";
    /// <summary>The card's value this parameter takes when you haven't typed one: "busBits", "bandwidthGbs" or "memoryGb".</summary>
    public string? Gpu { get; set; }
}

public sealed class StepDef
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>setup | local | service | hosted | keys</summary>
    public string Kind { get; set; } = "local";
    /// <summary>Id of a service step that must be running and ready (e.g. "mock"); other values only describe the step.</summary>
    public string? Target { get; set; }
    /// <summary>Steps in the same group can't run at the same time (e.g. "gpu": one model in memory).</summary>
    public string? Group { get; set; }
    public bool Optional { get; set; }
    /// <summary>Where the step's requests go, for the token count: hosted, local (your GPU) or mock (simulated). Default: from Kind and Target.</summary>
    public string? Where { get; set; }
    public string Explain { get; set; } = "";
    public string Watch { get; set; } = "";
    public string After { get; set; } = "";
    public string Command { get; set; } = "";
    public int Requests { get; set; }
    public bool Aiperf { get; set; }
    public string? ReadyPattern { get; set; }
    public string? RecommendAfterStep { get; set; }
    public int RecommendAfterMinutes { get; set; }
    public Dictionary<string, string> Annotations { get; set; } = new();
    public List<BubbleRule> Bubbles { get; set; } = new();
    /// <summary>Ids of global bubble rules (glossary.json) that this step mutes, e.g. a traceback the step explains itself.</summary>
    public List<string> Suppress { get; set; } = new();
    /// <summary>Web pages the step points to, shown as buttons under its explanation (a model's page, a download).</summary>
    public List<LinkDef> Links { get; set; } = new();

    public bool IsHosted => Kind == "hosted";
}

/// <summary>
/// A button that opens a web page. The URL may name parameters ({{model}}) in its path, never in its host, and must
/// be https: <see cref="LinkDef.Resolve"/> refuses anything else.
/// </summary>
public sealed class LinkDef
{
    public string Label { get; set; } = "";
    public string Url { get; set; } = "";

    /// <summary>The URL with its parameters filled, or null when it isn't an https URL on the host the lab wrote, or a
    /// parameter in it wasn't filled.</summary>
    public string? Resolve(Func<string, string> fill)
    {
        // The host as written, with any parameter standing as "x": a parameter that tried to change the host fails
        // the comparison below.
        if (!Uri.TryCreate(Regex.Replace(Url, @"\{\{[\w.]+\}\}", "x"), UriKind.Absolute, out var written)
            || written.Scheme != Uri.UriSchemeHttps)
            return null;
        var filled = fill(Url).Trim();
        if (filled.Contains("{{")) return null;   // a parameter the lab doesn't have: the address isn't finished
        return Uri.TryCreate(filled, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
               && string.Equals(u.Host, written.Host, StringComparison.OrdinalIgnoreCase) ? u.AbsoluteUri : null;
    }
}

public sealed class SectionDef
{
    public string Title { get; set; } = "";
    public string Intro { get; set; } = "";
    public List<StepDef> Steps { get; set; } = new();

    // A station (labs with a Stack): the layers it touches and what it teaches around its steps. All optional.
    /// <summary>Ids of the lab's Stack layers this station works on. A section with layers is shown as a station.</summary>
    public List<string> Layers { get; set; } = new();
    public TermDef? Fundamental { get; set; }
    /// <summary>Illustrative output: what a run on this kind of machine prints.</summary>
    public string See { get; set; } = "";
    public string Highlight { get; set; } = "";
    public string Fix { get; set; } = "";
    public QuizDef? Quiz { get; set; }
    /// <summary>The same station as a prompt for an IDE agent.</summary>
    public string Prompt { get; set; } = "";
    /// <summary>A built-in panel shown after the steps: "curve" (the lab's Curve).</summary>
    public string? Panel { get; set; }

    [JsonIgnore] public bool IsStation => Layers.Count > 0;
}

public sealed class QuizDef
{
    public string Q { get; set; } = "";
    public string A { get; set; } = "";
}

/// <summary>One layer of a lab's stack diagram, top to bottom.</summary>
public sealed class LayerDef
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Desc { get; set; } = "";
}

/// <summary>The throughput–latency curve panel: which sweep step to read, and which parameters hold the targets.</summary>
public sealed class CurveDef
{
    public string Step { get; set; } = "";
    public string ItlSlo { get; set; } = "";
    public string TtftSlo { get; set; } = "";
}

public sealed class PredictionDef
{
    public string Id { get; set; } = "";
    public string Step { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>metric.stat in profile_export_aiperf.json, e.g. time_to_first_token.p50</summary>
    public string Metric { get; set; } = "";
    public string Unit { get; set; } = "";
    public string Hint { get; set; } = "";
}

public sealed class LabDef
{
    public string Id { get; set; } = "";
    public int Number { get; set; }
    public string Status { get; set; } = "ready";
    public string Title { get; set; } = "";
    public List<string> Tags { get; set; } = new();
    public string Why { get; set; } = "";
    public int RateLimitRpm { get; set; } = 40;
    public List<ParamDef> Params { get; set; } = new();
    public List<SectionDef> Sections { get; set; } = new();
    public List<PredictionDef> Predictions { get; set; } = new();
    public List<string> CannotConclude { get; set; } = new();
    /// <summary>Named values for the generic report: a measurement, a parameter, or arithmetic on other values.</summary>
    public Dictionary<string, ValueDef> Values { get; set; } = new();
    /// <summary>Report sections, in order. Labs without any use their own code (Lab 1, Lab 2).</summary>
    public List<ReportBlock> Report { get; set; } = new();
    /// <summary>"Say it in one sentence", with {=value} or {=value:format} filled from Values.</summary>
    public string Say { get; set; } = "";
    /// <summary>The layers the stations light up, top to bottom. A lab with a stack is shown as stations.</summary>
    public List<LayerDef> Stack { get; set; } = new();
    /// <summary>A prompt that turns an IDE agent into a coach for the whole lab.</summary>
    public string Coach { get; set; } = "";
    public CurveDef? Curve { get; set; }

    [JsonIgnore] public bool HasStations => Stack.Count > 0 && Sections.Any(s => s.IsStation);
    [JsonIgnore] public IEnumerable<StepDef> AllSteps => Sections.SelectMany(s => s.Steps);
    [JsonIgnore] public bool IsReady => Status == "ready";
    public StepDef? Step(string id) => AllSteps.FirstOrDefault(s => s.Id == id);
}

/// <summary>
/// One named value. Exactly one of: Step + Metric (a measurement, LabContext.Measure syntax), Step + Text (a string
/// captured by "out:regex" or "file:glob:regex"), Param, Const, or Op ("ratio" a÷b, "pct" (a−b)÷b×100, "diff" a−b,
/// "sum" a+b, "mul" a×b) over two other values A and B; "lt" and "ge" compare A with B and give the text Then or Else.
/// </summary>
public sealed class ValueDef
{
    public string? Step { get; set; }
    public string? Metric { get; set; }
    public string? Text { get; set; }
    public string? Param { get; set; }
    public double? Const { get; set; }
    public string? Op { get; set; }
    public string? A { get; set; }
    public string? B { get; set; }
    /// <summary>For Op "lt" (A &lt; B) and "ge" (A ≥ B): the text to use when the test holds, and when it doesn't. Both are
    /// report templates ({=name}, {{param}}), so a sentence can follow what was measured instead of asserting it.</summary>
    public string? Then { get; set; }
    public string? Else { get; set; }
}

public sealed class ReportTile
{
    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
    public string Unit { get; set; } = "";
    public string Fmt { get; set; } = "";
    public string Sub { get; set; } = "";
}

public sealed class ReportRow
{
    public string Label { get; set; } = "";
    public string Step { get; set; } = "";
    /// <summary>For "csv" blocks: a file glob in the step's run folder ("**/agg/pareto.csv").</summary>
    public string? File { get; set; }
    /// <summary>For "compare" blocks: replaces {key} in each column's metric or text, so several rows can read one
    /// step's output, one line each ("result {key}: ttft ([\d.]+)").</summary>
    public string? Key { get; set; }
}

public sealed class ReportCol
{
    public string Label { get; set; } = "";
    /// <summary>A metric of the row's step (Measure syntax), or…</summary>
    public string? Metric { get; set; }
    /// <summary>…a captured string ("out:regex").</summary>
    public string? Text { get; set; }
    public string Unit { get; set; } = "";
    public string Fmt { get; set; } = "";
}

public sealed class ReportChart
{
    public string Title { get; set; } = "";
    public string Metric { get; set; } = "";
    public string Y { get; set; } = "";
    /// <summary>A parameter id (or number) drawn as a dashed target line.</summary>
    public string? Target { get; set; }
    public string TargetLabel { get; set; } = "target";
}

/// <summary>One number in a shared lab result: a key in the saved file, the named value it comes from, and how the
/// report and the community table show it.</summary>
public sealed class ShareField
{
    /// <summary>The key in the file: camelCase letters and digits ("kvTokens").</summary>
    public string Key { get; set; } = "";
    /// <summary>A name in the lab's Values.</summary>
    public string Value { get; set; } = "";
    public string Label { get; set; } = "";
    public string Unit { get; set; } = "";
    public string Fmt { get; set; } = "";
    /// <summary>The result can be shared without it (a step that may be skipped).</summary>
    public bool Optional { get; set; }
    /// <summary>Shown as a column of the community table (tools/community/make_table.py); false keeps it in the file only.</summary>
    public bool Column { get; set; } = true;
}

/// <summary>A "share" block: what a lab's result for community/results holds, beyond the card, driver and engine.</summary>
public sealed class ReportShare
{
    /// <summary>The parameter that names the served model.</summary>
    public string Model { get; set; } = "model";
    /// <summary>The step whose output says vLLM's version ("vLLM 0.19.1").</summary>
    public string EngineStep { get; set; } = "check";
    /// <summary>The conditions the numbers depend on (parameters, as named values): all required.</summary>
    public List<ShareField> Settings { get; set; } = new();
    /// <summary>The measured numbers.</summary>
    public List<ShareField> Results { get; set; } = new();
    /// <summary>The server step whose run the model is read at (the Model parameter as it was then); null: the first
    /// measured step's run.</summary>
    public string? Server { get; set; }
    /// <summary>
    /// Which server step each measured step must have run against, when the lab starts more than one: the last of
    /// these servers (or Rivals) ready before the step's latest run must be this one. Lab 5's sweep counts only against
    /// vLLM, not NIM; Lab 3's cached numbers only against the server with the cache on. Steps not named here (a GPU
    /// reading before any server) aren't checked.
    /// </summary>
    public Dictionary<string, string> Served { get; set; } = new();
    /// <summary>Other servers that could have answered a step instead (Lab 5's NIM).</summary>
    public List<string> Rivals { get; set; } = new();
    /// <summary>The line above the buttons, a report template ({=name}).</summary>
    public string Summary { get; set; } = "";
}

/// <summary>
/// A report section. Type "tiles" (Tiles), "compare" (Rows × Cols, plus a bar chart of Bar), "sweeps" (Series of
/// concurrency sweeps: Charts and a table of Cols per level, with Ratio between the first two series), "csv" (Series
/// of CSV files from the steps' runs, column X against column Y), "share" (Share: the card's result for
/// community/results) or "text" (Text).
/// </summary>
public sealed class ReportBlock
{
    public string Type { get; set; } = "tiles";
    public string Title { get; set; } = "";
    public string Sub { get; set; } = "";
    public string Text { get; set; } = "";
    public List<ReportTile> Tiles { get; set; } = new();
    public List<ReportRow> Rows { get; set; } = new();
    public List<ReportCol> Cols { get; set; } = new();
    public ReportCol? Bar { get; set; }
    public List<ReportRow> Series { get; set; } = new();
    public List<ReportChart> Charts { get; set; } = new();
    /// <summary>Sweeps: a column per level with the first series' value ÷ the second's ("Speed-up").</summary>
    public ReportCol? Ratio { get; set; }
    /// <summary>"csv" blocks: the columns plotted from each series' CSV file, and the axis titles.</summary>
    public string X { get; set; } = "";
    public string Y { get; set; } = "";
    public string XTitle { get; set; } = "";
    public string YTitle { get; set; } = "";
    public ReportShare? Share { get; set; }
}

sealed class CatalogEntry
{
    public int Number { get; set; }
    public string Id { get; set; } = "";
    public string? File { get; set; }
    public string? Status { get; set; }
    public string? Title { get; set; }
    public List<string>? Tags { get; set; }
    public string? Why { get; set; }
}

sealed class Catalog
{
    public List<CatalogEntry> Labs { get; set; } = new();
}

public static class ContentLoader
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static Glossary LoadGlossary()
    {
        var g = JsonSerializer.Deserialize<Glossary>(File.ReadAllText(Path.Combine(Paths.Content, "glossary.json")), Json) ?? new Glossary();
        g.Normalise();
        return g;
    }

    public static List<LabDef> LoadLabs()
    {
        var dir = Path.Combine(Paths.Content, "labs");
        var cat = JsonSerializer.Deserialize<Catalog>(File.ReadAllText(Path.Combine(dir, "catalog.json")), Json) ?? new Catalog();
        var labs = new List<LabDef>();
        foreach (var e in cat.Labs.OrderBy(e => e.Number))
        {
            if (e.File is { Length: > 0 } f && File.Exists(Path.Combine(dir, f)))
            {
                var lab = JsonSerializer.Deserialize<LabDef>(File.ReadAllText(Path.Combine(dir, f)), Json);
                if (lab != null) { labs.Add(lab); continue; }
            }
            labs.Add(new LabDef
            {
                Id = e.Id,
                Number = e.Number,
                Status = e.Status ?? "planned",
                Title = e.Title ?? e.Id,
                Tags = e.Tags ?? new(),
                Why = e.Why ?? "",
            });
        }
        return labs;
    }
}
