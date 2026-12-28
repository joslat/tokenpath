using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using Avalonia.Threading;
using InferenceLabs.Observatory.Rendering;
using SkiaSharp;

namespace InferenceLabs.Observatory.Controls;

/// <summary>
/// Shows an <see cref="ISkiaScene"/> in the Avalonia tree. Each frame the control hands the compositor a custom
/// draw operation, which ticks the scene by the wall-clock time since the last frame and paints it straight onto
/// the compositor's Skia canvas, on the render thread. While <see cref="ISkiaScene.IsAnimating"/> holds it asks for
/// a frame every vsync; between animations it repaints a few times a second, so live numbers stay current.
/// </summary>
public class SkiaSceneHost : Control, ICustomHitTest
{
    const double ResumeStep = 1.0 / 60;         // the first tick after an idle stretch: motion resumes, it does not jump
    const int IdleChecksPerRepaint = 5;          // idle: check for motion every 50 ms, repaint every 250 ms

    readonly ISkiaScene _scene;
    readonly FrameState _state = new();
    readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromMilliseconds(50) };
    bool _frameRequested;
    int _idleChecks;

    public SkiaSceneHost(ISkiaScene scene)
    {
        _scene = scene;
        _idle.Tick += OnIdleTick;
    }

    /// <summary>Asks for a repaint, for example after a property or the hover state changed.</summary>
    public void Poke()
    {
        if (!_state.Disposed) InvalidateVisual();
    }

    /// <summary>
    /// Stops drawing and disposes the scene if it is disposable. Waits for a frame in progress to finish first;
    /// calling it again does nothing.
    /// </summary>
    public void DisposeScene()
    {
        _idle.Stop();
        lock (_state.Gate)
        {
            if (_state.Disposed) return;
            _state.Disposed = true;
        }
        (_scene as IDisposable)?.Dispose();     // the render thread checks Disposed under the gate, so it no longer touches the scene
    }

    public override void Render(DrawingContext context)
    {
        var size = Bounds.Size;
        if (_state.Disposed || size.Width < 1 || size.Height < 1) return;
        context.Custom(new SceneDrawOperation(new Rect(size), _scene, _state));
        if (_scene.IsAnimating) RequestFrame();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _frameRequested = false;                 // a request made before a detach may never be answered
        if (!_state.Disposed) _idle.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _idle.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    // The whole rectangle takes pointer input, drawn on or not.
    bool ICustomHitTest.HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    void RequestFrame()
    {
        if (_frameRequested || TopLevel.GetTopLevel(this) is not { } top) return;
        _frameRequested = true;
        top.RequestAnimationFrame(_ =>
        {
            _frameRequested = false;
            InvalidateVisual();
        });
    }

    void OnIdleTick(object? sender, EventArgs e)
    {
        if (_frameRequested || _state.Disposed) return;
        if (_scene.IsAnimating || ++_idleChecks >= IdleChecksPerRepaint)
        {
            _idleChecks = 0;
            InvalidateVisual();
        }
    }

    /// <summary>What the draw operations of one host share: the gate against disposal, and the frame clock.</summary>
    sealed class FrameState
    {
        public readonly Lock Gate = new();
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public double LastFrame = -1;
        public bool WasIdle = true;              // the scene was still after the previous frame
        public volatile bool Disposed;
    }

    sealed class SceneDrawOperation(Rect bounds, ISkiaScene scene, FrameState state) : ICustomDrawOperation
    {
        public Rect Bounds => bounds;

        public bool HitTest(Point p) => bounds.Contains(p);

        // Every frame is new: never let the compositor reuse an earlier one.
        public bool Equals(ICustomDrawOperation? other) => false;

        public void Render(ImmediateDrawingContext context)
        {
            if (context.TryGetFeature<ISkiaSharpApiLeaseFeature>() is not { } feature) return;
            using var lease = feature.Lease();
            var canvas = lease.SkCanvas;
            float width = (float)bounds.Width, height = (float)bounds.Height;
            lock (state.Gate)
            {
                if (state.Disposed) return;
                double now = state.Clock.Elapsed.TotalSeconds;
                double dt = state.LastFrame < 0 ? 0 : now - state.LastFrame;   // the scenes clamp long frames themselves
                if (state.WasIdle) dt = Math.Min(dt, ResumeStep);
                state.LastFrame = now;
                int saved = canvas.Save();
                try
                {
                    canvas.ClipRect(new SKRect(0, 0, width, height));
                    scene.Tick(dt);
                    scene.Render(canvas, width, height);
                    state.WasIdle = !scene.IsAnimating;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // An exception here would take down the render thread and the app with it: skip the frame.
                    Trace.TraceError("Observatory scene failed to draw a frame: " + ex);
                }
                finally
                {
                    canvas.RestoreToCount(saved);
                }
            }
        }

        public void Dispose() { }
    }
}
