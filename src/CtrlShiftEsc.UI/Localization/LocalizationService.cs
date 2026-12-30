using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.Styling;
using CtrlShiftEsc.Managed.Models;

namespace CtrlShiftEsc.UI.Localization;

/// <summary>
/// Runtime localization manager supporting hot-swapping across 8 languages
/// (<c>en</c>, <c>zh-CN</c>, <c>zh-TW</c>, <c>ja-JP</c>, <c>ko-KR</c>, <c>de-DE</c>, <c>fr-FR</c>, <c>es-ES</c>)
/// plus <c>system</c> auto-detection by swapping the active merged <see cref="ResourceDictionary"/>.
/// </summary>
public sealed class LocalizationService
{
    public const string SystemLanguageCode = "system";
    public const string EnglishLanguageCode = "en";
    public const string SimplifiedChineseLanguageCode = "zh-CN";
    public const string TraditionalChineseLanguageCode = "zh-TW";
    public const string JapaneseLanguageCode = "ja-JP";
    public const string KoreanLanguageCode = "ko-KR";
    public const string GermanLanguageCode = "de-DE";
    public const string FrenchLanguageCode = "fr-FR";
    public const string SpanishLanguageCode = "es-ES";

    public static IReadOnlyList<string> SupportedLanguageCodes { get; } =
    [
        EnglishLanguageCode,
        SimplifiedChineseLanguageCode,
        TraditionalChineseLanguageCode,
        JapaneseLanguageCode,
        KoreanLanguageCode,
        GermanLanguageCode,
        FrenchLanguageCode,
        SpanishLanguageCode,
    ];

    private static readonly IReadOnlyDictionary<string, (string CultureName, Func<ResourceDictionary> Factory)> LanguageTable =
        new Dictionary<string, (string, Func<ResourceDictionary>)>(StringComparer.OrdinalIgnoreCase)
        {
            [EnglishLanguageCode] = ("en-US", static () => new StringsEn()),
            [SimplifiedChineseLanguageCode] = ("zh-CN", static () => new StringsZhCn()),
            [TraditionalChineseLanguageCode] = ("zh-TW", static () => new StringsZhTw()),
            [JapaneseLanguageCode] = ("ja-JP", static () => new StringsJaJp()),
            [KoreanLanguageCode] = ("ko-KR", static () => new StringsKoKr()),
            [GermanLanguageCode] = ("de-DE", static () => new StringsDeDe()),
            [FrenchLanguageCode] = ("fr-FR", static () => new StringsFrFr()),
            [SpanishLanguageCode] = ("es-ES", static () => new StringsEsEs()),
        };

    private readonly Lock _sync = new();
    private IResourceProvider? _activeResourceProvider;
    private IResourceDictionary? _cachedDictionary;
    private string[] _availabilityTooltips = BuildDefaultAvailabilityTooltips();
    private string[] _availabilityLabels = BuildDefaultAvailabilityLabels();

    public static LocalizationService Instance { get; } = new();

    public string LanguagePreference { get; private set; } = SystemLanguageCode;

    public string ResolvedLanguageCode { get; private set; } = EnglishLanguageCode;

    public bool IsZhUi { get; private set; }

    public CultureInfo CurrentCulture { get; private set; } = CultureInfo.GetCultureInfo("en-US");

    private static string[] BuildDefaultAvailabilityTooltips() =>
    [
        string.Empty,
        "This metric is not supported by the current operating system or hardware.",
        "Elevated privileges (Administrator / sudo) are required to read this metric.",
        "This metric is temporarily unavailable (awaiting the next sampling interval or the target process exited).",
        "This metric does not apply to this device, process, or system architecture.",
        "Collecting this metric failed due to an unexpected OS telemetry error.",
    ];

    private static string[] BuildDefaultAvailabilityLabels() =>
    [
        string.Empty,
        "Unsupported",
        "Permission denied",
        "Temporarily unavailable",
        "Not applicable",
        "Collection failed",
    ];

    /// <summary>
    /// Raised whenever the active language or resolved culture changes at runtime.
    /// </summary>
    public event EventHandler<CultureInfo>? LanguageChanged;

    /// <summary>
    /// Resolves a language preference (<c>"system"</c>, <c>"en"</c>, <c>"zh-CN"</c>) and hot-swaps
    /// the merged string dictionary on <see cref="Application.Current"/>.
    /// </summary>
    public void SetLanguage(string? languageCode)
    {
        var normalizedPreference = NormalizePreference(languageCode);
        var resolvedCode = ResolveLanguageCode(normalizedPreference);
        var entry = LanguageTable.TryGetValue(resolvedCode, out var found)
            ? found
            : LanguageTable[EnglishLanguageCode];
        var culture = CultureInfo.GetCultureInfo(entry.CultureName);

        lock (_sync)
        {
            LanguagePreference = normalizedPreference;
            ResolvedLanguageCode = resolvedCode;
            IsZhUi = resolvedCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
            CurrentCulture = culture;

            CultureInfo.CurrentUICulture = culture;
            CultureInfo.DefaultThreadCurrentUICulture = culture;

            SwapApplicationDictionary(resolvedCode, entry.Factory);
            RefreshCachedAvailabilityStrings();
        }

        LanguageChanged?.Invoke(this, culture);
    }

    /// <summary>
    /// Re-evaluates the OS preferred language list when the user's preference is <c>"system"</c>,
    /// hot-swapping immediately if the OS display language changed since startup or last activation.
    /// </summary>
    public bool RefreshSystemLanguageIfNeeded()
    {
        string pref;
        string currentResolved;
        lock (_sync)
        {
            pref = LanguagePreference;
            currentResolved = ResolvedLanguageCode;
        }

        if (!string.Equals(pref, SystemLanguageCode, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string nextResolved = ResolveLanguageCode(SystemLanguageCode);
        if (string.Equals(nextResolved, currentResolved, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        SetLanguage(SystemLanguageCode);
        return true;
    }

    /// <summary>
    /// Retrieves a localized string by resource key from the active dictionary or Application resources.
    /// Lock-free read via <see cref="Volatile.Read{T}(ref readonly T)"/> for zero contention on hot UI ticks.
    /// </summary>
    public string GetString(string key, string? fallback = null)
    {
        if (string.IsNullOrEmpty(key))
        {
            return fallback ?? string.Empty;
        }

        IResourceDictionary? cached = Volatile.Read(ref _cachedDictionary);
        if (cached is not null && cached.TryGetResource(key, null, out var localValue) && localValue is string localStr)
        {
            return localStr;
        }

        var app = Application.Current;
        if (app is not null && app.TryFindResource(key, out var appValue) && appValue is string appStr)
        {
            return appStr;
        }

        return fallback ?? key;
    }

    /// <summary>
    /// Formats a localized string resource using <see cref="CurrentCulture"/>.
    /// </summary>
    public string FormatString(string key, params object?[] args)
    {
        var template = GetString(key);
        return string.Format(CurrentCulture, template, args);
    }

    /// <summary>
    /// Returns the localized explanatory tooltip for a non-Available <see cref="MetricAvailability"/> state,
    /// or <c>null</c> when the metric is <see cref="MetricAvailability.Available"/> so no blank tooltip opens.
    /// </summary>
    public string? GetAvailabilityTooltip(MetricAvailability availability)
    {
        string[] table = Volatile.Read(ref _availabilityTooltips);
        return availability switch
        {
            MetricAvailability.Available => null,
            MetricAvailability.Unsupported => table[1],
            MetricAvailability.PermissionDenied => table[2],
            MetricAvailability.TemporarilyUnavailable => table[3],
            MetricAvailability.NotApplicable => table[4],
            MetricAvailability.CollectionFailed => table[5],
            _ => table[3],
        };
    }

    /// <summary>
    /// Returns the localized short status label for a non-Available <see cref="MetricAvailability"/> state.
    /// </summary>
    public string GetAvailabilityLabel(MetricAvailability availability)
    {
        string[] table = Volatile.Read(ref _availabilityLabels);
        return availability switch
        {
            MetricAvailability.Available => string.Empty,
            MetricAvailability.Unsupported => table[1],
            MetricAvailability.PermissionDenied => table[2],
            MetricAvailability.TemporarilyUnavailable => table[3],
            MetricAvailability.NotApplicable => table[4],
            MetricAvailability.CollectionFailed => table[5],
            _ => table[3],
        };
    }

    private void RefreshCachedAvailabilityStrings()
    {
        Volatile.Write(ref _availabilityTooltips, [
            string.Empty,
            GetString("Str.Availability.Unsupported.Tooltip", "This metric is not supported by the current operating system or hardware."),
            GetString("Str.Availability.PermissionDenied.Tooltip", "Elevated privileges (Administrator / sudo) are required to read this metric."),
            GetString("Str.Availability.TemporarilyUnavailable.Tooltip", "This metric is temporarily unavailable (awaiting the next sampling interval or the target process exited)."),
            GetString("Str.Availability.NotApplicable.Tooltip", "This metric does not apply to this device, process, or system architecture."),
            GetString("Str.Availability.CollectionFailed.Tooltip", "Collecting this metric failed due to an unexpected OS telemetry error."),
        ]);
        Volatile.Write(ref _availabilityLabels, [
            string.Empty,
            GetString("Str.Availability.Unsupported.Label", "Unsupported"),
            GetString("Str.Availability.PermissionDenied.Label", "Permission denied"),
            GetString("Str.Availability.TemporarilyUnavailable.Label", "Temporarily unavailable"),
            GetString("Str.Availability.NotApplicable.Label", "Not applicable"),
            GetString("Str.Availability.CollectionFailed.Label", "Collection failed"),
        ]);
    }

    public static string NormalizePreference(string? languageCode)
    {
        if (string.IsNullOrWhiteSpace(languageCode))
        {
            return SystemLanguageCode;
        }

        var trimmed = languageCode.Trim().Replace('_', '-');
        if (trimmed.Equals(SystemLanguageCode, StringComparison.OrdinalIgnoreCase))
        {
            return SystemLanguageCode;
        }

        return MatchSupportedLanguage(trimmed);
    }

    public static string ResolveLanguageCode(
        string normalizedPreference,
        IReadOnlyList<string>? preferredSystemLanguages = null)
    {
        if (!string.Equals(normalizedPreference, SystemLanguageCode, StringComparison.OrdinalIgnoreCase))
        {
            return MatchSupportedLanguage(normalizedPreference);
        }

        IReadOnlyList<string> candidates = preferredSystemLanguages ?? SystemLanguageDetector.GetPreferredSystemLanguages();
        for (int i = 0; i < candidates.Count; i++)
        {
            if (TryMatchSupportedLanguage(candidates[i], out string matched))
            {
                return matched;
            }
        }

        return EnglishLanguageCode;
    }

    public static bool TryMatchSupportedLanguage(string? rawTag, out string supportedCode)
    {
        supportedCode = EnglishLanguageCode;
        if (string.IsNullOrWhiteSpace(rawTag))
        {
            return false;
        }

        string cleaned = rawTag.Trim();
        int metaSep = cleaned.IndexOfAny(['.', '@']);
        if (metaSep >= 0)
        {
            cleaned = cleaned[..metaSep];
        }

        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return false;
        }

        string normalized = cleaned.Replace('_', '-');
        string[] subtags = normalized.Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (subtags.Length == 0)
        {
            return false;
        }

        string primary = subtags[0];
        if (primary.Equals("c", StringComparison.OrdinalIgnoreCase) ||
            primary.Equals("posix", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (primary.Equals("en", StringComparison.OrdinalIgnoreCase))
        {
            supportedCode = EnglishLanguageCode;
            return true;
        }

        if (primary.Equals("yue", StringComparison.OrdinalIgnoreCase))
        {
            supportedCode = TraditionalChineseLanguageCode;
            return true;
        }

        if (primary.Equals("zh", StringComparison.OrdinalIgnoreCase) ||
            primary.Equals("cmn", StringComparison.OrdinalIgnoreCase))
        {
            for (int i = 1; i < subtags.Length; i++)
            {
                string sub = subtags[i];
                if (sub.Equals("hant", StringComparison.OrdinalIgnoreCase) ||
                    sub.Equals("cht", StringComparison.OrdinalIgnoreCase) ||
                    sub.Equals("tw", StringComparison.OrdinalIgnoreCase) ||
                    sub.Equals("hk", StringComparison.OrdinalIgnoreCase) ||
                    sub.Equals("mo", StringComparison.OrdinalIgnoreCase))
                {
                    supportedCode = TraditionalChineseLanguageCode;
                    return true;
                }
            }

            supportedCode = SimplifiedChineseLanguageCode;
            return true;
        }

        if (primary.Equals("ja", StringComparison.OrdinalIgnoreCase))
        {
            supportedCode = JapaneseLanguageCode;
            return true;
        }

        if (primary.Equals("ko", StringComparison.OrdinalIgnoreCase))
        {
            supportedCode = KoreanLanguageCode;
            return true;
        }

        if (primary.Equals("de", StringComparison.OrdinalIgnoreCase))
        {
            supportedCode = GermanLanguageCode;
            return true;
        }

        if (primary.Equals("fr", StringComparison.OrdinalIgnoreCase))
        {
            supportedCode = FrenchLanguageCode;
            return true;
        }

        if (primary.Equals("es", StringComparison.OrdinalIgnoreCase))
        {
            supportedCode = SpanishLanguageCode;
            return true;
        }

        return false;
    }

    private static string MatchSupportedLanguage(string tag) =>
        TryMatchSupportedLanguage(tag, out string matched) ? matched : EnglishLanguageCode;

    private void SwapApplicationDictionary(string resolvedCode, Func<ResourceDictionary> factory)
    {
        var app = Application.Current;

        // Avoid instantiating and swapping a duplicate Strings.en.axaml on startup when App.axaml
        // already merged the default English dictionary.
        if (app is not null &&
            _activeResourceProvider is null &&
            string.Equals(resolvedCode, EnglishLanguageCode, StringComparison.OrdinalIgnoreCase))
        {
            var initialMerged = app.Resources.MergedDictionaries;
            for (int i = 0; i < initialMerged.Count; i++)
            {
                if (initialMerged[i] is ResourceInclude include &&
                    include.Source?.OriginalString.EndsWith("/Localization/Strings.en.axaml", StringComparison.OrdinalIgnoreCase) == true &&
                    include.Loaded is IResourceDictionary preloadedEn)
                {
                    _activeResourceProvider = include;
                    Volatile.Write(ref _cachedDictionary, preloadedEn);
                    return;
                }
            }
        }

        IResourceDictionary? loaded = null;
        try
        {
            loaded = factory();
        }
        catch (Exception)
        {
            // Headless or non-Avalonia unit test context without compiled asset loader initialized.
            loaded = null;
        }

        Volatile.Write(ref _cachedDictionary, loaded);

        if (app is null || loaded is null)
        {
            return;
        }

        var merged = app.Resources.MergedDictionaries;
        var existingIndex = -1;

        if (_activeResourceProvider is not null)
        {
            existingIndex = merged.IndexOf(_activeResourceProvider);
        }

        if (existingIndex < 0)
        {
            for (var i = 0; i < merged.Count; i++)
            {
                if (IsLocalizationDictionary(merged[i]))
                {
                    existingIndex = i;
                    break;
                }
            }
        }

        if (existingIndex >= 0)
        {
            merged[existingIndex] = loaded;
        }
        else
        {
            merged.Add(loaded);
        }

        _activeResourceProvider = loaded;
    }

    private static bool IsLocalizationDictionary(IResourceProvider provider)
    {
        if (provider is ResourceInclude include && include.Source is { } source)
        {
            var path = source.OriginalString;
            if (path.Contains("/Localization/Strings.", StringComparison.OrdinalIgnoreCase) &&
                path.EndsWith(".axaml", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (provider is IResourceDictionary dict && dict.ContainsKey("Str.App.Title"))
        {
            return true;
        }

        return false;
    }
}

/// <summary>
/// Culture-aware static telemetry formatters using <see cref="LocalizationService.CurrentCulture"/>.
/// Any non-Available <see cref="MetricAvailability"/> or non-finite value strictly formats as <c>"—"</c>.
/// </summary>
public static class MetricFormatter
{
    public const string UnavailableDash = "—";

    private const double KiB = 1024.0;
    private const double MiB = 1024.0 * 1024.0;
    private const double GiB = 1024.0 * 1024.0 * 1024.0;
    private const double TiB = 1024.0 * 1024.0 * 1024.0 * 1024.0;
    private const double PiB = 1024.0 * 1024.0 * 1024.0 * 1024.0 * 1024.0;

    private const double Kbps = 1_000.0;
    private const double Mbps = 1_000_000.0;
    private const double Gbps = 1_000_000_000.0;
    private const double Tbps = 1_000_000_000_000.0;

    /// <summary>
    /// Returns <c>"—"</c> for any non-Available metric, or empty string when Available.
    /// </summary>
    public static string FormatUnavailable(MetricAvailability availability) =>
        availability == MetricAvailability.Available ? string.Empty : UnavailableDash;

    /// <summary>
    /// Returns the localized explanatory tooltip for a <see cref="MetricAvailability"/> value,
    /// or <c>null</c> for <see cref="MetricAvailability.Available"/>.
    /// </summary>
    public static string? FormatAvailabilityTooltip(MetricAvailability availability) =>
        LocalizationService.Instance.GetAvailabilityTooltip(availability);

    /// <summary>
    /// Formats a byte count using binary IEC thresholds (B, KB, MB, GB, TB, PB) matching Windows Task Manager.
    /// </summary>
    public static string FormatBytes(ulong bytes, MetricAvailability availability = MetricAvailability.Available)
    {
        if (availability != MetricAvailability.Available)
        {
            return UnavailableDash;
        }

        return FormatBytesDouble(bytes);
    }

    /// <inheritdoc cref="FormatBytes(ulong, MetricAvailability)"/>
    public static string FormatBytes(long bytes, MetricAvailability availability = MetricAvailability.Available)
    {
        if (availability != MetricAvailability.Available || bytes < 0)
        {
            return UnavailableDash;
        }

        return FormatBytesDouble(bytes);
    }

    /// <inheritdoc cref="FormatBytes(ulong, MetricAvailability)"/>
    public static string FormatBytes(double bytes, MetricAvailability availability = MetricAvailability.Available)
    {
        if (availability != MetricAvailability.Available || !double.IsFinite(bytes) || bytes < 0)
        {
            return UnavailableDash;
        }

        return FormatBytesDouble(bytes);
    }

    /// <summary>
    /// Returns <paramref name="value"/> if <paramref name="availability"/> is <see cref="MetricAvailability.Available"/>;
    /// otherwise returns <see cref="UnavailableDash"/>.
    /// </summary>
    public static string FormatOrUnavailable(string? value, MetricAvailability availability)
    {
        if (availability != MetricAvailability.Available || string.IsNullOrEmpty(value))
        {
            return UnavailableDash;
        }

        return value;
    }

    /// <summary>
    /// Formats a byte throughput rate (B/s, KB/s, MB/s, GB/s).
    /// </summary>
    public static string FormatRateBytesPerSec(double bytesPerSec, MetricAvailability availability = MetricAvailability.Available)
    {
        if (availability != MetricAvailability.Available || !double.IsFinite(bytesPerSec) || bytesPerSec < 0)
        {
            return UnavailableDash;
        }

        var culture = LocalizationService.Instance.CurrentCulture;
        if (bytesPerSec < KiB)
        {
            return string.Format(culture, "{0:N0} B/s", bytesPerSec);
        }

        if (bytesPerSec < MiB)
        {
            return string.Format(culture, "{0:N1} KB/s", bytesPerSec / KiB);
        }

        if (bytesPerSec < GiB)
        {
            return string.Format(culture, "{0:N1} MB/s", bytesPerSec / MiB);
        }

        return string.Format(culture, "{0:N2} GB/s", bytesPerSec / GiB);
    }

    /// <summary>
    /// Formats a network bit rate using decimal SI units (bps, Kbps, Mbps, Gbps, Tbps).
    /// </summary>
    public static string FormatBitsPerSec(double bitsPerSec, MetricAvailability availability = MetricAvailability.Available)
    {
        if (availability != MetricAvailability.Available || !double.IsFinite(bitsPerSec) || bitsPerSec < 0)
        {
            return UnavailableDash;
        }

        var culture = LocalizationService.Instance.CurrentCulture;
        if (bitsPerSec < Kbps)
        {
            return string.Format(culture, "{0:N0} bps", bitsPerSec);
        }

        if (bitsPerSec < Mbps)
        {
            return string.Format(culture, "{0:N1} Kbps", bitsPerSec / Kbps);
        }

        if (bitsPerSec < Gbps)
        {
            return string.Format(culture, "{0:N1} Mbps", bitsPerSec / Mbps);
        }

        if (bitsPerSec < Tbps)
        {
            return string.Format(culture, "{0:N2} Gbps", bitsPerSec / Gbps);
        }

        return string.Format(culture, "{0:N2} Tbps", bitsPerSec / Tbps);
    }

    /// <summary>
    /// Formats a clock frequency supplied in MHz (renders as <c>GHz</c> at >= 1000 MHz, otherwise <c>MHz</c>).
    /// </summary>
    public static string FormatFrequencyMhz(double mhz, MetricAvailability availability = MetricAvailability.Available)
    {
        if (availability != MetricAvailability.Available || !double.IsFinite(mhz) || mhz <= 0)
        {
            return UnavailableDash;
        }

        var culture = LocalizationService.Instance.CurrentCulture;
        if (mhz >= 1000.0)
        {
            return string.Format(culture, "{0:F2} GHz", mhz / 1000.0);
        }

        return string.Format(culture, "{0:F0} MHz", mhz);
    }

    /// <summary>
    /// Formats memory transfer speed in MT/s (Win11 24H2+ standard).
    /// </summary>
    public static string FormatMemorySpeedMts(double megaTransfersPerSec, MetricAvailability availability = MetricAvailability.Available)
    {
        if (availability != MetricAvailability.Available || !double.IsFinite(megaTransfersPerSec) || megaTransfersPerSec <= 0)
        {
            return UnavailableDash;
        }

        return string.Format(LocalizationService.Instance.CurrentCulture, "{0:N0} MT/s", megaTransfersPerSec);
    }

    /// <summary>
    /// Formats a percentage value (default 1 decimal place, e.g., <c>12.4%</c>).
    /// </summary>
    public static string FormatPercent(double percent, MetricAvailability availability = MetricAvailability.Available, int decimals = 1)
    {
        if (availability != MetricAvailability.Available || !double.IsFinite(percent))
        {
            return UnavailableDash;
        }

        var clampedDecimals = Math.Clamp(decimals, 0, 3);
        var culture = LocalizationService.Instance.CurrentCulture;
        var format = clampedDecimals switch
        {
            0 => "{0:F0}%",
            1 => "{0:F1}%",
            2 => "{0:F2}%",
            _ => "{0:F3}%",
        };
        return string.Format(culture, format, percent);
    }

    /// <summary>
    /// Formats system uptime in Windows Task Manager <c>D:HH:MM:SS</c> format.
    /// </summary>
    public static string FormatUptime(TimeSpan uptime, MetricAvailability availability = MetricAvailability.Available)
    {
        if (availability != MetricAvailability.Available || uptime < TimeSpan.Zero)
        {
            return UnavailableDash;
        }

        var totalDays = (long)uptime.TotalDays;
        return string.Format(
            LocalizationService.Instance.CurrentCulture,
            "{0}:{1:00}:{2:00}:{3:00}",
            totalDays,
            uptime.Hours,
            uptime.Minutes,
            uptime.Seconds);
    }

    /// <inheritdoc cref="FormatUptime(TimeSpan, MetricAvailability)"/>
    public static string FormatUptime(ulong uptimeSeconds, MetricAvailability availability = MetricAvailability.Available)
    {
        if (availability != MetricAvailability.Available)
        {
            return UnavailableDash;
        }

        var days = uptimeSeconds / 86_400UL;
        var rem = uptimeSeconds % 86_400UL;
        var hours = rem / 3_600UL;
        rem %= 3_600UL;
        var minutes = rem / 60UL;
        var seconds = rem % 60UL;

        return string.Format(
            LocalizationService.Instance.CurrentCulture,
            "{0}:{1:00}:{2:00}:{3:00}",
            days,
            hours,
            minutes,
            seconds);
    }

    /// <summary>
    /// Formats a temperature reading in degrees Celsius.
    /// </summary>
    public static string FormatTemperatureCelsius(double celsius, MetricAvailability availability = MetricAvailability.Available)
    {
        if (availability != MetricAvailability.Available || !double.IsFinite(celsius))
        {
            return UnavailableDash;
        }

        return string.Format(LocalizationService.Instance.CurrentCulture, "{0:F0} °C", celsius);
    }

    /// <summary>
    /// Formats a latency value in milliseconds.
    /// </summary>
    public static string FormatLatencyMs(double milliseconds, MetricAvailability availability = MetricAvailability.Available)
    {
        if (availability != MetricAvailability.Available || !double.IsFinite(milliseconds) || milliseconds < 0)
        {
            return UnavailableDash;
        }

        return string.Format(LocalizationService.Instance.CurrentCulture, "{0:F1} ms", milliseconds);
    }

    /// <summary>
    /// Formats a discrete integer counter (processes, threads, handles, FDs).
    /// </summary>
    public static string FormatCount(long count, MetricAvailability availability = MetricAvailability.Available)
    {
        if (availability != MetricAvailability.Available || count < 0)
        {
            return UnavailableDash;
        }

        return string.Format(LocalizationService.Instance.CurrentCulture, "{0:N0}", count);
    }

    private static string FormatBytesDouble(double bytes)
    {
        var culture = LocalizationService.Instance.CurrentCulture;
        if (bytes < KiB)
        {
            return string.Format(culture, "{0:N0} B", bytes);
        }

        if (bytes < MiB)
        {
            return string.Format(culture, "{0:N1} KB", bytes / KiB);
        }

        if (bytes < GiB)
        {
            return string.Format(culture, "{0:N1} MB", bytes / MiB);
        }

        if (bytes < TiB)
        {
            return string.Format(culture, "{0:N1} GB", bytes / GiB);
        }

        if (bytes < PiB)
        {
            return string.Format(culture, "{0:N2} TB", bytes / TiB);
        }

        return string.Format(culture, "{0:N2} PB", bytes / PiB);
    }
}
