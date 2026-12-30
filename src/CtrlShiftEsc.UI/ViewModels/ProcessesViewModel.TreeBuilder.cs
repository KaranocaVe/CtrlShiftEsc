using Avalonia.Media;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;
using CtrlShiftEsc.UI.Services;

namespace CtrlShiftEsc.UI.ViewModels;

public sealed partial class ProcessesViewModel
{
    private static readonly string[] CountBadgeCache = BuildCountBadgeCache();

    private static string[] BuildCountBadgeCache()
    {
        var arr = new string[257];
        for (int i = 0; i < arr.Length; i++)
        {
            arr[i] = $"({i})";
        }

        return arr;
    }

    private static string FormatCountBadge(int count) =>
        (uint)count < (uint)CountBadgeCache.Length ? CountBadgeCache[count] : $"({count})";

    private static string GetTierKey(ProcessTier tier) => tier switch
    {
        ProcessTier.App => "tier:App",
        ProcessTier.Background => "tier:Background",
        ProcessTier.System => "tier:System",
        _ => $"tier:{tier}",
    };

    private void RebuildRows()
    {
        if (_lastSnapshot is null)
        {
            return;
        }

        SystemSnapshot snap = _lastSnapshot;
        bool hasSearch = !string.IsNullOrWhiteSpace(_searchQuery);
        uint? parsedPidQuery = hasSearch && uint.TryParse(_searchQuery, out uint parsedPid) ? parsedPid : null;
        HeatmapPaletteOption palette = _host.Settings.Current.HeatmapPalette;
        bool isDark = _host.IsDarkTheme;
        bool compact = _host.Settings.Current.Density == RowDensityOption.Compact;
        double parentRowHeight = compact ? 22 : 28;
        double childRowHeight = parentRowHeight;
        ulong totalRam = Math.Max(1UL, snap.Memory.TotalBytes);

        // Preserve selection identity
        string? prevKey = SelectedRow?.RowKey;
        uint prevPid = SelectedRow?.Pid ?? 0;
        ulong prevStart = SelectedRow?.StartTimeNs ?? 0;

        // Filter processes
        List<ProcessInfo> matched = new(snap.Processes.Count);
        for (int i = 0; i < snap.Processes.Count; i++)
        {
            ProcessInfo p = snap.Processes[i];
            if (!hasSearch || MatchesSearch(p, _searchQuery, parsedPidQuery))
            {
                matched.Add(p);
            }
        }

        IsEmptySearchResult = hasSearch && matched.Count == 0;
        MatchCountText = hasSearch
            ? LocalizationService.Instance.FormatString("Str.App.ShowingCount", matched.Count, snap.Processes.Count)
            : string.Empty;

        var desired = new List<ProcessRowViewModel>(matched.Count + 16);

        if (GroupByType)
        {
            ProcessTier[] tierOrder = [ProcessTier.App, ProcessTier.Background, ProcessTier.System];
            foreach (ProcessTier tier in tierOrder)
            {
                var tierProcs = new List<ProcessInfo>();
                for (int i = 0; i < matched.Count; i++)
                {
                    if (matched[i].Tier == tier)
                    {
                        tierProcs.Add(matched[i]);
                    }
                }

                if (tierProcs.Count == 0)
                {
                    continue;
                }

                string tierKey = GetTierKey(tier);
                ProcessRowViewModel tierRow = GetOrCreateRow(tierKey, ProcessRowKind.TierHeader);
                tierRow.Depth = 0;
                tierRow.EffectiveRowHeight = 38;
                tierRow.IconExePath = null;
                tierRow.AppIcon = null;
                tierRow.Tier = tier;
                tierRow.Name = PlatformFormatter.FormatTierName(tier, snap.Host.Platform);
                tierRow.IsExpandable = false;
                tierRow.IsExpanded = true;
                tierRow.CpuText = string.Empty;
                tierRow.MemoryText = string.Empty;
                tierRow.DiskText = string.Empty;
                tierRow.NetworkText = string.Empty;
                tierRow.GpuText = string.Empty;
                tierRow.PowerUsageText = string.Empty;
                tierRow.StatusText = string.Empty;
                tierRow.CpuHeatTier = 0;
                tierRow.MemoryHeatTier = 0;
                tierRow.DiskHeatTier = 0;
                tierRow.NetworkHeatTier = 0;
                tierRow.GpuHeatTier = 0;
                tierRow.CpuHeatBrush = Brushes.Transparent;
                tierRow.MemoryHeatBrush = Brushes.Transparent;
                tierRow.DiskHeatBrush = Brushes.Transparent;
                tierRow.NetworkHeatBrush = Brushes.Transparent;
                tierRow.GpuHeatBrush = Brushes.Transparent;
                desired.Add(tierRow);

                int groupCount = AppendGroupedOrFlatNodes(
                    desired,
                    tierProcs,
                    tier,
                    baseDepth: 0,
                    hasSearch,
                    snap,
                    totalRam,
                    palette,
                    isDark,
                    parentRowHeight,
                    childRowHeight);
                // Windows 11 Task Manager displays the count of top-level rows in each tier
                // (e.g. "Apps (3)" when 3 app rows are shown, even if one row is a multi-process group).
                tierRow.CountBadge = FormatCountBadge(groupCount);
            }
        }
        else
        {
            var sorted = SortProcessList(matched);
            foreach (ProcessInfo p in sorted)
            {
                desired.Add(PopulateSingleProcessRow(
                    p,
                    depth: 0,
                    snap,
                    totalRam,
                    palette,
                    isDark,
                    parentRowHeight,
                    childRowHeight));
            }
        }

        ReconcileCollection(desired);

        // Restore selection stably (including when a child row's parent group collapses
        // or a 2-process group shrinks to a single standalone process row).
        if (prevKey is not null)
        {
            ProcessRowViewModel? restored = Rows.FirstOrDefault(r =>
                (prevPid != 0 && r.Pid == prevPid && r.StartTimeNs == prevStart) ||
                string.Equals(r.RowKey, prevKey, StringComparison.Ordinal));
            if (restored is null && prevPid != 0)
            {
                restored = Rows.FirstOrDefault(r =>
                    r.GroupMembers is { Count: > 0 } members &&
                    members.Any(m => m.Pid == prevPid && m.StartTimeNs == prevStart));
            }
            if (restored is null && prevKey.StartsWith("group:", StringComparison.Ordinal))
            {
                int secondColon = prevKey.IndexOf(':', 6);
                if (secondColon > 0 && secondColon + 1 < prevKey.Length)
                {
                    string prevGroupKey = prevKey[(secondColon + 1)..];
                    restored = Rows.FirstOrDefault(r =>
                        r.RawProcess is { } rp &&
                        string.Equals(
                            !string.IsNullOrWhiteSpace(rp.GroupKey) ? rp.GroupKey : rp.DisplayName,
                            prevGroupKey,
                            StringComparison.OrdinalIgnoreCase));
                }
            }
            if (!ReferenceEquals(SelectedRow, restored))
            {
                SelectedRow = restored;
            }
        }
    }

    private int AppendGroupedOrFlatNodes(
        List<ProcessRowViewModel> output,
        List<ProcessInfo> tierProcs,
        ProcessTier tier,
        int baseDepth,
        bool hasSearch,
        SystemSnapshot snap,
        ulong totalRam,
        HeatmapPaletteOption palette,
        bool isDark,
        double parentRowHeight,
        double childRowHeight)
    {
        var byGroup = new Dictionary<string, List<ProcessInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (ProcessInfo p in tierProcs)
        {
            string gk = !string.IsNullOrWhiteSpace(p.GroupKey) ? p.GroupKey : p.DisplayName;
            if (!byGroup.TryGetValue(gk, out List<ProcessInfo>? bucket))
            {
                bucket = [];
                byGroup[gk] = bucket;
            }

            bucket.Add(p);
        }

        var nodes = new List<(ProcessRowViewModel Row, List<ProcessInfo>? Children)>(byGroup.Count);
        foreach ((string gk, List<ProcessInfo> members) in byGroup)
        {
            if (members.Count == 1)
            {
                ProcessRowViewModel single = PopulateSingleProcessRow(
                    members[0],
                    baseDepth,
                    snap,
                    totalRam,
                    palette,
                    isDark,
                    parentRowHeight,
                    childRowHeight);
                nodes.Add((single, null));
            }
            else
            {
                string groupRowKey = $"group:{tier}:{gk}";
                bool isExpanded = hasSearch || _expandedKeys.Contains(groupRowKey);
                ProcessRowViewModel groupRow = PopulateGroupRow(
                    groupRowKey,
                    gk,
                    tier,
                    members,
                    baseDepth,
                    isExpanded,
                    snap,
                    totalRam,
                    palette,
                    isDark,
                    parentRowHeight,
                    childRowHeight);
                nodes.Add((groupRow, members));
            }
        }

        SortNodes(nodes);

        foreach ((ProcessRowViewModel row, List<ProcessInfo>? children) in nodes)
        {
            output.Add(row);
            if (children is not null && row.IsExpanded)
            {
                var sortedChildren = SortProcessList(children);
                foreach (ProcessInfo child in sortedChildren)
                {
                    output.Add(PopulateSingleProcessRow(
                        child,
                        baseDepth + 1,
                        snap,
                        totalRam,
                        palette,
                        isDark,
                        parentRowHeight,
                        childRowHeight));
                }
            }
        }

        return nodes.Count;
    }

    private ProcessRowViewModel PopulateGroupRow(
        string rowKey,
        string groupKey,
        ProcessTier tier,
        List<ProcessInfo> members,
        int depth,
        bool isExpanded,
        SystemSnapshot snap,
        ulong totalRam,
        HeatmapPaletteOption palette,
        bool isDark,
        double parentRowHeight,
        double childRowHeight)
    {
        ProcessRowViewModel row = GetOrCreateRow(rowKey, ProcessRowKind.AppGroup);
        row.Depth = depth;
        row.EffectiveRowHeight = depth >= 1 ? childRowHeight : parentRowHeight;
        row.Tier = tier;
        row.Pid = 0;
        row.StartTimeNs = 0;
        row.RawProcess = null;
        row.GroupMembers = members;
        row.IsExpandable = true;
        row.IsExpanded = isExpanded;

        // Pick icon and display title deterministically by lowest PID so group identity
        // never flickers if snapshot process ordering changes between ticks.
        ProcessInfo? iconMember = null;
        ProcessInfo? friendlyMember = null;
        ProcessInfo? namedMember = null;
        for (int i = 0; i < members.Count; i++)
        {
            ProcessInfo m = members[i];
            if (!string.IsNullOrWhiteSpace(m.ExePath) && (iconMember is null || m.Pid < iconMember.Pid))
            {
                iconMember = m;
            }

            if (!string.IsNullOrWhiteSpace(m.DisplayName))
            {
                if (namedMember is null || m.Pid < namedMember.Pid)
                {
                    namedMember = m;
                }

                if (!string.Equals(m.DisplayName, m.Name, StringComparison.OrdinalIgnoreCase) &&
                    (friendlyMember is null || m.Pid < friendlyMember.Pid))
                {
                    friendlyMember = m;
                }
            }
        }

        string? iconPath = iconMember?.ExePath;
        row.IconExePath = iconPath;
        row.AppIcon = NativeIconProvider.TryGetIcon(iconPath);

        string? macBundleStem = snap.Host.Platform == PlatformId.MacOs &&
                                groupKey.EndsWith(".app", StringComparison.OrdinalIgnoreCase) &&
                                groupKey.Length > 4
            ? groupKey[..^4]
            : null;
        ProcessInfo? bundlePrimaryMember = macBundleStem is not null
            ? members.FirstOrDefault(m => string.Equals(m.DisplayName, macBundleStem, StringComparison.OrdinalIgnoreCase))
            : null;

        string displayTitle = bundlePrimaryMember?.DisplayName
                              ?? friendlyMember?.DisplayName
                              ?? macBundleStem
                              ?? namedMember?.DisplayName
                              ?? groupKey;

        if (snap.Host.Platform == PlatformId.Windows &&
            snap.Host.Arch != ArchId.X86 &&
            members.All(m => m.Arch == ArchId.X86) &&
            !displayTitle.Contains("(32", StringComparison.OrdinalIgnoreCase))
        {
            displayTitle += LocalizationService.Instance.GetString("Str.Process.Bit32Suffix", " (32 bit)");
        }

        row.Name = displayTitle;
        row.CountBadge = FormatCountBadge(members.Count);
        row.IsEfficiencyMode = members.All(m => m.EfficiencyMode.IsAvailable && m.EfficiencyMode.Value);
        row.IsSuspended = members.All(m => m.Status is ProcessStatus.Suspended or ProcessStatus.Stopped);
        row.IsCritical = members.Any(PlatformFormatter.IsCriticalProcess);
        // Win11 25H2: group rows show right-aligned icon badges only (green double-leaf for Efficiency mode,
        // amber pause badge for Suspended) without text clutter.
        row.StatusText = string.Empty;

        double sumCpu = 0;
        bool anyCpu = false;
        ulong sumMem = 0;
        bool anyMem = false;
        double sumDisk = 0;
        bool anyDisk = false;
        double sumNet = 0;
        bool anyNet = false;
        double sumGpu = 0;
        bool anyGpu = false;
        double sumEnergy = 0;
        bool anyEnergy = false;

        MetricAvailability fallbackDiskAvail = MetricAvailability.TemporarilyUnavailable;
        MetricAvailability fallbackNetAvail = MetricAvailability.TemporarilyUnavailable;
        MetricAvailability fallbackGpuAvail = MetricAvailability.TemporarilyUnavailable;

        for (int i = 0; i < members.Count; i++)
        {
            ProcessInfo m = members[i];
            if (m.CpuPct.IsAvailable)
            {
                anyCpu = true;
                sumCpu += m.CpuPct.Value;
            }

            if (m.MemoryWorkingBytes.IsAvailable)
            {
                anyMem = true;
                sumMem += m.MemoryWorkingBytes.Value;
            }

            if (m.DiskReadBytesPerSec.IsAvailable || m.DiskWriteBytesPerSec.IsAvailable)
            {
                anyDisk = true;
                if (m.DiskReadBytesPerSec.IsAvailable) sumDisk += m.DiskReadBytesPerSec.Value;
                if (m.DiskWriteBytesPerSec.IsAvailable) sumDisk += m.DiskWriteBytesPerSec.Value;
            }
            else
            {
                fallbackDiskAvail = m.DiskReadBytesPerSec.Availability;
            }

            if (m.NetRxBytesPerSec.IsAvailable || m.NetTxBytesPerSec.IsAvailable)
            {
                anyNet = true;
                if (m.NetRxBytesPerSec.IsAvailable) sumNet += m.NetRxBytesPerSec.Value;
                if (m.NetTxBytesPerSec.IsAvailable) sumNet += m.NetTxBytesPerSec.Value;
            }
            else
            {
                fallbackNetAvail = m.NetRxBytesPerSec.Availability;
            }

            if (m.GpuPct.IsAvailable)
            {
                anyGpu = true;
                sumGpu += m.GpuPct.Value;
            }
            else
            {
                fallbackGpuAvail = m.GpuPct.Availability;
            }

            if (m.EnergyWatts.IsAvailable)
            {
                anyEnergy = true;
                sumEnergy += m.EnergyWatts.Value;
            }
        }

        bool defaultZeroWindowsNetwork = snap.Host.Platform == PlatformId.Windows && snap.Networks.Count > 0;
        ApplyRowMetrics(
            row,
            anyCpu ? MetricValue<double>.Available(Math.Min(100.0, sumCpu)) : MetricValue<double>.Unavailable(MetricAvailability.TemporarilyUnavailable),
            anyMem ? MetricValue<ulong>.Available(sumMem) : MetricValue<ulong>.Unavailable(MetricAvailability.TemporarilyUnavailable),
            anyDisk ? MetricValue<double>.Available(sumDisk) : MetricValue<double>.Unavailable(fallbackDiskAvail),
            anyNet
                ? MetricValue<double>.Available(sumNet)
                : defaultZeroWindowsNetwork
                    ? MetricValue<double>.Available(0.0)
                    : MetricValue<double>.Unavailable(fallbackNetAvail),
            anyGpu ? MetricValue<double>.Available(Math.Min(100.0, sumGpu)) : MetricValue<double>.Unavailable(fallbackGpuAvail),
            anyEnergy ? MetricValue<double>.Available(sumEnergy) : MetricValue<double>.Unavailable(MetricAvailability.NotApplicable),
            totalRam,
            palette,
            isDark);

        return row;
    }

    private ProcessRowViewModel PopulateSingleProcessRow(
        ProcessInfo proc,
        int depth,
        SystemSnapshot snap,
        ulong totalRam,
        HeatmapPaletteOption palette,
        bool isDark,
        double parentRowHeight,
        double childRowHeight)
    {
        var pidKey = (proc.Pid, proc.StartTimeNs);
        if (!_singleProcessRowCache.TryGetValue(pidKey, out ProcessRowViewModel? row))
        {
            string rowKey = $"proc:{proc.Pid}:{proc.StartTimeNs}";
            row = GetOrCreateRow(rowKey, ProcessRowKind.Process);
            _singleProcessRowCache[pidKey] = row;
        }

        row.Depth = depth;
        row.EffectiveRowHeight = depth >= 1 ? childRowHeight : parentRowHeight;
        row.Tier = proc.Tier;
        row.Pid = proc.Pid;
        row.StartTimeNs = proc.StartTimeNs;
        row.RawProcess = proc;
        row.GroupMembers = null;
        row.IsExpandable = false;
        row.IsExpanded = false;
        row.IconExePath = proc.ExePath;
        row.AppIcon = NativeIconProvider.TryGetIcon(proc.ExePath);

        string procTitle = string.IsNullOrWhiteSpace(proc.DisplayName) ? proc.Name : proc.DisplayName;
        if (snap.Host.Platform == PlatformId.Windows &&
            snap.Host.Arch != ArchId.X86 &&
            proc.Arch == ArchId.X86 &&
            !procTitle.Contains("(32", StringComparison.OrdinalIgnoreCase))
        {
            procTitle += LocalizationService.Instance.GetString("Str.Process.Bit32Suffix", " (32 bit)");
        }

        row.Name = procTitle;
        row.CountBadge = string.Empty;
        row.IsEfficiencyMode = proc.EfficiencyMode.IsAvailable && proc.EfficiencyMode.Value;
        row.IsSuspended = proc.Status is ProcessStatus.Suspended or ProcessStatus.Stopped;
        row.IsCritical = PlatformFormatter.IsCriticalProcess(proc);
        // Win11 25H2: leaf rows show "Suspended" text alongside the pause badge, while Efficiency mode
        // renders solely as the right-aligned green double-leaf badge (with tooltip).
        row.StatusText = row.IsSuspended
            ? LocalizationService.Instance.GetString("Str.Status.Suspended", "Suspended")
            : string.Empty;

        MetricValue<double> disk = (proc.DiskReadBytesPerSec.IsAvailable || proc.DiskWriteBytesPerSec.IsAvailable)
            ? MetricValue<double>.Available(
                (proc.DiskReadBytesPerSec.IsAvailable ? proc.DiskReadBytesPerSec.Value : 0.0) +
                (proc.DiskWriteBytesPerSec.IsAvailable ? proc.DiskWriteBytesPerSec.Value : 0.0))
            : MetricValue<double>.Unavailable(proc.DiskReadBytesPerSec.Availability);

        bool defaultZeroWindowsNetwork = snap.Host.Platform == PlatformId.Windows && snap.Networks.Count > 0;
        MetricValue<double> net = (proc.NetRxBytesPerSec.IsAvailable || proc.NetTxBytesPerSec.IsAvailable)
            ? MetricValue<double>.Available(
                (proc.NetRxBytesPerSec.IsAvailable ? proc.NetRxBytesPerSec.Value : 0.0) +
                (proc.NetTxBytesPerSec.IsAvailable ? proc.NetTxBytesPerSec.Value : 0.0))
            : defaultZeroWindowsNetwork
                ? MetricValue<double>.Available(0.0)
                : MetricValue<double>.Unavailable(proc.NetRxBytesPerSec.Availability);

        ApplyRowMetrics(
            row,
            proc.CpuPct,
            proc.MemoryWorkingBytes,
            disk,
            net,
            proc.GpuPct,
            proc.EnergyWatts,
            totalRam,
            palette,
            isDark);

        return row;
    }

    private void ApplyRowMetrics(
        ProcessRowViewModel row,
        MetricValue<double> cpu,
        MetricValue<ulong> memory,
        MetricValue<double> diskBytesPerSec,
        MetricValue<double> netBytesPerSec,
        MetricValue<double> gpu,
        MetricValue<double> energyWatts,
        ulong totalRam,
        HeatmapPaletteOption palette,
        bool isDark)
    {
        int formatGen = (LocalizationService.Instance.IsZhUi ? 1 : 0)
                        | (ShowMemoryAsPercent ? 2 : 0)
                        | (ShowDiskAsPercent ? 4 : 0)
                        | (ShowNetworkAsPercent ? 8 : 0)
                        | (LocalizationService.Instance.ResolvedLanguageCode.GetHashCode(StringComparison.Ordinal) << 4);
        if (row.CachedFormatGen != formatGen)
        {
            row.CachedFormatGen = formatGen;
            row.CachedCpuTenths = int.MinValue;
            row.CachedMemTenthsMb = long.MinValue;
            row.CachedMemPctTenths = int.MinValue;
            row.CachedDiskTenths = long.MinValue;
            row.CachedNetTenths = long.MinValue;
            row.CachedGpuTenths = int.MinValue;
        }

        // CPU
        if (!cpu.IsAvailable)
        {
            int availCode = -(int)cpu.Availability - 1;
            if (row.CachedCpuTenths != availCode)
            {
                row.CachedCpuTenths = availCode;
                row.CpuText = MetricFormatter.UnavailableDash;
                row.CpuTooltip = MetricFormatter.FormatAvailabilityTooltip(cpu.Availability);
            }
        }
        else
        {
            int cpuTenths = double.IsFinite(cpu.Value) ? (int)Math.Round(cpu.Value * 10.0) : -999;
            if (row.CachedCpuTenths != cpuTenths)
            {
                row.CachedCpuTenths = cpuTenths;
                row.CpuText = ProcessMetricsFormatter.FormatZeroAwarePercent(cpu.Value);
                row.CpuTooltip = null;
            }
        }

        row.SortCpu = cpu.IsAvailable ? cpu.Value : -1;
        row.CpuHeatTier = cpu.IsAvailable ? HeatmapHelper.ComputeCpuOrGpuTier(cpu.Value) : 0;
        row.CpuHeatBrush = HeatmapHelper.GetDataCellBackgroundBrush(row.CpuHeatTier, palette, isDark, cpu.IsAvailable);
        row.CpuForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(row.CpuHeatTier, palette, isDark, !cpu.IsAvailable);

        // Memory
        double memPct = memory.IsAvailable ? (memory.Value * 100.0) / totalRam : 0;
        if (!memory.IsAvailable)
        {
            long availCode = -(long)memory.Availability - 1;
            if (row.CachedMemTenthsMb != availCode)
            {
                row.CachedMemTenthsMb = availCode;
                row.CachedMemPctTenths = int.MinValue;
                row.MemoryText = MetricFormatter.UnavailableDash;
                row.MemoryTooltip = MetricFormatter.FormatAvailabilityTooltip(memory.Availability);
            }
        }
        else if (ShowMemoryAsPercent)
        {
            int pctTenths = (int)Math.Round(memPct * 10.0);
            long memTenthsMb = (long)Math.Round((memory.Value / (1024.0 * 1024.0)) * 10.0);
            if (row.CachedMemPctTenths != pctTenths)
            {
                row.CachedMemPctTenths = pctTenths;
                row.MemoryText = ProcessMetricsFormatter.FormatZeroAwarePercent(memPct);
            }

            if (row.CachedMemTenthsMb != memTenthsMb)
            {
                row.CachedMemTenthsMb = memTenthsMb;
                row.MemoryTooltip = MetricFormatter.FormatBytes(memory.Value);
            }
        }
        else
        {
            long memTenthsMb = (long)Math.Round((memory.Value / (1024.0 * 1024.0)) * 10.0);
            int pctTenths = (int)Math.Round(memPct * 10.0);
            if (row.CachedMemTenthsMb != memTenthsMb)
            {
                row.CachedMemTenthsMb = memTenthsMb;
                row.MemoryText = ProcessMetricsFormatter.FormatMemoryMb(memory.Value);
            }

            if (row.CachedMemPctTenths != pctTenths)
            {
                row.CachedMemPctTenths = pctTenths;
                row.MemoryTooltip = $"{MetricFormatter.FormatPercent(memPct, decimals: 1)} of system memory";
            }
        }

        row.SortMemoryBytes = memory.IsAvailable ? memory.Value : -1;
        row.MemoryHeatTier = memory.IsAvailable ? HeatmapHelper.ComputeMemoryTier(memPct) : 0;
        row.MemoryHeatBrush = HeatmapHelper.GetDataCellBackgroundBrush(row.MemoryHeatTier, palette, isDark, memory.IsAvailable);
        row.MemoryForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(row.MemoryHeatTier, palette, isDark, !memory.IsAvailable);

        // Disk
        if (!diskBytesPerSec.IsAvailable)
        {
            long availCode = -(long)diskBytesPerSec.Availability - 1;
            if (row.CachedDiskTenths != availCode)
            {
                row.CachedDiskTenths = availCode;
                row.DiskText = MetricFormatter.UnavailableDash;
                row.DiskTooltip = MetricFormatter.FormatAvailabilityTooltip(diskBytesPerSec.Availability);
            }
        }
        else if (ShowDiskAsPercent)
        {
            double diskPct = Math.Min(100.0, (diskBytesPerSec.Value / (500.0 * 1024 * 1024)) * 100.0);
            long diskQ = (long)Math.Round(diskPct * 10.0);
            if (row.CachedDiskTenths != diskQ)
            {
                row.CachedDiskTenths = diskQ;
                row.DiskText = ProcessMetricsFormatter.FormatZeroAwarePercent(diskPct);
                row.DiskTooltip = MetricFormatter.FormatRateBytesPerSec(diskBytesPerSec.Value);
            }
        }
        else
        {
            long diskTenths = double.IsFinite(diskBytesPerSec.Value)
                ? (long)Math.Round((diskBytesPerSec.Value / (1024.0 * 1024.0)) * 10.0)
                : -999;
            if (row.CachedDiskTenths != diskTenths)
            {
                row.CachedDiskTenths = diskTenths;
                row.DiskText = ProcessMetricsFormatter.FormatDiskMbPerSec(diskBytesPerSec.Value);
                row.DiskTooltip = null;
            }
        }

        row.SortDiskBytesPerSec = diskBytesPerSec.IsAvailable ? diskBytesPerSec.Value : -1;
        row.DiskHeatTier = diskBytesPerSec.IsAvailable ? HeatmapHelper.ComputeDiskTier(diskBytesPerSec.Value) : 0;
        row.DiskHeatBrush = HeatmapHelper.GetDataCellBackgroundBrush(row.DiskHeatTier, palette, isDark, diskBytesPerSec.IsAvailable);
        row.DiskForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(row.DiskHeatTier, palette, isDark, !diskBytesPerSec.IsAvailable);

        // Network
        if (!netBytesPerSec.IsAvailable)
        {
            long availCode = -(long)netBytesPerSec.Availability - 1;
            if (row.CachedNetTenths != availCode)
            {
                row.CachedNetTenths = availCode;
                row.NetworkText = MetricFormatter.UnavailableDash;
                row.NetworkTooltip = MetricFormatter.FormatAvailabilityTooltip(netBytesPerSec.Availability);
            }
        }
        else if (ShowNetworkAsPercent)
        {
            double netPct = Math.Min(100.0, ((netBytesPerSec.Value * 8.0) / 1_000_000_000.0) * 100.0);
            long netQ = (long)Math.Round(netPct * 10.0);
            if (row.CachedNetTenths != netQ)
            {
                row.CachedNetTenths = netQ;
                row.NetworkText = ProcessMetricsFormatter.FormatZeroAwarePercent(netPct);
                row.NetworkTooltip = MetricFormatter.FormatBitsPerSec(netBytesPerSec.Value * 8.0);
            }
        }
        else
        {
            long netTenths = double.IsFinite(netBytesPerSec.Value)
                ? (long)Math.Round(((netBytesPerSec.Value * 8.0) / 1_000_000.0) * 10.0)
                : -999;
            if (row.CachedNetTenths != netTenths)
            {
                row.CachedNetTenths = netTenths;
                row.NetworkText = ProcessMetricsFormatter.FormatNetMbps(netBytesPerSec.Value);
                row.NetworkTooltip = null;
            }
        }

        row.SortNetworkBytesPerSec = netBytesPerSec.IsAvailable ? netBytesPerSec.Value : -1;
        row.NetworkHeatTier = netBytesPerSec.IsAvailable ? HeatmapHelper.ComputeNetworkTier(netBytesPerSec.Value) : 0;
        row.NetworkHeatBrush = HeatmapHelper.GetDataCellBackgroundBrush(row.NetworkHeatTier, palette, isDark, netBytesPerSec.IsAvailable);
        row.NetworkForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(row.NetworkHeatTier, palette, isDark, !netBytesPerSec.IsAvailable);

        // GPU (skip formatting/brush churn when GPU column is hidden or quantized value unchanged)
        row.SortGpu = gpu.IsAvailable ? gpu.Value : -1;
        if (ShowGpuColumn)
        {
            int gpuTenths = gpu.IsAvailable
                ? (int)Math.Round(Math.Clamp(gpu.Value, 0, 100) * 10.0)
                : -(int)gpu.Availability - 1;
            if (row.CachedGpuTenths != gpuTenths)
            {
                row.CachedGpuTenths = gpuTenths;
                if (!gpu.IsAvailable)
                {
                    row.GpuText = MetricFormatter.UnavailableDash;
                    row.GpuTooltip = MetricFormatter.FormatAvailabilityTooltip(gpu.Availability);
                }
                else
                {
                    row.GpuText = ProcessMetricsFormatter.FormatZeroAwarePercent(gpu.Value);
                    row.GpuTooltip = null;
                }
            }

            row.GpuHeatTier = gpu.IsAvailable ? HeatmapHelper.ComputeCpuOrGpuTier(gpu.Value) : 0;
            row.GpuHeatBrush = HeatmapHelper.GetDataCellBackgroundBrush(row.GpuHeatTier, palette, isDark, gpu.IsAvailable);
            row.GpuForegroundBrush = HeatmapHelper.GetDataCellForegroundBrush(row.GpuHeatTier, palette, isDark, !gpu.IsAvailable);
        }

        // Power usage (skip localization/formatting when Power column is hidden)
        double cpuVal = cpu.IsAvailable ? cpu.Value : 0;
        double gpuVal = gpu.IsAvailable ? gpu.Value : 0;
        double diskVal = diskBytesPerSec.IsAvailable ? diskBytesPerSec.Value : 0;
        row.SortPowerScore = cpuVal + (gpuVal * 0.8) + ((diskVal / (1024.0 * 1024.0)) * 0.3);
        if (ShowPowerColumn)
        {
            row.PowerUsageText = PlatformFormatter.FormatPowerImpact(cpuVal, gpuVal, diskVal, energyWatts);
        }
    }

    private ProcessRowViewModel GetOrCreateRow(string key, ProcessRowKind kind)
    {
        if (!_rowCache.TryGetValue(key, out ProcessRowViewModel? existing) || existing.Kind != kind)
        {
            existing = new ProcessRowViewModel(key, kind);
            _rowCache[key] = existing;
        }

        return existing;
    }

    private void ReconcileCollection(List<ProcessRowViewModel> desired)
    {
        bool alreadyIdentical = Rows.Count == desired.Count;
        if (alreadyIdentical)
        {
            for (int i = 0; i < desired.Count; i++)
            {
                if (!ReferenceEquals(Rows[i], desired[i]))
                {
                    alreadyIdentical = false;
                    break;
                }
            }
        }

        if (!alreadyIdentical)
        {
            BeforeRowsReconciled?.Invoke(_pendingAnchorRow);
            try
            {
                CollectionReconciler.Reconcile(Rows, desired, _suppressScrollAnchor ? null : SelectedRow);
            }
            finally
            {
                AfterRowsReconciled?.Invoke(_pendingAnchorRow);
            }
        }

        // Periodically prune stale cache keys
        if (_rowCache.Count > Math.Max(1024, desired.Count * 3))
        {
            var desiredSet = new HashSet<string>(desired.Count, StringComparer.Ordinal);
            foreach (ProcessRowViewModel r in desired)
            {
                desiredSet.Add(r.RowKey);
            }

            foreach (string key in _rowCache.Keys.ToList())
            {
                if (!desiredSet.Contains(key) && !_expandedKeys.Contains(key))
                {
                    if (_rowCache.Remove(key, out ProcessRowViewModel? removed) && removed.Kind == ProcessRowKind.Process)
                    {
                        _singleProcessRowCache.Remove((removed.Pid, removed.StartTimeNs));
                    }
                }
            }
        }
    }

    private void SortNodes(List<(ProcessRowViewModel Row, List<ProcessInfo>? Children)> nodes)
    {
        nodes.Sort((a, b) =>
        {
            int cmp = CompareRows(a.Row, b.Row);
            return SortDescending ? -cmp : cmp;
        });
    }

    private List<ProcessInfo> SortProcessList(IReadOnlyList<ProcessInfo> procs)
    {
        var copy = new List<ProcessInfo>(procs);
        copy.Sort((a, b) =>
        {
            int cmp = SortColumn switch
            {
                "Name" => StringComparer.CurrentCultureIgnoreCase.Compare(
                    string.IsNullOrWhiteSpace(a.DisplayName) ? a.Name : a.DisplayName,
                    string.IsNullOrWhiteSpace(b.DisplayName) ? b.Name : b.DisplayName),
                "Status" => a.Status.CompareTo(b.Status),
                "Memory" => (a.MemoryWorkingBytes.IsAvailable ? (double)a.MemoryWorkingBytes.Value : -1)
                    .CompareTo(b.MemoryWorkingBytes.IsAvailable ? (double)b.MemoryWorkingBytes.Value : -1),
                "Disk" => ProcessMetricsFormatter.GetTotalDisk(a).CompareTo(ProcessMetricsFormatter.GetTotalDisk(b)),
                "Network" => ProcessMetricsFormatter.GetTotalNet(a).CompareTo(ProcessMetricsFormatter.GetTotalNet(b)),
                "Gpu" => (a.GpuPct.IsAvailable ? a.GpuPct.Value : -1).CompareTo(b.GpuPct.IsAvailable ? b.GpuPct.Value : -1),
                "Power" => GetPowerScore(a).CompareTo(GetPowerScore(b)),
                _ => (a.CpuPct.IsAvailable ? a.CpuPct.Value : -1).CompareTo(b.CpuPct.IsAvailable ? b.CpuPct.Value : -1),
            };
            if (cmp == 0)
            {
                int nameCmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.DisplayName, b.DisplayName);
                return nameCmp != 0 ? nameCmp : a.Pid.CompareTo(b.Pid);
            }

            return SortDescending ? -cmp : cmp;
        });
        return copy;
    }

    private int CompareRows(ProcessRowViewModel a, ProcessRowViewModel b)
    {
        int cmp = SortColumn switch
        {
            "Name" => StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name),
            "Status" => StringComparer.CurrentCultureIgnoreCase.Compare(a.StatusText, b.StatusText),
            "Memory" => a.SortMemoryBytes.CompareTo(b.SortMemoryBytes),
            "Disk" => a.SortDiskBytesPerSec.CompareTo(b.SortDiskBytesPerSec),
            "Network" => a.SortNetworkBytesPerSec.CompareTo(b.SortNetworkBytesPerSec),
            "Gpu" => a.SortGpu.CompareTo(b.SortGpu),
            "Power" => a.SortPowerScore.CompareTo(b.SortPowerScore),
            _ => a.SortCpu.CompareTo(b.SortCpu),
        };

        if (cmp != 0)
        {
            return cmp;
        }

        int nameCmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
        if (nameCmp != 0)
        {
            return nameCmp;
        }

        int pidCmp = a.Pid.CompareTo(b.Pid);
        return pidCmp != 0
            ? pidCmp
            : StringComparer.Ordinal.Compare(a.RowKey, b.RowKey);
    }

    private static double GetPowerScore(ProcessInfo p)
    {
        double cpuVal = p.CpuPct.IsAvailable ? p.CpuPct.Value : 0;
        double gpuVal = p.GpuPct.IsAvailable ? p.GpuPct.Value : 0;
        double diskVal = ProcessMetricsFormatter.GetTotalDisk(p);
        return cpuVal + (gpuVal * 0.8) + ((diskVal / (1024.0 * 1024.0)) * 0.3);
    }

    private static bool MatchesSearch(ProcessInfo p, string q, uint? parsedPidQuery)
    {
        if (p.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            p.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
            p.GroupKey.Contains(q, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(p.Publisher) && p.Publisher.Contains(q, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(p.CommandLine) && p.CommandLine.Contains(q, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (parsedPidQuery.HasValue && p.Pid == parsedPidQuery.Value)
        {
            return true;
        }

        return false;
    }
}
