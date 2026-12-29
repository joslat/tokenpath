using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;

namespace InferenceLabs;

public sealed class CliOptions
{
    public string? Root { get; set; }
    public string? Runs { get; set; }
    public string? SnapshotPath { get; set; }
    public string? Lab { get; set; }
    public string? Checks { get; set; }
    public bool SystemTitleBar { get; set; }
    public string? RenderIcon { get; set; }
    public string Tab { get; set; } = "run";
    public string? ScrollTo { get; set; }
    public string? RunStep { get; set; }
    /// <summary>Snapshot mode on the Observe page: "start" presses Start vLLM and waits for Live; "start+16" then runs 16 agents; "sim@h100-sxm+16" simulates that card.</summary>
    public string? Observe { get; set; }
    /// <summary>Snapshot mode, for the docs: write where every named control sits, as JSON.</summary>
    public string? Layout { get; set; }
    /// <summary>Snapshot mode: "stepId:chip" pins that chip of the step's command, so its explanation shows.</summary>
    public string? Pin { get; set; }
    /// <summary>Snapshot mode: a step whose last saved output to show again in its console and bubbles.</summary>
    public string? Replay { get; set; }
    /// <summary>Snapshot mode on the Calculator: "step:Copies" opens that step, "task:2" the third task.</summary>
    public string? Calc { get; set; }
    /// <summary>Snapshot mode: start the page's walkthrough at this stop (0-based), for the docs' pictures.</summary>
    public int? Tour { get; set; }
    /// <summary>Snapshot mode: show this server step as running, so the steps after it aren't locked in the picture.</summary>
    public string? Ready { get; set; }
    public int Width { get; set; } = 1500;
    public int Height { get; set; } = 1000;

    public static CliOptions Parse(string[] args)
    {
        var o = new CliOptions();
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : "";
            switch (args[i])
            {
                case "--root": o.Root = Next(); break;
                case "--runs": o.Runs = Next(); break;
                case "--snapshot": o.SnapshotPath = Next(); break;
                case "--lab": o.Lab = Next(); break;
                case "--tab": o.Tab = Next(); break;
                case "--scroll": o.ScrollTo = Next(); break;
                case "--run-step": o.RunStep = Next(); break;
                case "--observe": o.Observe = Next(); break;
                case "--layout": o.Layout = Next(); break;
                case "--pin": o.Pin = Next(); break;
                case "--replay": o.Replay = Next(); break;
                case "--calc": o.Calc = Next(); break;
                case "--tour": o.Tour = int.TryParse(Next(), out var tn) ? tn : -1; break; // -1: not a stop, reported
                case "--ready": o.Ready = Next(); break;
                case "--width": o.Width = int.Parse(Next()); break;
                case "--height": o.Height = int.Parse(Next()); break;
                case "--checks": o.Checks = Next(); break;
                case "--system-titlebar": o.SystemTitleBar = true; break;
                case "--render-icon": o.RenderIcon = Next(); break;
            }
        }
        return o;
    }
}

internal static class Program
{
    public static CliOptions Options { get; private set; } = new();

    [STAThread]
    public static int Main(string[] args)
    {
        Options = CliOptions.Parse(args);
        if (Options.Root != null) Paths.SetRoot(Options.Root);
        if (Options.Runs != null) Paths.SetRuns(Options.Runs);

        if (Options.RenderIcon != null)
            return RenderIcon(Options.RenderIcon);
        if (Options.SnapshotPath != null)
            return Snapshot(Options);

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();

    /// <summary>
    /// Hidden developer mode: render the window off-screen and save it as a PNG, optionally
    /// after running one step for real. Used to check layouts without a visible desktop.
    /// </summary>
    static int Snapshot(CliOptions o)
    {
        // Only a snapshot that runs a step records anything; a plain render leaves runs/ untouched.
        // Only a snapshot that starts something (a step, or Observe's server) may write to the runs it is given.
        Notebook.ReadOnly = o.RunStep == null && !(o.Observe?.StartsWith("start", StringComparison.Ordinal) ?? false);
        AppBuilder.Configure<App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();

        var w = new MainWindow(o) { Width = o.Width, Height = o.Height };
        w.Show();
        Pump(15);

        if (o.Checks != null)
        {
            var task = w.RunChecksForSnapshot(o.Checks == "online");
            var deadline = DateTime.UtcNow.AddMinutes(3);
            while (!task.IsCompleted && DateTime.UtcNow < deadline) Pump(1, 30);
            Pump(20, 20);
        }

        var missed = new List<string>(); // options that weren't applied: the picture is taken, the exit code is 2
        if (o.RunStep != null)
        {
            var task = w.RunStepForSnapshot(o.RunStep);
            var deadline = DateTime.UtcNow.AddMinutes(5);
            while (!task.IsCompleted && DateTime.UtcNow < deadline) Pump(1, 30);
            Pump(30, 20); // let bubbles animate in and the console settle
        }

        // The header's chips come from the first key check: wait for it, so every picture shows the same header
        // (first: Observe's picture catches a moment that a slow WSL answer would let pass).
        var keysBy = DateTime.UtcNow.AddSeconds(30);
        while (!w.KeysChecked.IsCompleted && DateTime.UtcNow < keysBy) Pump(1, 30);
        if (o.Observe != null)
        {
            var task = w.ObserveForSnapshot(o.Observe);
            var deadline = DateTime.UtcNow.AddMinutes(6);
            while (!task.IsCompleted && DateTime.UtcNow < deadline) Pump(1, 30);
            if (!task.IsCompletedSuccessfully || !task.Result) missed.Add("--observe");
            Pump(4, 20); // a few frames: a moment later the run has moved on
        }

        if (o.Ready != null) { if (!w.ReadyForSnapshot(o.Ready)) missed.Add("--ready"); Pump(5); }
        if (o.Replay != null) { if (!w.ReplayForSnapshot(o.Replay)) missed.Add("--replay"); Pump(30, 20); }
        if (o.Pin != null) { if (!w.PinForSnapshot(o.Pin)) missed.Add("--pin"); Pump(10); }
        if (o.Calc != null) { if (!w.CalcForSnapshot(o.Calc)) missed.Add("--calc"); Pump(20); }
        if (o.ScrollTo != null) { w.ScrollToForSnapshot(o.ScrollTo); Pump(15); }
        if (o.Tour is int stop)
        {
            if (!w.StartTour(stop))
            {
                Console.Error.WriteLine(stop < 0 ? "--tour: not a stop number" : $"--tour {stop}: this page's walkthrough has no such stop");
                missed.Add("--tour");
            }
            else
            {
                Pump(120, 20); // its action, the part's lookup, and the glide into place
                // A stop whose part isn't on the page is skipped: the picture would show another stop, or none.
                if (w.TourStop != stop)
                {
                    Console.Error.WriteLine($"--tour {stop}: its part isn't on this page; showing {(w.TourStop is int k ? $"stop {k}" : "no stop")}");
                    missed.Add("--tour");
                }
            }
        }
        Pump(10);
        var frame = w.CaptureRenderedFrame();
        frame?.Save(o.SnapshotPath!, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        if (o.Layout != null) File.WriteAllText(o.Layout, LayoutJson(w));
        w.Close();
        if (frame == null) return 1;
        if (missed.Count > 0) { Console.Error.WriteLine($"not applied: {string.Join(", ", missed)}"); return 2; }
        return 0;
    }

    /// <summary>Where every named, visible control sits in the window: { "width", "height", "items": { name: [x, y, w, h] } }.
    /// The first control with a name wins; boxes are clipped to the window.</summary>
    static string LayoutJson(Avalonia.Controls.Window w)
    {
        var items = new Dictionary<string, double[]>();
        foreach (var (name, r) in TourTargets.Collect(w, w))
            items[name] = new[] { Math.Round(r.X, 1), Math.Round(r.Y, 1), Math.Round(r.Width, 1), Math.Round(r.Height, 1) };
        return System.Text.Json.JsonSerializer.Serialize(new { width = w.Bounds.Width, height = w.Bounds.Height, items });
    }

    /// <summary>
    /// Developer mode: draws <see cref="AppIcon"/> at the standard icon sizes and writes app.ico
    /// (PNG-compressed entries) plus the PNGs into the given folder, and the README's logo and the social preview
    /// (<see cref="BrandArt"/>).
    /// </summary>
    static int RenderIcon(string dir)
    {
        AppBuilder.Configure<App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        Directory.CreateDirectory(dir);
        var images = new List<(int size, byte[] png)>();
        foreach (var size in new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 })
        {
            var icon = new AppIcon { Width = size, Height = size };
            icon.Measure(new Size(size, size));
            icon.Arrange(new Rect(0, 0, size, size));
            using var rtb = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
            rtb.Render(icon);
            using var ms = new MemoryStream();
            rtb.Save(ms, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            images.Add((size, ms.ToArray()));
            File.WriteAllBytes(Path.Combine(dir, $"icon-{size}.png"), ms.ToArray());
        }
        using (var fs = File.Create(Path.Combine(dir, "app.ico")))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write((short)0); bw.Write((short)1); bw.Write((short)images.Count);
            int offset = 6 + 16 * images.Count;
            foreach (var (size, png) in images)
            {
                bw.Write((byte)(size >= 256 ? 0 : size)); bw.Write((byte)(size >= 256 ? 0 : size));
                bw.Write((byte)0); bw.Write((byte)0);
                bw.Write((short)1); bw.Write((short)32);
                bw.Write(png.Length); bw.Write(offset);
                offset += png.Length;
            }
            foreach (var (_, png) in images) bw.Write(png);
        }
        BrandArt.Render(dir);
        return 0;
    }

    static void Pump(int times, int sleepMs = 15)
    {
        for (int i = 0; i < times; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(sleepMs);
        }
    }
}
