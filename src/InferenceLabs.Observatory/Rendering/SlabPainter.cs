using InferenceLabs.Observatory.Engine;
using SkiaSharp;

namespace InferenceLabs.Observatory.Rendering;

/// <summary>The look of one stack layer, shared by the Observe page and <see cref="Controls.StackDiagram"/>: a dark slab that lights up green.</summary>
public sealed class SlabPainter : IDisposable
{
    readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    readonly SKPaint _glow = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, MaskFilter = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 5f) };
    readonly SKPaint _hatch = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1f };

    /// <param name="activity">0 = dark, 1 = lit green.</param>
    /// <param name="bypassed">Draw hatched and dim: the layer exists in the design but not on this server.</param>
    public void Draw(SKCanvas c, SKRect r, float activity, bool bypassed = false, bool hovered = false, float radius = 9f)
    {
        activity = MathUtil.Clamp01(activity);
        if (bypassed)
        {
            _fill.Color = Palette.Panel;
            c.DrawRoundRect(r, radius, radius, _fill);
            c.Save();
            c.ClipRoundRect(new SKRoundRect(r, radius), antialias: true);
            _hatch.Color = Palette.Line.WithAlpha(150);
            for (float x = r.Left - r.Height; x < r.Right; x += 9f) c.DrawLine(x, r.Bottom, x + r.Height, r.Top, _hatch);
            c.Restore();
            _stroke.Color = hovered ? Palette.Soft : Palette.Line;
            _stroke.StrokeWidth = 1f;
            _stroke.PathEffect = SKPathEffect.CreateDash([5f, 4f], 0);
            c.DrawRoundRect(r, radius, radius, _stroke);
            _stroke.PathEffect?.Dispose();
            _stroke.PathEffect = null;
            return;
        }
        _fill.Color = MathUtil.MixOklab(Palette.Card, Palette.CardHi, activity);
        c.DrawRoundRect(r, radius, radius, _fill);
        if (activity > 0.03f)
        {
            _glow.Color = MathUtil.WithAlpha(Palette.Nv, 0.55f * activity);
            _glow.StrokeWidth = 3f;
            c.DrawRoundRect(r, radius, radius, _glow);
        }
        _stroke.Color = hovered ? Palette.Soft : MathUtil.MixOklab(Palette.Line, Palette.Nv, activity);
        _stroke.StrokeWidth = 1f + activity * 0.6f;
        c.DrawRoundRect(r, radius, radius, _stroke);
    }

    public void Dispose()
    {
        _fill.Dispose(); _stroke.Dispose(); _glow.Dispose(); _hatch.Dispose();
    }
}
