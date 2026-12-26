using System.Globalization;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Localization;

namespace CtrlShiftEsc.UI.Helpers;

/// <summary>
/// Shared process-table formatting and tree calculation helpers used across
/// Processes, Users, and Details ViewModels to eliminate duplicated hot-path logic.
/// </summary>
internal static class ProcessMetricsFormatter
{
    public static double GetTotalDisk(ProcessInfo p) =>
        (p.DiskReadBytesPerSec.IsAvailable ? p.DiskReadBytesPerSec.Value : 0) +
        (p.DiskWriteBytesPerSec.IsAvailable ? p.DiskWriteBytesPerSec.Value : 0);

    public static double GetTotalNet(ProcessInfo p) =>
        (p.NetRxBytesPerSec.IsAvailable ? p.NetRxBytesPerSec.Value : 0) +
        (p.NetTxBytesPerSec.IsAvailable ? p.NetTxBytesPerSec.Value : 0);

    public static double ComputeSystemNetworkPercent(IReadOnlyList<NetworkInfo> networks)
    {
        double totalThroughputBps = 0;
        double totalCapacityBps = 0;
        for (int i = 0; i < networks.Count; i++)
        {
            NetworkInfo n = networks[i];
            if (n.InterfaceType == NetworkInterfaceType.Loopback || n.OperState != NetworkOperState.Up)
            {
                continue;
            }

            double rate = ((n.RxBytesPerSec.IsAvailable ? n.RxBytesPerSec.Value : 0) +
                           (n.TxBytesPerSec.IsAvailable ? n.TxBytesPerSec.Value : 0)) * 8.0;
            totalThroughputBps += rate;

            double link = n.LinkSpeedRxBps.IsAvailable && n.LinkSpeedRxBps.Value > 0
                ? n.LinkSpeedRxBps.Value
                : 1_000_000_000.0;
            totalCapacityBps += link;
        }

        if (totalCapacityBps <= 0)
        {
            return 0;
        }

        return Math.Min(100.0, (totalThroughputBps * 100.0) / totalCapacityBps);
    }

    public static int CountDescendants(IReadOnlyList<ProcessInfo>? processes, uint rootPid)
    {
        if (processes is null || processes.Count == 0)
        {
            return 0;
        }

        var childrenByParent = new Dictionary<uint, List<uint>>();
        for (int i = 0; i < processes.Count; i++)
        {
            ProcessInfo p = processes[i];
            if (p.ParentPid is uint ppid && ppid != p.Pid)
            {
                if (!childrenByParent.TryGetValue(ppid, out List<uint>? list))
                {
                    list = [];
                    childrenByParent[ppid] = list;
                }

                list.Add(p.Pid);
            }
        }

        var visited = new HashSet<uint> { rootPid };
        var queue = new Queue<uint>();
        queue.Enqueue(rootPid);
        int count = 0;
        while (queue.Count > 0)
        {
            uint cur = queue.Dequeue();
            if (!childrenByParent.TryGetValue(cur, out List<uint>? kids))
            {
                continue;
            }

            foreach (uint kid in kids)
            {
                if (visited.Add(kid))
                {
                    count++;
                    queue.Enqueue(kid);
                }
            }
        }

        return count;
    }

    public static string FormatZeroAwarePercent(double percent)
    {
        if (!double.IsFinite(percent))
        {
            return MetricFormatter.UnavailableDash;
        }

        if (percent < 0.05)
        {
            return "0%";
        }

        return string.Format(CultureInfo.CurrentUICulture, "{0:F1}%", percent);
    }

    public static string FormatMemoryMb(ulong bytes)
    {
        double mb = bytes / (1024.0 * 1024.0);
        return string.Format(CultureInfo.CurrentUICulture, "{0:N1} MB", mb);
    }

    public static string FormatDiskMbPerSec(double bytesPerSec)
    {
        if (!double.IsFinite(bytesPerSec) || bytesPerSec < 0)
        {
            return MetricFormatter.UnavailableDash;
        }

        bool isZh = LocalizationService.Instance.ResolvedLanguageCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase);
        string unit = isZh ? "MB/秒" : "MB/s";
        double mbPerSec = bytesPerSec / (1024.0 * 1024.0);
        if (mbPerSec < 0.05)
        {
            return isZh ? "0 MB/秒" : "0 MB/s";
        }

        return string.Format(CultureInfo.CurrentUICulture, "{0:F1} {1}", mbPerSec, unit);
    }

    public static string FormatNetMbps(double bytesPerSec)
    {
        if (!double.IsFinite(bytesPerSec) || bytesPerSec < 0)
        {
            return MetricFormatter.UnavailableDash;
        }

        double mbps = (bytesPerSec * 8.0) / 1_000_000.0;
        if (mbps < 0.05)
        {
            return "0 Mbps";
        }

        return string.Format(CultureInfo.CurrentUICulture, "{0:F1} Mbps", mbps);
    }
}
