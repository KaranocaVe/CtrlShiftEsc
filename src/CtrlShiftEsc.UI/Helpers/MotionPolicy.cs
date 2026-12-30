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
public static partial class MotionPolicy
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

    public static readonly TimeSpan NavPillDuration = TimeSpan.FromMilliseconds(220);
    public static readonly TimeSpan NavPaneDuration = TimeSpan.FromMilliseconds(120);
    public static readonly TimeSpan DrawerOpenDuration = TimeSpan.FromMilliseconds(160);
    public static readonly TimeSpan DrawerCloseDuration = TimeSpan.FromMilliseconds(120);
    public static readonly TimeSpan ExpanderDuration = TimeSpan.FromMilliseconds(167);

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
    private const uint KfCFStringEncodingUtf8 = 0x08000100;

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SystemParametersInfoW(
        uint uiAction,
        uint uiParam,
        out int pvParam,
        uint fWinIni);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint CFStringCreateWithCString(nint alloc, string cStr, uint encoding);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial nint CFPreferencesCopyAppValue(nint key, nint applicationId);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static partial bool CFBooleanGetValue(nint boolean);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial nint CFBooleanGetTypeID();

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial nint CFGetTypeID(nint cf);

    [LibraryImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")]
    private static partial void CFRelease(nint cf);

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
                if (SystemParametersInfoW(SpiGetClientAreaAnimation, 0, out int clientAnimEnabled, 0))
                {
                    return clientAnimEnabled == 0;
                }
            }
            catch
            {
                // Ignore if P/Invoke unavailable
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            nint key = nint.Zero;
            nint appId = nint.Zero;
            nint val = nint.Zero;
            try
            {
                key = CFStringCreateWithCString(nint.Zero, "reduceMotion", KfCFStringEncodingUtf8);
                appId = CFStringCreateWithCString(nint.Zero, "com.apple.universalaccess", KfCFStringEncodingUtf8);
                if (key != nint.Zero && appId != nint.Zero)
                {
                    val = CFPreferencesCopyAppValue(key, appId);
                    if (val != nint.Zero && CFGetTypeID(val) == CFBooleanGetTypeID())
                    {
                        return CFBooleanGetValue(val);
                    }
                }
            }
            catch
            {
                // Ignore if CoreFoundation lookup fails
            }
            finally
            {
                if (val != nint.Zero) CFRelease(val);
                if (appId != nint.Zero) CFRelease(appId);
                if (key != nint.Zero) CFRelease(key);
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
