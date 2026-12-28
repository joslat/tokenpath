using System.Numerics;

namespace InferenceLabs.Observatory.Engine;

/// <summary>
/// A wire that particles travel along, stored as points spaced evenly by arc length. Because the spacing is
/// even, "a fraction p of the way along" is an index lookup, and a particle moving at a constant rate in p
/// moves at a constant speed on screen, corners included.
/// </summary>
public sealed class SampledRoute
{
    SampledRoute(Vector2[] positions, float totalLength)
    {
        Positions = positions;
        TotalLength = totalLength;
    }

    /// <summary>The evenly spaced samples, first at the start of the wire and last at its end. Treat as read-only.</summary>
    public Vector2[] Positions { get; }

    /// <summary>Length of the wire in DIPs.</summary>
    public float TotalLength { get; }

    /// <summary>
    /// Builds a route through <paramref name="points"/>, rounding every interior corner with a curve of about
    /// <paramref name="cornerRadius"/> (shrunk where the neighbouring segments are short), then resamples it.
    /// </summary>
    /// <param name="samples">How many evenly spaced samples to keep; 0 picks one about every 3 DIPs.</param>
    public static SampledRoute Polyline(ReadOnlySpan<Vector2> points, float cornerRadius, int samples = 0)
    {
        if (points.IsEmpty) throw new ArgumentException("A route needs at least one point.", nameof(points));
        var dense = Densify(points, cornerRadius);

        // Cumulative length along the dense outline.
        var along = new float[dense.Count];
        for (int i = 1; i < dense.Count; i++) along[i] = along[i - 1] + Vector2.Distance(dense[i - 1], dense[i]);
        float total = along[^1];

        int n = samples > 1 ? samples : Math.Clamp((int)MathF.Ceiling(total / 3f) + 1, 2, 4096);
        var even = new Vector2[n];
        int seg = 0;
        for (int k = 0; k < n; k++)
        {
            float target = total * k / (n - 1);
            while (seg < dense.Count - 2 && along[seg + 1] < target) seg++;
            if (dense.Count == 1) { even[k] = dense[0]; continue; }
            float span = along[seg + 1] - along[seg];
            float u = span > 1e-6f ? Math.Clamp((target - along[seg]) / span, 0f, 1f) : 0f;
            even[k] = Vector2.Lerp(dense[seg], dense[seg + 1], u);
        }
        return new SampledRoute(even, total);
    }

    /// <summary>The point a fraction <paramref name="progress"/> (0..1) of the way along, and the unit direction of travel there.</summary>
    internal void Sample(float progress, out Vector2 position, out Vector2 direction)
    {
        var pts = Positions;                      // always at least two samples
        float f = MathUtil.Clamp01(progress) * (pts.Length - 1);
        int i = Math.Min((int)f, pts.Length - 2);
        var a = pts[i];
        var b = pts[i + 1];
        position = Vector2.Lerp(a, b, f - i);
        var d = b - a;
        float len = d.Length();
        direction = len > 1e-5f ? d / len : Vector2.UnitX;
    }

    // The corner points with each interior corner replaced by a short quadratic curve, as a dense outline.
    static List<Vector2> Densify(ReadOnlySpan<Vector2> points, float radius)
    {
        var pts = new List<Vector2>(points.Length);
        foreach (var p in points)
            if (pts.Count == 0 || Vector2.DistanceSquared(pts[^1], p) > 1e-8f) pts.Add(p);

        var dense = new List<Vector2>(pts.Count * 8) { pts[0] };
        for (int i = 1; i < pts.Count - 1; i++)
        {
            Vector2 prev = pts[i - 1], corner = pts[i], next = pts[i + 1];
            float lenIn = Vector2.Distance(prev, corner), lenOut = Vector2.Distance(corner, next);
            var dirIn = (corner - prev) / lenIn;
            var dirOut = (next - corner) / lenOut;
            float turn = MathF.Acos(Math.Clamp(Vector2.Dot(dirIn, dirOut), -1f, 1f));
            if (radius <= 0f || turn < 0.01f || turn > MathF.PI - 0.01f)
            {
                dense.Add(corner);
                continue;
            }
            // Where the curve leaves each segment: the tangent distance of a circle of this radius,
            // but never more than half a segment, so neighbouring corners cannot overlap.
            float cut = MathF.Min(radius * MathF.Tan(turn / 2f), MathF.Min(lenIn, lenOut) / 2f);
            var start = corner - dirIn * cut;
            var end = corner + dirOut * cut;
            int steps = Math.Clamp((int)MathF.Ceiling(cut * turn / 1.5f), 3, 24);
            for (int s = 0; s <= steps; s++)
            {
                float u = (float)s / steps, w = 1f - u;
                dense.Add(w * w * start + 2f * w * u * corner + u * u * end);
            }
        }
        if (pts.Count > 1) dense.Add(pts[^1]);
        return dense;
    }
}
