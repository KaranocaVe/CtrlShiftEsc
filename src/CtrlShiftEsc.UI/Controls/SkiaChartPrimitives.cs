using Avalonia.Media;
using Avalonia.Platform;
using CtrlShiftEsc.UI.Localization;
using SkiaSharp;

namespace CtrlShiftEsc.UI.Controls;

/// <summary>
/// Shared Skia chart rendering primitives: cached cross-platform typefaces (locale-matched CJK
/// or Latin-first with automatic CJK fallback), global-matrix physical pixel snapping (crisp 1px
/// lines at 100%, 125%, 150%, 175%, and 200% DPI), and zero-allocation path builders.
/// </summary>
internal static class SkiaChartPrimitives
{
    public static readonly SKTypeface LatinTypeface = ResolveLatinTypeface();
    public static readonly SKTypeface CjkTypeface = ResolveCjkTypeface();

    /// <summary>
    /// Selects the unified locale CJK typeface in CJK locales (or whenever <paramref name="text"/>
    /// contains non-ASCII characters) so Skia chart annotations match adjacent XAML axis labels,
    /// and uses the Latin-first UI typeface for ASCII strings in Western locales.
    /// </summary>
    public static SKFont SelectFont(string text, SKFont latinFont, SKFont cjkFont)
    {
        if (LocalizationService.Instance.ResolvedLanguageCode is "zh-CN" or "zh-TW" or "ja-JP" or "ko-KR")
        {
            return cjkFont;
        }

        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] > 0x7F)
            {
                return cjkFont;
            }
        }

        return latinFont;
    }

    /// <summary>
    /// Computes physical pixel scale, inverse scale, and canvas origin translation for an axis
    /// from <see cref="SKCanvas.TotalMatrix"/> so lines snap to physical device pixel centers
    /// regardless of fractional DPI scaling or sub-pixel control offsets.
    /// </summary>
    public static void GetAxisTransform(
        in SKMatrix matrix,
        out float scaleX,
        out float invScaleX,
        out float transX,
        out float scaleY,
        out float invScaleY,
        out float transY)
    {
        scaleX = MathF.Max(1f, MathF.Abs(matrix.ScaleX));
        scaleY = MathF.Max(1f, MathF.Abs(matrix.ScaleY));
        invScaleX = 1f / scaleX;
        invScaleY = 1f / scaleY;
        transX = matrix.TransX;
        transY = matrix.TransY;
    }

    /// <summary>
    /// Snaps a local logical coordinate to the nearest physical pixel center (+0.5px in device
    /// space) accounting for the global canvas translation <paramref name="trans"/>.
    /// </summary>
    public static float SnapCenter(float localCoord, float scale, float invScale, float trans)
    {
        float dev = (localCoord * scale) + trans;
        float snappedDev = MathF.Floor(dev) + 0.5f;
        return (snappedDev - trans) * invScale;
    }

    public static SKColor ToSkColor(Color c) => new(c.R, c.G, c.B, c.A);

    /// <summary>
    /// Populates <paramref name="linePath"/> and optionally <paramref name="fillPath"/> from
    /// gap-aware (<see cref="float.NaN"/>) ring-buffer samples. Returns <see langword="true"/>
    /// if at least one finite sample was emitted.
    /// </summary>
    public static bool BuildSeriesPaths(
        ReadOnlySpan<float> samples,
        int capacity,
        float plotLeft,
        float plotTop,
        float plotWidth,
        float plotHeight,
        float plotBottom,
        float effectiveMax,
        SKPath linePath,
        SKPath? fillPath,
        bool buildFill,
        bool snapY = false,
        float scaleY = 1f,
        float invScaleY = 1f,
        float transY = 0f,
        bool rewind = true)
    {
        if (rewind)
        {
            linePath.Rewind();
            if (buildFill)
            {
                fillPath?.Rewind();
            }
        }

        int intervals = Math.Max(1, capacity - 1);
        int startSlot = capacity - samples.Length;

        bool hasFinite = false;
        bool inSegment = false;
        float segStartX = 0f;
        float lastX = 0f;

        for (int i = 0; i < samples.Length; i++)
        {
            float v = samples[i];
            if (!float.IsFinite(v))
            {
                if (inSegment && buildFill && fillPath is not null)
                {
                    fillPath.LineTo(lastX, plotBottom);
                    fillPath.LineTo(segStartX, plotBottom);
                    fillPath.Close();
                }

                inSegment = false;
                continue;
            }

            bool isLeadingSample = !hasFinite;
            hasFinite = true;
            int slot = startSlot + i;
            float x = plotLeft + (plotWidth * slot / intervals);
            float normalized = Math.Clamp(v / effectiveMax, 0f, 1f);
            float rawY = plotTop + ((1f - normalized) * plotHeight);
            float y = snapY
                ? Math.Clamp(SnapCenter(rawY, scaleY, invScaleY, transY), plotTop, plotBottom)
                : rawY;

            if (!inSegment)
            {
                // Match official Windows 11 Task Manager ChartView: when no prior readings exist to
                // the left (slot > 0) and the first sample is above zero, close the leading edge
                // cleanly down to the bottom baseline at (slot - 1, plotBottom).
                if (isLeadingSample && slot > 0 && normalized > 0f)
                {
                    float anchorX = plotLeft + (plotWidth * (slot - 1) / intervals);
                    linePath.MoveTo(anchorX, plotBottom);
                    linePath.LineTo(x, y);
                    if (buildFill)
                    {
                        fillPath?.MoveTo(anchorX, plotBottom);
                        fillPath?.LineTo(x, y);
                    }

                    segStartX = anchorX;
                }
                else
                {
                    linePath.MoveTo(x, y);
                    if (buildFill)
                    {
                        fillPath?.MoveTo(x, y);
                    }

                    segStartX = x;
                }

                inSegment = true;
            }
            else
            {
                linePath.LineTo(x, y);
                if (buildFill)
                {
                    fillPath?.LineTo(x, y);
                }
            }

            lastX = x;
        }

        if (inSegment && buildFill && fillPath is not null)
        {
            fillPath.LineTo(lastX, plotBottom);
            fillPath.LineTo(segStartX, plotBottom);
            fillPath.Close();
        }

        return hasFinite;
    }

    private static SKTypeface ResolveLatinTypeface()
    {
        if (OperatingSystem.IsWindows())
        {
            return SKTypeface.FromFamilyName("Segoe UI")
                ?? SKTypeface.FromFamilyName("Microsoft YaHei UI")
                ?? SKTypeface.Default;
        }

        // Load bundled Selawik (metric-compatible with Segoe UI) so Skia chart annotations
        // match the adjacent XAML axis labels on macOS and Linux.
        try
        {
            var uri = new Uri("avares://CtrlShiftEsc.UI/Assets/Fonts/selawk.ttf");
            if (AssetLoader.Exists(uri))
            {
                using Stream stream = AssetLoader.Open(uri);
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                using var data = SKData.CreateCopy(ms.ToArray());
                SKTypeface? bundled = SKTypeface.FromData(data);
                if (bundled is not null)
                {
                    return bundled;
                }
            }
        }
        catch
        {
            // Fall back to system font when running without Avalonia asset loader initialized.
        }

        if (OperatingSystem.IsMacOS())
        {
            return SKTypeface.FromFamilyName("Helvetica Neue")
                ?? SKTypeface.FromFamilyName("SF Pro Text")
                ?? SKTypeface.FromFamilyName("PingFang SC")
                ?? SKTypeface.Default;
        }

        return SKTypeface.FromFamilyName("Noto Sans")
            ?? SKTypeface.FromFamilyName("DejaVu Sans")
            ?? SKTypeface.FromFamilyName("Liberation Sans")
            ?? SKTypeface.Default;
    }

    private static SKTypeface ResolveCjkTypeface()
    {
        if (OperatingSystem.IsWindows())
        {
            return SKTypeface.FromFamilyName("Microsoft YaHei UI")
                ?? SKTypeface.FromFamilyName("Segoe UI")
                ?? SKTypeface.Default;
        }

        if (OperatingSystem.IsMacOS())
        {
            return SKTypeface.FromFamilyName("PingFang SC")
                ?? SKTypeface.FromFamilyName("Helvetica Neue")
                ?? SKTypeface.Default;
        }

        return SKTypeface.FromFamilyName("Noto Sans CJK SC")
            ?? SKTypeface.FromFamilyName("WenQuanYi Micro Hei")
            ?? SKTypeface.FromFamilyName("DejaVu Sans")
            ?? SKTypeface.Default;
    }
}
