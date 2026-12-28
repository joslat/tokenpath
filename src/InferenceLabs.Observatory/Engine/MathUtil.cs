using SkiaSharp;

namespace InferenceLabs.Observatory.Engine;

/// <summary>Small numeric, easing, hashing and colour helpers used by the scenes, the painters and the simulator.</summary>
internal static class MathUtil
{
    /// <summary>Limits <paramref name="x"/> to the range 0..1; NaN becomes 0.</summary>
    public static float Clamp01(float x) => x > 0f ? (x < 1f ? x : 1f) : 0f;

    /// <summary>Hermite ease between two edges: 0 at or below <paramref name="edge0"/>, 1 at or above <paramref name="edge1"/>.</summary>
    public static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Clamp01((x - edge0) / (edge1 - edge0));
        return t * t * (3f - 2f * t);
    }

    /// <summary>Fast start, gentle stop: 1 − (1 − t)³ for t in 0..1.</summary>
    public static float EaseOutCubic(float t)
    {
        float u = 1f - Clamp01(t);
        return 1f - u * u * u;
    }

    /// <summary>
    /// Moves <paramref name="current"/> toward <paramref name="target"/> by exponential decay at
    /// <paramref name="rate"/> per second, the same at any frame rate; snaps once it is within 0.001.
    /// </summary>
    public static float Approach(float current, float target, float rate, float dt)
    {
        float next = current + (target - current) * (1f - MathF.Exp(-rate * dt));
        return MathF.Abs(target - next) < 1e-3f ? target : next;
    }

    /// <summary>A well-mixed 32-bit hash of <paramref name="x"/> (golden-ratio offset, then the MurmurHash3 finaliser).</summary>
    public static uint Hash(uint x)
    {
        x += 0x9E3779B9u;
        x ^= x >> 16;
        x *= 0x85EBCA6Bu;
        x ^= x >> 13;
        x *= 0xC2B2AE35u;
        x ^= x >> 16;
        return x;
    }

    /// <summary><see cref="Hash"/> mapped to a float in [0, 1): the same input always gives the same value.</summary>
    public static float Hash01(uint x) => (Hash(x) >> 8) * (1f / 16777216f);

    /// <summary>The colour with its alpha replaced by <paramref name="alpha"/> (0..1).</summary>
    public static SKColor WithAlpha(SKColor color, float alpha) => color.WithAlpha((byte)(Clamp01(alpha) * 255f + 0.5f));

    /// <summary>The colour moved toward white by <paramref name="amount"/> (0..1), alpha unchanged.</summary>
    public static SKColor WhiteMix(SKColor color, float amount)
    {
        float t = Clamp01(amount);
        return new SKColor(
            (byte)(color.Red + (255 - color.Red) * t + 0.5f),
            (byte)(color.Green + (255 - color.Green) * t + 0.5f),
            (byte)(color.Blue + (255 - color.Blue) * t + 0.5f),
            color.Alpha);
    }

    /// <summary>
    /// Blends two colours in the Oklab space (perceptually even, so mid-points do not go muddy or dark);
    /// alpha is blended linearly.
    /// </summary>
    public static SKColor MixOklab(SKColor a, SKColor b, float t)
    {
        t = Clamp01(t);
        if (t <= 0f) return a;
        if (t >= 1f) return b;
        var (l1, a1, b1) = ToOklab(a);
        var (l2, a2, b2) = ToOklab(b);
        var (r, g, bl) = FromOklab(l1 + (l2 - l1) * t, a1 + (a2 - a1) * t, b1 + (b2 - b1) * t);
        return new SKColor(Encode(r), Encode(g), Encode(bl), (byte)(a.Alpha + (b.Alpha - a.Alpha) * t + 0.5f));
    }

    // ---- Oklab (Björn Ottosson's published matrices) -------------------------------------------

    static (float L, float A, float B) ToOklab(SKColor c)
    {
        float r = Decode(c.Red), g = Decode(c.Green), b = Decode(c.Blue);
        float l = MathF.Cbrt(0.4122214708f * r + 0.5363325363f * g + 0.0514459929f * b);
        float m = MathF.Cbrt(0.2119034982f * r + 0.6806995451f * g + 0.1073969566f * b);
        float s = MathF.Cbrt(0.0883024619f * r + 0.2817188376f * g + 0.6299787005f * b);
        return (
            0.2104542553f * l + 0.7936177850f * m - 0.0040720468f * s,
            1.9779984951f * l - 2.4285922050f * m + 0.4505937099f * s,
            0.0259040371f * l + 0.7827717662f * m - 0.8086757660f * s);
    }

    static (float R, float G, float B) FromOklab(float lightness, float a, float b)
    {
        float l = lightness + 0.3963377774f * a + 0.2158037573f * b;
        float m = lightness - 0.1055613458f * a - 0.0638541728f * b;
        float s = lightness - 0.0894841775f * a - 1.2914855480f * b;
        l = l * l * l; m = m * m * m; s = s * s * s;
        return (
            4.0767416621f * l - 3.3077115913f * m + 0.2309699292f * s,
            -1.2684380046f * l + 2.6097574011f * m - 0.3413193965f * s,
            -0.0041960863f * l - 0.7034186147f * m + 1.7076147010f * s);
    }

    // sRGB transfer function: byte to linear light and back.
    static float Decode(byte v)
    {
        float c = v / 255f;
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }

    static byte Encode(float linear)
    {
        float c = linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
        return (byte)(Clamp01(c) * 255f + 0.5f);
    }
}
