using InferenceLabs.Observatory.Model;

namespace InferenceLabs.Observatory.Replay;

/// <summary>
/// One input to the hub, as a session file stores it. <see cref="T"/> is in hub seconds: absolute while the hub hands
/// it to the recorder, relative to the start of the recording once written (and when read back).
/// </summary>
public abstract record SessionEvent(double T);

public sealed record ServerEvent(double T, ServerInfo Server) : SessionEvent(T);
/// <summary>A GPU sample (its own At is a hub time too), or null when a mode switch cleared it.</summary>
public sealed record GpuEvent(double T, GpuSample? Sample) : SessionEvent(T);
public sealed record GpuStatusEvent(double T, string Text) : SessionEvent(T);
public sealed record DriverEvent(double T, string? Version) : SessionEvent(T);
public sealed record ToolPauseEvent(double T, TimeSpan Pause) : SessionEvent(T);
/// <summary>A metrics snapshot (its At is a hub time) and the external load the hub derived from it.</summary>
public sealed record MetricsEvent(double T, MetricsSnapshot Snapshot, ExternalLoad External) : SessionEvent(T);
public sealed record MetricsMissingEvent(double T) : SessionEvent(T);
/// <summary>A reading from AIPerf (its own At is a hub time too), or null when its run ended.</summary>
public sealed record AiperfEvent(double T, AiperfSnapshot? Snapshot) : SessionEvent(T);
public sealed record SeriesResetEvent(double T) : SessionEvent(T);
public sealed record BatchStartEvent(double T, int Agents) : SessionEvent(T);
public sealed record BatchEndEvent(double T) : SessionEvent(T);
/// <summary>An agent sent a chat request. <see cref="Id"/> is the recording hub's id: a replay maps it to a new one.</summary>
public sealed record CallStartEvent(double T, long Id, int Agent, AgentStep Step, int PromptTokens, int MaxTokens) : SessionEvent(T);
public sealed record TokensEvent(double T, long Id, string Text, int Count) : SessionEvent(T);
public sealed record CallEndEvent(double T, long Id, Usage? Usage, string Text) : SessionEvent(T);
public sealed record CallFailEvent(double T, long Id, string Error, bool Cancelled) : SessionEvent(T);
/// <summary>The router sent call <see cref="Id"/> to replica <see cref="Replica"/> (0-based): only with two replicas.</summary>
public sealed record RouteEvent(double T, long Id, int Replica) : SessionEvent(T);
public sealed record ToolStartEvent(double T, int Agent) : SessionEvent(T);
public sealed record ToolEndEvent(double T, int Agent, string Result) : SessionEvent(T);
public sealed record AgentEndEvent(double T, int Agent, LaneStatus Status, string? Error) : SessionEvent(T);

/// <summary>A session a picker can offer: the bundled sample, a bundled story (a recording with its own narration), or
/// one of the user's recordings.</summary>
public sealed record SessionListing(string Path, SessionHeader Header, bool Bundled, string? Story = null)
{
    public string Label => Story is { } s ? $"Story · {s}" : (Bundled ? "Sample · " : "") + Header.Describe();
}
