using InferenceLabs.Observatory.Model;

namespace InferenceLabs.Observatory.Sources;

public sealed record ChatMessage(string Role, string Content);

/// <summary>A streaming chat request. <see cref="Tag"/> is free text for logs and the simulator.</summary>
public sealed record ChatRequest(string Model, IReadOnlyList<ChatMessage> Messages, int MaxTokens, string Tag = "")
{
    /// <summary>
    /// The page's id for this call (<see cref="ObservatoryHub.CallStarted(int, AgentStep, int, int)"/>), or 0.
    /// Never sent to a server: a simulator with two replicas uses it to say which one served the call.
    /// </summary>
    public long CallId { get; init; }
}

/// <summary>One thing that came back on a stream.</summary>
public abstract record StreamEvent;
/// <summary>Generated text (one SSE chunk: usually one token).</summary>
public sealed record ContentDelta(string Text, bool Reasoning = false) : StreamEvent;
/// <summary>The usage chunk (stream_options.include_usage).</summary>
public sealed record UsageReport(Usage Usage) : StreamEvent;
/// <summary>The choice finished ("stop", "length", "abort").</summary>
public sealed record Finished(string? Reason) : StreamEvent;

/// <summary>An OpenAI-compatible streaming chat endpoint: the real server, or the simulator.</summary>
public interface IChatBackend
{
    IAsyncEnumerable<StreamEvent> StreamAsync(ChatRequest request, CancellationToken ct);
}

/// <summary>Something that returns Prometheus text (an HTTP endpoint, or the simulator).</summary>
public interface IMetricsSource
{
    /// <summary>Returns the text and the path that served it, or null when there are no metrics.</summary>
    Task<(string Text, string Path)?> FetchAsync(CancellationToken ct);
}

/// <summary>Thrown when the server answers with an error.</summary>
public sealed class ChatBackendException(string message) : Exception(message);
