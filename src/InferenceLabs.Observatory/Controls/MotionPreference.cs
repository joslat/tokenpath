using System.Runtime.InteropServices;

namespace InferenceLabs.Observatory.Controls;

/// <summary>
/// Reduced motion. Avalonia 12.2 exposes no reduced-motion setting, so on Windows this reads the system's
/// "Show animations in Windows" switch (SPI_GETCLIENTAREAANIMATION); elsewhere it answers false.
/// Hosts can override it with <see cref="ObservatoryOptions.ReducedMotion"/>.
/// </summary>
public static class MotionPreference
{
    const uint SpiGetClientAreaAnimation = 0x1042;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = false)]
    static extern int SystemParametersInfo(uint action, uint param, out int value, uint winIni);

    public static bool IsReduced()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            return SystemParametersInfo(SpiGetClientAreaAnimation, 0, out int on, 0) != 0 && on == 0;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }
}
