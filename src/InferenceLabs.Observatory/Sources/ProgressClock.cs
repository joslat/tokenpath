namespace InferenceLabs.Observatory.Sources;

/// <summary>
/// Times AIPerf's progress updates on Observe's own clock: an update happened between the poll that first saw its
/// timestamp and the poll before, so about half a poll before the first (at most half a second, as Observe polls every
/// second). Comparing AIPerf's timestamps with Windows' clock would need Ubuntu's clock to agree with it; this doesn't.
/// </summary>
public sealed class ProgressClock
{
    string? _run;
    double? _lastNs;
    double _lastPoll = double.NaN;
    double? _changedAt;

    /// <summary>How old the progress is at this poll (seconds), or null until its timestamp has changed once in this run.</summary>
    public double? Age(string run, double? updateNs, double at)
    {
        if (_run != run) { _run = run; _lastNs = null; _changedAt = null; _lastPoll = double.NaN; }
        if (updateNs is double ns)
        {
            if (_lastNs is double prev && ns != prev && !double.IsNaN(_lastPoll))
                _changedAt = at - Math.Clamp((at - _lastPoll) / 2, 0, 0.5);
            _lastNs = ns;
        }
        _lastPoll = at;
        return _changedAt is double c ? Math.Max(0, at - c) : null;
    }
}
