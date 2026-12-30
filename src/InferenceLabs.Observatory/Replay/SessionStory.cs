using System.Text.Json;
using InferenceLabs.Observatory.Narration;

namespace InferenceLabs.Observatory.Replay;

/// <summary>
/// A recorded scenario: a session file with its own narration, in <c>&lt;session&gt;.story.json</c> beside it. Its cues
/// use narration.json's format and fire on the same values and events, so they can point at what happened in that one
/// run ("the other client's prompt", "the agents' first token"). With <see cref="General"/> the usual cues play too,
/// after the story's own.
/// <code>{ "title": "One long prompt on a real RTX 3070", "about": "Recorded live: …", "general": true, "cues": [ … ] }</code>
/// </summary>
public sealed record SessionStory(string Title, string About, bool General, NarrationScript Script)
{
    static readonly JsonDocumentOptions Options = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
    static readonly HashSet<string> Keys = ["title", "about", "general", "cues"];

    /// <summary>The story file a session would have: <c>long-prompt.jsonl</c> → <c>long-prompt.story.json</c>.</summary>
    public static string PathFor(string sessionPath) =>
        Path.Combine(Path.GetDirectoryName(sessionPath) ?? "", Path.GetFileNameWithoutExtension(sessionPath) + ".story.json");

    /// <summary>The session's story, or null when it has none. A story that doesn't parse throws <see cref="NarrationException"/>.</summary>
    public static SessionStory? For(string sessionPath)
    {
        string path = PathFor(sessionPath);
        if (!File.Exists(path)) return null;
        try { return Parse(File.ReadAllText(path)); }
        catch (NarrationException e) { throw new NarrationException($"{Path.GetFileName(path)}: {e.Message}"); }
    }

    public static SessionStory Parse(string json)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, Options); }
        catch (JsonException e) { throw new NarrationException($"not valid JSON ({e.Message})"); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new NarrationException("expected an object with a title and cues");
            foreach (var p in root.EnumerateObject())
                if (!p.Name.StartsWith('_') && !Keys.Contains(p.Name))
                    throw new NarrationException($"unknown key \"{p.Name}\" (keys: {string.Join(", ", Keys)})");
            string title = root.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() is { Length: > 0 } s
                ? s : throw new NarrationException("no \"title\"");
            string about = root.TryGetProperty("about", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() ?? "" : "";
            bool general = !root.TryGetProperty("general", out var g) || g.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                _ => throw new NarrationException("\"general\" must be true or false"),
            };
            return new SessionStory(title, about, general, NarrationScript.Parse(json));
        }
    }

    /// <summary>The cues a replay of this session plays: the story's, then (with <see cref="General"/>) the usual ones.</summary>
    public NarrationScript ScriptWith(NarrationScript? usual) =>
        General && usual is not null ? NarrationScript.Combine(Script, usual) : Script;
}
