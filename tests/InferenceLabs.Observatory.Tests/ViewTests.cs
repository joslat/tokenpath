using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.LogicalTree;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using InferenceLabs.Observatory.Controls;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Rendering;
using SkiaSharp;

namespace InferenceLabs.Observatory.Tests;

public sealed class TestApp : Application
{
    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TestApp>()
        .UseSkia()
        .WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>The real controls in a headless Avalonia window: the compositor path draws, and Dispose cleans up.</summary>
public class ViewTests
{
    internal static readonly Lazy<HeadlessUnitTestSession> Session = new(() => HeadlessUnitTestSession.StartNew(typeof(TestApp)));

    internal static async Task Pump(Window w, double seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(16);
        }
        _ = w;
    }

    static SKColor Pixel(SKBitmap b, int x, int y) => b.GetPixel(x, y);

    /// <summary>The replicas menu: one engine by default; picking two behind a KV-aware router starts Simulated on them.</summary>
    [Fact]
    public async Task TheReplicasMenuPicksTwoReplicasAndARoutingPolicy()
    {
        await Session.Value.Dispatch(async () =>
        {
            var view = new ObservatoryView(new ObservatoryOptions { Mode = ObservatoryMode.Simulated, UseNvidiaSmi = false, Agents = 4 });
            var w = new Window { Width = 1500, Height = 950, Content = view };
            w.Show();
            for (int i = 0; i < 100 && !view.Hub.Server.Connected; i++) await Pump(w, 0.05);
            Assert.Equal(["✓ One replica", "Two replicas · round-robin", "Two replicas · KV-aware routing"], view.ReplicaChoices());
            var button = view.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "TourObserveReplicas");
            Assert.True(button.IsVisible);
            Assert.Equal("1 replica ▾", button.Content);

            Assert.True(view.PickReplicas(2, Simulation.SimRouting.KvAware));
            for (int i = 0; i < 100 && view.Controller.Simulator?.Replicas != 2; i++) await Pump(w, 0.05);
            await Pump(w, 0.3);
            Assert.Equal(2, view.Hub.Server.Replicas);
            Assert.Equal("✓ Two replicas · KV-aware routing", view.ReplicaChoices()[2]);
            Assert.Equal("2 replicas · KV-aware ▾", button.Content);
            // The engine region now spans the router and both replicas.
            var regions = view.TourRegions().ToDictionary(r => r.Name, r => r.Box);
            Assert.True(regions["TourEngine"].Contains(regions["TourQueue"]) && regions["TourEngine"].Contains(regions["TourBatch"]));
            Assert.True(regions["TourStack"].Inflate(4).Contains(regions["TourEngine"]));
            Assert.Equal(2, view.Scene.Layout!.Replicas);
            w.Close();
            view.Dispose();
            return true;
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ObservatoryViewDrawsThroughTheCompositorAndDisposes()
    {
        string png = Path.Combine(ShotRig.ShotFolder, "6-view-in-window.png");
        await Session.Value.Dispatch(async () =>
        {
            var view = new ObservatoryView(new ObservatoryOptions
            {
                Mode = ObservatoryMode.Simulated,
                UseNvidiaSmi = false,
                TraceFolder = Path.Combine(Path.GetTempPath(), "observe-tests", "view"),
                Agents = 4,
            });
            var w = new Window { Width = 1330, Height = 920, Content = view };
            w.Show();
            for (int i = 0; i < 100 && !view.Hub.Server.Connected; i++) await Pump(w, 0.05);
            Assert.Equal(ObservatoryMode.Simulated, view.Hub.Server.Mode);
            _ = view.Controller.RunAgentsAsync(4);
            await Pump(w, 1.4);
            var frame = w.CaptureRenderedFrame();
            Assert.NotNull(frame);
            frame!.Save(png, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            w.Close();
            view.Dispose();
            view.Dispose();                                    // twice is harmless
            Assert.False(view.Controller.AgentsRunning);
            return true;
        }, TestContext.Current.CancellationToken);

        using var bmp = SKBitmap.Decode(png);
        // The scene drew: the amber SIMULATED badge sits at the top left of the canvas, under the header.
        bool amber = false;
        for (int y = 40; y < 160 && !amber; y += 2)
            for (int x = 10; x < 160 && !amber; x += 2)
            {
                var p = Pixel(bmp, x, y);
                amber = p.Red > 220 && p.Green > 170 && p.Green < 220 && p.Blue < 120;
            }
        Assert.True(amber, "the SIMULATED badge was not drawn: the compositor visual did not render");
    }

    [Fact]
    public async Task StackDiagramMeasuresAndDraws()
    {
        string png = Path.Combine(ShotRig.ShotFolder, "7-stack-diagram-in-window.png");
        await Session.Value.Dispatch(async () =>
        {
            var stack = new StackDiagram
            {
                LitLayers = [StackLayers.Gpu, StackLayers.Windows, StackLayers.Wsl, StackLayers.Docker],
                BypassedLayers = [StackLayers.Nim],
                Notes = new Dictionary<string, string> { [StackLayers.Gpu] = "✓ 8 GB", [StackLayers.Docker] = "✓ --gpus all" },
            };
            var w = new Window { Width = 520, Height = 380, Content = stack, Background = Avalonia.Media.Brushes.Black };
            w.Show();
            await Pump(w, 0.8);
            Assert.True(stack.Bounds.Height > 250);
            var frame = w.CaptureRenderedFrame();
            Assert.NotNull(frame);
            frame!.Save(png, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            w.Close();
            stack.Dispose();
            return true;
        }, TestContext.Current.CancellationToken);
        Assert.True(new FileInfo(png).Length > 5000);
    }

    [Fact]
    public void StackDiagramSceneRendersHeadlesslyToo()
    {
        using var scene = new StackDiagramScene
        {
            LitLayers = ["aiperf", "api", "eng", "dock", "wsl", "win", "gpu"],
            BypassedLayers = ["nim"],
            Notes = new Dictionary<string, string> { ["eng"] = "✓ healthy", ["api"] = "✓ :8000" },
        };
        using var surface = SKSurface.Create(new SKImageInfo(520, 360));
        surface.Canvas.Clear(Palette.Bg);
        for (int i = 0; i < 40; i++) { scene.Tick(1 / 60.0); scene.Render(surface.Canvas, 520, 360); }
        scene.HoverLayer = 3;
        scene.HoverPoint = new(140, 150);
        surface.Canvas.Clear(Palette.Bg);
        scene.Tick(1 / 60.0);
        scene.Render(surface.Canvas, 520, 360);
        Assert.True(scene.IsAnimating);
        using var img = surface.Snapshot();
        using var data = img.Encode(SKEncodedImageFormat.Png, 92);
        File.WriteAllBytes(Path.Combine(ShotRig.ShotFolder, "8-stack-diagram-scene.png"), data.ToArray());
        Assert.Equal(3, scene.LayerAt(100, 3.5f * 360 / 8));
    }
}
