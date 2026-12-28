using System.Numerics;
using SkiaSharp;

namespace InferenceLabs.Observatory.Engine;

/// <summary>A cell of a <see cref="SpriteAtlas"/>: its rectangle in the atlas image and how many atlas pixels one unit of size covers.</summary>
internal readonly struct Sprite(SKRect source, float unit)
{
    public SKRect Source { get; } = source;
    /// <summary>Atlas pixels across the round part of the sprite; a drawn size of <c>s</c> scales by <c>s / Unit</c>.</summary>
    public float Unit { get; } = unit;
}

/// <summary>
/// A small white-on-transparent image holding the particle shapes, generated in code at start-up. Draw them
/// tinted through an <see cref="AtlasBatch"/>.
/// </summary>
internal sealed class SpriteAtlas : IDisposable
{
    const int U = 32;                 // atlas pixels per unit of size for the dot and the comet head
    const int Pad = 4;                // empty border round every cell, so filtering never bleeds between cells

    public SpriteAtlas()
    {
        var comet = new SKRectI(Pad, Pad, Pad + 4 * U, Pad + U);
        var core = new SKRectI(Pad, comet.Bottom + 2 * Pad, Pad + U, comet.Bottom + 2 * Pad + U);
        var halo = new SKRectI(core.Right + 2 * Pad, core.Top, core.Right + 2 * Pad + 2 * U, core.Top + 2 * U);
        int width = comet.Right + Pad, height = halo.Bottom + Pad;

        var pixels = new byte[width * height * 4];
        Paint(pixels, width, comet, CometAlpha);
        Paint(pixels, width, core, CoreAlpha);
        Paint(pixels, width, halo, HaloAlpha);
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul);
        Image = SKImage.FromPixelCopy(info, pixels, info.RowBytes);

        Comet = new Sprite(comet, U);
        Core = new Sprite(core, U);
        Halo = new Sprite(halo, 2 * U);
    }

    /// <summary>The atlas image to pass to <see cref="AtlasBatch.Flush"/>.</summary>
    public SKImage Image { get; }
    /// <summary>A solid dot with a soft rim; size is its diameter.</summary>
    public Sprite Core { get; }
    /// <summary>A soft round glow, brightest in the middle; size is its diameter.</summary>
    public Sprite Halo { get; }
    /// <summary>A glowing head at the right end with a tapering tail four sizes long; size is the head's diameter.</summary>
    public Sprite Comet { get; }

    public void Dispose() => Image.Dispose();

    // Fills one cell, white with the given coverage. x and y are relative to the cell, in atlas pixels.
    static void Paint(byte[] pixels, int stride, SKRectI cell, Func<float, float, float> alpha)
    {
        for (int y = cell.Top; y < cell.Bottom; y++)
            for (int x = cell.Left; x < cell.Right; x++)
            {
                byte a = (byte)(MathUtil.Clamp01(alpha(x - cell.Left + 0.5f, y - cell.Top + 0.5f)) * 255f + 0.5f);
                int i = (y * stride + x) * 4;
                pixels[i] = pixels[i + 1] = pixels[i + 2] = pixels[i + 3] = a;   // premultiplied white
            }
    }

    static float CoreAlpha(float x, float y) => 1f - MathUtil.SmoothStep(0.62f, 1f, Vector2.Distance(new(x, y), new(U / 2f, U / 2f)) / (U / 2f));

    static float HaloAlpha(float x, float y)
    {
        float d = MathUtil.Clamp01(Vector2.Distance(new(x, y), new(U, U)) / U);
        return (1f - d) * (1f - d);
    }

    static float CometAlpha(float x, float y)
    {
        const float r = U / 2f, headX = 4 * U - r;
        float head = MathUtil.Clamp01(1f - Vector2.Distance(new(x, y), new(headX, r)) / r);
        head *= head;
        if (x >= headX) return head;
        float back = (headX - x) / headX;                    // 0 at the head, 1 at the end of the tail
        float halfWidth = r * (1f - 0.7f * back);
        float across = MathUtil.Clamp01(1f - MathF.Abs(y - r) / halfWidth);
        float tail = 0.75f * (1f - back) * (1f - back) * across * across;
        return MathF.Max(head, tail);
    }
}

/// <summary>
/// Collects tinted, scaled and rotated sprites and draws them in one go with <see cref="SKCanvas.DrawAtlas(SKImage, SKRect[], SKRotationScaleMatrix[], SKColor[], SKBlendMode, SKSamplingOptions, SKPaint)"/>.
/// Nothing is allocated per frame: the batch grows only if a frame ever holds more than its capacity.
/// </summary>
internal sealed class AtlasBatch(int capacity)
{
    static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    SKRect[] _sources = new SKRect[capacity];
    SKRotationScaleMatrix[] _transforms = new SKRotationScaleMatrix[capacity];
    SKColor[] _colors = new SKColor[capacity];
    int _count;

    // DrawAtlas draws whole arrays, so a flush is cut into power-of-two chunks with an exact-size array set
    // each, made on first use and kept.
    readonly (SKRect[] Sources, SKRotationScaleMatrix[] Transforms, SKColor[] Colors)?[] _chunks = new (SKRect[], SKRotationScaleMatrix[], SKColor[])?[31];

    /// <summary>
    /// Queues <paramref name="sprite"/> at (<paramref name="x"/>, <paramref name="y"/>), <paramref name="size"/> DIPs
    /// across its round part, turned by <paramref name="rotation"/> radians and tinted by <paramref name="color"/>.
    /// The sprite's centre sits on the point, or with <paramref name="anchorRight"/> the centre of its rightmost
    /// round part (a comet's head), so the rest trails behind the direction it points.
    /// </summary>
    public void Add(Sprite sprite, float x, float y, float size, float rotation, SKColor color, bool anchorRight = false)
    {
        if (color.Alpha == 0 || size <= 0f) return;
        if (_count == _sources.Length) Grow();
        var src = sprite.Source;
        float scale = size / sprite.Unit;
        float ax = anchorRight ? src.Width - sprite.Unit / 2f : src.Width / 2f, ay = src.Height / 2f;
        float c = scale * MathF.Cos(rotation), s = scale * MathF.Sin(rotation);
        _sources[_count] = src;
        _transforms[_count] = new SKRotationScaleMatrix(c, s, x - c * ax + s * ay, y - s * ax - c * ay);
        _colors[_count] = color;
        _count++;
    }

    /// <summary>Draws everything queued, tinting the <paramref name="atlas"/> cells by their colours, and empties the batch.</summary>
    public void Flush(SKCanvas canvas, SKImage atlas, SKPaint paint)
    {
        int done = 0;
        while (done < _count)
        {
            int bit = 31 - System.Numerics.BitOperations.LeadingZeroCount((uint)(_count - done));
            int n = 1 << bit;
            var chunk = _chunks[bit] ??= (new SKRect[n], new SKRotationScaleMatrix[n], new SKColor[n]);
            Array.Copy(_sources, done, chunk.Sources, 0, n);
            Array.Copy(_transforms, done, chunk.Transforms, 0, n);
            Array.Copy(_colors, done, chunk.Colors, 0, n);
            canvas.DrawAtlas(atlas, chunk.Sources, chunk.Transforms, chunk.Colors, SKBlendMode.Modulate, Sampling, paint);
            done += n;
        }
        _count = 0;
    }

    void Grow()
    {
        int size = Math.Max(16, _sources.Length * 2);
        Array.Resize(ref _sources, size);
        Array.Resize(ref _transforms, size);
        Array.Resize(ref _colors, size);
    }
}
