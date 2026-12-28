using Avalonia;
using Avalonia.Input;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Rendering;

namespace InferenceLabs.Observatory.Controls;

/// <summary>
/// The eight serving layers (client, API, NIM, engine, Docker, WSL2, Windows driver, GPU memory) in the Observe
/// look, for lab pages: set <see cref="LitLayers"/> to the ids that already work and they light up green.
/// Ids are in <see cref="StackLayers"/>: aiperf, api, nim, eng, dock, wsl, win, gpu.
/// <code>var stack = new StackDiagram { LitLayers = ["gpu", "win", "wsl"], BypassedLayers = ["nim"] };</code>
/// Call <see cref="Dispose"/> when the page goes away for good.
/// </summary>
public sealed class StackDiagram : SkiaSceneHost, IDisposable
{
    readonly StackDiagramScene _scene;

    public StackDiagram() : this(new StackDiagramScene()) { }

    StackDiagram(StackDiagramScene scene) : base(scene)
    {
        _scene = scene;
        _scene.ReducedMotion = MotionPreference.IsReduced();
        MinHeight = 8 * 30 + 7 * 5;
    }

    /// <summary>Layer ids drawn lit (green).</summary>
    public IReadOnlyList<string> LitLayers { get => _scene.LitLayers; set { _scene.LitLayers = value; Poke(); } }

    /// <summary>Layer ids drawn hatched as bypassed.</summary>
    public IReadOnlyList<string> BypassedLayers { get => _scene.BypassedLayers; set { _scene.BypassedLayers = value; Poke(); } }

    /// <summary>Short text per layer id at the right of its slab (for example "✓ healthy").</summary>
    public IReadOnlyDictionary<string, string> Notes { get => _scene.Notes; set { _scene.Notes = value; Poke(); } }

    /// <summary>Requests flow down through the lit layers and tokens back up (off with reduced motion).</summary>
    public bool ShowParticles { get => _scene.ShowParticles; set { _scene.ShowParticles = value; Poke(); } }

    public bool ReducedMotion { get => _scene.ReducedMotion; set { _scene.ReducedMotion = value; Poke(); } }

    /// <summary>Preferred height of one slab when the parent does not fix the height.</summary>
    public double RowHeight { get; set; } = 38;

    protected override Size MeasureOverride(Size availableSize)
    {
        double w = double.IsInfinity(availableSize.Width) ? 420 : availableSize.Width;
        double h = 8 * RowHeight + 7 * 5;
        if (!double.IsInfinity(availableSize.Height)) h = Math.Min(h, availableSize.Height);
        return new Size(w, h);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        int layer = _scene.LayerAt((float)p.X, (float)p.Y);
        _scene.HoverLayer = layer;
        _scene.HoverPoint = layer >= 0 ? new((float)p.X, (float)p.Y) : new(-1, -1);
        Poke();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _scene.HoverLayer = -1;
        _scene.HoverPoint = new(-1, -1);
        Poke();
    }

    public void Dispose() => DisposeScene();
}
