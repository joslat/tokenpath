using System.Numerics;

namespace InferenceLabs.Observatory.Engine;

/// <summary>What a particle stands for. The painters choose its look from this, and the scenes react to its arrival.</summary>
public enum ParticleKind : byte
{
    /// <summary>One of our agents' prompts on its way to the server.</summary>
    Request,
    /// <summary>A generated token on its way back to our agent.</summary>
    Token,
    /// <summary>A prompt from another client.</summary>
    ExternalRequest,
    /// <summary>A token streamed to another client.</summary>
    ExternalToken,
    /// <summary>GPU work: engine steps reading weights and KV cache.</summary>
    Kernel,
}

/// <summary>One particle on a route. <see cref="RouteFlow"/> moves it; the painters read the public fields.</summary>
public struct Particle
{
    /// <summary>Where to draw it, in DIPs.</summary>
    public Vector2 Position;
    /// <summary>Direction of travel times speed, in DIPs per second.</summary>
    public Vector2 Velocity;
    /// <summary>Fraction of the route covered: 0 at the start, 1 on arrival.</summary>
    public float Progress;
    /// <summary>Base size in DIPs; the painters scale their sprites from it.</summary>
    public float Size;
    /// <summary>What it stands for.</summary>
    public ParticleKind Kind;
    /// <summary>The spawner's own id (a request id, a lane index, or −1), handed back on arrival.</summary>
    public long Tag;

    // Motion state, owned by RouteFlow.
    internal int Route;
    internal float Speed;     // DIPs per second along the route
    internal float Sway;      // amplitude of the sideways oscillation
    internal float Phase;     // sway phase in radians, shared by particles with the same tag
    internal float Age;       // seconds since launch
}

/// <summary>
/// Fixed-capacity particle storage. A particle keeps its slot in <see cref="Items"/> for its whole life;
/// <see cref="ActiveIndices"/> lists the occupied slots, and freed slots go on a free list for reuse.
/// </summary>
public sealed class ParticlePool
{
    readonly Particle[] _items;
    readonly int[] _active;    // occupied slot indices, packed at the front
    readonly int[] _free;      // stack of unoccupied slot indices
    int _activeCount, _freeCount;

    public ParticlePool(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _items = new Particle[capacity];
        _active = new int[capacity];
        _free = new int[capacity];
        for (int i = 0; i < capacity; i++) _free[i] = capacity - 1 - i;   // slot 0 is handed out first
        _freeCount = capacity;
    }

    /// <summary>All slots, live or not; index it with the values from <see cref="ActiveIndices"/>.</summary>
    public Particle[] Items => _items;

    /// <summary>The slots that hold live particles, in no particular order.</summary>
    public ReadOnlySpan<int> ActiveIndices => _active.AsSpan(0, _activeCount);

    /// <summary>How many particles are live.</summary>
    public int ActiveCount => _activeCount;

    /// <summary>Takes a free slot, or returns false when the pool is full.</summary>
    internal bool TryAdd(out int slot)
    {
        if (_freeCount == 0) { slot = -1; return false; }
        slot = _free[--_freeCount];
        _active[_activeCount++] = slot;
        return true;
    }

    /// <summary>
    /// Frees the slot listed at <paramref name="position"/> in <see cref="ActiveIndices"/>. The last entry moves
    /// into its place, so walk the list from the end when removing while iterating.
    /// </summary>
    internal void RemoveAt(int position)
    {
        _free[_freeCount++] = _active[position];
        _active[position] = _active[--_activeCount];
    }

    /// <summary>Frees every slot.</summary>
    internal void Clear()
    {
        for (int i = 0; i < _activeCount; i++) _free[_freeCount++] = _active[i];
        _activeCount = 0;
    }
}
