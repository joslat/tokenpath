using System.Diagnostics;

namespace InferenceLabs.Observatory.Model;

/// <summary>
/// The hub's clock: seconds that run at <see cref="Speed"/> times the wall clock, and stand still while
/// <see cref="Paused"/>. Live and Simulated always run at 1 (real time). A replay slows it down (0.25 = a quarter of
/// the recorded pace) or pauses it, so every span, duration and age the page shows is still in recorded seconds while
/// things happen more slowly on screen. Changing the speed or pausing never makes the clock jump. Thread-safe.
/// </summary>
public sealed class HubClock
{
    public const double MinSpeed = 0.05, MaxSpeed = 8;

    sealed record State(double BaseHub, double BaseWall, double Speed, bool Paused)
    {
        public double Rate => Paused ? 0 : Speed;
    }

    readonly Func<double> _wall;
    readonly Lock _lock = new();
    volatile State _s;

    public HubClock() : this(null) { }

    /// <param name="wallSeconds">The wall clock, in seconds (tests pass their own); null = a <see cref="Stopwatch"/>.</param>
    public HubClock(Func<double>? wallSeconds)
    {
        if (wallSeconds is null)
        {
            var sw = Stopwatch.StartNew();
            _wall = () => sw.Elapsed.TotalSeconds;
        }
        else _wall = wallSeconds;
        _s = new State(0, _wall(), 1, false);
    }

    /// <summary>Hub seconds since the clock was made (at the speeds it ran at).</summary>
    public double Now
    {
        get
        {
            var s = _s;
            return s.BaseHub + (_wall() - s.BaseWall) * s.Rate;
        }
    }

    /// <summary>Hub seconds per wall second while running: 1 = real time (the default), 0.25 = quarter speed.</summary>
    public double Speed
    {
        get => _s.Speed;
        set => Rebase(Math.Clamp(double.IsFinite(value) ? value : 1, MinSpeed, MaxSpeed), null);
    }

    /// <summary>Stops the clock (<see cref="Now"/> stands still) until set false again.</summary>
    public bool Paused
    {
        get => _s.Paused;
        set => Rebase(null, value);
    }

    /// <summary>What the clock does now: <see cref="Speed"/>, or 0 while paused.</summary>
    public double Rate => _s.Rate;

    /// <summary>Back to real time: speed 1, running.</summary>
    public void RealTime() => Rebase(1, false);

    void Rebase(double? speed, bool? paused)
    {
        lock (_lock)
        {
            var s = _s;
            double wall = _wall();
            double now = s.BaseHub + (wall - s.BaseWall) * s.Rate;
            _s = new State(now, wall, speed ?? s.Speed, paused ?? s.Paused);
        }
    }
}
