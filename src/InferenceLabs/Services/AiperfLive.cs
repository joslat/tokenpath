using System.Globalization;
using System.Text.RegularExpressions;

namespace InferenceLabs;

/// <summary>
/// Watching a benchmark live in AIPerf's own dashboard (roadmap item 2, stage 2). With the switch on, each
/// <c>aiperf profile</c> in a step's command gets <c>--api-port</c> and <c>--stats-interval</c>. AIPerf then serves its
/// live page at http://127.0.0.1:&lt;port&gt;/dashboard while the run lasts, and stops it when the run ends.
/// The stats interval also prints a metrics block into the console every few seconds, which is why it's opt-in.
/// </summary>
public static class AiperfLive
{
    public const int FirstPort = 9300;
    public const int StatsSeconds = 5;
    /// <summary>Printed by the script with the port it found; hidden from the console.</summary>
    public const string Marker = "\u001eIL_AIPERF_LIVE=";
    static readonly Regex Profile = new(@"\baiperf\s+profile\b", RegexOptions.Compiled);

    /// <summary>True when a command runs AIPerf's benchmark and doesn't already choose its own API port.</summary>
    public static bool Applies(string command) => Profile.IsMatch(command) && !command.Contains("--api-port", StringComparison.Ordinal);

    /// <summary>
    /// The command with the live flags. A free port is found inside Ubuntu, from <paramref name="startPort"/> up (WSL
    /// forwards it to Windows' 127.0.0.1), and printed after <see cref="Marker"/> so the app knows where to look.
    /// </summary>
    public static string Inject(string command, int startPort = FirstPort)
    {
        if (!Applies(command)) return command;
        var withFlags = Profile.Replace(command, m =>
            $"{m.Value} --api-port \"$IL_AIPERF_PORT\" --stats-interval {StatsSeconds.ToString(CultureInfo.InvariantCulture)}");
        return
            $"IL_AIPERF_PORT={startPort.ToString(CultureInfo.InvariantCulture)}; while (: > /dev/tcp/127.0.0.1/$IL_AIPERF_PORT) 2>/dev/null; do IL_AIPERF_PORT=$((IL_AIPERF_PORT+1)); done\n" +
            "printf '\\036IL_AIPERF_LIVE=%s\\n' \"$IL_AIPERF_PORT\"\n" +
            withFlags;
    }

    /// <summary>The port in a chunk of output carrying the marker, and the chunk without the marker's line.</summary>
    public static (int? Port, string Remainder) TakeMarker(string chunk)
    {
        int i = chunk.IndexOf(Marker, StringComparison.Ordinal);
        if (i < 0) return (null, chunk);
        int end = chunk.IndexOf('\n', i);
        var value = chunk[(i + Marker.Length)..(end < 0 ? chunk.Length : end)].Trim();
        var rest = chunk[..i] + (end < 0 ? "" : chunk[(end + 1)..]);
        return (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var p) ? p : null, rest);
    }

    public static string Url(int port) => $"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/dashboard";

    /// <summary>Waits until AIPerf's API answers on <paramref name="port"/> (it starts about 12 s into a run), or the
    /// time runs out, or <paramref name="stillRunning"/> turns false.</summary>
    public static async Task<bool> WaitReadyAsync(int port, Func<bool> stillRunning, TimeSpan timeout, CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until && stillRunning() && !ct.IsCancellationRequested)
        {
            try
            {
                using var r = await http.GetAsync($"http://127.0.0.1:{port.ToString(CultureInfo.InvariantCulture)}/healthz", ct);
                if (r.IsSuccessStatusCode) return true;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
            try { await Task.Delay(1000, ct); } catch (TaskCanceledException) { return false; }
        }
        return false;
    }
}
