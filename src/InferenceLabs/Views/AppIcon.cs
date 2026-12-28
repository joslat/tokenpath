using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace InferenceLabs;

/// <summary>
/// Tokenpath's mark, drawn as vectors on a 256-unit grid: a path that enters at the top left, runs down through the
/// serving stack's layers to the GPU, turns there and comes back up as an arrow. An orange bead goes down it (the
/// prompt) and a blue bead comes back up (a token), the colours Observe uses for prompts and tokens. Below 40 px it
/// drops the layers and glows and thickens the path, so it still reads at 16 px. docs/brand/tokenpath-mark.svg is
/// the same drawing, with the same coordinates.
/// </summary>
public sealed class AppIcon : Control
{
    // The road: in from the left, down the left leg, round the turn at the GPU, up the right leg.
    static readonly Geometry Road = Geometry.Parse("M 40,62 L 58,62 Q 76,62 76,80 L 76,146 A 52,52 0 0 0 180,146 L 180,78");
    static readonly Geometry Arrow = Geometry.Parse("M 158,92 L 180,68 L 202,92");

    static readonly Color Prompt = Color.Parse("#f07a2a");
    static readonly Color Gpu = Color.Parse("#9be01c");
    static readonly Color Token = Color.Parse("#3d98f5");

    static readonly IBrush Tile = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Color.Parse("#1b2a11"), 0), new GradientStop(Color.Parse("#090d06"), 1) },
    }.ToImmutable();
    static readonly IBrush TileEdge = new ImmutableSolidColorBrush(Color.Parse("#34481f"));
    static readonly IBrush Layer = new ImmutableSolidColorBrush(Color.FromArgb(0x1c, 0xff, 0xff, 0xff));
    // Across the road's bounds (x 40 to 180): orange down the left leg, green at the turn, blue up the right leg.
    static readonly IBrush RoadInk = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
        GradientStops = { new GradientStop(Prompt, 0), new GradientStop(Prompt, 0.28), new GradientStop(Gpu, 0.63), new GradientStop(Token, 1) },
    }.ToImmutable();
    static readonly IBrush TokenInk = new ImmutableSolidColorBrush(Token);
    static readonly IBrush GpuInk = new ImmutableSolidColorBrush(Gpu);
    static readonly IBrush GpuGlow = new ImmutableSolidColorBrush(Color.FromArgb(0x38, Gpu.R, Gpu.G, Gpu.B));
    static readonly IBrush PromptGlow = new ImmutableSolidColorBrush(Color.FromArgb(0x60, Prompt.R, Prompt.G, Prompt.B));
    static readonly IBrush TokenGlow = new ImmutableSolidColorBrush(Color.FromArgb(0x60, Token.R, Token.G, Token.B));
    static readonly IBrush PromptBead = new ImmutableSolidColorBrush(Color.Parse("#ffe0c2"));
    static readonly IBrush TokenBead = new ImmutableSolidColorBrush(Color.Parse("#d6eaff"));

    /// <summary>Draw the rounded tile behind the mark (on for the app icon, off on busy backgrounds).</summary>
    public bool ShowTile { get; set; } = true;

    public override void Render(DrawingContext dc)
    {
        double size = Math.Min(Bounds.Width, Bounds.Height);
        if (size <= 0) return;
        bool small = size < 40;
        double s = size / 256.0;
        using (dc.PushTransform(Matrix.CreateTranslation((Bounds.Width - size) / 2 / s, (Bounds.Height - size) / 2 / s) * Matrix.CreateScale(s, s)))
        {
            if (ShowTile)
                dc.DrawRectangle(Tile, new Pen(TileEdge, small ? 0 : 6), new RoundedRect(new Rect(3, 3, 250, 250), 58));
            if (!small)
            {
                // The stack's layers the road crosses, and the GPU's glow at the turn.
                var layer = new Pen(Layer, 5, lineCap: PenLineCap.Round);
                foreach (var y in new[] { 92.0, 124.0, 156.0 })
                    dc.DrawLine(layer, new Point(36, y), new Point(220, y));
                dc.DrawEllipse(GpuGlow, null, new Point(128, 208), 50, 20);
                dc.DrawRectangle(GpuInk, null, new RoundedRect(new Rect(98, 214, 60, 12), 6));
            }
            if (!small)
            {
                // Under the road, so only a halo shows beside it.
                dc.DrawEllipse(PromptGlow, null, new Point(76, 118), 21, 21);
                dc.DrawEllipse(TokenGlow, null, new Point(180, 132), 21, 21);
            }
            double w = small ? 30 : 22;
            dc.DrawGeometry(null, new Pen(RoadInk, w, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), Road);
            dc.DrawGeometry(null, new Pen(TokenInk, w, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), Arrow);
            double bead = small ? 11 : 8.5;
            dc.DrawEllipse(PromptBead, null, new Point(76, 118), bead, bead);
            dc.DrawEllipse(TokenBead, null, new Point(180, 132), bead, bead);
        }
    }
}
