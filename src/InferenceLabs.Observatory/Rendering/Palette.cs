using SkiaSharp;

namespace InferenceLabs.Observatory.Rendering;

/// <summary>The host's palette (InferenceLabs.Skin) as Skia colours: NVIDIA green on near-black, three chart slots.</summary>
public static class Palette
{
    public static readonly SKColor Bg = SKColor.Parse("#0b0e0a");
    public static readonly SKColor Panel = SKColor.Parse("#0f140c");
    public static readonly SKColor Card = SKColor.Parse("#121a0c");
    public static readonly SKColor CardHi = SKColor.Parse("#17220f");
    /// <summary>Panel borders only: too faint (about 1.4:1) for anything that carries meaning.</summary>
    public static readonly SKColor Line = SKColor.Parse("#2a3622");
    /// <summary>Outlines that carry meaning (empty batch slots, the queue box, meter tracks, chart baselines): at least 3.2:1.</summary>
    public static readonly SKColor Outline = SKColor.Parse("#607354");
    public static readonly SKColor Ink = SKColor.Parse("#edf3e6");
    public static readonly SKColor Soft = SKColor.Parse("#a5b29d");
    /// <summary>Small secondary text: at least 4.8:1 on every background, still clearly dimmer than <see cref="Soft"/>.</summary>
    public static readonly SKColor Dim = SKColor.Parse("#838f7c");
    public static readonly SKColor Nv = SKColor.Parse("#76b900");
    public static readonly SKColor G = SKColor.Parse("#8fd400");
    public static readonly SKColor Amb = SKColor.Parse("#f0c050");
    public static readonly SKColor Code = SKColor.Parse("#070906");
    public static readonly SKColor CodeInk = SKColor.Parse("#d7f0a8");

    public static readonly SKColor Good = SKColor.Parse("#0aac23");
    public static readonly SKColor GoodText = SKColor.Parse("#53c556");
    public static readonly SKColor Warn = SKColor.Parse("#fbb315");
    public static readonly SKColor Critical = SKColor.Parse("#dc3c3d");
    public static readonly SKColor CriticalText = SKColor.Parse("#ff7b7b");
    public static readonly SKColor Info = SKColor.Parse("#8fb4ff");

    /// <summary>Chart slot 1: decode, tokens, running.</summary>
    public static readonly SKColor S1 = SKColor.Parse("#338ced");
    /// <summary>Chart slot 2: queue and prefill (TTFT), prompts, waiting.</summary>
    public static readonly SKColor S2 = SKColor.Parse("#e76624");
    /// <summary>Chart slot 3: the tool step.</summary>
    public static readonly SKColor S3 = SKColor.Parse("#00a888");
    public static readonly SKColor GridLine = SKColor.Parse("#2b3326");
    public static readonly SKColor Ink2 = SKColor.Parse("#9c9c9c");
    /// <summary>Traffic from clients that are not our agents.</summary>
    public static readonly SKColor External = SKColor.Parse("#9c9c9c");
}
