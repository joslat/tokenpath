namespace InferenceLabs.Observatory.Simulation;

/// <summary>How the router in front of several replicas picks one for a request.</summary>
public enum SimRouting
{
    /// <summary>A plain load balancer: each request goes to the next replica in turn, whatever its cache holds.</summary>
    RoundRobin,
    /// <summary>
    /// KV-aware, like Dynamo's router: to the replica whose prefix cache holds the longest start of the prompt (the
    /// least loaded one on a tie), unless that replica already holds far more requests than another.
    /// </summary>
    KvAware,
}

/// <summary>
/// The router in front of the simulated replicas. It reads each replica's block table, as Dynamo's router learns it
/// from the workers' KV events, and picks one replica per request. Lab 7 compares the two policies with Dynamo's
/// mocker; here they run on the simulator's own engines, so a difference in prefix hits comes from what each
/// replica's cache really holds, not from a script. Not thread-safe: <see cref="SimulatedBackend"/> calls it under
/// its lock.
/// </summary>
public sealed class SimRouter(SimRouting policy)
{
    /// <summary>
    /// KV-aware's guard: the replica with the longest cached match is passed over, for the least loaded one, when it
    /// holds more than this many requests beyond that one's. Without it, agents that share a prefix could all pile
    /// onto one replica while the other idles.
    /// </summary>
    public const int MaxImbalance = 4;

    int _next;

    public SimRouting Policy { get; } = policy;

    /// <summary>The settings' name: "round-robin" or "kv-aware" (scenarios and session files use it).</summary>
    public static string Name(SimRouting policy) => policy == SimRouting.KvAware ? "kv-aware" : "round-robin";

    /// <summary>The policy a name stands for, or null for a name that isn't one.</summary>
    public static SimRouting? Parse(string? name) => name switch
    {
        "round-robin" => SimRouting.RoundRobin,
        "kv-aware" => SimRouting.KvAware,
        _ => null,
    };

    /// <summary>The replica (an index into <paramref name="replicas"/>) that gets a prompt with these block hashes.</summary>
    public int Pick(IReadOnlyList<SimEngine> replicas, ulong[] blockHashes)
    {
        if (replicas.Count <= 1) return 0;
        if (Policy == SimRouting.RoundRobin)
        {
            int turn = _next;
            _next = (_next + 1) % replicas.Count;
            return turn;
        }
        int best = 0, bestMatch = -1, least = 0;
        for (int i = 0; i < replicas.Count; i++)
        {
            int match = replicas[i].CachedPrefixBlocks(blockHashes), load = replicas[i].Load;
            if (match > bestMatch || (match == bestMatch && load < replicas[best].Load)) { best = i; bestMatch = match; }
            if (load < replicas[least].Load) least = i;
        }
        return replicas[best].Load - replicas[least].Load > MaxImbalance ? least : best;
    }
}
