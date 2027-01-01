using System.Collections.Concurrent;
using Avalonia.Media;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using SkiaSharp;

namespace CtrlShiftEsc.UI.Controls;

/// <summary>
/// Shared Skia chart rendering primitives: cached cross-platform typefaces (authentic Windows 11
/// per-language UI fonts whenever installed, with clean cross-platform fallbacks), global-matrix
/// physical pixel snapping (crisp 1px lines at 100%, 125%, 150%, 175%, and 200% DPI), and
/// zero-allocation path builders.
/// </summary>
internal static class SkiaChartPrimitives
{
    private static readonly ConcurrentDictionary<string, SKTypeface> LocaleTypefaceCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<SKTypeface> LazyLatinTypeface = new(ResolveLatinTypeface);
    private static readonly Lazy<SKTypeface> LazyCjkTypeface = new(() => ResolveCjkTypefaceForLanguage("zh-CN"));

    public static SKTypeface LatinTypeface => LazyLatinTypeface.Value;
    public static SKTypeface CjkTypeface => LazyCjkTypeface.Value;

    /// <summary>
    /// Resolves and caches the authentic Windows 11 typeface for <paramref name="langCode"/>
    /// (e.g. Microsoft YaHei UI for zh-CN, Microsoft JhengHei UI/JhengHei for zh-TW, Yu Gothic UI
    /// for ja-JP, Malgun Gothic for ko-KR, Segoe UI Variable Small / Segoe UI / Selawik for Western).
    /// </summary>
    public static SKTypeface ResolveTypefaceForLanguage(string? langCode)
    {
        string key = string.IsNullOrWhiteSpace(langCode) ? "en" : langCode;
        return LocaleTypefaceCache.GetOrAdd(key, static code => code switch
        {
            "zh-CN" or "zh-TW" or "ja-JP" or "ko-KR" => ResolveCjkTypefaceForLanguage(code),
            _ => LatinTypeface,
        });
    }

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

    private static SKTypeface? TryMatchExactInstalledFamily(params string[] candidates)
    {
        SKFontManager mgr = SKFontManager.Default;
        for (int i = 0; i < candidates.Length; i++)
        {
            string name = candidates[i];
            SKTypeface? tf = mgr.MatchFamily(name, SKFontStyle.Normal);
            if (tf is not null)
            {
                if (string.Equals(tf.FamilyName, name, StringComparison.OrdinalIgnoreCase))
                {
                    return tf;
                }

                tf.Dispose();
            }
        }

        return null;
    }

    private static bool ForceBundledFonts =>
        string.Equals(Environment.GetEnvironmentVariable("CSE_FORCE_BUNDLED_FONTS"), "1", StringComparison.Ordinal);

    private static SKTypeface ResolveLatinTypeface()
    {
        // 1. Prefer authentic Windows 11 Segoe UI Variable Small / Text / Variable / Segoe UI whenever installed.
        if (!ForceBundledFonts &&
            TryMatchExactInstalledFamily("Segoe UI Variable Small", "Segoe UI Variable Text", "Segoe UI Variable", "Segoe UI") is { } segoe)
        {
            return segoe;
        }

        // 2. Load bundled Brotli-compressed Selawik (metric-compatible Segoe UI twin).
        if (BundledFontCollection.TryCreateSkTypefaceStatic("selawk.ttf") is { } bundled)
        {
            return bundled;
        }

        return TryMatchExactInstalledFamily(
            "SF Pro Text",
            "Helvetica Neue",
            "Noto Sans",
            "DejaVu Sans",
            "Liberation Sans",
            "Microsoft YaHei UI",
            "PingFang SC")
            ?? SKTypeface.Default;
    }

    private static SKTypeface ResolveCjkTypefaceForLanguage(string langCode)
    {
        string[] winAuthentic = langCode switch
        {
            "zh-TW" => ["Microsoft JhengHei UI", "Microsoft JhengHei"],
            "ja-JP" => ["Yu Gothic UI", "Yu Gothic", "Meiryo UI", "Meiryo"],
            "ko-KR" => ["Malgun Gothic"],
            _ => ["Microsoft YaHei UI", "Microsoft YaHei"],
        };

        // On Windows, prefer native Explorer / WinUI 3 CJK system fonts first so zero bundled packs
        // decompress on standard Windows installs.
        if (OperatingSystem.IsWindows() && !ForceBundledFonts && TryMatchExactInstalledFamily(winAuthentic) is { } winNative)
        {
            return winNative;
        }

        // On macOS/Linux (and Windows without optional CJK packs), prefer our compact bundled CFF
        // .otf regional CJK typeface first so charts match XAML typography 1:1 without pulling
        // 20-117 MB system .ttc collections into memory.
        if (BundledFontCollection.GetBundledCjkRegularEntryForLanguage(langCode) is { } entryName &&
            BundledFontCollection.TryCreateSkTypefaceStatic(entryName) is { } bundledCjk)
        {
            return bundledCjk;
        }

        if (!ForceBundledFonts && TryMatchExactInstalledFamily(winAuthentic) is { } authenticFallback)
        {
            return authenticFallback;
        }

        // Platform CJK fallback if bundled pack is unavailable.
        string[] fallbacks = langCode switch
        {
            "zh-TW" => ["Noto Sans CJK TC", "Source Han Sans TC", "PingFang TC", "PingFang SC"],
            "ja-JP" => ["Noto Sans CJK JP", "Source Han Sans JP", "Hiragino Sans", "PingFang SC"],
            "ko-KR" => ["Noto Sans CJK KR", "Source Han Sans KR", "Apple SD Gothic Neo", "PingFang SC"],
            _ => ["Noto Sans CJK SC", "Source Han Sans CN", "PingFang SC", "WenQuanYi Micro Hei"],
        };

        return TryMatchExactInstalledFamily(fallbacks) ?? LatinTypeface;
    }
}
