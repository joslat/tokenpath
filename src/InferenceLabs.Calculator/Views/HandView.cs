using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using InferenceLabs.Calculator.Guide;
using InferenceLabs.Calculator.ViewModels;

namespace InferenceLabs.Calculator.Views;

/// <summary>
/// A left hand, palm towards you. Five fingers are five questions, each segment one formula with its live value,
/// and the palm holds the answer. Dark segment: not yet; green outline: formula rebuilt; solid green: remembered.
/// Click a segment (or move with the arrow keys and press Enter) to run <see cref="Command"/> with its <see cref="StepId"/>.
/// </summary>
public class HandView : Control, ICustomHitTest
{
    public static readonly StyledProperty<HandState?> StateProperty = AvaloniaProperty.Register<HandView, HandState?>(nameof(State));
    public static readonly StyledProperty<ICommand?> CommandProperty = AvaloniaProperty.Register<HandView, ICommand?>(nameof(Command));
    public HandState? State { get => GetValue(StateProperty); set => SetValue(StateProperty, value); }
    public ICommand? Command { get => GetValue(CommandProperty); set => SetValue(CommandProperty, value); }

    static HandView()
    {
        AffectsRender<HandView>(StateProperty, IsFocusedProperty);
        FocusableProperty.OverrideDefaultValue<HandView>(true);
    }

    // The drawing is made in a 532 × 594 box whose left edge is at x = -36, as in the original design.
    const double BoxX = -36, BoxW = 532, BoxH = 594;
    static readonly (double X, double Y, double Len, double W, double Rot)[] Shape =
        [(82, 430, 222, 94, -20), (150, 352, 246, 84, -4), (243, 340, 300, 84, 0), (336, 350, 256, 84, 4), (426, 374, 176, 84, 9)];
    static readonly Geometry Palm = Geometry.Parse("M106 330 Q104 318 118 318 L452 330 Q472 332 470 352 L446 520 Q436 590 372 590 L214 590 Q150 590 118 530 L58 430 Z");

    static readonly IBrush Skin = Brush.Parse("#121A0C"), Segment = Brush.Parse("#23291F"), Green = Brush.Parse("#8FD400"), Ink = Brushes.White, Dark = Brush.Parse("#0B0E0A");
    static readonly IPen Outline = new Pen(Brush.Parse("#76B900"), 5), Rebuilt = new Pen(Green, 3), Hover = new Pen(Brushes.White, 3), FocusRing = new Pen(Brushes.White, 5);
    static readonly Typeface Semi = new("Inter", FontStyle.Normal, FontWeight.SemiBold), Bold = new("Inter", FontStyle.Normal, FontWeight.Bold);

    StepId? _hover, _pressed;
    int _focus = -1;
    double _scale = 1, _ox, _oy;

    static IEnumerable<StepId> Order => Hand.Task.Steps;

    void Layout()
    {
        _scale = Math.Max(.01, Math.Min(Bounds.Width / BoxW, Bounds.Height / BoxH));
        _ox = (Bounds.Width - BoxW * _scale) / 2 - BoxX * _scale;
        _oy = (Bounds.Height - BoxH * _scale) / 2;
    }

    static Matrix FingerTransform(int i) => Matrix.CreateRotation(Shape[i].Rot * Math.PI / 180) * Matrix.CreateTranslation(Shape[i].X, Shape[i].Y);
    static Rect FingerRect(int i) => new(-Shape[i].W / 2, -Shape[i].Len - 8, Shape[i].W, Shape[i].Len + 70);
    static Rect SegmentRect(int i, int k, int count)
    {
        var (_, _, len, w, _) = Shape[i];
        var sh = len / count;
        return new Rect(-w / 2 + 5, -(k + 1) * sh + 4, w - 10, sh - 8);
    }

    public override void Render(DrawingContext c)
    {
        if (State is not { Fingers.Length: 5 } state || Bounds.Width < 40 || Bounds.Height < 40) return;
        Layout();
        using var _ = c.PushTransform(Matrix.CreateScale(_scale, _scale) * Matrix.CreateTranslation(_ox, _oy));

        // The outline of the whole hand: stroke every part, then fill them all, so only the outer edge stays green.
        c.DrawGeometry(null, Outline, Palm);
        for (var i = 0; i < 5; i++)
            using (c.PushTransform(FingerTransform(i))) c.DrawRectangle(null, Outline, FingerRect(i), Shape[i].W / 2.1, Shape[i].W / 2.1);
        c.DrawGeometry(Skin, null, Palm);
        for (var i = 0; i < 5; i++)
            using (c.PushTransform(FingerTransform(i))) c.DrawRectangle(Skin, null, FingerRect(i), Shape[i].W / 2.1, Shape[i].W / 2.1);

        for (var i = 0; i < 5; i++)
        {
            var segs = state.Fingers[i].Segments;
            using (c.PushTransform(FingerTransform(i)))
                for (var k = 0; k < segs.Length; k++)
                {
                    var seg = segs[k];
                    var r = SegmentRect(i, k, segs.Length);
                    double radius = k == segs.Length - 1 ? 32 : 14;
                    var done = seg.Progress >= 2;
                    c.DrawRectangle(done ? Green : Segment, null, r, radius, radius);
                    var pen = IsFocused && _focus >= 0 && Order.ElementAt(_focus) == seg.Id ? FocusRing : _hover == seg.Id ? Hover : seg.Progress == 1 ? Rebuilt : null;
                    if (pen is not null) c.DrawRectangle(null, pen, r.Deflate(pen.Thickness / 2), radius, radius);
                    var ink = done ? Dark : Ink;
                    Text(c, seg.Label, r.Center.X, r.Center.Y - 12, 15.5, Semi, ink, r.Width - 8);
                    Text(c, seg.Value, r.Center.X, r.Center.Y + 12, 20, Bold, ink, r.Width - 8);
                }
        }

        // The question each finger answers, at its tip.
        for (var i = 0; i < 5; i++)
        {
            var (x, y, len, _, rot) = Shape[i];
            double a = rot * Math.PI / 180, l = len + 24;
            Text(c, state.Fingers[i].Name, x + Math.Sin(a) * l, Math.Max(14, y - Math.Cos(a) * l - 8), 23, Bold, Green, 200);
        }

        Text(c, state.PalmBig, 285, 448, 40, Bold, Ink, 330);
        Text(c, state.PalmSmall, 285, 488, 17, Semi, Ink, 330);
        Text(c, state.Remembered, 285, 542, 16, Semi, Green, 330);
    }

    /// <summary>Text centred on (x, y), made smaller until it fits <paramref name="width"/>.</summary>
    static void Text(DrawingContext c, string text, double x, double y, double size, Typeface face, IBrush brush, double width)
    {
        var f = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush);
        if (f.Width > width && width > 0)
            f = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, Math.Max(9, size * width / f.Width), brush);
        c.DrawText(f, new Point(x - f.Width / 2, y - f.Height / 2));
    }

    /// <summary>The whole box takes the pointer, also between the fingers, so hovering never flickers.</summary>
    public bool HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    /// <summary>The segment under a point of this control, if any.</summary>
    public StepId? SegmentAt(Point p)
    {
        if (State is not { Fingers.Length: 5 } state) return null;
        Layout();
        var box = new Point((p.X - _ox) / _scale, (p.Y - _oy) / _scale);
        for (var i = 0; i < 5; i++)
        {
            if (!FingerTransform(i).TryInvert(out var back)) continue;
            var local = back.Transform(box);
            var segs = state.Fingers[i].Segments;
            for (var k = 0; k < segs.Length; k++)
                if (SegmentRect(i, k, segs.Length).Contains(local)) return segs[k].Id;
        }
        return null;
    }

    /// <summary>The centre of a segment in this control's coordinates, for tests and keyboard focus.</summary>
    public Point? CentreOf(StepId id)
    {
        if (State is not { Fingers.Length: 5 } state) return null;
        Layout();
        for (var i = 0; i < 5; i++)
        {
            var segs = state.Fingers[i].Segments;
            var k = Array.FindIndex(segs, s => s.Id == id);
            if (k < 0) continue;
            var box = FingerTransform(i).Transform(SegmentRect(i, k, segs.Length).Center);
            return new Point(box.X * _scale + _ox, box.Y * _scale + _oy);
        }
        return null;
    }

    void SetHover(StepId? id)
    {
        if (id == _hover) return;
        _hover = id;
        Cursor = id is null ? Cursor.Default : new Cursor(StandardCursorType.Hand);
        ToolTip.SetTip(this, id is { } s && Hand.FingerOf(s) is { } f ? $"{f.Title}. {f.Mnemonic}\n{Steps.Get(s).Question}" : null);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e) { base.OnPointerMoved(e); SetHover(SegmentAt(e.GetPosition(this))); }
    protected override void OnPointerExited(PointerEventArgs e) { base.OnPointerExited(e); SetHover(null); }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _pressed = SegmentAt(e.GetPosition(this));
        if (_pressed is not null) e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        var id = SegmentAt(e.GetPosition(this));
        if (id is not null && id == _pressed) { e.Handled = true; Open(id.Value); }
        _pressed = null;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
        var n = Order.Count();
        switch (e.Key)
        {
            case Key.Right or Key.Down: _focus = (_focus + 1) % n; break;
            case Key.Left or Key.Up: _focus = _focus <= 0 ? n - 1 : _focus - 1; break;
            case Key.Enter or Key.Space when _focus >= 0: Open(Order.ElementAt(_focus)); e.Handled = true; return;
            default: return;
        }
        e.Handled = true;
        InvalidateVisual();
    }


    void Open(StepId id)
    {
        if (Command?.CanExecute(id) == true) Command.Execute(id);
    }
}
