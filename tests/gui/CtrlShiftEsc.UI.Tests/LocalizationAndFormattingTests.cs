using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;
using CtrlShiftEsc.UI.ViewModels;
using Xunit;

namespace CtrlShiftEsc.UI.Tests;

[Trait("Category", "Unit")]
public sealed partial class LocalizationAndFormattingTests
{
    [GeneratedRegex(@"\{(\d+)(?:,[^}]+)?(?::[^}]+)?\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderRegex();

    [AvaloniaFact]
    public void AllEightLanguageDictionaries_HaveExactKeyAndPlaceholderParityWithEnglish()
    {
        ResourceDictionary enDict = LocalizationService.CreateDictionary(LocalizationService.EnglishLanguageCode);
        var enStrings = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (KeyValuePair<object, object?> kvp in enDict)
        {
            string key = Assert.IsType<string>(kvp.Key);
            string value = Assert.IsType<string>(kvp.Value);
            Assert.False(string.IsNullOrWhiteSpace(value), $"English string '{key}' must not be blank.");
            enStrings[key] = value;
        }

        Assert.True(enStrings.Count >= 200, $"Expected rich English dictionary, got {enStrings.Count} keys.");

        foreach (string lang in LocalizationService.SupportedLanguageCodes)
        {
            if (lang == LocalizationService.EnglishLanguageCode)
            {
                continue;
            }

            ResourceDictionary dict = LocalizationService.CreateDictionary(lang);
            var langStrings = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (KeyValuePair<object, object?> kvp in dict)
            {
                string key = Assert.IsType<string>(kvp.Key);
                string value = Assert.IsType<string>(kvp.Value);
                Assert.False(string.IsNullOrWhiteSpace(value), $"Localized string '{key}' in '{lang}' must not be blank.");
                langStrings[key] = value;
            }

            string[] missing = enStrings.Keys.Except(langStrings.Keys, StringComparer.Ordinal).Order().ToArray();
            string[] extra = langStrings.Keys.Except(enStrings.Keys, StringComparer.Ordinal).Order().ToArray();
            Assert.True(missing.Length == 0, $"Language '{lang}' is missing keys: {string.Join(", ", missing.Take(10))}");
            Assert.True(extra.Length == 0, $"Language '{lang}' has orphaned keys: {string.Join(", ", extra.Take(10))}");

            // Every string with {0}/{1} placeholders must keep identical placeholder index sets across languages.
            foreach ((string key, string enVal) in enStrings)
            {
                HashSet<string> enPlaceholders = ExtractPlaceholderIndices(enVal);
                HashSet<string> locPlaceholders = ExtractPlaceholderIndices(langStrings[key]);
                Assert.True(
                    enPlaceholders.SetEquals(locPlaceholders),
                    $"Placeholder mismatch for key '{key}' in '{lang}': en={{{string.Join(",", enPlaceholders)}}} vs {lang}={{{string.Join(",", locPlaceholders)}}}");
            }
        }
    }

    private static HashSet<string> ExtractPlaceholderIndices(string value)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in PlaceholderRegex().Matches(value))
        {
            set.Add(m.Groups[1].Value);
        }

        return set;
    }

    [AvaloniaFact]
    public void MetricFormatter_HandlesUnitsBoundariesNonFiniteAndCulture()
    {
        LocalizationService.Instance.SetLanguage("en");
        Assert.Equal("0 B", MetricFormatter.FormatBytes(0UL));
        Assert.Equal("512 B", MetricFormatter.FormatBytes(512UL));
        Assert.Contains("KB", MetricFormatter.FormatBytes(2048UL));
        Assert.Contains("MB", MetricFormatter.FormatBytes(5UL * 1024 * 1024));
        Assert.Contains("GB", MetricFormatter.FormatBytes(4UL * 1024 * 1024 * 1024));
        Assert.Contains("TB", MetricFormatter.FormatBytes(2UL * 1024 * 1024 * 1024 * 1024));
        Assert.Equal(MetricFormatter.UnavailableDash, MetricFormatter.FormatBytes(-1L));
        Assert.Equal(MetricFormatter.UnavailableDash, MetricFormatter.FormatBytes(double.NaN));
        Assert.Equal(MetricFormatter.UnavailableDash, MetricFormatter.FormatBytes(double.PositiveInfinity));

        Assert.Equal(MetricFormatter.UnavailableDash, MetricFormatter.FormatRateBytesPerSec(-5.0));
        Assert.Equal(MetricFormatter.UnavailableDash, MetricFormatter.FormatRateBytesPerSec(double.NaN));
        Assert.Contains("/s", MetricFormatter.FormatRateBytesPerSec(4096.0));

        Assert.Equal(MetricFormatter.UnavailableDash, MetricFormatter.FormatBitsPerSec(-1.0));
        Assert.Contains("Kbps", MetricFormatter.FormatBitsPerSec(25_000.0));
        Assert.Contains("Mbps", MetricFormatter.FormatBitsPerSec(25_000_000.0));
        Assert.Contains("Gbps", MetricFormatter.FormatBitsPerSec(2_500_000_000.0));

        Assert.Equal(MetricFormatter.UnavailableDash, MetricFormatter.FormatFrequencyMhz(0));
        Assert.Equal("999 MHz", MetricFormatter.FormatFrequencyMhz(999));
        Assert.Equal("1.00 GHz", MetricFormatter.FormatFrequencyMhz(1000));
        Assert.Equal(MetricFormatter.UnavailableDash, MetricFormatter.FormatMemorySpeedMts(0));
        Assert.Contains("MT/s", MetricFormatter.FormatMemorySpeedMts(6400));

        Assert.Equal(MetricFormatter.UnavailableDash, MetricFormatter.FormatPercent(double.NaN));
        Assert.Equal("12%", MetricFormatter.FormatPercent(12.34, decimals: -5));
        Assert.Equal("12.340%", MetricFormatter.FormatPercent(12.34, decimals: 9));

        Assert.Equal(MetricFormatter.UnavailableDash, MetricFormatter.FormatUptime(TimeSpan.FromSeconds(-10)));
        Assert.Equal("0:00:00:00", MetricFormatter.FormatUptime(TimeSpan.Zero));
        Assert.Equal("2:03:04:05", MetricFormatter.FormatUptime((2UL * 86400) + (3UL * 3600) + (4UL * 60) + 5UL));

        Assert.Equal(MetricFormatter.UnavailableDash, MetricFormatter.FormatTemperatureCelsius(double.NaN));
        Assert.Contains("°C", MetricFormatter.FormatTemperatureCelsius(52.4));
        Assert.Equal(MetricFormatter.UnavailableDash, MetricFormatter.FormatLatencyMs(-1));
        Assert.Contains("ms", MetricFormatter.FormatLatencyMs(4.2));
        Assert.Equal(MetricFormatter.UnavailableDash, MetricFormatter.FormatCount(-1));
        Assert.Equal(MetricFormatter.UnavailableDash, MetricFormatter.FormatOrUnavailable("", MetricAvailability.Available));
        Assert.Equal(MetricFormatter.UnavailableDash, MetricFormatter.FormatOrUnavailable("ok", MetricAvailability.Unsupported));
        Assert.Equal("ok", MetricFormatter.FormatOrUnavailable("ok", MetricAvailability.Available));
    }

    [AvaloniaFact]
    public void LocalizationServiceAndPosixLocaleDetector_CoverAvailabilityAndOverrides()
    {
        var loc = LocalizationService.Instance;
        loc.SetLanguage("en");
        Assert.Null(loc.GetAvailabilityTooltip(MetricAvailability.Available));
        foreach (MetricAvailability avail in Enum.GetValues<MetricAvailability>())
        {
            if (avail == MetricAvailability.Available)
            {
                continue;
            }

            Assert.False(string.IsNullOrWhiteSpace(loc.GetAvailabilityTooltip(avail)));
            Assert.False(string.IsNullOrWhiteSpace(loc.GetAvailabilityLabel(avail)));
        }

        // Unknown enum value falls back safely without IndexOutOfRangeException.
        Assert.False(string.IsNullOrWhiteSpace(loc.GetAvailabilityTooltip((MetricAvailability)99)));

        Assert.Equal("de-DE", LocalizationService.ResolveLanguageCode("de_DE.UTF-8@euro"));
        Assert.Equal("zh-CN", LocalizationService.ResolveLanguageCode("cmn-Hans-CN"));
        Assert.Equal("zh-TW", LocalizationService.ResolveLanguageCode("zh-MO"));
        Assert.Equal("en", LocalizationService.ResolveLanguageCode(".UTF-8"));

        // POSIX rule: LC_ALL=C or POSIX suppresses LANGUAGE, LC_MESSAGES, and LANG, falling back to English.
        Assert.Equal("en", LocalizationService.ResolveLanguageCode("system", SystemLanguageDetector.ParsePosixLocaleEnv("C", "zh_CN:ja_JP", "zh_CN.UTF-8", "zh_CN.UTF-8")));
        Assert.Equal("en", LocalizationService.ResolveLanguageCode("system", SystemLanguageDetector.ParsePosixLocaleEnv("POSIX", "de_DE", "de_DE.UTF-8", "de_DE.UTF-8")));
        Assert.Equal("ja-JP", LocalizationService.ResolveLanguageCode("system", SystemLanguageDetector.ParsePosixLocaleEnv(null, "ja_JP:en_US", null, "C")));
    }

    private static ProcessInfo MakeTestProcess(uint pid, string name, uint? ppid = null) => new(
        Pid: pid,
        ParentPid: ppid,
        StartTimeNs: 1,
        Name: name,
        DisplayName: name,
        GroupKey: name,
        ExePath: null,
        CommandLine: null,
        User: null,
        Uid: null,
        SessionId: null,
        Publisher: null,
        Tier: ProcessTier.Background,
        Status: ProcessStatus.Running,
        Arch: ArchId.X86_64,
        CpuPct: MetricValue<double>.Available(0),
        CpuRawPct: MetricValue<double>.Available(0),
        CpuTimeMs: MetricValue<ulong>.Available(0),
        MemoryWorkingBytes: MetricValue<ulong>.Available(0),
        MemoryRssBytes: MetricValue<ulong>.Available(0),
        MemoryVirtualBytes: MetricValue<ulong>.Available(0),
        DiskReadBytesPerSec: MetricValue<double>.Available(1024),
        DiskWriteBytesPerSec: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
        NetRxBytesPerSec: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
        NetTxBytesPerSec: MetricValue<double>.Available(2048),
        GpuPct: MetricValue<double>.Unavailable(MetricAvailability.Unsupported),
        GpuMemoryBytes: MetricValue<ulong>.Unavailable(MetricAvailability.Unsupported),
        GpuEngine: MetricValue<string>.Unavailable(MetricAvailability.Unsupported),
        ThreadCount: MetricValue<uint>.Available(1),
        HandleOrFdCount: MetricValue<uint>.Available(1),
        PriorityRaw: MetricValue<int>.Available(0),
        EfficiencyMode: MetricValue<bool>.Unavailable(MetricAvailability.Unsupported),
        IsElevated: MetricValue<bool>.Unavailable(MetricAvailability.Unsupported),
        EnergyWatts: MetricValue<double>.Unavailable(MetricAvailability.Unsupported));

    [AvaloniaFact]
    public void PlatformFormatter_CoversPrioritiesStatusesDisksPowerAndLocations()
    {
        LocalizationService.Instance.SetLanguage("en");

        Assert.True(PlatformFormatter.IsCriticalProcess(MakeTestProcess(0, "any")));
        Assert.True(PlatformFormatter.IsCriticalProcess(MakeTestProcess(1, "any")));
        Assert.True(PlatformFormatter.IsCriticalProcess(MakeTestProcess((uint)Environment.ProcessId, "CtrlShiftEsc")));
        Assert.True(PlatformFormatter.IsCriticalProcess(MakeTestProcess(500, "csrss.exe")));
        Assert.True(PlatformFormatter.IsCriticalProcess(MakeTestProcess(500, "WindowServer")));
        Assert.False(PlatformFormatter.IsCriticalProcess(MakeTestProcess(999999, "regular_demo_app")));

        // Windows base priority buckets vs POSIX nice buckets
        Assert.False(string.IsNullOrWhiteSpace(PlatformFormatter.FormatPriority(MetricValue<int>.Available(4), PlatformId.Windows)));
        Assert.False(string.IsNullOrWhiteSpace(PlatformFormatter.FormatPriority(MetricValue<int>.Available(8), PlatformId.Windows)));
        Assert.False(string.IsNullOrWhiteSpace(PlatformFormatter.FormatPriority(MetricValue<int>.Available(24), PlatformId.Windows)));
        Assert.False(string.IsNullOrWhiteSpace(PlatformFormatter.FormatPriority(MetricValue<int>.Available(-20), PlatformId.Linux)));
        Assert.False(string.IsNullOrWhiteSpace(PlatformFormatter.FormatPriority(MetricValue<int>.Available(0), PlatformId.Linux)));
        Assert.False(string.IsNullOrWhiteSpace(PlatformFormatter.FormatPriority(MetricValue<int>.Available(19), PlatformId.Linux)));
        Assert.Equal(MetricFormatter.UnavailableDash, PlatformFormatter.FormatPriority(MetricValue<int>.Unavailable(MetricAvailability.Unsupported), PlatformId.Linux));

        foreach (ProcessStatus st in Enum.GetValues<ProcessStatus>())
        {
            Assert.False(string.IsNullOrWhiteSpace(PlatformFormatter.FormatProcessStatus(st)));
        }

        foreach (DiskType dt in Enum.GetValues<DiskType>())
        {
            Assert.False(string.IsNullOrWhiteSpace(PlatformFormatter.FormatDiskType(dt)));
        }

        foreach (NetworkInterfaceType nt in Enum.GetValues<NetworkInterfaceType>())
        {
            Assert.False(string.IsNullOrWhiteSpace(PlatformFormatter.FormatNetworkType(nt)));
        }

        foreach (NetworkOperState ns in Enum.GetValues<NetworkOperState>())
        {
            Assert.False(string.IsNullOrWhiteSpace(PlatformFormatter.FormatNetworkOperState(ns)));
        }

        foreach (MemoryPressureLevel mp in Enum.GetValues<MemoryPressureLevel>())
        {
            Assert.False(string.IsNullOrWhiteSpace(PlatformFormatter.FormatMemoryPressureLevel(mp)));
        }

        Assert.NotEqual(string.Empty, PlatformFormatter.FormatDriverDate("2026-05-15"));
        Assert.Equal("raw-bad-date", PlatformFormatter.FormatDriverDate("raw-bad-date"));
        Assert.Contains("3", PlatformFormatter.FormatPhysicalLocation("PCI bus 3, device 0, function 1"));
        Assert.Equal("Integrated", PlatformFormatter.FormatPhysicalLocation("Integrated"));

        Assert.Equal("0:00:00", PlatformFormatter.FormatCpuTime(0));
        Assert.Contains("25:00:00", PlatformFormatter.FormatCpuTime(25UL * 3600 * 1000));
        Assert.Equal(MetricFormatter.UnavailableDash, PlatformFormatter.FormatCpuTimeSeconds(double.NaN));
        Assert.Equal(MetricFormatter.UnavailableDash, PlatformFormatter.FormatMetricWatts(MetricValue<double>.Available(double.NaN)).Text);
        Assert.Equal(MetricFormatter.UnavailableDash, PlatformFormatter.FormatMetricBool(MetricValue<bool>.Unavailable(MetricAvailability.Unsupported)).Text);
    }

    [AvaloniaFact]
    public void ProcessMetricsFormatter_HandlesCyclesNetworkPercentAndLocalizedUnits()
    {
        ProcessInfo MakeProc(uint pid, uint? ppid) => MakeTestProcess(pid, $"p{pid}", ppid);

        ProcessInfo root = MakeProc(10, 10); // self-parent
        Assert.Equal(1024.0, ProcessMetricsFormatter.GetTotalDisk(root));
        Assert.Equal(2048.0, ProcessMetricsFormatter.GetTotalNet(root));

        // Cycle 10 -> 20 -> 30 -> 20 must terminate cleanly and count exactly 2 descendants (20, 30).
        ProcessInfo[] cyclic = [MakeProc(10, 10), MakeProc(20, 10), MakeProc(30, 20), MakeProc(40, 999)];
        Assert.Equal(2, ProcessMetricsFormatter.CountDescendants(cyclic, 10));
        Assert.Equal(0, ProcessMetricsFormatter.CountDescendants(null, 10));

        // System network % ignores Loopback and Down NICs, falls back to 1 Gbps when link speed absent, clamps to 100%.
        NetworkInfo loopback = new("lo0", "lo0", NetworkInterfaceType.Loopback, NetworkOperState.Up, "", [], [], 16384,
            MetricValue<ulong>.Unavailable(MetricAvailability.Unsupported), MetricValue<ulong>.Unavailable(MetricAvailability.Unsupported),
            MetricValue<double>.Available(999_999_999), MetricValue<double>.Available(0), 0, 0,
            MetricValue<double>.Available(0), MetricValue<double>.Available(0), 0, 0);
        NetworkInfo wifi = new("en0", "Wi-Fi", NetworkInterfaceType.Wifi, NetworkOperState.Up, "", ["10.0.0.2/24"], [], 1500,
            MetricValue<ulong>.Available(100_000_000), MetricValue<ulong>.Available(100_000_000),
            MetricValue<double>.Available(1_250_000), MetricValue<double>.Available(0), 0, 0,
            MetricValue<double>.Available(0), MetricValue<double>.Available(0), 0, 0);
        // 1.25 MB/s = 10 Mbps on 100 Mbps link = 10%
        Assert.Equal(10.0, ProcessMetricsFormatter.ComputeSystemNetworkPercent([loopback, wifi]), precision: 2);
        Assert.Equal(0.0, ProcessMetricsFormatter.ComputeSystemNetworkPercent([]));

        LocalizationService.Instance.SetLanguage("en");
        Assert.Equal("0%", ProcessMetricsFormatter.FormatZeroAwarePercent(0.01));
        Assert.Equal(MetricFormatter.UnavailableDash, ProcessMetricsFormatter.FormatZeroAwarePercent(double.NaN));
        Assert.Equal("0 MB/s", ProcessMetricsFormatter.FormatDiskMbPerSec(10));
        Assert.Equal("0 Mbps", ProcessMetricsFormatter.FormatNetMbps(10));
        Assert.Equal(MetricFormatter.UnavailableDash, ProcessMetricsFormatter.FormatDiskMbPerSec(-1));
        Assert.Equal(MetricFormatter.UnavailableDash, ProcessMetricsFormatter.FormatNetMbps(double.PositiveInfinity));

        LocalizationService.Instance.SetLanguage("zh-CN");
        try
        {
            Assert.Equal("0 MB/秒", ProcessMetricsFormatter.FormatDiskMbPerSec(10));
        }
        finally
        {
            LocalizationService.Instance.SetLanguage("en");
        }
    }

    [AvaloniaFact]
    public void PerformanceFormattingHelpers_CoverDiskNetworkPoolCacheAndNicSelection()
    {
        LocalizationService.Instance.SetLanguage("en");
        Assert.Equal(" (C:)", PerformanceViewModel.FormatDiskMountTag(["C:\\"]));
        Assert.Equal(string.Empty, PerformanceViewModel.FormatDiskMountTag([]));

        Assert.Equal("0 KB/s", PerformanceViewModel.FormatDiskRateValue(10, isZh: false));
        Assert.Equal("0 KB/秒", PerformanceViewModel.FormatDiskRateValue(10, isZh: true));
        Assert.Contains("KB/s", PerformanceViewModel.FormatDiskRateValue(10_240, isZh: false));
        Assert.Contains("MB/s", PerformanceViewModel.FormatDiskRateValue(5_242_880, isZh: false));
        Assert.Contains("GB/s", PerformanceViewModel.FormatDiskRateValue(2_147_483_648, isZh: false));

        Assert.Equal("192.168.1.5", PerformanceViewModel.StripCidrPrefix("192.168.1.5/24"));
        Assert.Equal("fe80::1", PerformanceViewModel.StripCidrPrefix("fe80::1"));

        Assert.Contains("MB", PerformanceViewModel.FormatPoolBytes(256UL * 1024 * 1024));
        Assert.Contains("GB", PerformanceViewModel.FormatPoolBytes(2UL * 1024 * 1024 * 1024));
        Assert.Contains("GB", PerformanceViewModel.FormatCompactByteRatio(4UL * 1024 * 1024 * 1024, 16UL * 1024 * 1024 * 1024));
        Assert.Contains("GB", PerformanceViewModel.FormatDiskCapacityText(512UL * 1024 * 1024 * 1024));

        (string latText, string? latTip) = PerformanceViewModel.FormatDiskLatencyMs(MetricValue<double>.Available(3.4), isZh: false);
        Assert.Contains("ms", latText);
        Assert.Null(latTip);

        (string cacheText, _) = PerformanceViewModel.FormatCleanCacheBytes(MetricValue<ulong>.Available(12UL * 1024 * 1024));
        Assert.Contains("MB", cacheText);

        NetworkInfo lo = new("lo0", "lo0", NetworkInterfaceType.Loopback, NetworkOperState.Up, "", [], [], 16384,
            default, default, default, default, 0, 0, default, default, 0, 0);
        NetworkInfo utun = new("utun4", "utun4", NetworkInterfaceType.Virtual, NetworkOperState.Up, "", ["10.8.0.2/24"], [], 1400,
            default, default, default, default, 0, 0, default, default, 0, 0);
        NetworkInfo en0 = new("en0", "Wi-Fi", NetworkInterfaceType.Wifi, NetworkOperState.Up, "", ["192.168.1.9/24"], [], 1500,
            default, default, MetricValue<double>.Available(5000), MetricValue<double>.Available(1000), 10000, 2000, default, default, 0, 0);

        Assert.True(PerformanceViewModel.IsVirtualOrTunnelInterface(utun));
        Assert.False(PerformanceViewModel.IsVirtualOrTunnelInterface(en0));

        List<NetworkInfo> selected = PerformanceViewModel.SelectDisplayNetworks([lo, utun, en0]);
        Assert.Single(selected);
        Assert.Equal("en0", selected[0].Name);

        string tileRates = PerformanceViewModel.FormatNetworkTileRates(50_000, 120_000, LocalizationService.Instance, isZh: false);
        Assert.Contains("Kbps", tileRates);
    }

    [Fact]
    public void HeatmapHelper_CoversAllTiersBoundsAndForegroundContrastMatrix()
    {
        Assert.Equal(0, HeatmapHelper.ComputeCpuTimeTier(TimeSpan.FromSeconds(-1)));
        Assert.Equal(0, HeatmapHelper.ComputeCpuTimeTier(TimeSpan.Zero));
        Assert.Equal(1, HeatmapHelper.ComputeCpuTimeTier(TimeSpan.FromMinutes(5)));
        Assert.Equal(4, HeatmapHelper.ComputeCpuTimeTier(TimeSpan.FromHours(10)));

        Assert.Equal(0, HeatmapHelper.ComputeCumulativeBytesTier(0));
        Assert.Equal(1, HeatmapHelper.ComputeCumulativeBytesTier(50UL * 1024 * 1024));
        Assert.Equal(4, HeatmapHelper.ComputeCumulativeBytesTier(20UL * 1024 * 1024 * 1024));

        Assert.Equal(0, HeatmapHelper.ComputeDiskTier(double.NaN));
        Assert.Equal(0, HeatmapHelper.ComputeNetworkTier(double.NegativeInfinity));

        // Clamping out-of-range tiers (<0, >5) never throws across both themes and palettes.
        foreach (bool dark in new[] { false, true })
        {
            foreach (HeatmapPaletteOption palette in Enum.GetValues<HeatmapPaletteOption>())
            {
                Assert.NotNull(HeatmapHelper.GetBackgroundBrush(-5, palette, dark));
                Assert.NotNull(HeatmapHelper.GetBackgroundBrush(99, palette, dark));
                Assert.NotNull(HeatmapHelper.GetDataCellBackgroundBrush(5, palette, dark));
                Assert.NotNull(HeatmapHelper.GetForegroundBrush(5, palette, dark));
                Assert.NotNull(HeatmapHelper.GetDataCellForegroundBrush(5, palette, dark));
            }
        }

        // High-intensity Light SystemAccent tier 5 must use white foreground for legibility.
        IBrush fgLightAccent5 = HeatmapHelper.GetForegroundBrush(5, HeatmapPaletteOption.SystemAccent, isDark: false);
        Assert.Equal(Colors.White, Assert.IsAssignableFrom<ISolidColorBrush>(fgLightAccent5).Color);
    }
}
