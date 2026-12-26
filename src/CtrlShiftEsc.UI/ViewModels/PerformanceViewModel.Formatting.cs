using System.Globalization;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;

namespace CtrlShiftEsc.UI.ViewModels;

public sealed partial class PerformanceViewModel
{
    private static bool IsChineseUi() =>
        LocalizationService.Instance.ResolvedLanguageCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase);

    private static string FormatDiskMountTag(IReadOnlyList<string> mountPoints)
    {
        if (mountPoints.Count == 0)
        {
            return string.Empty;
        }

        string primary = mountPoints[0].Trim();
        if (string.IsNullOrEmpty(primary))
        {
            return string.Empty;
        }

        // Strip trailing backslash on Windows drive letters (e.g., "C:\" -> "C:") while preserving POSIX "/".
        if (primary.Length > 1 && primary.EndsWith('\\'))
        {
            primary = primary.TrimEnd('\\');
        }
        else if (primary.Length >= 3 && char.IsLetter(primary[0]) && primary[1] == ':' && primary.EndsWith('/'))
        {
            primary = primary.TrimEnd('/');
        }

        return string.IsNullOrEmpty(primary) ? string.Empty : $" ({primary})";
    }

    private static (string Text, string? Tooltip) FormatDiskLatencyMs(MetricValue<double> metric, bool isZh)
    {
        if (!metric.IsAvailable || !double.IsFinite(metric.Value) || metric.Value < 0)
        {
            return (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));
        }

        string unit = isZh ? "毫秒" : "ms";
        return (string.Format(CultureInfo.CurrentUICulture, "{0:F1} {1}", metric.Value, unit), null);
    }

    private static (string Text, string? Tooltip) FormatDiskRateBytes(MetricValue<double> metric, bool isZh)
    {
        if (!metric.IsAvailable || !double.IsFinite(metric.Value) || metric.Value < 0)
        {
            return (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));
        }

        return (FormatDiskRateValue(metric.Value, isZh), null);
    }

    private static string FormatDiskRateValue(double bytesPerSec, bool isZh)
    {
        const double kiB = 1024.0;
        const double miB = 1024.0 * 1024.0;
        const double giB = 1024.0 * 1024.0 * 1024.0;

        string perSec = isZh ? "/秒" : "/s";
        if (!double.IsFinite(bytesPerSec) || bytesPerSec < 51.2)
        {
            return $"0 KB{perSec}";
        }

        var culture = CultureInfo.CurrentUICulture;
        if (bytesPerSec < miB)
        {
            double kb = bytesPerSec / kiB;
            return kb >= 100.0
                ? string.Format(culture, "{0:F0} KB{1}", kb, perSec)
                : string.Format(culture, "{0:F1} KB{1}", kb, perSec);
        }

        if (bytesPerSec < giB)
        {
            return string.Format(culture, "{0:F1} MB{1}", bytesPerSec / miB, perSec);
        }

        return string.Format(culture, "{0:F2} GB{1}", bytesPerSec / giB, perSec);
    }

    private static (string Text, string? Tooltip) FormatPlainMetricCount(MetricValue<uint> metric) =>
        metric.IsAvailable
            ? (metric.Value.ToString(CultureInfo.CurrentUICulture), null)
            : (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));

    private static (string Text, string? Tooltip) FormatPlainMetricCount(MetricValue<ulong> metric) =>
        metric.IsAvailable
            ? (metric.Value.ToString(CultureInfo.CurrentUICulture), null)
            : (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));

    private static string FormatPoolBytes(ulong bytes)
    {
        const double miB = 1024.0 * 1024.0;
        const double giB = 1024.0 * 1024.0 * 1024.0;
        if (bytes >= miB && bytes < giB)
        {
            double mb = bytes / miB;
            if (mb >= 100.0)
            {
                return string.Format(CultureInfo.CurrentUICulture, "{0:F0} MB", mb);
            }
        }

        return MetricFormatter.FormatBytes(bytes);
    }

    private static (string Text, string? Tooltip) FormatMetricPoolBytes(MetricValue<ulong> metric) =>
        metric.IsAvailable
            ? (FormatPoolBytes(metric.Value), null)
            : (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));

    private static string FormatCompactByteRatio(ulong usedBytes, ulong totalBytes)
    {
        string usedText = FormatPoolBytes(usedBytes);
        string totalText = FormatPoolBytes(totalBytes);

        int usedSpace = usedText.LastIndexOf(' ');
        int totalSpace = totalText.LastIndexOf(' ');
        if (usedSpace > 0 && totalSpace > 0)
        {
            string usedUnit = usedText[(usedSpace + 1)..];
            string totalUnit = totalText[(totalSpace + 1)..];
            if (string.Equals(usedUnit, totalUnit, StringComparison.Ordinal))
            {
                return $"{usedText[..usedSpace]}/{totalText[..totalSpace]} {totalUnit}";
            }
        }

        return $"{usedText}/{totalText}";
    }

    private static string FormatNetworkTileRates(double txBitsPerSec, double rxBitsPerSec, LocalizationService loc, bool isZh)
    {
        double safeTx = double.IsFinite(txBitsPerSec) && txBitsPerSec > 0 ? txBitsPerSec : 0.0;
        double safeRx = double.IsFinite(rxBitsPerSec) && rxBitsPerSec > 0 ? rxBitsPerSec : 0.0;
        double peak = Math.Max(safeTx, safeRx);

        double divisor;
        string unit;
        if (peak >= 999_500_000.0)
        {
            divisor = 1_000_000_000.0;
            unit = "Gbps";
        }
        else if (peak >= 999_500.0)
        {
            divisor = 1_000_000.0;
            unit = "Mbps";
        }
        else
        {
            divisor = 1_000.0;
            unit = "Kbps";
        }

        string rawSend = loc.GetString("Str.Perf.Send", isZh ? "发送" : "S");
        string rawRecv = loc.GetString("Str.Perf.Receive", isZh ? "接收" : "R");
        string sendLabel = string.Equals(rawSend, "Send", StringComparison.OrdinalIgnoreCase) ? "S" : rawSend;
        string recvLabel = string.Equals(rawRecv, "Receive", StringComparison.OrdinalIgnoreCase) ? "R" : rawRecv;

        string txText = FormatCompactTileRateNumber(safeTx / divisor, isKbps: unit == "Kbps");
        string rxText = FormatCompactTileRateNumber(safeRx / divisor, isKbps: unit == "Kbps");
        return $"{sendLabel}: {txText} {recvLabel}: {rxText} {unit}";
    }

    private static string FormatNetworkKbpsOrHigher(double bitsPerSec)
    {
        if (!double.IsFinite(bitsPerSec) || bitsPerSec < 50.0)
        {
            return "0 Kbps";
        }

        var culture = CultureInfo.CurrentUICulture;
        if (bitsPerSec < 1_000_000.0)
        {
            double kbps = bitsPerSec / 1_000.0;
            return kbps >= 10.0
                ? string.Format(culture, "{0:F0} Kbps", kbps)
                : string.Format(culture, "{0:0.#} Kbps", kbps);
        }

        if (bitsPerSec < 1_000_000_000.0)
        {
            return string.Format(culture, "{0:0.#} Mbps", bitsPerSec / 1_000_000.0);
        }

        return string.Format(culture, "{0:0.##} Gbps", bitsPerSec / 1_000_000_000.0);
    }

    private static string StripCidrPrefix(string ip)
    {
        if (string.IsNullOrWhiteSpace(ip))
        {
            return ip;
        }

        int slash = ip.IndexOf('/');
        return slash > 0 ? ip[..slash] : ip;
    }

    private static string FormatCompactTileRateNumber(double value, bool isKbps)
    {
        if (!double.IsFinite(value) || value < 0.05)
        {
            return "0";
        }

        var culture = CultureInfo.CurrentUICulture;
        if (isKbps)
        {
            return value >= 10.0
                ? string.Format(culture, "{0:F0}", value)
                : string.Format(culture, "{0:0.0}", value);
        }

        return value >= 100.0
            ? string.Format(culture, "{0:F0}", value)
            : string.Format(culture, "{0:0.#}", value);
    }

    private static (string Text, string? Tooltip) FormatCleanCacheBytes(MetricValue<ulong> metric)
    {
        if (!metric.IsAvailable)
        {
            return (MetricFormatter.UnavailableDash, MetricFormatter.FormatAvailabilityTooltip(metric.Availability));
        }

        ulong bytes = metric.Value;
        var culture = CultureInfo.CurrentUICulture;
        if (bytes >= 1024UL * 1024UL)
        {
            double mb = bytes / (1024.0 * 1024.0);
            string fmt = Math.Abs(mb - Math.Round(mb)) < 0.05 ? "{0:F0} MB" : "{0:F1} MB";
            return (string.Format(culture, fmt, mb), null);
        }

        if (bytes >= 1024UL)
        {
            double kb = bytes / 1024.0;
            string fmt = Math.Abs(kb - Math.Round(kb)) < 0.05 ? "{0:F0} KB" : "{0:F1} KB";
            return (string.Format(culture, fmt, kb), null);
        }

        return (string.Format(culture, "{0:N0} B", bytes), null);
    }

    private static string FormatDiskCapacityText(ulong bytes)
    {
        if (bytes == 0)
        {
            return MetricFormatter.UnavailableDash;
        }

        var culture = CultureInfo.CurrentUICulture;
        double gb = bytes / (1024.0 * 1024.0 * 1024.0);
        if (gb >= 1024.0)
        {
            double tb = gb / 1024.0;
            return string.Format(culture, "{0:0.##} TB", tb);
        }

        if (gb >= 100.0)
        {
            return string.Format(culture, "{0:F0} GB", Math.Round(gb));
        }

        return string.Format(culture, "{0:0.#} GB", gb);
    }

    private static string FormatCoreLabel(CpuCoreInfo core) => core.Tier switch
    {
        CoreTier.Performance => $"P{core.Index}",
        CoreTier.Efficiency => $"E{core.Index}",
        CoreTier.Super => $"S{core.Index}",
        _ => string.IsNullOrWhiteSpace(core.Name) ? $"CPU {core.Index}" : core.Name,
    };

    private static string FormatNetworkDisplayTitle(NetworkInfo nic)
    {
        var loc = LocalizationService.Instance;
        string name = nic.Name?.Trim() ?? string.Empty;

        if (nic.InterfaceType is NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wifi)
        {
            string typeLabel = nic.InterfaceType == NetworkInterfaceType.Wifi
                ? loc.GetString("Str.Perf.Wifi", "Wi-Fi")
                : loc.GetString("Str.Perf.Ethernet", "Ethernet");

            if (string.IsNullOrEmpty(name) || IsGenericNetworkInterfaceName(name, nic.InterfaceType, typeLabel))
            {
                return typeLabel;
            }

            if (StartsWithNetworkTypePrefix(name, nic.InterfaceType, typeLabel))
            {
                return name;
            }

            return $"{typeLabel} ({name})";
        }

        // Never wrap unknown/virtual adapters as "Network (以太网)"; show adapter name directly when non-empty.
        if (!string.IsNullOrEmpty(name))
        {
            return name;
        }

        return PlatformFormatter.FormatNetworkType(nic.InterfaceType);
    }

    private static bool IsGenericNetworkInterfaceName(string name, NetworkInterfaceType type, string localizedTypeLabel)
    {
        if (string.Equals(name, localizedTypeLabel, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return type switch
        {
            NetworkInterfaceType.Ethernet =>
                string.Equals(name, "Ethernet", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "以太网", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "Local Area Connection", StringComparison.OrdinalIgnoreCase),
            NetworkInterfaceType.Wifi =>
                string.Equals(name, "Wi-Fi", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "WiFi", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "WLAN", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "无线网络连接", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private static bool StartsWithNetworkTypePrefix(string name, NetworkInterfaceType type, string localizedTypeLabel)
    {
        if (name.StartsWith(localizedTypeLabel + " ", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return type switch
        {
            NetworkInterfaceType.Ethernet =>
                name.StartsWith("Ethernet ", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("以太网 ", StringComparison.OrdinalIgnoreCase),
            NetworkInterfaceType.Wifi =>
                name.StartsWith("Wi-Fi ", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("WiFi ", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("WLAN ", StringComparison.OrdinalIgnoreCase),
            _ => false,
        };
    }

    private static bool IsLoopbackName(string? rawName)
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return false;
        }

        string name = rawName.Trim();
        return string.Equals(name, "lo", StringComparison.OrdinalIgnoreCase) ||
               (name.Length > 2 &&
                name.StartsWith("lo", StringComparison.OrdinalIgnoreCase) &&
                char.IsAsciiDigit(name[2]));
    }

    private static bool IsVirtualOrTunnelInterface(NetworkInfo nic)
    {
        if (nic.InterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Virtual)
        {
            return true;
        }

        if (IsLoopbackName(nic.Name))
        {
            return true;
        }

        string name = nic.Name?.Trim() ?? string.Empty;
        if (name.Length == 0)
        {
            return false;
        }

        if (name.StartsWith("utun", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("awdl", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("llw", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("bridge", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("gif", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("stf", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("anpi", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("vmenet", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("vmnet", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("feth", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("pktap", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("vboxnet", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("docker", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("veth", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("virbr", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("tailscale", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith("xhc", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (name.StartsWith("ap", StringComparison.OrdinalIgnoreCase) &&
            (nic.InterfaceType is not (NetworkInterfaceType.Ethernet or NetworkInterfaceType.Wifi) ||
             name.Length == 2 ||
             char.IsAsciiDigit(name[2])))
        {
            return true;
        }

        return false;
    }

    private static List<NetworkInfo> SelectDisplayNetworks(IReadOnlyList<NetworkInfo> networks)
    {
        var physicalActive = networks
            .Where(n => !IsVirtualOrTunnelInterface(n) &&
                        n.OperState == NetworkOperState.Up &&
                        (n.Ipv4Addresses.Count > 0 || n.RxTotalBytes > 0 || n.TxTotalBytes > 0))
            .OrderByDescending(n => n.InterfaceType is NetworkInterfaceType.Wifi or NetworkInterfaceType.Ethernet)
            .ThenByDescending(n => n.Ipv4Addresses.Count > 0)
            .ThenByDescending(n => n.RxTotalBytes + n.TxTotalBytes)
            .Take(2)
            .ToList();

        if (physicalActive.Count > 0)
        {
            return physicalActive;
        }

        var physicalFallback = networks
            .Where(n => !IsVirtualOrTunnelInterface(n))
            .OrderByDescending(n => n.OperState == NetworkOperState.Up)
            .ThenByDescending(n => n.InterfaceType is NetworkInterfaceType.Wifi or NetworkInterfaceType.Ethernet)
            .ThenByDescending(n => n.Ipv4Addresses.Count > 0)
            .ThenByDescending(n => n.RxTotalBytes + n.TxTotalBytes)
            .Take(1)
            .ToList();

        if (physicalFallback.Count > 0)
        {
            return physicalFallback;
        }

        var virtualFallback = networks
            .Where(n => n.InterfaceType != NetworkInterfaceType.Loopback && !IsLoopbackName(n.Name))
            .OrderByDescending(n => n.OperState == NetworkOperState.Up)
            .ThenByDescending(n => n.Ipv4Addresses.Count > 0)
            .ThenByDescending(n => n.RxTotalBytes + n.TxTotalBytes)
            .Take(1)
            .ToList();

        if (virtualFallback.Count > 0)
        {
            return virtualFallback;
        }

        return networks.Count > 0 ? [networks[0]] : [];
    }
}
