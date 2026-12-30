using Avalonia.Media;
using Avalonia.Media.Immutable;
using CtrlShiftEsc.UI.Services;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Computes Windows 11 25H2 Task Manager 6-tier (<c>0..5</c>) heatmap levels and WCAG-AA-verified cell brushes
/// for both System Accent (25H2 default) and Classic Warm Amber palettes in Light and Dark themes.
/// </summary>
public static class HeatmapHelper
{
    private const int MaxTier = 5;

    private static readonly IBrush TransparentBrush = Brushes.Transparent;

    // Win11 25H2 TASKMANAGER Classic Warm Amber stops (0..5)
    private static readonly IBrush[] AmberLight =
    [
        TransparentBrush,
        new ImmutableSolidColorBrush(Color.Parse("#FFFFF4C4")),
        new ImmutableSolidColorBrush(Color.Parse("#FFFFE487")),
        new ImmutableSolidColorBrush(Color.Parse("#FFFFC63D")),
        new ImmutableSolidColorBrush(Color.Parse("#FFFCA71D")),
        new ImmutableSolidColorBrush(Color.Parse("#FFFC682A")),
    ];

    // Dark-mode warm-amber WCAG-AA calibrated stops over #FF191919 (0..5)
    private static readonly IBrush[] AmberDark =
    [
        TransparentBrush,
        new ImmutableSolidColorBrush(Color.Parse("#24F5B333")),
        new ImmutableSolidColorBrush(Color.Parse("#42F5A623")),
        new ImmutableSolidColorBrush(Color.Parse("#6BE8801A")),
        new ImmutableSolidColorBrush(Color.Parse("#94D95F0E")),
        new ImmutableSolidColorBrush(Color.Parse("#B8FC682A")),
    ];

    // Win11 25H2 System Accent 6-tier Light ramp (measured directly from live Win11 25H2 Taskmgr.exe)
    private static readonly IBrush[] AccentLight =
    [
        TransparentBrush,
        new ImmutableSolidColorBrush(Color.Parse("#FFD6F1FF")),
        new ImmutableSolidColorBrush(Color.Parse("#FF9CDDFF")),
        new ImmutableSolidColorBrush(Color.Parse("#FF62C7FF")),
        new ImmutableSolidColorBrush(Color.Parse("#FF28B2FF")),
        new ImmutableSolidColorBrush(Color.Parse("#FF0078D4")),
    ];

    // Win11 25H2 System Accent 6-tier Dark ramp (measured directly from live Win11 25H2 Taskmgr.exe)
    private static readonly IBrush[] AccentDark =
    [
        TransparentBrush,
        new ImmutableSolidColorBrush(Color.Parse("#FF11243E")),
        new ImmutableSolidColorBrush(Color.Parse("#FF08336E")),
        new ImmutableSolidColorBrush(Color.Parse("#FF084FA6")),
        new ImmutableSolidColorBrush(Color.Parse("#FF0064D2")),
        new ImmutableSolidColorBrush(Color.Parse("#FF0078F0")),
    ];

    private static readonly IBrush LightHeatmapText = new ImmutableSolidColorBrush(Color.Parse("#FF000000"));
    private static readonly IBrush WhiteText = new ImmutableSolidColorBrush(Color.Parse("#FFFFFFFF"));
    private static readonly IBrush LightNormalText = new ImmutableSolidColorBrush(Color.Parse("#E4000000"));
    private static readonly IBrush LightMutedText = new ImmutableSolidColorBrush(Color.Parse("#9E000000"));
    private static readonly IBrush DarkMutedText = new ImmutableSolidColorBrush(Color.Parse("#C5FFFFFF"));

    public static int ComputeCpuOrGpuTier(double percent) => ComputePercentageTier(percent);

    public static int ComputeMemoryTier(double percentOfRam)
    {
        if (!double.IsFinite(percentOfRam) || percentOfRam < 0.6)
        {
            return 0;
        }

        if (percentOfRam < 8.0)
        {
            return 1;
        }

        if (percentOfRam < 25.0)
        {
            return 2;
        }

        if (percentOfRam < 50.0)
        {
            return 3;
        }

        return 4;
    }

    private static int ComputePercentageTier(double percent)
    {
        if (!double.IsFinite(percent) || percent < 1.0)
        {
            return 0;
        }

        if (percent < 25.0)
        {
            return 1;
        }

        if (percent < 50.0)
        {
            return 2;
        }

        if (percent < 75.0)
        {
            return 3;
        }

        return 4;
    }

    public static int ComputeDiskTier(double bytesPerSec)
    {
        if (!double.IsFinite(bytesPerSec) || bytesPerSec <= 0)
        {
            return 0;
        }

        double mbPerSec = bytesPerSec / (1024.0 * 1024.0);
        if (mbPerSec < 0.15)
        {
            return 0;
        }

        if (mbPerSec < 5.0)
        {
            return 1;
        }

        if (mbPerSec < 30.0)
        {
            return 2;
        }

        if (mbPerSec < 120.0)
        {
            return 3;
        }

        return 4;
    }

    public static int ComputeNetworkTier(double bytesPerSec)
    {
        if (!double.IsFinite(bytesPerSec) || bytesPerSec <= 0)
        {
            return 0;
        }

        double mbps = (bytesPerSec * 8.0) / 1_000_000.0;
        if (mbps < 1.0)
        {
            return 0;
        }

        if (mbps < 10.0)
        {
            return 1;
        }

        if (mbps < 50.0)
        {
            return 2;
        }

        if (mbps < 200.0)
        {
            return 3;
        }

        return 4;
    }

    public static int ComputeCpuTimeTier(TimeSpan cpuTime)
    {
        double minutes = cpuTime.TotalMinutes;
        if (!double.IsFinite(minutes) || minutes < 1.0)
        {
            return 0;
        }

        if (minutes < 10.0)
        {
            return 1;
        }

        if (minutes < 60.0)
        {
            return 2;
        }

        if (minutes < 360.0)
        {
            return 3;
        }

        return 4;
    }

    public static int ComputeCumulativeBytesTier(ulong bytes)
    {
        const double mb = 1024.0 * 1024.0;
        double megabytes = bytes / mb;
        if (megabytes < 10.0)
        {
            return 0;
        }

        if (megabytes < 100.0)
        {
            return 1;
        }

        if (megabytes < 1024.0)
        {
            return 2;
        }

        if (megabytes < 10240.0)
        {
            return 3;
        }

        return 4;
    }

    public static IBrush GetBackgroundBrush(int tier, HeatmapPaletteOption palette, bool isDark)
    {
        int clamped = Math.Clamp(tier, 0, MaxTier);
        return (palette, isDark) switch
        {
            (HeatmapPaletteOption.ClassicAmber, false) => AmberLight[clamped],
            (HeatmapPaletteOption.ClassicAmber, true) => AmberDark[clamped],
            (HeatmapPaletteOption.SystemAccent, false) => AccentLight[clamped],
            (HeatmapPaletteOption.SystemAccent, true) => AccentDark[clamped],
            _ => TransparentBrush,
        };
    }

    /// <summary>
    /// Returns the Win11 25H2 data-cell heatmap background brush. All metric data rows in Processes/Users
    /// start at Tier 1 (#D6F1FF Light / #11243E Dark) so the heatmap block stays visually cohesive across
    /// Windows, macOS, and Linux even when a platform reports an unavailable ("—") metric with muted text.
    /// </summary>
    public static IBrush GetDataCellBackgroundBrush(int tier, HeatmapPaletteOption palette, bool isDark, bool isAvailable = true)
    {
        if (!isAvailable)
        {
            return GetBackgroundBrush(1, palette, isDark);
        }

        int effectiveStop = Math.Min(MaxTier, Math.Max(0, tier) + 1);
        return GetBackgroundBrush(effectiveStop, palette, isDark);
    }

    public static IBrush GetForegroundBrush(int tier, HeatmapPaletteOption palette, bool isDark, bool isUnavailable = false)
    {
        if (isUnavailable)
        {
            return isDark ? DarkMutedText : LightMutedText;
        }

        if (isDark)
        {
            return WhiteText;
        }

        int clamped = Math.Clamp(tier, 0, MaxTier);
        if (clamped == 0)
        {
            return LightNormalText;
        }

        if (palette == HeatmapPaletteOption.SystemAccent && clamped >= 5)
        {
            return WhiteText;
        }

        return LightHeatmapText;
    }

    public static IBrush GetDataCellForegroundBrush(int tier, HeatmapPaletteOption palette, bool isDark, bool isUnavailable = false)
    {
        int effectiveStop = isUnavailable ? 1 : Math.Min(MaxTier, Math.Max(0, tier) + 1);
        return GetForegroundBrush(effectiveStop, palette, isDark, isUnavailable);
    }
}
