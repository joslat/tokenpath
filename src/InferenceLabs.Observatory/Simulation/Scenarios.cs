using System.Text.Json;
using InferenceLabs.Observatory.Model;

namespace InferenceLabs.Observatory.Simulation;

/// <summary>
/// A scripted Simulated run of a classic situation: a change to the simulated card's settings, a number of agents,
/// and other traffic. <c>content/observe/scenarios.json</c> holds them, so adding one is adding an entry.
/// </summary>
public sealed record ObserveScenario
{
    public string Id { get; init; } = "";
    /// <summary>The menu's line.</summary>
    public string Title { get; init; } = "";
    /// <summary>What is changed, in one sentence: shown in the banner while it runs.</summary>
    public string Setup { get; init; } = "";
    /// <summary>What to watch: the scenario's opening card.</summary>
    public string Watch { get; init; } = "";
    /// <summary>The region the opening card points at (see <see cref="ObserveRegions"/>).</summary>
    public string Target { get; init; } = "TourEngine";
    public int Agents { get; init; } = 4;
    /// <summary>Requests another client keeps in flight while the agents run (closed loop, no shared prefix).</summary>
    public int OtherClient { get; init; }
    /// <summary>The other client's prompt and answer, in tokens (an AIPerf-like 600 and 150 by default).</summary>
    public int OtherClientPromptTokens { get; init; } = 600;
    /// <inheritdoc cref="OtherClientPromptTokens"/>
    public int OtherClientAnswerTokens { get; init; } = 150;
    /// <summary>One-shot requests another client sends all at once as the agents start (a burst: they don't come back).</summary>
    public int BurstRequests { get; init; }
    /// <summary>One request of this many prompt tokens from another client, sent just before the agents (0: none).</summary>
    public int LongPromptTokens { get; init; }
    public int LongPromptOutputTokens { get; init; } = 32;
    /// <summary>
    /// The agents run this many times in a row, with the same prompts each time, like agents that come back for another
    /// turn: what a replica's cache kept from the last run decides the next one's prefix hits.
    /// </summary>
    public int Rounds { get; init; } = 1;
    /// <summary>KV-cache capacity in tokens: each replica's, with two.</summary>
    public int? KvCapacityTokens { get; init; }
    public bool? PrefixCaching { get; init; }
    public int? MaxBatchedTokens { get; init; }
    public int? MaxNumSeqs { get; init; }
    /// <summary>1, or 2 engines behind a router. Null runs one engine, whatever the page's choice: a scenario's texts
    /// describe the engines it names, so one that names none is written for one.</summary>
    public int? Replicas { get; init; }
    /// <summary>The router's policy, with two replicas (null: the page's choice).</summary>
    public SimRouting? Routing { get; init; }

    /// <summary>The card's spec with this scenario's changes.</summary>
    public SimSpec Apply(SimSpec s) => s with
    {
        KvCapacityTokens = KvCapacityTokens ?? s.KvCapacityTokens,
        PrefixCaching = PrefixCaching ?? s.PrefixCaching,
        MaxBatchedTokens = MaxBatchedTokens ?? s.MaxBatchedTokens,
        MaxNumSeqs = MaxNumSeqs ?? s.MaxNumSeqs,
    };
}

public sealed class ScenarioException(string message) : Exception(message);

/// <summary>Reads and checks <c>scenarios.json</c>: a mistake names the scenario and the field.</summary>
public static class ScenarioFile
{
    static readonly JsonDocumentOptions Options = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    static readonly HashSet<string> Keys =
    [
        "id", "title", "setup", "watch", "target", "agents", "rounds", "otherClient", "otherClientPromptTokens", "otherClientAnswerTokens",
        "burstRequests", "longPromptTokens", "longPromptOutputTokens",
        "kvCapacityTokens", "prefixCaching", "maxBatchedTokens", "maxNumSeqs", "replicas", "routing",
    ];

    public static IReadOnlyList<ObserveScenario> Load(string path)
    {
        try { return Parse(File.ReadAllText(path)); }
        catch (ScenarioException e) { throw new ScenarioException($"{Path.GetFileName(path)}: {e.Message}"); }
    }

    public static IReadOnlyList<ObserveScenario> Parse(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, Options); }
        catch (JsonException e) { throw new ScenarioException($"not valid JSON ({e.Message})"); }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("scenarios", out var list) || list.ValueKind != JsonValueKind.Array)
                throw new ScenarioException("expected an object with a \"scenarios\" array");
            var all = new List<ObserveScenario>();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            int n = 0;
            foreach (var e in list.EnumerateArray())
            {
                n++;
                if (e.ValueKind != JsonValueKind.Object) throw new ScenarioException($"scenario {n} is not an object");
                string where = e.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? $"scenario \"{idEl.GetString()}\"" : $"scenario {n}";
                foreach (var p in e.EnumerateObject())
                    if (!p.Name.StartsWith('_') && !Keys.Contains(p.Name)) throw new ScenarioException($"{where}: unknown field \"{p.Name}\"");
                string Str(string k, bool required = true)
                {
                    if (e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s) return s;
                    if (required) throw new ScenarioException($"{where}: \"{k}\" is missing or empty");
                    return "";
                }
                int? Int(string k, int min, int max)
                {
                    if (!e.TryGetProperty(k, out var v)) return null;
                    if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out int i) || i < min || i > max)
                        throw new ScenarioException($"{where}: \"{k}\" must be a whole number from {min} to {max}");
                    return i;
                }
                bool? Bool(string k)
                {
                    if (!e.TryGetProperty(k, out var v)) return null;
                    return v.ValueKind switch
                    {
                        JsonValueKind.True => true,
                        JsonValueKind.False => false,
                        _ => throw new ScenarioException($"{where}: \"{k}\" must be true or false"),
                    };
                }
                SimRouting? routing = !e.TryGetProperty("routing", out var routingEl) ? null
                    : SimRouter.Parse(routingEl.ValueKind == JsonValueKind.String ? routingEl.GetString() : null)
                      ?? throw new ScenarioException($"{where}: \"routing\" must be \"round-robin\" or \"kv-aware\"");
                var s = new ObserveScenario
                {
                    Id = Str("id"),
                    Title = Str("title"),
                    Setup = Str("setup"),
                    Watch = Str("watch"),
                    Target = Str("target", required: false) is { Length: > 0 } t ? t : "TourEngine",
                    Agents = Int("agents", 1, 64) ?? 4,
                    Rounds = Int("rounds", 1, 10) ?? 1,
                    OtherClient = Int("otherClient", 0, 256) ?? 0,
                    OtherClientPromptTokens = Int("otherClientPromptTokens", 1, 100_000) ?? 600,
                    OtherClientAnswerTokens = Int("otherClientAnswerTokens", 1, 8192) ?? 150,
                    BurstRequests = Int("burstRequests", 0, 1024) ?? 0,
                    LongPromptTokens = Int("longPromptTokens", 0, 1_000_000) ?? 0,
                    LongPromptOutputTokens = Int("longPromptOutputTokens", 1, 4096) ?? 32,
                    KvCapacityTokens = Int("kvCapacityTokens", 256, 50_000_000),
                    PrefixCaching = Bool("prefixCaching"),
                    MaxBatchedTokens = Int("maxBatchedTokens", 16, 1_000_000),
                    MaxNumSeqs = Int("maxNumSeqs", 1, 4096),
                    Replicas = Int("replicas", 1, SimulatedBackend.MaxReplicas),
                    Routing = routing,
                };
                if (!ids.Add(s.Id)) throw new ScenarioException($"{where}: the id is used twice");
                // A policy picks between replicas: with one there is nothing to route.
                if (s.Routing is not null && s.Replicas != 2) throw new ScenarioException($"{where}: \"routing\" needs \"replicas\": 2");
                if (!ObserveRegions.All.Contains(s.Target)) throw new ScenarioException($"{where}: target \"{s.Target}\" is not a region of the page");
                all.Add(s);
            }
            return all;
        }
    }
}
