using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using InferenceLabs.Observatory.Model;

namespace InferenceLabs.Observatory.Sources;

/// <summary>
/// Reads Windows' nvidia-smi.exe (read-only) as a stream:
/// <c>nvidia-smi --query-gpu=name,utilization.gpu,memory.used,memory.total,power.draw,power.limit --format=csv,noheader,nounits -lms 500</c>.
/// Disposing kills only the process this monitor started; the process is also tied to the app (a job object), so it
/// ends with the app even on a crash.
/// </summary>
public sealed class NvidiaSmiMonitor : IDisposable
{
    public const string Arguments = "--query-gpu=name,utilization.gpu,memory.used,memory.total,power.draw,power.limit --format=csv,noheader,nounits -lms 500";

    readonly ObservatoryHub _hub;
    Process? _process;
    bool _disposed;

    public NvidiaSmiMonitor(ObservatoryHub hub) => _hub = hub;

    /// <summary>The executable to run (on PATH by default). Tests point it elsewhere.</summary>
    public string FileName { get; init; } = "nvidia-smi";

    public bool Running => _process is { HasExited: false };

    public void Start()
    {
        if (_disposed || Running) return;
        try
        {
            var psi = new ProcessStartInfo(FileName, Arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
            p.OutputDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                if (ParseLine(e.Data, _hub.Now) is { } sample) { _hub.SetGpu(sample); _hub.GpuStatus = "nvidia-smi every 500 ms"; }
            };
            p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _hub.GpuStatus = "nvidia-smi: " + e.Data.Trim(); };
            p.Exited += (_, _) => { if (!_disposed) _hub.GpuStatus = "nvidia-smi stopped"; };
            p.Start();
            ChildProcessJob.Add(p);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            _process = p;
            _hub.GpuStatus = "nvidia-smi starting…";
            _ = Task.Run(ReadDriverVersion);
        }
        catch (Win32Exception)
        {
            _hub.GpuStatus = "nvidia-smi not found: GPU numbers not reported";
        }
        catch (InvalidOperationException e)
        {
            _hub.GpuStatus = "nvidia-smi failed: " + e.Message;
        }
    }

    void ReadDriverVersion()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(FileName, "--query-gpu=driver_version --format=csv,noheader")
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
            });
            if (p is null) return;
            ChildProcessJob.Add(p);
            // Read while waiting, with a deadline: a busy driver can hang nvidia-smi, and a blocking read would never return.
            var read = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(5000)) { try { p.Kill(); } catch (Exception e) when (e is InvalidOperationException or Win32Exception) { } return; }
            if (!read.Wait(1000)) return;
            var v = read.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
            if (!string.IsNullOrEmpty(v)) _hub.DriverVersion = v;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or AggregateException or IOException) { }
    }

    /// <summary>Stop the stream (the view went away). <see cref="Start"/> may run it again.</summary>
    public void Stop()
    {
        var p = Interlocked.Exchange(ref _process, null);
        if (p is null) return;
        try { if (!p.HasExited) p.Kill(entireProcessTree: false); }
        catch (InvalidOperationException) { }
        catch (Win32Exception) { }
        p.Dispose();
    }

    /// <summary>Parse one CSV line: "NVIDIA GeForce RTX 3070, 13, 3266, 8192, 20.04, 220.00". "[N/A]" fields become null.</summary>
    public static GpuSample? ParseLine(string line, double at)
    {
        var parts = line.Split(',');
        if (parts.Length < 6) return null;
        static double? N(string s)
        {
            s = s.Trim();
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        }
        // A GPU name never contains a comma in practice, but be safe: the last five fields are numbers.
        int k = parts.Length - 5;
        string name = string.Join(",", parts[..k]).Trim();
        if (name.Length == 0) return null;
        var util = N(parts[k]); var used = N(parts[k + 1]); var total = N(parts[k + 2]);
        if (util is null && used is null && total is null) return null;
        return new GpuSample(name, util, used, total, N(parts[k + 3]), N(parts[k + 4]), at);
    }

    public void Dispose()
    {
        _disposed = true;
        Stop();
    }
}
