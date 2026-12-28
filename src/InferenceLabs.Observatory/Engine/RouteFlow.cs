using System.Numerics;

namespace InferenceLabs.Observatory.Engine;

/// <summary>Told when a particle reaches the end of its route.</summary>
public interface IArrivalSink
{
    /// <summary>Called once per particle, just before its slot is freed. Spawning from here is allowed.</summary>
    void OnParticleArrived(in Particle particle);
}

/// <summary>
/// Launches particles onto indexed <see cref="SampledRoute"/>s and moves them at a constant speed. Particles
/// launched together are jittered a little along the wire and sway slightly across it, so a burst reads as a
/// short string of particles rather than one blob. Every arrival is reported to an <see cref="IArrivalSink"/>.
/// </summary>
public sealed class RouteFlow
{
    const float SwayRate = 7f;        // radians per second

    readonly ParticlePool _pool;
    SampledRoute[] _routes = [];
    uint _noise = 0x6C8E9CF5u;        // xorshift state: the spread needs variety, not true randomness

    public RouteFlow(ParticlePool pool) => _pool = pool;

    /// <summary>When true nothing new is launched, and particles still in flight arrive on the next <see cref="Update"/>.</summary>
    public bool ReducedMotion { get; set; }

    /// <summary>How many routes are set.</summary>
    public int RouteCount => _routes.Length;

    /// <summary>The route at <paramref name="index"/>.</summary>
    public SampledRoute Route(int index) => _routes[index];

    /// <summary>
    /// Replaces the routes. Particles keep their route index and progress, so after a relayout they continue
    /// on the new geometry; one whose index no longer exists arrives on the next <see cref="Update"/>.
    /// </summary>
    public void SetRoutes(SampledRoute[] routes) => _routes = routes;

    /// <summary>Removes every particle without reporting arrivals.</summary>
    public void Clear() => _pool.Clear();

    /// <summary>
    /// Launches one particle on route <paramref name="route"/>. Returns false, launching nothing, under reduced
    /// motion, for an unknown route, or when the pool is full.
    /// </summary>
    /// <param name="speed">DIPs per second along the route.</param>
    /// <param name="size">Base size handed to the painters.</param>
    /// <param name="tag">The caller's id, given back in <see cref="IArrivalSink.OnParticleArrived"/>.</param>
    /// <param name="spread">Largest random shift along the wire, forward or back, in DIPs.</param>
    /// <param name="wobble">Amplitude of a sideways sway, in DIPs. Particles with the same tag sway in step, so one stream bends as a whole instead of zig-zagging.</param>
    /// <param name="startProgress">Where along the route (0..1) it starts, for particles that left part-way through a frame.</param>
    public bool Spawn(int route, ParticleKind kind, float speed, float size, long tag, float spread = 0f, float wobble = 0f, float startProgress = 0f)
    {
        if (ReducedMotion || (uint)route >= (uint)_routes.Length || !_pool.TryAdd(out int slot)) return false;
        var r = _routes[route];
        ref var p = ref _pool.Items[slot];
        p = new Particle
        {
            Kind = kind,
            Size = size,
            Tag = tag,
            Progress = MathUtil.Clamp01(startProgress + spread * (2f * NextUnit() - 1f) / MathF.Max(1f, r.TotalLength)),
            Route = route,
            Speed = speed,
            Sway = wobble,
            Phase = MathUtil.Hash01((uint)tag) * MathF.Tau,
        };
        Place(ref p, r);
        return true;
    }

    /// <summary>Advances every particle by <paramref name="dt"/> seconds and retires the ones that reach the end.</summary>
    public void Update(float dt, IArrivalSink sink)
    {
        var active = _pool.ActiveIndices;
        var items = _pool.Items;
        // From the end: removing swaps the last entry into the freed position, which is then already visited.
        for (int i = active.Length - 1; i >= 0; i--)
        {
            ref var p = ref items[active[i]];
            bool arrived = ReducedMotion || (uint)p.Route >= (uint)_routes.Length;
            if (!arrived)
            {
                var route = _routes[p.Route];
                p.Age += dt;
                p.Progress += p.Speed * dt / MathF.Max(1f, route.TotalLength);
                if (p.Progress >= 1f) { p.Progress = 1f; arrived = true; }
                Place(ref p, route);
            }
            if (!arrived) continue;
            sink.OnParticleArrived(in p);
            _pool.RemoveAt(i);
        }
    }

    static void Place(ref Particle p, SampledRoute route)
    {
        route.Sample(p.Progress, out var at, out var dir);
        float side = p.Sway * MathF.Sin(p.Phase + p.Age * SwayRate);
        p.Position = at + new Vector2(-dir.Y, dir.X) * side;
        p.Velocity = dir * p.Speed;
    }

    float NextUnit()
    {
        uint x = _noise;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _noise = x;
        return (x >> 8) * (1f / 16777216f);
    }
}
