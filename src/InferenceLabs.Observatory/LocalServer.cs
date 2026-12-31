namespace InferenceLabs.Observatory;

/// <summary>Where the local server is, as far as the host can tell.</summary>
public enum LocalServerState
{
    /// <summary>Not checked yet, or the check is running.</summary>
    Checking,
    /// <summary>The server software isn't installed: <see cref="ILocalServer.Install"/> installs it.</summary>
    NotInstalled,
    /// <summary>Installed, but the model isn't downloaded: <see cref="ILocalServer.Download"/> fetches it.</summary>
    ModelMissing,
    Installing,
    Downloading,
    /// <summary>Ready to start.</summary>
    Stopped,
    /// <summary>Started, loading the model; not answering yet.</summary>
    Starting,
    /// <summary>Answering at <see cref="ILocalServer.Endpoint"/>.</summary>
    Ready,
    /// <summary>Another server of the host (another lab's) is running: connect to it rather than start a second one.</summary>
    OtherRunning,
    /// <summary>The last install, download or start failed: <see cref="ILocalServer.Detail"/> says why.</summary>
    Failed,
}

/// <summary>Where one step on the way to a live server stands.</summary>
public enum SetupState
{
    /// <summary>Not reached yet: an earlier step comes first.</summary>
    Waiting,
    Checking,
    /// <summary>Needs you: <see cref="SetupStep.Action"/> or <see cref="SetupStep.Fix"/> says how.</summary>
    ToDo,
    /// <summary>A lab step is running for it now.</summary>
    Running,
    Done,
    /// <summary>Works, but something slows it down or may cause trouble.</summary>
    Warning,
    /// <summary>Failed or blocked: <see cref="SetupStep.Detail"/> says why.</summary>
    Problem,
}

/// <param name="Id">Stable id, passed back to <see cref="ILocalServer.Act"/>.</param>
/// <param name="Title">One or two words: "WSL", "GPU", "vLLM".</param>
/// <param name="Detail">What was found, or what is wrong and why it matters.</param>
public sealed record SetupStep(string Id, string Title, SetupState State, string Detail)
{
    /// <summary>A button that does it here ("Install vLLM"), or null.</summary>
    public string? Action { get; init; }
    /// <summary>A command for you to run yourself (it changes your system, so the app doesn't), or null.</summary>
    public string? Fix { get; init; }
    /// <summary>Where <see cref="Fix"/> runs: "a Windows terminal", "an Ubuntu terminal" or null (any terminal).</summary>
    public string? FixWhere { get; init; }
}

/// <summary>
/// Lets the Observe page install, start and stop a local inference server (in Tokenpath: vLLM in WSL, through
/// the same lab steps Labs 2 and 5 use). Observe reads <see cref="State"/> and <see cref="Detail"/> a few times a
/// second on the UI thread, so both must be cheap.
/// </summary>
public interface ILocalServer
{
    /// <summary>What would run, in a few words: "vLLM 0.19.1 · Qwen/Qwen3-0.6B · port 8000".</summary>
    string Name { get; }
    /// <summary>Where it answers once ready, e.g. http://127.0.0.1:8000.</summary>
    string Endpoint { get; }
    LocalServerState State { get; }
    /// <summary>One line on what is happening or what went wrong (the latest output line while it runs).</summary>
    string Detail { get; }
    /// <summary>Look again: installed? model downloaded? already running?</summary>
    Task CheckAsync();
    void Install();
    void Download();
    void Start();
    Task StopAsync();
    /// <summary>Open the place where the full output is (the lab step).</summary>
    void ShowOutput();

    /// <summary>Every step on the way to a live server, in order: WSL, the GPU, the tools, the model, the server.</summary>
    IReadOnlyList<SetupStep> Steps { get; }
    /// <summary>The last lines of the lab step running now (or of the one that just failed), oldest first.</summary>
    IReadOnlyList<string> RecentLines { get; }
    /// <summary>Do <see cref="SetupStep.Action"/> for the step with this id.</summary>
    void Act(string stepId);
}
