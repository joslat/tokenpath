using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using InferenceLabs.Observatory.Rendering;
using InferenceLabs.Observatory.Replay;
using SkiaSharp;

namespace InferenceLabs.Observatory.Controls;

/// <summary>
/// Records what a control shows as an animated GIF: it renders the control a few times a second on the UI thread and
/// hands the pixels to a background encoder (<see cref="GifWriter"/>). A frame that matches the one before only extends
/// that frame's time on screen, and a long hold (a paused card) is cut short, so the GIF keeps moving.
/// </summary>
public sealed class GifCapture : IDisposable
{
    public const int FramesPerSecond = 8;
    public const double MaxSeconds = 90;
    public const double MaxHoldSeconds = 3;
    public const double LastFrameSeconds = 1.5;
    public const int MaxWidth = 1200;

    readonly Visual _target;
    readonly DispatcherTimer _timer;
    readonly Channel<(byte[] Pixels, double At)> _frames = Channel.CreateBounded<(byte[], double)>(
        new BoundedChannelOptions(12) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true, SingleWriter = true });
    readonly Stopwatch _clock = new();
    Task<int>? _encoder;
    int _width, _height;
    double _scale;
    bool _stopped;

    /// <param name="target">The control to record, at its current size.</param>
    /// <param name="path">Where the GIF goes.</param>
    public GifCapture(Visual target, string path)
    {
        _target = target;
        Path = path;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000.0 / FramesPerSecond) };
        _timer.Tick += (_, _) => Capture();
    }

    public string Path { get; }
    public double Seconds => _clock.Elapsed.TotalSeconds;
    public bool Running => _clock.IsRunning && !_stopped;
    /// <summary>Raised on the UI thread when the capture reaches <see cref="MaxSeconds"/> of recording (pauses
    /// included); the host then stops it.</summary>
    public event Action? LimitReached;
    /// <summary>Raised on the UI thread when the encoder failed (a full disk, say): the host stops it at once, and
    /// <see cref="StopAsync"/> throws the encoder's error.</summary>
    public event Action? Failed;

    /// <summary>The app's own colours, kept exact in the GIF's palette.</summary>
    static IEnumerable<(byte, byte, byte)> AppColours() =>
        typeof(Palette).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(SKColor))
            .Select(f => (SKColor)f.GetValue(null)!)
            .Select(c => (c.Red, c.Green, c.Blue));

    public void Start()
    {
        var size = _target.Bounds.Size;
        if (size.Width < 2 || size.Height < 2) throw new InvalidOperationException("Nothing to record: the page has no size yet.");
        _scale = Math.Min(1, MaxWidth / size.Width);
        _width = Math.Max(1, (int)(size.Width * _scale));
        _height = Math.Max(1, (int)(size.Height * _scale));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        _encoder = Task.Run(EncodeAsync);
        _clock.Start();
        Capture();
        _timer.Start();
    }

    void Capture()
    {
        if (_stopped) return;
        if (_encoder is { IsFaulted: true }) { _timer.Stop(); Failed?.Invoke(); return; }
        if (Seconds >= MaxSeconds) { _timer.Stop(); LimitReached?.Invoke(); return; }
        // The GIF keeps its first size. A page resized since is scaled to fit inside it, top left, on the background.
        var size = _target.Bounds.Size;
        if (size.Width < 2 || size.Height < 2) return;
        bool resized = (int)(size.Width * _scale) != _width || (int)(size.Height * _scale) != _height;
        double scale = resized ? Math.Min(_width / size.Width, _height / size.Height) : _scale;
        using var rtb = new RenderTargetBitmap(new PixelSize(_width, _height), new Vector(96 * scale, 96 * scale));
        rtb.Render(_target);
        var pixels = new byte[_width * _height * 4];
        var pin = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try { rtb.CopyPixels(new PixelRect(0, 0, _width, _height), pin.AddrOfPinnedObject(), pixels.Length, _width * 4); }
        finally { pin.Free(); }
        if (resized)
            for (int i = 0; i < pixels.Length; i += 4)
                if (pixels[i + 3] == 0) { pixels[i] = Palette.Bg.Blue; pixels[i + 1] = Palette.Bg.Green; pixels[i + 2] = Palette.Bg.Red; pixels[i + 3] = 255; }
        _frames.Writer.TryWrite((pixels, Seconds));
    }

    async Task<int> EncodeAsync()
    {
        await using var file = new FileStream(Path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        using var gif = new GifWriter(file, _width, _height, AppColours());
        byte[]? pending = null;
        double pendingAt = 0;
        await foreach (var (pixels, at) in _frames.Reader.ReadAllAsync())
        {
            if (pending is not null && pixels.AsSpan().SequenceEqual(pending)) continue;   // the same picture: it stays longer
            if (pending is not null) gif.AddFrame(pending, _width * 4, Centiseconds(at - pendingAt));
            pending = pixels;
            pendingAt = at;
        }
        if (pending is not null) gif.AddFrame(pending, _width * 4, Centiseconds(LastFrameSeconds));
        gif.Finish();
        return gif.Frames;
    }

    static int Centiseconds(double seconds) => (int)Math.Round(Math.Clamp(seconds, 0.02, MaxHoldSeconds) * 100);

    /// <summary>Stops and finishes the file. Returns its path and frame count, or null (and no file) when nothing was
    /// recorded. When the encoder failed, deletes the partial file and throws its error.</summary>
    public async Task<(string Path, int Frames)?> StopAsync()
    {
        if (_stopped) return null;
        _stopped = true;
        _timer.Stop();
        _clock.Stop();
        _frames.Writer.TryComplete();
        int frames;
        try { frames = _encoder is null ? 0 : await _encoder; }
        catch
        {
            Delete();
            throw;
        }
        if (frames > 0) return (Path, frames);
        Delete();
        return null;
    }

    void Delete()
    {
        try { File.Delete(Path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A path in <paramref name="folder"/> named after the session and the time, with -2, -3… when a GIF of
    /// that name already exists (a second one started in the same second).</summary>
    public static string NewPath(string folder, string name, DateTime now)
    {
        string stem = System.IO.Path.Combine(folder, $"{name}-{now:yyyyMMdd-HHmmss}");
        string path = stem + ".gif";
        for (int n = 2; File.Exists(path); n++) path = $"{stem}-{n}.gif";
        return path;
    }

    public void Dispose()
    {
        if (_stopped) return;
        _stopped = true;
        _timer.Stop();
        _frames.Writer.TryComplete();
    }
}
