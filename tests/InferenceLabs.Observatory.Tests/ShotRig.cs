using System.Diagnostics;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Rendering;
using SkiaSharp;

namespace InferenceLabs.Observatory.Tests;

/// <summary>
/// Drives a simulated controller and a scene in real time on the test thread, the way the compositor
/// would, and saves frames as PNG. Headless: the painter draws on a raster surface.
/// </summary>
public sealed class ShotRig : IDisposable
{
    public readonly int W, H;
    readonly SKSurface _surface;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double _last;

    public ShotRig(ObservatoryOptions? options = null, int width = 1330, int height = 860)
    {
        W = width; H = height;
        _surface = SKSurface.Create(new SKImageInfo(W, H, SKColorType.Rgba8888, SKAlphaType.Premul));
        Hub = new ObservatoryHub();
        Controller = new ObservatoryController(options ?? new ObservatoryOptions
        {
            Mode = ObservatoryMode.Simulated,
            UseNvidiaSmi = false,
            TraceFolder = Path.Combine(Path.GetTempPath(), "observe-tests-traces"),
        }, Hub);
        Scene = new ObservatoryScene(Hub);
    }

    public ObservatoryHub Hub { get; }
    public ObservatoryController Controller { get; }
    public ObservatoryScene Scene { get; }

    public static string ShotFolder
    {
        get
        {
            string dir = Environment.GetEnvironmentVariable("OBSERVE_SHOTS") ?? Path.Combine(Path.GetTempPath(), "observe-shots");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>Tick and paint one frame.</summary>
    public void Frame()
    {
        double now = _clock.Elapsed.TotalSeconds;
        Scene.Tick(now - _last);
        _last = now;
        Scene.Render(_surface.Canvas, W, H);
    }

    /// <summary>Run frames at ~60 fps until <paramref name="until"/> holds (or the timeout passes).</summary>
    public bool RunUntil(Func<bool> until, double timeoutSeconds)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < timeoutSeconds)
        {
            Frame();
            if (until()) return true;
            Thread.Sleep(15);
        }
        return false;
    }

    public void RunFor(double seconds) => RunUntil(() => false, seconds);

    public string Save(string name)
    {
        Frame();
        string path = Path.Combine(ShotFolder, name + ".png");
        using var image = _surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 92);
        using (var fs = File.Create(path)) data.SaveTo(fs);
        return path;
    }

    public LaneStatus Status(int lane) { lock (Hub.Sync) return Hub.Lanes.Count > lane ? Hub.Lanes[lane].Status : LaneStatus.Idle; }
    public AgentStep Step(int lane) { lock (Hub.Sync) return Hub.Lanes.Count > lane ? Hub.Lanes[lane].Step : AgentStep.Plan; }
    public int CallTokens(int lane) { lock (Hub.Sync) return Hub.Lanes.Count > lane ? Hub.Lanes[lane].CallTokens : 0; }

    public void Dispose()
    {
        Controller.Dispose();
        Scene.Dispose();
        _surface.Dispose();
    }
}
