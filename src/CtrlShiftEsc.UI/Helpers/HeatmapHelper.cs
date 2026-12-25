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

    // Win11 25H2 System Accent 6-tier Light ramp (SystemAccentColorLight2 @ 0x1F/0x54/0xA8/0xFF + Light1 @ 0xE0)
    private static readonly IBrush[] AccentLight =
    [
        TransparentBrush,
        new ImmutableSolidColorBrush(Color.Parse("#1F4CC2FF")),
        new ImmutableSolidColorBrush(Color.Parse("#544CC2FF")),
        new ImmutableSolidColorBrush(Color.Parse("#A84CC2FF")),
        new ImmutableSolidColorBrush(Color.Parse("#FF4CC2FF")),
        new ImmutableSolidColorBrush(Color.Parse("#E00078D4")),
    ];

    // Win11 25H2 System Accent 6-tier Dark ramp (SystemAccentColorDark2 @ 0x2B/0x73/0xBA/0xFF + Dark1 @ 0xFF)
    private static readonly IBrush[] AccentDark =
    [
        TransparentBrush,
        new ImmutableSolidColorBrush(Color.Parse("#2B003E92")),
        new ImmutableSolidColorBrush(Color.Parse("#73003E92")),
        new ImmutableSolidColorBrush(Color.Parse("#BA003E92")),
        new ImmutableSolidColorBrush(Color.Parse("#FF003E92")),
        new ImmutableSolidColorBrush(Color.Parse("#FF005FB8")),
    ];

    private static readonly IBrush LightHeatmapText = new ImmutableSolidColorBrush(Color.Parse("#FF1A1A1A"));
    private static readonly IBrush WhiteText = new ImmutableSolidColorBrush(Color.Parse("#FFFFFFFF"));
    private static readonly IBrush LightNormalText = new ImmutableSolidColorBrush(Color.Parse("#E4000000"));
    private static readonly IBrush LightMutedText = new ImmutableSolidColorBrush(Color.Parse("#9E000000"));
    private static readonly IBrush DarkMutedText = new ImmutableSolidColorBrush(Color.Parse("#C5FFFFFF"));

    public static int ComputeCpuOrGpuTier(double percent) => ComputePercentageTier(percent);

    public static int ComputeMemoryTier(double percentOfRam) => ComputePercentageTier(percentOfRam);

    private static int ComputePercentageTier(double percent)
    {
        if (!double.IsFinite(percent) || percent < 1.0)
        {
            return 0;
        }

        if (percent < 40.0)
        {
            return 1;
        }

        if (percent < 60.0)
        {
            return 2;
        }

        if (percent < 80.0)
        {
            return 3;
        }

        if (percent < 100.0)
        {
            return 4;
        }

        return 5;
    }

    public static int ComputeDiskTier(double bytesPerSec)
    {
        if (!double.IsFinite(bytesPerSec) || bytesPerSec <= 0)
        {
            return 0;
        }

        double mbPerSec = bytesPerSec / (1024.0 * 1024.0);
        if (mbPerSec < 0.1)
        {
            return 0;
        }

        if (mbPerSec < 5.0)
        {
            return 1;
        }

        if (mbPerSec < 25.0)
        {
            return 2;
        }

        if (mbPerSec < 100.0)
        {
            return 3;
        }

        if (mbPerSec < 250.0)
        {
            return 4;
        }

        return 5;
    }

    public static int ComputeNetworkTier(double bytesPerSec)
    {
        if (!double.IsFinite(bytesPerSec) || bytesPerSec <= 0)
        {
            return 0;
        }

        double mbps = (bytesPerSec * 8.0) / 1_000_000.0;
        if (mbps < 0.1)
        {
            return 0;
        }

        if (mbps < 5.0)
        {
            return 1;
        }

        if (mbps < 25.0)
        {
            return 2;
        }

        if (mbps < 100.0)
        {
            return 3;
        }

        if (mbps < 500.0)
        {
            return 4;
        }

        return 5;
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
}
