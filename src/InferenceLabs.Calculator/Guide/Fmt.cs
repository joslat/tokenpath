using System.Globalization;

namespace InferenceLabs.Calculator.Guide;

/// <summary>
/// Numbers the way the sizing drills write them (1,000.5), whatever the host's culture is.
/// The calculator never changes the thread culture: everything it shows or reads goes through here.
/// </summary>
public static class Fmt
{
    /// <summary>The one number style of the calculator.</summary>
    public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("en-US");
    /// <summary>For the number boxes, which otherwise format and parse with the thread culture.</summary>
    public static NumberFormatInfo NumberFormat => Culture.NumberFormat;

    public static string N(double v, int? digits = null)
    {
        var d = digits ?? (Math.Abs(v) < 10 ? 2 : Math.Abs(v) < 100 ? 1 : 0);
        return Math.Round(v, d, MidpointRounding.AwayFromZero).ToString("#,0." + new string('#', d), Culture);
    }
    /// <summary>GB that can be small: up to four decimals below 0.1 GB, so a request's notes never read "0 GB".</summary>
    public static string Gb(double v) => Math.Abs(v) >= .1 || v == 0 ? N(v) : v.ToString("0.0###", Culture);
    /// <summary>A rate per second with its noun: "1 request a second", "4.5 requests a second".</summary>
    public static string PerSecond(double v, string one, string many) => $"{N(v)} {(N(v) == "1" ? one : many)} a second";
    public static string Bytes(double v) => v >= 1048576 ? N(v / 1048576) + " MiB" : N(v / 1024, 1) + " KiB";
    public static string Seconds(double v) => v < .0995 ? N(v * 1000) + " ms" : N(v) + " s";
    public static string Money(double v) => "$" + v.ToString("#,0.00", Culture);
    /// <summary>Money that can be a fraction of a cent: cents from $1, and below that two significant digits.</summary>
    public static string SmallMoney(double v)
    {
        if (v >= 1 || v <= 0) return Money(v);
        int decimals = Math.Min(8, (int)-Math.Floor(Math.Log10(v)) + 1);
        return "$" + v.ToString("F" + decimals, Culture);
    }
    public static string Count(int n, string one, string many) => $"{N(n, 0)} {(n == 1 ? one : many)}";
}
