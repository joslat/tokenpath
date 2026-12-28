using System.Text;
using System.Text.Json;
using InferenceLabs.Observatory.Model;

namespace InferenceLabs.Observatory.Sources;

/// <summary>
/// Server-sent events, line by line: "data:" lines accumulate until a blank line ends the event.
/// Comments (":"), "event:", "id:" and "retry:" lines are ignored. "[DONE]" is reported as <see cref="IsDone"/>.
/// </summary>
public sealed class SseParser
{
    readonly StringBuilder _data = new();
    bool _hasData;

    public bool IsDone { get; private set; }

    /// <summary>Feed one line (without its newline). Returns the event's data when the line completes an event.</summary>
    public string? Feed(string line)
    {
        if (line.Length == 0) return Dispatch();
        if (line[0] == ':') return null;
        int colon = line.IndexOf(':');
        string field = colon < 0 ? line : line[..colon];
        if (field != "data") return null;
        string value = colon < 0 ? "" : line[(colon + 1)..];
        if (value.StartsWith(' ')) value = value[1..];
        if (_hasData) _data.Append('\n');
        _data.Append(value);
        _hasData = true;
        return null;
    }

    /// <summary>End of stream: a last event without its blank line still counts.</summary>
    public string? Flush() => Dispatch();

    string? Dispatch()
    {
        if (!_hasData) return null;
        string data = _data.ToString();
        _data.Clear();
        _hasData = false;
        if (data.Trim() == "[DONE]") { IsDone = true; return null; }
        return data;
    }
}

/// <summary>One parsed chat.completion.chunk.</summary>
public readonly record struct ChatChunk(string? Content, string? Reasoning, string? FinishReason, Usage? Usage, string? Error);

public static class ChatChunkParser
{
    /// <summary>Parse an OpenAI-compatible streaming chunk. Unknown shapes give an empty chunk, never an exception.</summary>
    public static ChatChunk Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return default;
            string? error = null;
            if (root.TryGetProperty("error", out var err))
                error = err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var m) ? m.GetString() : err.ToString();
            string? content = null, reasoning = null, finish = null;
            if (root.TryGetProperty("choices", out var choices) && choices.ValueKind == JsonValueKind.Array && choices.GetArrayLength() > 0)
            {
                var c0 = choices[0];
                if (c0.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
                {
                    if (delta.TryGetProperty("content", out var ct) && ct.ValueKind == JsonValueKind.String) content = ct.GetString();
                    if (delta.TryGetProperty("reasoning_content", out var rc) && rc.ValueKind == JsonValueKind.String) reasoning = rc.GetString();
                    else if (delta.TryGetProperty("reasoning", out var r2) && r2.ValueKind == JsonValueKind.String) reasoning = r2.GetString();
                }
                else if (c0.TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.String) content = tx.GetString();
                if (c0.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String) finish = fr.GetString();
            }
            Usage? usage = null;
            if (root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
            {
                int Int(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
                int? cached = null;
                if (u.TryGetProperty("prompt_tokens_details", out var d) && d.ValueKind == JsonValueKind.Object
                    && d.TryGetProperty("cached_tokens", out var cv) && cv.ValueKind == JsonValueKind.Number)
                    cached = cv.GetInt32();
                usage = new Usage(Int(u, "prompt_tokens"), Int(u, "completion_tokens"), cached);
            }
            return new ChatChunk(content, reasoning, finish, usage, error);
        }
        catch (JsonException)
        {
            return default;
        }
    }
}
