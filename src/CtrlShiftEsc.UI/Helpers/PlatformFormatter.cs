using System.Globalization;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Localization;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Platform-honest telemetry formatting helpers bridging <see cref="MetricValue{T}"/> and
/// localized UI strings, ensuring unavailable metrics always render as <c>"—"</c> with tooltips.
/// </summary>
public static class PlatformFormatter
{
    private static readonly HashSet<string> CriticalProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "kernel_task",
        "launchd",
        "WindowServer",
        "loginwindow",
        "systemd",
        "init",
        "System",
        "Idle",
        "csrss.exe",
        "smss.exe",
        "wininit.exe",
        "winlogon.exe",
        "lsass.exe",
        "services.exe",
    };

    public static bool IsCriticalProcess(ProcessInfo proc)
    {
        if (proc.Pid <= 1 || proc.Pid == (uint)Environment.ProcessId)
        {
            return true;
        }

        return CriticalProcessNames.Contains(proc.Name);
    }

    public static (string Text, string? Tooltip) FormatMetricPercent(MetricValue<double> metric, int decimals = 1)
    {
        if (!metric.IsAvailable)
        {
            return (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));
        }

        return (MetricFormatter.FormatPercent(metric.Value, metric.Availability, decimals), null);
    }

    public static (string Text, string? Tooltip) FormatMetricBytes(MetricValue<ulong> metric)
    {
        if (!metric.IsAvailable)
        {
            return (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));
        }

        return (MetricFormatter.FormatBytes(metric.Value, metric.Availability), null);
    }

    public static (string Text, string? Tooltip) FormatMetricRateBytes(MetricValue<double> metric)
    {
        if (!metric.IsAvailable)
        {
            return (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));
        }

        return (MetricFormatter.FormatRateBytesPerSec(metric.Value, metric.Availability), null);
    }

    public static (string Text, string? Tooltip) FormatMetricBitsPerSec(MetricValue<double> metric)
    {
        if (!metric.IsAvailable)
        {
            return (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));
        }

        return (MetricFormatter.FormatBitsPerSec(metric.Value, metric.Availability), null);
    }

    public static (string Text, string? Tooltip) FormatMetricFreqMhz(MetricValue<double> metric)
    {
        if (!metric.IsAvailable)
        {
            return (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));
        }

        return (MetricFormatter.FormatFrequencyMhz(metric.Value, metric.Availability), null);
    }

    public static (string Text, string? Tooltip) FormatMetricTempC(MetricValue<double> metric)
    {
        if (!metric.IsAvailable)
        {
            return (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));
        }

        return (MetricFormatter.FormatTemperatureCelsius(metric.Value, metric.Availability), null);
    }

    public static (string Text, string? Tooltip) FormatMetricWatts(MetricValue<double> metric)
    {
        if (!metric.IsAvailable || !double.IsFinite(metric.Value))
        {
            return (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));
        }

        return (string.Format(CultureInfo.CurrentUICulture, "{0:F1} W", metric.Value), null);
    }

    public static (string Text, string? Tooltip) FormatMetricLatencyMs(MetricValue<double> metric)
    {
        if (!metric.IsAvailable)
        {
            return (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));
        }

        return (MetricFormatter.FormatLatencyMs(metric.Value, metric.Availability), null);
    }

    public static (string Text, string? Tooltip) FormatMetricCount(MetricValue<uint> metric)
    {
        if (!metric.IsAvailable)
        {
            return (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));
        }

        return (MetricFormatter.FormatCount(metric.Value, metric.Availability), null);
    }

    public static (string Text, string? Tooltip) FormatMetricCount(MetricValue<ulong> metric)
    {
        if (!metric.IsAvailable)
        {
            return (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));
        }

        return (MetricFormatter.FormatCount((long)Math.Min(metric.Value, long.MaxValue), metric.Availability), null);
    }

    public static (string Text, string? Tooltip) FormatMetricBool(MetricValue<bool> metric)
    {
        if (!metric.IsAvailable)
        {
            return (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));
        }

        var loc = LocalizationService.Instance;
        return (metric.Value
            ? loc.GetString("Str.Status.Enabled", "Enabled")
            : loc.GetString("Str.Status.Disabled", "Disabled"), null);
    }

    public static string FormatCpuTime(ulong milliseconds)
    {
        var ts = TimeSpan.FromMilliseconds(milliseconds);
        long totalHours = (long)ts.TotalHours;
        return string.Format(
            CultureInfo.CurrentUICulture,
            "{0}:{1:00}:{2:00}",
            totalHours,
            ts.Minutes,
            ts.Seconds);
    }

    public static string FormatCpuTimeSeconds(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
        {
            return MetricFormatter.UnavailableDash;
        }

        var ts = TimeSpan.FromSeconds(seconds);
        long totalHours = (long)ts.TotalHours;
        return string.Format(
            CultureInfo.CurrentUICulture,
            "{0}:{1:00}:{2:00}",
            totalHours,
            ts.Minutes,
            ts.Seconds);
    }

    public static string FormatProcessStatus(ProcessStatus status)
    {
        var loc = LocalizationService.Instance;
        return status switch
        {
            ProcessStatus.Running or ProcessStatus.Sleeping or ProcessStatus.Idle => loc.GetString("Str.Status.Running", "Running"),
            ProcessStatus.Suspended => loc.GetString("Str.Status.Suspended", "Suspended"),
            ProcessStatus.Stopped => loc.GetString("Str.Status.Stopped", "Stopped"),
            ProcessStatus.Zombie or ProcessStatus.Dead => loc.GetString("Str.Status.Zombie", "Zombie"),
            _ => MetricFormatter.UnavailableDash,
        };
    }

    public static string FormatArchitecture(ArchId arch) => arch switch
    {
        ArchId.Aarch64 => "ARM64",
        ArchId.X86_64 => "x64",
        ArchId.X86 => "x86",
        _ => MetricFormatter.UnavailableDash,
    };

    public static string FormatPriority(MetricValue<int> priorityRaw, PlatformId platform)
    {
        if (!priorityRaw.IsAvailable)
        {
            return MetricFormatter.UnavailableDash;
        }

        var loc = LocalizationService.Instance;
        int raw = priorityRaw.Value;

        if (platform == PlatformId.Windows)
        {
            return raw switch
            {
                >= 24 => loc.GetString("Str.Priority.Realtime", "Realtime"),
                >= 13 => loc.GetString("Str.Priority.High", "High"),
                >= 10 => loc.GetString("Str.Priority.AboveNormal", "Above normal"),
                >= 8 => loc.GetString("Str.Priority.Normal", "Normal"),
                >= 6 => loc.GetString("Str.Priority.BelowNormal", "Below normal"),
                _ => loc.GetString("Str.Priority.Low", "Low"),
            };
        }

        // POSIX nice values (-20 highest .. +19 lowest)
        string bucket = raw switch
        {
            <= -15 => loc.GetString("Str.Priority.Realtime", "Realtime"),
            <= -5 => loc.GetString("Str.Priority.High", "High"),
            < 0 => loc.GetString("Str.Priority.AboveNormal", "Above normal"),
            0 => loc.GetString("Str.Priority.Normal", "Normal"),
            <= 10 => loc.GetString("Str.Priority.BelowNormal", "Below normal"),
            _ => loc.GetString("Str.Priority.Low", "Low"),
        };

        return $"{bucket} ({raw})";
    }

    public static string FormatDiskType(DiskType type) => type switch
    {
        DiskType.NvmeSsd => "SSD (NVMe)",
        DiskType.SataSsd => "SSD (SATA)",
        DiskType.SataHdd => "HDD (SATA)",
        DiskType.UsbRemovable => "Removable (USB)",
        DiskType.UsbSsd => "SSD (USB)",
        DiskType.UsbHdd => "HDD (USB)",
        DiskType.SdCard => "SD",
        DiskType.Ssd => "SSD",
        DiskType.Hdd => "HDD",
        DiskType.Removable => "Removable",
        DiskType.Network => "Network",
        DiskType.Virtual => "Virtual",
        _ => MetricFormatter.UnavailableDash,
    };

    public static string FormatDriverDate(string? isoDate)
    {
        if (string.IsNullOrWhiteSpace(isoDate))
        {
            return MetricFormatter.UnavailableDash;
        }

        if (DateOnly.TryParseExact(isoDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsed))
        {
            return parsed.ToString("d", CultureInfo.CurrentUICulture);
        }

        return isoDate.Trim();
    }

    public static string FormatPhysicalLocation(string? rawPciLocation)
    {
        if (string.IsNullOrWhiteSpace(rawPciLocation))
        {
            return MetricFormatter.UnavailableDash;
        }

        string trimmed = rawPciLocation.Trim();
        // Parse canonical Windows "PCI bus X, device Y, function Z" and localize into active UI culture.
        if (trimmed.StartsWith("PCI bus ", StringComparison.OrdinalIgnoreCase))
        {
            string[] parts = trimmed.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length == 3 &&
                TryParseTrailingInt(parts[0], out int bus) &&
                TryParseTrailingInt(parts[1], out int dev) &&
                TryParseTrailingInt(parts[2], out int func))
            {
                string fmt = LocalizationService.Instance.GetString(
                    "Str.Perf.PciLocationFormat",
                    "PCI bus {0}, device {1}, function {2}");
                return string.Format(CultureInfo.CurrentUICulture, fmt, bus, dev, func);
            }
        }

        return trimmed;
    }

    private static bool TryParseTrailingInt(string segment, out int value)
    {
        int sp = segment.LastIndexOf(' ');
        if (sp >= 0 && sp + 1 < segment.Length)
        {
            return int.TryParse(segment.AsSpan(sp + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        value = 0;
        return false;
    }

    public static string FormatNetworkType(NetworkInterfaceType type)
    {
        var loc = LocalizationService.Instance;
        return type switch
        {
            NetworkInterfaceType.Ethernet => loc.GetString("Str.Perf.Ethernet", "Ethernet"),
            NetworkInterfaceType.Wifi => loc.GetString("Str.Perf.Wifi", "Wi-Fi"),
            NetworkInterfaceType.Loopback => "Loopback",
            NetworkInterfaceType.Virtual => "Virtual",
            NetworkInterfaceType.Cellular => "Cellular",
            NetworkInterfaceType.Bluetooth => "Bluetooth",
            _ => loc.GetString("Str.Perf.Network", "Network"),
        };
    }

    public static string FormatNetworkOperState(NetworkOperState state)
    {
        var loc = LocalizationService.Instance;
        return state switch
        {
            NetworkOperState.Up => loc.GetString("Str.Status.Connected", "Connected"),
            NetworkOperState.Down or NetworkOperState.LowerLayerDown => loc.GetString("Str.Status.Disconnected", "Disconnected"),
            NetworkOperState.Dormant => loc.GetString("Str.Status.LoadedIdle", "Idle"),
            _ => MetricFormatter.UnavailableDash,
        };
    }

    public static string FormatPowerImpact(double cpuPct, double gpuPct, double diskBytesPerSec, MetricValue<double> energyWatts)
    {
        var loc = LocalizationService.Instance;
        double score = cpuPct + (gpuPct * 0.8) + ((diskBytesPerSec / (1024.0 * 1024.0)) * 0.3);
        if (energyWatts.IsAvailable && energyWatts.Value > 0)
        {
            score = Math.Max(score, energyWatts.Value * 10.0);
        }

        return score switch
        {
            < 1.0 => loc.GetString("Str.Status.VeryLow", "Very low"),
            < 5.0 => loc.GetString("Str.Status.Low", "Low"),
            < 15.0 => loc.GetString("Str.Status.Moderate", "Moderate"),
            < 35.0 => loc.GetString("Str.Status.High", "High"),
            _ => loc.GetString("Str.Status.VeryHigh", "Very high"),
        };
    }

    public static string FormatMemoryPressureLevel(MemoryPressureLevel level)
    {
        var loc = LocalizationService.Instance;
        return level switch
        {
            MemoryPressureLevel.Normal => loc.GetString("Str.Priority.Normal", "Normal"),
            MemoryPressureLevel.Warn => loc.GetString("Str.Status.Moderate", "Moderate"),
            MemoryPressureLevel.Critical => loc.GetString("Str.Status.High", "High"),
            _ => MetricFormatter.UnavailableDash,
        };
    }

    public static string FormatStartupImpact(MetricValue<string> impact)
    {
        var loc = LocalizationService.Instance;
        if (!impact.IsAvailable || string.IsNullOrWhiteSpace(impact.Value))
        {
            return loc.GetString("Str.Startup.ImpactNotMeasured", "Not measured");
        }

        return impact.Value.Trim().ToLowerInvariant() switch
        {
            "high" => loc.GetString("Str.Startup.ImpactHigh", "High"),
            "medium" => loc.GetString("Str.Startup.ImpactMedium", "Medium"),
            "low" => loc.GetString("Str.Startup.ImpactLow", "Low"),
            "none" => loc.GetString("Str.Startup.ImpactNone", "None"),
            _ => impact.Value,
        };
    }

    public static string FormatPlatformGraphicsApi(PlatformId platform) => platform switch
    {
        PlatformId.MacOs => "Metal",
        PlatformId.Windows => "DirectX 12",
        PlatformId.Linux => "Vulkan / DRM",
        _ => MetricFormatter.UnavailableDash,
    };

    public static string FormatTierName(ProcessTier tier, PlatformId platform)
    {
        var loc = LocalizationService.Instance;
        return tier switch
        {
            ProcessTier.App => loc.GetString("Str.Group.Apps", "Apps"),
            ProcessTier.Background => loc.GetString("Str.Group.BackgroundProcesses", "Background processes"),
            ProcessTier.System => platform == PlatformId.Windows
                ? loc.GetString("Str.Group.WindowsProcesses", "Windows processes")
                : loc.GetString("Str.Group.SystemProcesses", "System processes"),
            _ => loc.GetString("Str.Group.BackgroundProcesses", "Background processes"),
        };
    }
}
