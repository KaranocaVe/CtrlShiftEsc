using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Centralized WinUI 3 Fluent 2 motion policy, timing tokens, and reduced-motion detection.
/// Automatically disables animations under headless test harnesses, CLI screenshot automation,
/// XAML design mode, or OS accessibility "Reduce motion" settings so layout and visual state
/// snap deterministically on the first frame.
/// </summary>
public static class MotionPolicy
{
    private static readonly Lazy<bool> CachedOsReducedMotion = new(QueryOsReducedMotion);

    /// <summary>
    /// Set to <see langword="true"/> by headless test initialization so assertions observe
    /// synchronous final layout/transform values with zero in-flight frames.
    /// </summary>
    public static bool ForceDisabled { get; set; }

    /// <summary>
    /// Optional override used by tests to exercise enabled or disabled motion paths
    /// deterministically regardless of host OS accessibility settings (e.g. Windows Server
    /// runners where <c>SPI_GETCLIENTAREAANIMATION</c> defaults to disabled).
    /// </summary>
    public static bool? OverrideEnabled { get; set; }

    /// <summary>WinUI 3 Fluent 2 Decelerate / FastOutSlowIn curve: cubic-bezier(0.1, 0.9, 0.2, 1.0).</summary>
    public static readonly SplineEasing DecelerateEasing = new(0.1, 0.9, 0.2, 1.0);

    /// <summary>WinUI 3 Fluent 2 Accelerate exit curve: cubic-bezier(0.7, 0.0, 1.0, 0.5).</summary>
    public static readonly SplineEasing AccelerateEasing = new(0.7, 0.0, 1.0, 0.5);

    public static readonly TimeSpan NavPillDuration = TimeSpan.FromMilliseconds(240);
    public static readonly TimeSpan NavPaneDuration = TimeSpan.FromMilliseconds(180);
    public static readonly TimeSpan DrawerOpenDuration = TimeSpan.FromMilliseconds(200);
    public static readonly TimeSpan DrawerCloseDuration = TimeSpan.FromMilliseconds(150);
    public static readonly TimeSpan PageEntranceDuration = TimeSpan.FromMilliseconds(200);
    public static readonly TimeSpan PerfDetailEntranceDuration = TimeSpan.FromMilliseconds(150);
    public static readonly TimeSpan BannerEntranceDuration = TimeSpan.FromMilliseconds(160);

    public static bool IsEnabled
    {
        get
        {
            if (ForceDisabled || Design.IsDesignMode)
            {
                return false;
            }

            if (OverrideEnabled.HasValue)
            {
                return OverrideEnabled.Value;
            }

            if (Application.Current is App { IsAutomationRun: true })
            {
                return false;
            }

            return !CachedOsReducedMotion.Value;
        }
    }

    public static void ApplyMotionClass(Window window)
    {
        window.Classes.Set("motion-enabled", IsEnabled);
    }

    private const uint SpiGetClientAreaAnimation = 0x1042;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(
        uint uiAction,
        uint uiParam,
        [MarshalAs(UnmanagedType.Bool)] out bool pvParam,
        uint fWinIni);

    private static bool QueryOsReducedMotion()
    {
        string? envOverride = Environment.GetEnvironmentVariable("CSE_REDUCED_MOTION");
        if (string.Equals(envOverride, "1", StringComparison.Ordinal) ||
            string.Equals(envOverride, "true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (OperatingSystem.IsWindows())
        {
            try
            {
                if (SystemParametersInfoW(SpiGetClientAreaAnimation, 0, out bool clientAnimEnabled, 0))
                {
                    return !clientAnimEnabled;
                }
            }
            catch
            {
                // Ignore if P/Invoke unavailable
            }
        }
        else if (OperatingSystem.IsLinux())
        {
            string? gtkAnim = Environment.GetEnvironmentVariable("GTK_ENABLE_ANIMATIONS");
            if (string.Equals(gtkAnim, "0", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
