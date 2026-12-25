using Avalonia.Media;
using Avalonia.Media.Immutable;
using CtrlShiftEsc.UI.Services;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Computes Windows 11 Task Manager 5-tier heatmap levels and WCAG-AA-verified cell brushes
/// for both Classic Amber and System Accent Dynamic palettes in Light and Dark themes.
/// </summary>
public static class HeatmapHelper
{
    private static readonly IBrush TransparentBrush = Brushes.Transparent;

    private static readonly IBrush[] AmberLight =
    [
        TransparentBrush,
        new ImmutableSolidColorBrush(Color.Parse("#59FFE082")),
        new ImmutableSolidColorBrush(Color.Parse("#85FFC83D")),
        new ImmutableSolidColorBrush(Color.Parse("#ADF7A524")),
        new ImmutableSolidColorBrush(Color.Parse("#CCEB8214")),
    ];

    private static readonly IBrush[] AmberDark =
    [
        TransparentBrush,
        new ImmutableSolidColorBrush(Color.Parse("#24F5B333")),
        new ImmutableSolidColorBrush(Color.Parse("#42F5A623")),
        new ImmutableSolidColorBrush(Color.Parse("#6BE8801A")),
        new ImmutableSolidColorBrush(Color.Parse("#94D95F0E")),
    ];

    private static readonly IBrush[] AccentLight =
    [
        TransparentBrush,
        new ImmutableSolidColorBrush(Color.Parse("#1A005FB8")),
        new ImmutableSolidColorBrush(Color.Parse("#38005FB8")),
        new ImmutableSolidColorBrush(Color.Parse("#61005FB8")),
        new ImmutableSolidColorBrush(Color.Parse("#8A005FB8")),
    ];

    private static readonly IBrush[] AccentDark =
    [
        TransparentBrush,
        new ImmutableSolidColorBrush(Color.Parse("#1F60CDFF")),
        new ImmutableSolidColorBrush(Color.Parse("#3D60CDFF")),
        new ImmutableSolidColorBrush(Color.Parse("#6660CDFF")),
        new ImmutableSolidColorBrush(Color.Parse("#8F60CDFF")),
    ];

    private static readonly IBrush LightTier4Text = new ImmutableSolidColorBrush(Color.Parse("#FF1A1A1A"));
    private static readonly IBrush DarkTier4Text = new ImmutableSolidColorBrush(Color.Parse("#FFFFFFFF"));
    private static readonly IBrush LightNormalText = new ImmutableSolidColorBrush(Color.Parse("#E4000000"));
    private static readonly IBrush DarkNormalText = new ImmutableSolidColorBrush(Color.Parse("#FFFFFFFF"));
    private static readonly IBrush LightMutedText = new ImmutableSolidColorBrush(Color.Parse("#9E000000"));
    private static readonly IBrush DarkMutedText = new ImmutableSolidColorBrush(Color.Parse("#C5FFFFFF"));

    public static int ComputeCpuOrGpuTier(double percent)
    {
        if (!double.IsFinite(percent) || percent < 0.5)
        {
            return 0;
        }

        if (percent < 5.0)
        {
            return 1;
        }

        if (percent < 20.0)
        {
            return 2;
        }

        if (percent < 50.0)
        {
            return 3;
        }

        return 4;
    }

    public static int ComputeMemoryTier(double percentOfRam)
    {
        if (!double.IsFinite(percentOfRam) || percentOfRam < 0.5)
        {
            return 0;
        }

        if (percentOfRam < 5.0)
        {
            return 1;
        }

        if (percentOfRam < 15.0)
        {
            return 2;
        }

        if (percentOfRam < 35.0)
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

        return 4;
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

        return 4;
    }

    public static IBrush GetBackgroundBrush(int tier, HeatmapPaletteOption palette, bool isDark)
    {
        int clamped = Math.Clamp(tier, 0, 4);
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

        if (tier >= 4)
        {
            if (palette == HeatmapPaletteOption.SystemAccent && !isDark)
            {
                return DarkTier4Text;
            }

            return isDark ? DarkTier4Text : LightTier4Text;
        }

        return isDark ? DarkNormalText : LightNormalText;
    }
}
