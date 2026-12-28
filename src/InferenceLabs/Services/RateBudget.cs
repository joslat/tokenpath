namespace InferenceLabs;

/// <summary>Counts hosted requests in a sliding minute, so runs don't wander into HTTP 429.</summary>
public sealed class RateBudget
{
    readonly List<(DateTime t, int n)> _sent = new();
    readonly object _lock = new();

    public RateBudget(int limitPerMinute) => Limit = limitPerMinute;

    public int Limit { get; }

    public void Add(int n, DateTime? at = null)
    {
        lock (_lock) _sent.Add((at ?? DateTime.UtcNow, n));
    }

    public int UsedLastMinute()
    {
        lock (_lock)
        {
            Prune();
            return _sent.Sum(s => s.n);
        }
    }

    /// <summary>Seconds to wait before n more requests fit in the minute (0 = go).</summary>
    public int SecondsUntil(int n)
    {
        lock (_lock)
        {
            Prune();
            int used = _sent.Sum(s => s.n);
            if (used + n <= Limit) return 0;
            foreach (var (t, k) in _sent.OrderBy(s => s.t))
            {
                used -= k;
                if (used + n <= Limit)
                    return Math.Max(1, (int)Math.Ceiling((t.AddSeconds(60) - DateTime.UtcNow).TotalSeconds));
            }
            return 60;
        }
    }

    void Prune() => _sent.RemoveAll(s => (DateTime.UtcNow - s.t).TotalSeconds > 60);
}
