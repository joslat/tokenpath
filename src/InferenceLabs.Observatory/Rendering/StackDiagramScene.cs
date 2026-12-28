using System.Numerics;
using InferenceLabs.Observatory.Engine;
using InferenceLabs.Observatory.Model;
using SkiaSharp;

namespace InferenceLabs.Observatory.Rendering;

/// <summary>
/// The eight serving layers on their own, in the Observe look: dark slabs that light up green, an optional
/// trickle of requests down through the lit layers and tokens back up, and a hover card. Lab pages use it to
/// show which layers are already working.
/// </summary>
public sealed class StackDiagramScene : ISkiaScene, IArrivalSink, IDisposable
{
    readonly ParticlePool _pool = new(1024);
    readonly RouteFlow _flow;
    readonly SpriteAtlas _atlas = new();
    readonly AtlasBatch _glow = new(1024), _cores = new(1024);
    readonly SKPaint _additive = new() { IsAntialias = true, BlendMode = SKBlendMode.Plus };
    readonly SKPaint _normal = new() { IsAntialias = true };
    readonly SKPaint _fill = new() { IsAntialias = true };
    readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    readonly SlabPainter _slab = new();
    readonly TextDrawer _t = new();
    readonly SKFont _fName = ObservatoryFonts.Font(ObservatoryFonts.SemiBold, 13f);
    readonly SKFont _fRole = ObservatoryFonts.Font(ObservatoryFonts.Regular, 11f);
    readonly SKFont _fNote = ObservatoryFonts.Font(ObservatoryFonts.SemiBold, 11.5f);
    readonly SKFont _fBody = ObservatoryFonts.Font(ObservatoryFonts.Regular, 11.5f);
    readonly float[] _activity = new float[8];
    readonly SKRect[] _slabs = new SKRect[8];
    float _w, _h, _reqCarry, _tokCarry;
    int _routesFor = -1;

    volatile string[] _lit = [];
    volatile string[] _bypassed = [];
    volatile IReadOnlyDictionary<string, string> _notes = new Dictionary<string, string>();

    public StackDiagramScene() => _flow = new RouteFlow(_pool);

    /// <summary>Layer ids (see <see cref="StackLayers"/>) drawn lit.</summary>
    public IReadOnlyList<string> LitLayers { get => _lit; set => _lit = [.. value]; }
    /// <summary>Layer ids drawn hatched as bypassed (for example "nim" when plain vLLM serves).</summary>
    public IReadOnlyList<string> BypassedLayers { get => _bypassed; set => _bypassed = [.. value]; }
    /// <summary>Optional short text per layer id, shown at the right of its slab (for example "✓ healthy").</summary>
    public IReadOnlyDictionary<string, string> Notes { get => _notes; set => _notes = new Dictionary<string, string>(value); }
    /// <summary>Requests trickle down through the lit layers and tokens come back up.</summary>
    public bool ShowParticles { get; set; } = true;
    public bool ReducedMotion { get => _flow.ReducedMotion; set => _flow.ReducedMotion = value; }
    public int HoverLayer { get; set; } = -1;
    public Vector2 HoverPoint { get; set; } = new(-1, -1);

    public bool IsAnimating
    {
        get
        {
            if (_pool.ActiveCount > 0 || (ShowParticles && !ReducedMotion && DeepestLit() >= 0)) return true;
            var lit = _lit;
            for (int i = 0; i < 8; i++)
                if (MathF.Abs(_activity[i] - (Contains(lit, StackLayers.All[i].Id) ? 1f : 0f)) > 0.01f) return true;
            return false;
        }
    }

    static bool Contains(string[] set, string id)
    {
        foreach (var s in set) if (string.Equals(s, id, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    int TopmostLit()
    {
        var lit = _lit;
        for (int i = 0; i < 8; i++) if (Contains(lit, StackLayers.All[i].Id)) return i;
        return -1;
    }

    int DeepestLit()
    {
        var lit = _lit;
        int deepest = -1;
        for (int i = 0; i < 8; i++) if (Contains(lit, StackLayers.All[i].Id)) deepest = i;
        return deepest;
    }

    public int LayerAt(float x, float y)
    {
        for (int i = 0; i < 8; i++) if (_slabs[i].Contains(x, y)) return i;
        return -1;
    }

    public void Tick(double seconds)
    {
        float dt = (float)Math.Clamp(seconds, 0, 0.1);
        var lit = _lit;
        for (int i = 0; i < 8; i++)
        {
            float target = Contains(lit, StackLayers.All[i].Id) ? 1f : 0f;
            _activity[i] = ReducedMotion ? target : MathUtil.Approach(_activity[i], target, 6f, dt);
        }
        int deepest = DeepestLit();
        if (_w > 0 && deepest >= 0 && ShowParticles && !ReducedMotion)
        {
            EnsureRoutes(deepest);
            _reqCarry += dt * 3.5f;
            _tokCarry += dt * 18f;
            while (_reqCarry >= 1f) { _reqCarry -= 1f; _flow.Spawn(0, ParticleKind.Request, MathF.Max(260f, _flow.Route(0).TotalLength / 0.9f), 8f, 0, 1.5f, 0.8f); }
            while (_tokCarry >= 1f) { _tokCarry -= 1f; _flow.Spawn(1, ParticleKind.Token, MathF.Max(220f, _flow.Route(1).TotalLength / 1.1f), 4.8f, 0, 1.5f, 0.8f); }
        }
        if (_flow.RouteCount > 0) _flow.Update(dt, this);
    }

    // Requests run from the top of the topmost lit layer to the deepest lit one: only through the part that works.
    void EnsureRoutes(int deepest)
    {
        int topmost = Math.Max(0, TopmostLit());
        int key = HashCode.Combine(topmost, deepest, (int)_w, (int)_h);
        if (_routesFor == key) return;
        _routesFor = key;
        float xDown = _slabs[0].Right - 46f, xUp = _slabs[0].Right - 30f;
        float top = _slabs[topmost].Top + 4f, bottom = _slabs[deepest].MidY;
        _flow.Clear();
        _flow.SetRoutes(
        [
            SampledRoute.Polyline([new Vector2(xDown, top), new Vector2(xDown, bottom)], 6f, 96),
            SampledRoute.Polyline([new Vector2(xUp, bottom), new Vector2(xUp, top)], 6f, 96),
        ]);
    }

    public void OnParticleArrived(in Particle p) { }

    public void Render(SKCanvas c, float width, float height)
    {
        if (MathF.Abs(width - _w) > 0.5f || MathF.Abs(height - _h) > 0.5f)
        {
            _w = width; _h = height;
            const float gap = 5f;
            float slabH = (height - 7 * gap) / 8f;
            for (int i = 0; i < 8; i++) _slabs[i] = new SKRect(0.5f, i * (slabH + gap) + 0.5f, width - 0.5f, i * (slabH + gap) + slabH);
            _routesFor = -1;
            if (DeepestLit() is int d and >= 0) EnsureRoutes(d);
        }
        var bypassed = _bypassed;
        var notes = _notes;
        for (int i = 0; i < 8; i++)
        {
            var layer = StackLayers.All[i];
            var r = _slabs[i];
            bool by = Contains(bypassed, layer.Id);
            _slab.Draw(c, r, _activity[i], by, HoverLayer == i, MathF.Min(9f, r.Height / 3f));
            float noteW = 0;
            if (notes.TryGetValue(layer.Id, out var note) || by)
            {
                note ??= "bypassed";
                noteW = _t.Measure(note, _fNote) + 12f;
                var col = by ? Palette.Soft : _activity[i] > 0.5f ? Palette.G : Palette.Soft;
                _t.Draw(c, note, r.Right - (ShowParticles ? 60f : 12f), r.MidY + 4f, _fNote, col, SKTextAlign.Right);
            }
            float textW = r.Width - 24f - noteW - (ShowParticles ? 60f : 0f);
            bool two = r.Height >= 34f;
            float ny = two ? r.MidY - 2f : r.MidY + 4.5f;
            _t.DrawFit(c, layer.Label, r.Left + 12f, ny, textW * 0.45f, _fName, by ? Palette.Soft : Palette.Ink);
            if (two) _t.DrawFit(c, layer.Role, r.Left + 12f, ny + 14f, textW, _fRole, Palette.Soft);
            else _t.DrawFit(c, layer.Role, r.Left + 12f + MathF.Min(_t.Measure(layer.Label, _fName), textW * 0.45f) + 10f, ny, textW * 0.55f - 10f, _fRole, Palette.Soft);
        }

        foreach (int idx in _pool.ActiveIndices)
        {
            ref var p = ref _pool.Items[idx];
            float a = MathUtil.SmoothStep(0f, 0.08f, p.Progress) * (1f - MathUtil.SmoothStep(0.9f, 1f, p.Progress));
            if (p.Kind == ParticleKind.Request)
            {
                _glow.Add(_atlas.Comet, p.Position.X, p.Position.Y, p.Size, MathF.Atan2(p.Velocity.Y, p.Velocity.X), MathUtil.WithAlpha(Palette.S2, a * 0.85f), anchorRight: true);
                _cores.Add(_atlas.Core, p.Position.X, p.Position.Y, p.Size * 0.85f, 0, MathUtil.WithAlpha(MathUtil.WhiteMix(Palette.S2, 0.45f), a));
            }
            else
            {
                _glow.Add(_atlas.Halo, p.Position.X, p.Position.Y, p.Size * 2.4f, 0, MathUtil.WithAlpha(Palette.S1, a * 0.35f));
                _cores.Add(_atlas.Core, p.Position.X, p.Position.Y, p.Size, 0, MathUtil.WithAlpha(MathUtil.WhiteMix(Palette.S1, 0.4f), a));
            }
        }
        _glow.Flush(c, _atlas.Image, _additive);
        _cores.Flush(c, _atlas.Image, _normal);
        DrawHover(c, width, height);
    }

    void DrawHover(SKCanvas c, float width, float height)
    {
        if (HoverLayer is not (>= 0 and < 8) || HoverPoint.X < 0) return;
        var layer = StackLayers.All[HoverLayer];
        float w = MathF.Min(320f, width - 12f);
        var lines = TextDrawer.Wrap(layer.Explain, _fBody, w - 24f);
        float h = 34f + lines.Count * 15f;
        float x = Math.Clamp(HoverPoint.X + 14f, 6f, MathF.Max(6f, width - w - 6f));
        float y = HoverPoint.Y + 14f;
        if (y + h > height - 4f) y = MathF.Max(4f, HoverPoint.Y - 14f - h);
        var r = new SKRect(x, y, x + w, y + h);
        _fill.Color = Palette.CardHi;
        c.DrawRoundRect(r, 9, 9, _fill);
        _stroke.Color = Palette.Nv; _stroke.StrokeWidth = 1.2f;
        c.DrawRoundRect(r, 9, 9, _stroke);
        _t.DrawFit(c, layer.Label, x + 12, y + 20, w - 24, _fName, Palette.Ink);
        float ty = y + 38;
        foreach (var l in lines) { _t.Draw(c, l, x + 12, ty, _fBody, Palette.Soft); ty += 15f; }
    }

    public void Dispose()
    {
        _atlas.Dispose();
        _additive.Dispose(); _normal.Dispose(); _fill.Dispose(); _stroke.Dispose();
        _slab.Dispose(); _t.Dispose();
        _fName.Dispose(); _fRole.Dispose(); _fNote.Dispose(); _fBody.Dispose();
    }
}
