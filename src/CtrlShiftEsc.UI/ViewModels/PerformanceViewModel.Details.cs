using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Threading;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.UI.Controls;
using CtrlShiftEsc.UI.Helpers;
using CtrlShiftEsc.UI.Localization;

namespace CtrlShiftEsc.UI.ViewModels;

public sealed partial class PerformanceViewModel
{
    private static readonly Lazy<ulong?> WindowsPhysicalInstalledMemoryBytes = new(QueryWindowsPhysicalInstalledMemoryBytes);
    private readonly ConcurrentDictionary<int, ulong?> _windowsPhysicalDiskBytesCache = new();
    private readonly ConcurrentDictionary<int, byte> _windowsPhysicalDiskPending = new();
    private volatile Dictionary<string, (string DnsSuffix, long? LinkLocalScopeId)>? _windowsNetMetaCache;
    private long _windowsNetMetaUpdatedMs;
    private int _windowsNetMetaRefreshing;

    private const uint FileShareReadWrite = 0x00000001 | 0x00000002;
    private const uint OpenExistingDisposition = 3;
    private const uint IoctlDiskGetDriveGeometryEx = 0x000700A0;

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalMemoryInKilobytes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        nint hDevice,
        uint dwIoControlCode,
        nint lpInBuffer,
        uint nInBufferSize,
        byte[] lpOutBuffer,
        uint nOutBufferSize,
        out uint lpBytesReturned,
        nint lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    private static bool IsLiveLocalWindowsSnapshot(SystemSnapshot snap)
    {
        if (!OperatingSystem.IsWindows() || snap.Host.Platform != PlatformId.Windows)
        {
            return false;
        }

        string host = snap.Host.Hostname;
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        string machine = Environment.MachineName;
        return string.Equals(host, machine, StringComparison.OrdinalIgnoreCase) ||
               host.StartsWith(machine + ".", StringComparison.OrdinalIgnoreCase);
    }

    private ulong? QueryWindowsPhysicalDiskCapacityBytes(int diskIndex)
    {
        if (!OperatingSystem.IsWindows() || diskIndex < 0)
        {
            return null;
        }

        if (_windowsPhysicalDiskBytesCache.TryGetValue(diskIndex, out ulong? cached))
        {
            return cached;
        }

        if (_windowsPhysicalDiskPending.TryAdd(diskIndex, 1))
        {
            _ = Task.Run(() =>
            {
                ulong? result = null;
                try
                {
                    // IOCTL_DISK_GET_DRIVE_GEOMETRY_EX uses FILE_ANY_ACCESS so dwDesiredAccess=0 succeeds even unprivileged.
                    nint handle = CreateFileW(
                        $@"\\.\PhysicalDrive{diskIndex}",
                        0,
                        FileShareReadWrite,
                        0,
                        OpenExistingDisposition,
                        0,
                        0);
                    if (handle != 0 && handle != -1)
                    {
                        try
                        {
                            var buffer = new byte[64];
                            if (DeviceIoControl(handle, IoctlDiskGetDriveGeometryEx, 0, 0, buffer, (uint)buffer.Length, out uint returned, 0) &&
                                returned >= 32)
                            {
                                long diskSize = BitConverter.ToInt64(buffer, 24);
                                if (diskSize > 0)
                                {
                                    result = (ulong)diskSize;
                                }
                            }
                        }
                        finally
                        {
                            _ = CloseHandle(handle);
                        }
                    }
                }
                catch
                {
                    result = null;
                }

                _windowsPhysicalDiskBytesCache[diskIndex] = result;
                _windowsPhysicalDiskPending.TryRemove(diskIndex, out _);
                if (result.HasValue)
                {
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_isPageActive && IsDiskSelected)
                        {
                            RefreshDetailPane();
                        }
                    });
                }
            });
        }

        return null;
    }

    private static ulong? QueryWindowsPhysicalInstalledMemoryBytes()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            return GetPhysicallyInstalledSystemMemory(out ulong kb) && kb > 0
                ? kb * 1024UL
                : null;
        }
        catch
        {
            return null;
        }
    }

    private (string DnsSuffix, long? LinkLocalScopeId) LookupWindowsNetworkExtras(string name, string description)
    {
        if (!OperatingSystem.IsWindows())
        {
            return (string.Empty, null);
        }

        long nowMs = Environment.TickCount64;
        Dictionary<string, (string DnsSuffix, long? LinkLocalScopeId)>? cache = _windowsNetMetaCache;
        if ((cache is null || nowMs - Volatile.Read(ref _windowsNetMetaUpdatedMs) > 30_000) &&
            Interlocked.CompareExchange(ref _windowsNetMetaRefreshing, 1, 0) == 0)
        {
            _ = Task.Run(() =>
            {
                try
                {
                    var fresh = new Dictionary<string, (string DnsSuffix, long? LinkLocalScopeId)>(StringComparer.OrdinalIgnoreCase);
                    foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        IPInterfaceProperties props = ni.GetIPProperties();
                        string dns = props.DnsSuffix?.Trim() ?? string.Empty;
                        long? scopeId = null;
                        foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                        {
                            if (ua.Address.AddressFamily == AddressFamily.InterNetworkV6 && ua.Address.IsIPv6LinkLocal && ua.Address.ScopeId > 0)
                            {
                                scopeId = ua.Address.ScopeId;
                                break;
                            }
                        }

                        if (!string.IsNullOrEmpty(ni.Name))
                        {
                            fresh[ni.Name] = (dns, scopeId);
                        }

                        if (!string.IsNullOrEmpty(ni.Description))
                        {
                            fresh[ni.Description] = (dns, scopeId);
                        }
                    }

                    _windowsNetMetaCache = fresh;
                    Volatile.Write(ref _windowsNetMetaUpdatedMs, Environment.TickCount64);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_isPageActive && IsNetworkSelected)
                        {
                            RefreshDetailPane();
                        }
                    });
                }
                catch
                {
                    // Ignore transient NIC enumeration errors.
                }
                finally
                {
                    Volatile.Write(ref _windowsNetMetaRefreshing, 0);
                }
            });
        }

        if (cache is not null)
        {
            if (!string.IsNullOrEmpty(name) && cache.TryGetValue(name, out var byName))
            {
                return byName;
            }

            if (!string.IsNullOrEmpty(description) && cache.TryGetValue(description, out var byDesc))
            {
                return byDesc;
            }
        }

        return (string.Empty, null);
    }
    private void RefreshDetailPane()
    {
        if (_lastSnapshot is null || SelectedTile is null)
        {
            return;
        }

        SystemSnapshot snap = _lastSnapshot;
        switch (SelectedTile.Kind)
        {
            case PerformanceSubsystemKind.Cpu:
                UpdateCpuDetail(snap);
                break;
            case PerformanceSubsystemKind.Memory:
                UpdateMemoryDetail(snap);
                break;
            case PerformanceSubsystemKind.Disk:
                UpdateDiskDetail(snap, SelectedTile.Id);
                break;
            case PerformanceSubsystemKind.Network:
                UpdateNetworkDetail(snap, SelectedTile.Id);
                break;
            case PerformanceSubsystemKind.Gpu:
                UpdateGpuDetail(snap, SelectedTile.Id);
                break;
        }
    }

    private void UpdateCpuDetail(SystemSnapshot snap)
    {
        var loc = LocalizationService.Instance;
        CpuInfo cpu = snap.Cpu;
        CpuModelName = string.IsNullOrWhiteSpace(cpu.ModelName) ? snap.Host.CpuModel : cpu.ModelName;
        CpuUtilizationText = cpu.TotalUsagePct.IsAvailable
            ? string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", cpu.TotalUsagePct.Value)
            : MetricFormatter.UnavailableDash;

        (CpuSpeedText, CpuSpeedTooltip) = PlatformFormatter.FormatMetricFreqMhz(cpu.CurrentFrequencyMhz);
        (CpuBaseSpeedText, CpuBaseSpeedTooltip) = PlatformFormatter.FormatMetricFreqMhz(cpu.BaseFrequencyMhz);
        ShowCpuBaseSpeed = cpu.BaseFrequencyMhz.IsAvailable;
        CpuProcessesText = cpu.ProcessCount.ToString(CultureInfo.CurrentUICulture);
        (CpuThreadsText, _) = FormatPlainMetricCount(cpu.ThreadCount);

        CpuHandlesLabel = snap.Host.Platform == PlatformId.Windows
            ? loc.GetString("Str.Perf.Handles", "Handles")
            : loc.GetString("Str.Perf.OpenFileDescriptors", "Open file descriptors");
        (CpuHandlesText, CpuHandlesTooltip) = FormatPlainMetricCount(cpu.HandleOrFdCount);
        ShowCpuHandles = snap.Host.Platform == PlatformId.Windows || cpu.HandleOrFdCount.IsAvailable;

        CpuUptimeText = MetricFormatter.FormatUptime(cpu.UptimeSecs);
        CpuSocketsText = Math.Max(1U, cpu.Sockets).ToString(CultureInfo.CurrentUICulture);
        CpuCoresText = cpu.PhysicalCores.ToString(CultureInfo.CurrentUICulture);
        CpuLogicalProcessorsText = cpu.LogicalCores.ToString(CultureInfo.CurrentUICulture);
        IsCpuVirtualMachine = snap.Host.IsVirtualMachine;
        if (snap.Host.IsVirtualMachine)
        {
            CpuVirtualizationLabel = loc.GetString("Str.Perf.VirtualMachine", "Virtual machine");
            CpuVirtualizationText = loc.GetString("Str.Status.Yes", "Yes");
            CpuVirtualizationTooltip = null;
        }
        else
        {
            CpuVirtualizationLabel = loc.GetString("Str.Perf.Virtualization", "Virtualization");
            (CpuVirtualizationText, CpuVirtualizationTooltip) = PlatformFormatter.FormatMetricBool(cpu.VirtualizationEnabled);
        }

        if (snap.Host.Platform == PlatformId.Windows && snap.Host.IsVirtualMachine)
        {
            CpuL1CacheText = loc.GetString("Str.Startup.ImpactNone", "None");
            CpuL1Tooltip = null;
            CpuL2CacheText = MetricFormatter.UnavailableDash;
            CpuL2Tooltip = null;
            ShowCpuL2Cache = false;
            CpuL3CacheText = MetricFormatter.UnavailableDash;
            CpuL3Tooltip = null;
            ShowCpuL3Cache = false;
        }
        else
        {
            (CpuL1CacheText, CpuL1Tooltip) = FormatCleanCacheBytes(cpu.L1CacheBytes);
            (CpuL2CacheText, CpuL2Tooltip) = FormatCleanCacheBytes(cpu.L2CacheBytes);
            ShowCpuL2Cache = true;
            (CpuL3CacheText, CpuL3Tooltip) = FormatCleanCacheBytes(cpu.L3CacheBytes);
            ShowCpuL3Cache = cpu.L3CacheBytes.IsAvailable;
        }

        ShowCpuTemperature = cpu.TemperatureCelsius.IsAvailable;
        (CpuTemperatureText, CpuTemperatureTooltip) = PlatformFormatter.FormatMetricTempC(cpu.TemperatureCelsius);

        MetricValue<double> preferredPower = cpu.PowerWatts.IsAvailable
            ? cpu.PowerWatts
            : cpu.PackagePowerWatts.IsAvailable
                ? cpu.PackagePowerWatts
                : cpu.SystemPowerWatts;
        ShowCpuPower = preferredPower.IsAvailable;
        (CpuPowerText, CpuPowerTooltip) = PlatformFormatter.FormatMetricWatts(preferredPower);

        ShowLoadAvg = cpu.LoadAvg1m.IsAvailable;
        CpuLoadAvgText = cpu.LoadAvg1m.IsAvailable
            ? string.Format(
                CultureInfo.CurrentUICulture,
                "{0:F2}, {1:F2}, {2:F2}",
                cpu.LoadAvg1m.Value,
                cpu.LoadAvg5m.IsAvailable ? cpu.LoadAvg5m.Value : 0,
                cpu.LoadAvg15m.IsAvailable ? cpu.LoadAvg15m.Value : 0)
            : MetricFormatter.UnavailableDash;
    }

    private void UpdateMemoryDetail(SystemSnapshot snap)
    {
        var loc = LocalizationService.Instance;
        MemoryInfo mem = snap.Memory;

        bool isMac = snap.Host.Platform == PlatformId.MacOs;
        bool isLinux = snap.Host.Platform == PlatformId.Linux;
        IsUnifiedMemory = snap.Capabilities.GpuUnifiedMemory;

        double totalGb = mem.TotalBytes / (1024.0 * 1024.0 * 1024.0);
        MemoryGraphTopLabel = string.Format(CultureInfo.CurrentUICulture, "{0:F1} GB", totalGb);
        if (IsUnifiedMemory)
        {
            MemoryHardwareSubtitle = $"{MemoryGraphTopLabel} {loc.GetString("Str.Perf.UnifiedMemory", "Unified memory")}";
        }
        else if (mem.MemoryType.IsAvailable && !string.IsNullOrWhiteSpace(mem.MemoryType.Value))
        {
            MemoryHardwareSubtitle = $"{MemoryGraphTopLabel} {mem.MemoryType.Value}";
        }
        else
        {
            MemoryHardwareSubtitle = MemoryGraphTopLabel;
        }

        string compressedPart = mem.CompressedBytes.IsAvailable && mem.CompressedBytes.Value > 0
            ? $" ({FormatPoolBytes(mem.CompressedBytes.Value)})"
            : string.Empty;
        MemoryInUseText = $"{MetricFormatter.FormatBytes(mem.UsedBytes)}{compressedPart}";
        MemoryAvailableText = MetricFormatter.FormatBytes(mem.AvailableBytes);

        if (isMac || isLinux)
        {
            MemoryCommittedLabel = loc.GetString("Str.Perf.SwapUsed", "Swap used");
            MemoryCommittedText = mem.SwapTotalBytes > 0
                ? FormatCompactByteRatio(mem.SwapUsedBytes, mem.SwapTotalBytes)
                : MetricFormatter.FormatBytes(mem.SwapUsedBytes);
        }
        else
        {
            MemoryCommittedLabel = loc.GetString("Str.Perf.Committed", "Committed");
            MemoryCommittedText = mem.CommittedBytes.IsAvailable && mem.CommitLimitBytes.IsAvailable
                ? FormatCompactByteRatio(mem.CommittedBytes.Value, mem.CommitLimitBytes.Value)
                : MetricFormatter.UnavailableDash;
        }

        MemoryCachedText = mem.CachedBytes.IsAvailable
            ? MetricFormatter.FormatBytes(mem.CachedBytes.Value)
            : MetricFormatter.UnavailableDash;

        if (isMac)
        {
            MemoryPool1Label = loc.GetString("Str.Perf.WiredMemory", "Wired memory");
            (MemoryPool1Text, MemoryPool1Tooltip) = FormatMetricPoolBytes(mem.WiredBytes);
            MemoryPool2Label = loc.GetString("Str.Perf.AppMemory", "App memory");
            (MemoryPool2Text, MemoryPool2Tooltip) = FormatMetricPoolBytes(mem.ActiveBytes);
        }
        else if (isLinux)
        {
            MemoryPool1Label = loc.GetString("Str.Perf.Buffers", "Buffers");
            (MemoryPool1Text, MemoryPool1Tooltip) = FormatMetricPoolBytes(mem.BuffersBytes);
            MemoryPool2Label = loc.GetString("Str.Perf.KernelSlab", "Kernel slab");
            (MemoryPool2Text, MemoryPool2Tooltip) = FormatMetricPoolBytes(mem.ReclaimableBytes);
        }
        else
        {
            MemoryPool1Label = loc.GetString("Str.Perf.PagedPool", "Paged pool");
            (MemoryPool1Text, MemoryPool1Tooltip) = FormatMetricPoolBytes(mem.PagedPoolBytes);
            MemoryPool2Label = loc.GetString("Str.Perf.NonPagedPool", "Non-paged pool");
            (MemoryPool2Text, MemoryPool2Tooltip) = FormatMetricPoolBytes(mem.NonPagedPoolBytes);
        }

        bool isWindows = snap.Host.Platform == PlatformId.Windows;
        bool hasPressureLevel = mem.PressureLevel != MemoryPressureLevel.Unknown;
        string pressureLvl = PlatformFormatter.FormatMemoryPressureLevel(mem.PressureLevel);
        if (isWindows)
        {
            ShowMemoryPressure = false;
            MemoryPressureText = MetricFormatter.UnavailableDash;
        }
        else if (mem.PressurePct.IsAvailable && hasPressureLevel)
        {
            ShowMemoryPressure = true;
            MemoryPressureText = $"{MetricFormatter.FormatPercent(mem.PressurePct.Value, decimals: 0)} ({pressureLvl})";
        }
        else if (mem.PressurePct.IsAvailable)
        {
            ShowMemoryPressure = true;
            MemoryPressureText = MetricFormatter.FormatPercent(mem.PressurePct.Value, decimals: 0);
        }
        else if (hasPressureLevel)
        {
            ShowMemoryPressure = true;
            MemoryPressureText = pressureLvl;
        }
        else
        {
            ShowMemoryPressure = false;
            MemoryPressureText = MetricFormatter.UnavailableDash;
        }

        // VMware / hypervisor guests often expose synthetic SMBIOS tables (e.g., 64 DIMM slots / 4800 MT/s)
        // that Windows 11 Task Manager suppresses, showing "Slots used: None" + "Hardware reserved".
        bool suppressVirtualSmbios = isWindows &&
                                     snap.Host.IsVirtualMachine &&
                                     mem.SlotsTotal.IsAvailable &&
                                     mem.SlotsTotal.Value >= 16;

        if (!suppressVirtualSmbios && mem.SpeedMts.IsAvailable && mem.SpeedMts.Value > 0)
        {
            ShowMemorySpeed = true;
            MemorySpeedText = MetricFormatter.FormatMemorySpeedMts(mem.SpeedMts.Value);
            MemorySpeedTooltip = null;
        }
        else
        {
            ShowMemorySpeed = false;
            MemorySpeedText = MetricFormatter.UnavailableDash;
            MemorySpeedTooltip = MetricFormatter.FormatAvailabilityTooltip(mem.SpeedMts.Availability);
        }

        if (!suppressVirtualSmbios && mem.SlotsUsed.IsAvailable && mem.SlotsTotal.IsAvailable && mem.SlotsTotal.Value > 0)
        {
            ShowMemorySlots = true;
            MemorySlotsText = IsChineseUi()
                ? $"{mem.SlotsUsed.Value} / {mem.SlotsTotal.Value}"
                : $"{mem.SlotsUsed.Value} of {mem.SlotsTotal.Value}";
            MemorySlotsTooltip = null;
        }
        else if (isWindows)
        {
            ShowMemorySlots = true;
            MemorySlotsText = loc.GetString("Str.Startup.ImpactNone", "None");
            MemorySlotsTooltip = null;
        }
        else
        {
            ShowMemorySlots = false;
            MemorySlotsText = MetricFormatter.UnavailableDash;
            MemorySlotsTooltip = MetricFormatter.FormatAvailabilityTooltip(mem.SlotsUsed.Availability);
        }

        if (!suppressVirtualSmbios && mem.FormFactor.IsAvailable && !string.IsNullOrWhiteSpace(mem.FormFactor.Value))
        {
            ShowMemoryFormFactor = true;
            MemoryFormFactorText = string.Equals(mem.FormFactor.Value, "Unified Memory", StringComparison.OrdinalIgnoreCase)
                ? loc.GetString("Str.Perf.UnifiedMemory", "Unified memory")
                : mem.FormFactor.Value;
            MemoryFormFactorTooltip = null;
        }
        else if (IsUnifiedMemory)
        {
            ShowMemoryFormFactor = true;
            MemoryFormFactorText = loc.GetString("Str.Perf.UnifiedMemory", "Unified memory");
            MemoryFormFactorTooltip = null;
        }
        else
        {
            ShowMemoryFormFactor = false;
            MemoryFormFactorText = MetricFormatter.UnavailableDash;
            MemoryFormFactorTooltip = MetricFormatter.FormatAvailabilityTooltip(mem.FormFactor.Availability);
        }

        if (IsLiveLocalWindowsSnapshot(snap) && WindowsPhysicalInstalledMemoryBytes.Value is ulong installedBytes && installedBytes > mem.TotalBytes)
        {
            ulong reservedBytes = installedBytes - mem.TotalBytes;
            ShowMemoryHardwareReserved = reservedBytes >= 1024UL;
            MemoryHardwareReservedText = ShowMemoryHardwareReserved
                ? MetricFormatter.FormatBytes(reservedBytes)
                : MetricFormatter.UnavailableDash;
        }
        else
        {
            ShowMemoryHardwareReserved = false;
            MemoryHardwareReservedText = MetricFormatter.UnavailableDash;
        }

        // 4-segment Memory Composition Bar mapping (Win11 parity: In Use includes Compressed!)
        ulong total = mem.TotalBytes;
        ulong inUse = Math.Min(mem.UsedBytes, total);
        ulong remainingAfterInUse = total > inUse ? total - inUse : 0UL;
        ulong modified = mem.PurgeableBytes.IsAvailable
            ? Math.Min(mem.PurgeableBytes.Value, remainingAfterInUse)
            : 0UL;
        ulong remainingAfterModified = remainingAfterInUse > modified ? remainingAfterInUse - modified : 0UL;
        ulong cachedRaw = mem.CachedBytes.IsAvailable ? mem.CachedBytes.Value : 0UL;
        ulong standbyRaw = cachedRaw > modified ? cachedRaw - modified : cachedRaw;
        ulong free = Math.Min(mem.FreeBytes, remainingAfterModified);
        ulong standby = Math.Min(standbyRaw, remainingAfterModified > free ? remainingAfterModified - free : 0UL);
        if (inUse + modified + standby + free < total)
        {
            standby += total - (inUse + modified + standby + free);
        }

        MemoryInUseBytes = inUse;
        MemoryCompressedBytes = mem.CompressedBytes.IsAvailable ? mem.CompressedBytes.Value : 0UL;
        MemoryModifiedBytes = modified;
        MemoryStandbyBytes = standby;
        MemoryFreeBytes = free;
        MemoryTotalBytes = total;
    }

    private void UpdateDiskDetail(SystemSnapshot snap, string tileId)
    {
        var loc = LocalizationService.Instance;
        string rawId = tileId.StartsWith("disk:", StringComparison.Ordinal) ? tileId[5..] : tileId;
        int idx = -1;
        DiskInfo? disk = null;
        for (int i = 0; i < snap.Disks.Count; i++)
        {
            if (string.Equals(snap.Disks[i].Id, rawId, StringComparison.Ordinal))
            {
                idx = i;
                disk = snap.Disks[i];
                break;
            }
        }

        if (disk is null)
        {
            return;
        }

        bool isZh = IsChineseUi();
        string mountSuffix = FormatDiskMountTag(disk.MountPoints);
        DiskTitle = $"{loc.GetString("Str.Perf.Disk", "Disk")} {idx}{mountSuffix}";
        DiskModelSubtitle = string.IsNullOrWhiteSpace(disk.Model) ? disk.Name : disk.Model;
        DiskActiveTimeText = disk.ActiveTimePct.IsAvailable
            ? string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", disk.ActiveTimePct.Value)
            : MetricFormatter.UnavailableDash;
        (DiskAvgResponseText, DiskAvgResponseTooltip) = FormatDiskLatencyMs(disk.AvgLatencyMs, isZh);
        (DiskReadSpeedText, _) = FormatDiskRateBytes(disk.ReadBytesPerSec, isZh);
        (DiskWriteSpeedText, _) = FormatDiskRateBytes(disk.WriteBytesPerSec, isZh);
        DiskReadIopsText = disk.ReadIops.IsAvailable
            ? string.Format(CultureInfo.CurrentUICulture, "{0:N0} IOPS", disk.ReadIops.Value)
            : MetricFormatter.UnavailableDash;
        DiskWriteIopsText = disk.WriteIops.IsAvailable
            ? string.Format(CultureInfo.CurrentUICulture, "{0:N0} IOPS", disk.WriteIops.Value)
            : MetricFormatter.UnavailableDash;
        ulong effectiveTotalBytes = disk.TotalBytes;
        ulong effectiveFormattedBytes = disk.FormattedBytes.IsAvailable ? disk.FormattedBytes.Value : 0UL;
        if (IsLiveLocalWindowsSnapshot(snap) &&
            QueryWindowsPhysicalDiskCapacityBytes(idx) is ulong physicalBytes &&
            physicalBytes > effectiveTotalBytes)
        {
            effectiveTotalBytes = physicalBytes;
            // On GPT Windows disks, Task Manager sums all formatted partitions (OS + EFI + MSR + WinRE);
            // when the Rust core only saw the mounted drive volume (~98%+ of physical disk), match native total.
            if (effectiveFormattedBytes > 0 && effectiveFormattedBytes >= (ulong)(physicalBytes * 0.97))
            {
                effectiveFormattedBytes = physicalBytes;
            }
        }

        DiskCapacityText = FormatDiskCapacityText(effectiveTotalBytes);
        ShowDiskFormatted = effectiveFormattedBytes > 0;
        DiskFormattedText = ShowDiskFormatted
            ? FormatDiskCapacityText(effectiveFormattedBytes)
            : MetricFormatter.UnavailableDash;
        DiskAvailableText = MetricFormatter.FormatBytes(disk.AvailableBytes);
        DiskFileSystemText = string.IsNullOrWhiteSpace(disk.FileSystem) ? MetricFormatter.UnavailableDash : disk.FileSystem;
        DiskTypeText = PlatformFormatter.FormatDiskType(disk.DiskType);
        DiskSystemDiskText = disk.IsSystemDisk
            ? loc.GetString("Str.Status.Yes", "Yes")
            : loc.GetString("Str.Status.No", "No");
        ShowDiskPageFile = disk.HasPageFile.IsAvailable;
        DiskPageFileText = disk.HasPageFile.IsAvailable
            ? (disk.HasPageFile.Value
                ? loc.GetString("Str.Status.Yes", "Yes")
                : loc.GetString("Str.Status.No", "No"))
            : MetricFormatter.UnavailableDash;
        DiskMountPointsText = disk.MountPoints.Count > 0 ? string.Join(", ", disk.MountPoints) : MetricFormatter.UnavailableDash;

        DiskTransferRateUnitSuffix = isZh ? " MB/秒" : " MB/s";
        if (_diskSeries.TryGetValue(tileId, out var ds))
        {
            ActiveDiskActiveSeries = ds.Active;
            ActiveDiskReadSeries = ds.Read;
            ActiveDiskWriteSeries = ds.Write;

            double peakMb = Math.Max(ds.Read.MaxValue(), ds.Write.MaxValue());
            double ceilingMb = TelemetryChartControl.ComputeAutoScaleCeiling(peakMb, 0.1);
            string perSec = isZh ? "/秒" : "/s";
            DiskTransferRateMaxLabel = ceilingMb >= 1024.0
                ? string.Format(CultureInfo.CurrentUICulture, "{0:0.#} GB{1}", ceilingMb / 1024.0, perSec)
                : ceilingMb >= 1.0
                    ? string.Format(CultureInfo.CurrentUICulture, "{0:0.#} MB{1}", ceilingMb, perSec)
                    : string.Format(CultureInfo.CurrentUICulture, "{0:0} KB{1}", Math.Round(ceilingMb * 1000.0), perSec);
        }
    }

    private void UpdateNetworkDetail(SystemSnapshot snap, string tileId)
    {
        string name = tileId.StartsWith("net:", StringComparison.Ordinal) ? tileId[4..] : tileId;
        NetworkInfo? nic = snap.Networks.FirstOrDefault(n => string.Equals(n.Name, name, StringComparison.Ordinal));
        if (nic is null)
        {
            return;
        }

        string hardwareName = string.IsNullOrWhiteSpace(nic.Description) ? nic.Name : nic.Description;
        NetTitle = FormatNetworkDisplayTitle(nic);
        NetAdapterSubtitle = hardwareName;
        NetSendText = nic.TxBytesPerSec.IsAvailable
            ? FormatNetworkKbpsOrHigher(nic.TxBytesPerSec.Value * 8.0)
            : MetricFormatter.UnavailableDash;
        NetReceiveText = nic.RxBytesPerSec.IsAvailable
            ? FormatNetworkKbpsOrHigher(nic.RxBytesPerSec.Value * 8.0)
            : MetricFormatter.UnavailableDash;
        NetTotalRxText = MetricFormatter.FormatBytes(nic.RxTotalBytes);
        NetTotalTxText = MetricFormatter.FormatBytes(nic.TxTotalBytes);
        NetAdapterNameText = !string.IsNullOrWhiteSpace(nic.Name) ? nic.Name : hardwareName;
        (string winDnsSuffix, long? winLinkLocalScopeId) = IsLiveLocalWindowsSnapshot(snap)
            ? LookupWindowsNetworkExtras(nic.Name, hardwareName)
            : (string.Empty, null);
        NetDnsNameText = winDnsSuffix;
        ShowNetDnsName = !string.IsNullOrWhiteSpace(winDnsSuffix);
        NetConnectionTypeText = PlatformFormatter.FormatNetworkType(nic.InterfaceType);
        NetOperStateText = PlatformFormatter.FormatNetworkOperState(nic.OperState);
        NetIpv4Text = nic.Ipv4Addresses.Count > 0
            ? string.Join(", ", nic.Ipv4Addresses.Select(StripCidrPrefix))
            : MetricFormatter.UnavailableDash;
        string ipv6Text = nic.Ipv6Addresses.Count > 0
            ? StripCidrPrefix(nic.Ipv6Addresses[0])
            : MetricFormatter.UnavailableDash;
        if (winLinkLocalScopeId is long scopeId &&
            ipv6Text.StartsWith("fe80:", StringComparison.OrdinalIgnoreCase) &&
            !ipv6Text.Contains('%'))
        {
            ipv6Text = $"{ipv6Text}%{scopeId}";
        }

        NetIpv6Text = ipv6Text;
        NetMacText = string.IsNullOrWhiteSpace(nic.MacAddress) ? MetricFormatter.UnavailableDash : nic.MacAddress;
        NetMtuText = nic.Mtu > 0 ? nic.Mtu.ToString(CultureInfo.CurrentUICulture) : MetricFormatter.UnavailableDash;

        if (nic.LinkSpeedRxBps.IsAvailable && nic.LinkSpeedRxBps.Value > 0)
        {
            ShowNetLinkSpeed = true;
            NetLinkSpeedText = FormatLinkSpeedBps(nic.LinkSpeedRxBps.Value);
            NetLinkSpeedTooltip = null;
        }
        else if (nic.LinkSpeedTxBps.IsAvailable && nic.LinkSpeedTxBps.Value > 0)
        {
            ShowNetLinkSpeed = true;
            NetLinkSpeedText = FormatLinkSpeedBps(nic.LinkSpeedTxBps.Value);
            NetLinkSpeedTooltip = null;
        }
        else
        {
            ShowNetLinkSpeed = !IsWindows;
            NetLinkSpeedText = MetricFormatter.UnavailableDash;
            NetLinkSpeedTooltip = MetricFormatter.FormatAvailabilityTooltip(nic.LinkSpeedRxBps.Availability);
        }

        if (_netSeries.TryGetValue(tileId, out var ns))
        {
            ActiveNetRxSeries = ns.Rx;
            ActiveNetTxSeries = ns.Tx;

            double peakKbps = Math.Max(ns.Rx.MaxValue(), ns.Tx.MaxValue());
            double ceilingKbps = TelemetryChartControl.ComputeAutoScaleCeiling(peakKbps, 100.0);
            NetThroughputMaxLabel = ceilingKbps >= 1_000_000.0
                ? string.Format(CultureInfo.CurrentUICulture, "{0:0.#} Gbps", ceilingKbps / 1_000_000.0)
                : ceilingKbps >= 1_000.0
                    ? string.Format(CultureInfo.CurrentUICulture, "{0:0.#} Mbps", ceilingKbps / 1_000.0)
                    : string.Format(CultureInfo.CurrentUICulture, "{0:0.#} Kbps", ceilingKbps);
        }
    }

    public void SelectGpuEngineForSlot(int slotIndex, string engineName)
    {
        if (string.IsNullOrWhiteSpace(engineName) || SelectedTile is null || SelectedTile.Kind != PerformanceSubsystemKind.Gpu)
        {
            return;
        }

        if (!_gpuSeries.TryGetValue(SelectedTile.Id, out GpuSeriesState? gs))
        {
            return;
        }

        if (slotIndex < 0)
        {
            gs.SingleEngineName = engineName;
        }
        else if (slotIndex < gs.SelectedSlotEngines.Length)
        {
            gs.SelectedSlotEngines[slotIndex] = engineName;
        }
        else
        {
            return;
        }

        if (_lastSnapshot is not null)
        {
            UpdateGpuDetail(_lastSnapshot, SelectedTile.Id);
        }

        if (_isPageActive)
        {
            ChartsUpdated?.Invoke(this, EventArgs.Empty);
        }
    }

    public string GetSelectedGpuEngineForSlot(int slotIndex) => slotIndex switch
    {
        0 => GpuSlot0Name,
        1 => GpuSlot1Name,
        2 => GpuSlot2Name,
        3 => GpuSlot3Name,
        _ => GpuSingleEngineName,
    };

    private static List<GpuEngineInfo> ResolveGpuEnginesList(GpuInfo gpu)
    {
        if (gpu.Engines is { Count: > 0 } dynamicList)
        {
            return new List<GpuEngineInfo>(dynamicList);
        }

        var fallback = new List<GpuEngineInfo>(5);
        if (gpu.Engine3dPct.IsAvailable)
        {
            fallback.Add(new GpuEngineInfo("3D", gpu.Engine3dPct.Value));
        }

        if (gpu.EngineCopyPct.IsAvailable)
        {
            fallback.Add(new GpuEngineInfo("Copy", gpu.EngineCopyPct.Value));
        }

        if (gpu.EngineVideoEncodePct.IsAvailable)
        {
            fallback.Add(new GpuEngineInfo("Video Encode", gpu.EngineVideoEncodePct.Value));
        }

        if (gpu.EngineVideoDecodePct.IsAvailable)
        {
            fallback.Add(new GpuEngineInfo("Video Decode", gpu.EngineVideoDecodePct.Value));
        }

        if (gpu.EngineComputePct.IsAvailable)
        {
            fallback.Add(new GpuEngineInfo("Compute", gpu.EngineComputePct.Value));
        }

        return fallback;
    }

    private static void InitializeDefaultGpuEngineSlots(GpuSeriesState gs)
    {
        List<string> avail = gs.AvailableEngineNames;
        if (avail.Count == 0)
        {
            return;
        }

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string PickPreferred(params string[] candidates)
        {
            foreach (string cand in candidates)
            {
                string? exact = avail.FirstOrDefault(e =>
                    !used.Contains(e) && string.Equals(e, cand, StringComparison.OrdinalIgnoreCase));
                if (exact is not null)
                {
                    used.Add(exact);
                    return exact;
                }
            }

            foreach (string cand in candidates)
            {
                string? partial = avail.FirstOrDefault(e =>
                    !used.Contains(e) && e.Contains(cand, StringComparison.OrdinalIgnoreCase));
                if (partial is not null)
                {
                    used.Add(partial);
                    return partial;
                }
            }

            string? next = avail.FirstOrDefault(e => !used.Contains(e));
            if (next is not null)
            {
                used.Add(next);
                return next;
            }

            return avail[0];
        }

        // Exact Windows 11 24H2/25H2 2x2 default layout:
        // [3D | Copy] top row, [Video Encode | Video Decode] bottom row (or [Video Decode | Video Processing] on Intel iGPU).
        gs.SelectedSlotEngines[0] = PickPreferred("3D");
        gs.SelectedSlotEngines[1] = PickPreferred("Copy");
        gs.SelectedSlotEngines[2] = PickPreferred("Video Encode", "Video Decode", "Compute");
        gs.SelectedSlotEngines[3] = PickPreferred("Video Decode", "Video Processing", "Compute", "Cuda");
        gs.SingleEngineName = gs.SelectedSlotEngines[0];
    }

    private static string FormatLinkSpeedBps(ulong bitsPerSec)
    {
        if (bitsPerSec >= 1_000_000_000UL)
        {
            return string.Format(CultureInfo.CurrentUICulture, "{0:0.##} Gbps", bitsPerSec / 1_000_000_000.0);
        }

        if (bitsPerSec >= 1_000_000UL)
        {
            return string.Format(CultureInfo.CurrentUICulture, "{0:0.#} Mbps", bitsPerSec / 1_000_000.0);
        }

        if (bitsPerSec >= 1_000UL)
        {
            return string.Format(CultureInfo.CurrentUICulture, "{0:0.#} Kbps", bitsPerSec / 1_000.0);
        }

        return string.Format(CultureInfo.CurrentUICulture, "{0} bps", bitsPerSec);
    }

    private static string FormatWin11HardwareReservedBytes(ulong bytes)
    {
        const double gib = 1024.0 * 1024.0 * 1024.0;
        const double mib = 1024.0 * 1024.0;
        const double kib = 1024.0;
        if (bytes >= (ulong)gib)
        {
            double val = bytes / gib;
            return string.Format(CultureInfo.CurrentUICulture, val >= 100.0 ? "{0:F0} GB" : "{0:F1} GB", val);
        }

        if (bytes >= (ulong)mib)
        {
            double val = bytes / mib;
            return string.Format(CultureInfo.CurrentUICulture, val >= 100.0 ? "{0:F0} MB" : "{0:F1} MB", val);
        }

        if (bytes >= (ulong)kib)
        {
            double val = bytes / kib;
            return string.Format(CultureInfo.CurrentUICulture, val >= 100.0 ? "{0:F0} KB" : "{0:F1} KB", val);
        }

        return string.Format(CultureInfo.CurrentUICulture, "{0} B", bytes);
    }

    private static string FormatCompactGpuMemRatio(ulong usedBytes, ulong totalBytes)
    {
        const double gib = 1024.0 * 1024.0 * 1024.0;
        const double mib = 1024.0 * 1024.0;
        if (totalBytes >= (ulong)(0.9 * gib))
        {
            return string.Format(
                CultureInfo.CurrentUICulture,
                "{0:F1}/{1:F1} GB",
                usedBytes / gib,
                totalBytes / gib);
        }

        return string.Format(
            CultureInfo.CurrentUICulture,
            "{0:F0}/{1:F0} MB",
            usedBytes / mib,
            totalBytes / mib);
    }

    private void UpdateGpuDetail(SystemSnapshot snap, string tileId)
    {
        var loc = LocalizationService.Instance;
        GpuInfo? gpu = snap.Gpus.FirstOrDefault(g => $"gpu:{g.Index}:{g.Id}" == tileId);
        if (gpu is null)
        {
            return;
        }

        bool isWindowsSnap = snap.Host.Platform == PlatformId.Windows;

        // Win11 24H2/25H2 detail header is "GPU" (sidebar tile keeps "GPU 0", "GPU 1").
        GpuTitle = loc.GetString("Str.Perf.Gpu", "GPU");
        GpuModelSubtitle = gpu.Name;
        GpuUtilizationText = gpu.UtilizationPct.IsAvailable
            ? string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", gpu.UtilizationPct.Value)
            : MetricFormatter.UnavailableDash;

        GpuIsUnifiedMemory = gpu.IsUnifiedMemory;
        GpuIsSleepingD3 = gpu.IsSleepingD3;

        // Dedicated GPU VRAM KPI (hidden cleanly on iGPU / Apple Silicon with 0 dedicated VRAM, matching Win11)
        bool hasDedicated = gpu.DedicatedMemoryTotalBytes.IsAvailable && gpu.DedicatedMemoryTotalBytes.Value > 0;
        GpuDedicatedMemLabel = loc.GetString("Str.Perf.DedicatedGpuMemory", "Dedicated GPU memory");
        ShowGpuDedicatedMem = hasDedicated;
        if (hasDedicated)
        {
            if (gpu.DedicatedMemoryUsedBytes.IsAvailable)
            {
                GpuDedicatedMemText = FormatCompactGpuMemRatio(gpu.DedicatedMemoryUsedBytes.Value, gpu.DedicatedMemoryTotalBytes.Value);
                GpuDedicatedMemTooltip = null;
            }
            else
            {
                GpuDedicatedMemText = $"{MetricFormatter.UnavailableDash}/{MetricFormatter.FormatBytes(gpu.DedicatedMemoryTotalBytes.Value)}";
                GpuDedicatedMemTooltip = MetricFormatter.FormatAvailabilityTooltip(gpu.DedicatedMemoryUsedBytes.Availability);
            }
        }
        else
        {
            GpuDedicatedMemText = MetricFormatter.UnavailableDash;
            GpuDedicatedMemTooltip = null;
        }

        // Shared / Unified GPU memory KPI
        bool hasShared = (gpu.SharedMemoryTotalBytes.IsAvailable && gpu.SharedMemoryTotalBytes.Value > 0) ||
                         gpu.SharedMemoryUsedBytes.IsAvailable;
        GpuSharedMemLabel = gpu.IsUnifiedMemory && !isWindowsSnap
            ? loc.GetString("Str.Perf.UnifiedGpuMemory", "Unified GPU memory")
            : loc.GetString("Str.Perf.SharedGpuMemory", "Shared GPU memory");
        ShowGpuSharedMem = hasShared;
        if (gpu.SharedMemoryTotalBytes.IsAvailable && gpu.SharedMemoryTotalBytes.Value > 0)
        {
            if (gpu.SharedMemoryUsedBytes.IsAvailable)
            {
                GpuSharedMemText = FormatCompactGpuMemRatio(gpu.SharedMemoryUsedBytes.Value, gpu.SharedMemoryTotalBytes.Value);
                GpuSharedMemTooltip = null;
            }
            else
            {
                GpuSharedMemText = $"{MetricFormatter.UnavailableDash}/{MetricFormatter.FormatBytes(gpu.SharedMemoryTotalBytes.Value)}";
                GpuSharedMemTooltip = MetricFormatter.FormatAvailabilityTooltip(gpu.SharedMemoryUsedBytes.Availability);
            }
        }
        else if (gpu.SharedMemoryUsedBytes.IsAvailable)
        {
            GpuSharedMemText = MetricFormatter.FormatBytes(gpu.SharedMemoryUsedBytes.Value);
            GpuSharedMemTooltip = null;
        }
        else
        {
            GpuSharedMemText = MetricFormatter.UnavailableDash;
            GpuSharedMemTooltip = MetricFormatter.FormatAvailabilityTooltip(gpu.SharedMemoryTotalBytes.Availability);
        }

        // Combined "GPU Memory" KPI (Win11 24H2/25H2: (dedicated_used + shared_used) / (dedicated_total + shared_total))
        ulong combinedTotal = (hasDedicated ? gpu.DedicatedMemoryTotalBytes.Value : 0UL) +
                              (gpu.SharedMemoryTotalBytes.IsAvailable ? gpu.SharedMemoryTotalBytes.Value : 0UL);
        bool hasCombinedUsed = (hasDedicated && gpu.DedicatedMemoryUsedBytes.IsAvailable) ||
                               gpu.SharedMemoryUsedBytes.IsAvailable;
        // Show combined "GPU Memory" whenever dedicated + shared both exist, or on Windows iGPU (exact Win11 parity).
        ShowGpuCombinedMem = combinedTotal > 0 && hasCombinedUsed && (hasDedicated || isWindowsSnap);
        if (ShowGpuCombinedMem)
        {
            ulong combinedUsed = (gpu.DedicatedMemoryUsedBytes.IsAvailable ? gpu.DedicatedMemoryUsedBytes.Value : 0UL) +
                                 (gpu.SharedMemoryUsedBytes.IsAvailable ? gpu.SharedMemoryUsedBytes.Value : 0UL);
            GpuCombinedMemText = FormatCompactGpuMemRatio(combinedUsed, combinedTotal);
        }
        else
        {
            GpuCombinedMemText = MetricFormatter.UnavailableDash;
        }

        ShowGpuTemperature = gpu.TemperatureCelsius.IsAvailable;
        (GpuTempText, GpuTempTooltip) = PlatformFormatter.FormatMetricTempC(gpu.TemperatureCelsius);

        ShowGpuPower = gpu.PowerWatts.IsAvailable;
        (GpuPowerText, GpuPowerTooltip) = PlatformFormatter.FormatMetricWatts(gpu.PowerWatts);

        ShowGpuClock = gpu.CoreClockMhz.IsAvailable;
        (GpuClockText, GpuClockTooltip) = PlatformFormatter.FormatMetricFreqMhz(gpu.CoreClockMhz);

        // Right metadata column (Win11 order: Driver version, Driver date, DirectX version / Graphics API, Physical location, Hardware reserved memory; plus Cores on Apple Silicon)
        ShowGpuCoreCount = gpu.CoreCount.IsAvailable && gpu.CoreCount.Value > 0;
        GpuCoreCountText = ShowGpuCoreCount
            ? gpu.CoreCount.Value.ToString(CultureInfo.CurrentUICulture)
            : MetricFormatter.UnavailableDash;

        ShowGpuDriverVersion = gpu.DriverVersion.IsAvailable && !string.IsNullOrWhiteSpace(gpu.DriverVersion.Value);
        GpuDriverVersionText = ShowGpuDriverVersion
            ? gpu.DriverVersion.Value
            : MetricFormatter.UnavailableDash;

        ShowGpuDriverDate = gpu.DriverDate.IsAvailable && !string.IsNullOrWhiteSpace(gpu.DriverDate.Value);
        GpuDriverDateText = ShowGpuDriverDate
            ? PlatformFormatter.FormatDriverDate(gpu.DriverDate.Value)
            : MetricFormatter.UnavailableDash;

        GpuGraphicsApiLabel = isWindowsSnap
            ? loc.GetString("Str.Perf.DirectXVersion", "DirectX version")
            : loc.GetString("Str.Perf.GraphicsApi", "Graphics API");
        string apiValue = gpu.GraphicsApi.IsAvailable && !string.IsNullOrWhiteSpace(gpu.GraphicsApi.Value)
            ? gpu.GraphicsApi.Value
            : PlatformFormatter.FormatPlatformGraphicsApi(snap.Host.Platform);
        ShowGpuGraphicsApi = !string.IsNullOrWhiteSpace(apiValue) && apiValue != MetricFormatter.UnavailableDash;
        GpuGraphicsApiText = ShowGpuGraphicsApi ? apiValue : MetricFormatter.UnavailableDash;

        ShowGpuPhysicalLocation = gpu.PciBusId.IsAvailable && !string.IsNullOrWhiteSpace(gpu.PciBusId.Value);
        GpuPhysicalLocationText = ShowGpuPhysicalLocation
            ? PlatformFormatter.FormatPhysicalLocation(gpu.PciBusId.Value)
            : MetricFormatter.UnavailableDash;

        ShowGpuHardwareReserved = gpu.HardwareReservedMemoryBytes.IsAvailable && gpu.HardwareReservedMemoryBytes.Value > 0;
        GpuHardwareReservedText = ShowGpuHardwareReserved
            ? FormatWin11HardwareReservedBytes(gpu.HardwareReservedMemoryBytes.Value)
            : MetricFormatter.UnavailableDash;

        // Dual stacked GPU memory charts (Dedicated + Shared on discrete GPUs; Shared/Unified only on iGPU / Apple Silicon)
        ShowGpuDedicatedMemoryChart = hasDedicated && gpu.DedicatedMemoryUsedBytes.IsAvailable;
        GpuDedicatedMemChartMaxLabel = hasDedicated
            ? MetricFormatter.FormatBytes(gpu.DedicatedMemoryTotalBytes.Value)
            : string.Empty;

        ShowGpuSharedMemoryChart = gpu.SharedMemoryTotalBytes.IsAvailable &&
                                   gpu.SharedMemoryTotalBytes.Value > 0 &&
                                   gpu.SharedMemoryUsedBytes.IsAvailable;
        GpuSharedMemChartTitle = GpuSharedMemLabel;
        GpuSharedMemChartMaxLabel = gpu.SharedMemoryTotalBytes.IsAvailable && gpu.SharedMemoryTotalBytes.Value > 0
            ? MetricFormatter.FormatBytes(gpu.SharedMemoryTotalBytes.Value)
            : string.Empty;

        // Dynamic engine list + 4 slot bindings + Single Engine binding
        List<GpuEngineInfo> engines = ResolveGpuEnginesList(gpu);
        GpuHasEngines = engines.Count > 0;

        if (_gpuSeries.TryGetValue(tileId, out GpuSeriesState? gs))
        {
            ActiveGpuOverallSeries = gs.Overall;
            ActiveGpuDedicatedMemorySeries = gs.DedicatedMemory;
            ActiveGpuSharedMemorySeries = gs.SharedMemory;

            if (gs.AvailableEngineNames.Count > 0)
            {
                AvailableGpuEngines = gs.AvailableEngineNames.ToArray();

                var liveByName = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (GpuEngineInfo e in engines)
                {
                    liveByName[e.Name] = e.UsagePct;
                }

                string ResolveLivePct(string engName) =>
                    liveByName.TryGetValue(engName, out double pct)
                        ? string.Format(CultureInfo.CurrentUICulture, "{0:F0}%", pct)
                        : "0%";

                GpuSlot0Name = gs.SelectedSlotEngines[0];
                GpuSlot0PctText = ResolveLivePct(GpuSlot0Name);
                ActiveGpuSlot0Series = gs.GetOrCreateEngineSeries(GpuSlot0Name);

                GpuSlot1Name = gs.SelectedSlotEngines[1];
                GpuSlot1PctText = ResolveLivePct(GpuSlot1Name);
                ActiveGpuSlot1Series = gs.GetOrCreateEngineSeries(GpuSlot1Name);

                GpuSlot2Name = gs.SelectedSlotEngines[2];
                GpuSlot2PctText = ResolveLivePct(GpuSlot2Name);
                ActiveGpuSlot2Series = gs.GetOrCreateEngineSeries(GpuSlot2Name);

                GpuSlot3Name = gs.SelectedSlotEngines[3];
                GpuSlot3PctText = ResolveLivePct(GpuSlot3Name);
                ActiveGpuSlot3Series = gs.GetOrCreateEngineSeries(GpuSlot3Name);

                GpuSingleEngineName = gs.SingleEngineName;
                GpuSingleEnginePctText = ResolveLivePct(GpuSingleEngineName);
                ActiveGpuSingleSeries = gs.GetOrCreateEngineSeries(GpuSingleEngineName);
            }
            else
            {
                AvailableGpuEngines = Array.Empty<string>();
            }
        }
    }

    private string BuildCopySummary(SystemSnapshot snap, PerformanceTileViewModel tile)
    {
        var sb = new StringBuilder();
        switch (tile.Kind)
        {
            case PerformanceSubsystemKind.Cpu:
                sb.AppendLine($"CPU\t{CpuModelName}");
                sb.AppendLine();
                sb.AppendLine($"\tBase speed:\t{CpuBaseSpeedText}");
                sb.AppendLine($"\tSockets:\t{CpuSocketsText}");
                sb.AppendLine($"\tCores:\t{CpuCoresText}");
                sb.AppendLine($"\tLogical processors:\t{CpuLogicalProcessorsText}");
                sb.AppendLine($"\tVirtualization:\t{CpuVirtualizationText}");
                sb.AppendLine($"\tL1 cache:\t{CpuL1CacheText}");
                sb.AppendLine($"\tL2 cache:\t{CpuL2CacheText}");
                sb.AppendLine($"\tL3 cache:\t{CpuL3CacheText}");
                sb.AppendLine();
                sb.AppendLine($"\tUtilization\t{CpuUtilizationText}");
                sb.AppendLine($"\tSpeed\t{CpuSpeedText}");
                sb.AppendLine($"\tUp time\t{CpuUptimeText}");
                sb.AppendLine($"\tProcesses\t{CpuProcessesText}");
                sb.AppendLine($"\tThreads\t{CpuThreadsText}");
                sb.AppendLine($"\t{CpuHandlesLabel}\t{CpuHandlesText}");
                break;

            case PerformanceSubsystemKind.Memory:
                sb.AppendLine($"Memory\t{MemoryHardwareSubtitle}");
                sb.AppendLine();
                sb.AppendLine($"\tIn use:\t{MemoryInUseText}");
                sb.AppendLine($"\tAvailable:\t{MemoryAvailableText}");
                sb.AppendLine($"\t{MemoryCommittedLabel}:\t{MemoryCommittedText}");
                sb.AppendLine($"\tCached:\t{MemoryCachedText}");
                sb.AppendLine($"\t{MemoryPool1Label}:\t{MemoryPool1Text}");
                sb.AppendLine($"\t{MemoryPool2Label}:\t{MemoryPool2Text}");
                sb.AppendLine($"\tSpeed:\t{MemorySpeedText}");
                sb.AppendLine($"\tForm factor:\t{MemoryFormFactorText}");
                break;

            case PerformanceSubsystemKind.Disk:
                sb.AppendLine($"{DiskTitle}\t{DiskModelSubtitle}");
                sb.AppendLine();
                sb.AppendLine($"\tCapacity:\t{DiskCapacityText}");
                sb.AppendLine($"\tAvailable:\t{DiskAvailableText}");
                sb.AppendLine($"\tType:\t{DiskTypeText}");
                sb.AppendLine($"\tFile system:\t{DiskFileSystemText}");
                sb.AppendLine($"\tActive time:\t{DiskActiveTimeText}");
                sb.AppendLine($"\tRead speed:\t{DiskReadSpeedText}");
                sb.AppendLine($"\tWrite speed:\t{DiskWriteSpeedText}");
                sb.AppendLine($"\tAverage response time:\t{DiskAvgResponseText}");
                break;

            case PerformanceSubsystemKind.Network:
                sb.AppendLine($"{NetTitle}\t{NetAdapterSubtitle}");
                sb.AppendLine();
                sb.AppendLine($"\tConnection type:\t{NetConnectionTypeText}");
                sb.AppendLine($"\tStatus:\t{NetOperStateText}");
                sb.AppendLine($"\tIPv4 address:\t{NetIpv4Text}");
                sb.AppendLine($"\tIPv6 address:\t{NetIpv6Text}");
                sb.AppendLine($"\tMAC address:\t{NetMacText}");
                if (ShowNetLinkSpeed) sb.AppendLine($"\tLink speed:\t{NetLinkSpeedText}");
                sb.AppendLine($"\tSend:\t{NetSendText}");
                sb.AppendLine($"\tReceive:\t{NetReceiveText}");
                break;

            case PerformanceSubsystemKind.Gpu:
                sb.AppendLine($"{tile.Title}\t{GpuModelSubtitle}");
                sb.AppendLine();
                if (ShowGpuDriverVersion) sb.AppendLine($"\tDriver version:\t{GpuDriverVersionText}");
                if (ShowGpuDriverDate) sb.AppendLine($"\tDriver date:\t{GpuDriverDateText}");
                if (ShowGpuGraphicsApi) sb.AppendLine($"\t{GpuGraphicsApiLabel}:\t{GpuGraphicsApiText}");
                if (ShowGpuPhysicalLocation) sb.AppendLine($"\tPhysical location:\t{GpuPhysicalLocationText}");
                if (ShowGpuHardwareReserved) sb.AppendLine($"\tHardware reserved memory:\t{GpuHardwareReservedText}");
                if (ShowGpuCoreCount) sb.AppendLine($"\tCores:\t{GpuCoreCountText}");
                sb.AppendLine();
                sb.AppendLine($"\tUtilization:\t{GpuUtilizationText}");
                if (ShowGpuDedicatedMem) sb.AppendLine($"\t{GpuDedicatedMemLabel}:\t{GpuDedicatedMemText}");
                if (ShowGpuSharedMem) sb.AppendLine($"\t{GpuSharedMemLabel}:\t{GpuSharedMemText}");
                if (ShowGpuCombinedMem) sb.AppendLine($"\tGPU Memory:\t{GpuCombinedMemText}");
                if (ShowGpuTemperature) sb.AppendLine($"\tTemperature:\t{GpuTempText}");
                if (ShowGpuPower) sb.AppendLine($"\tPower:\t{GpuPowerText}");
                if (ShowGpuClock) sb.AppendLine($"\tClock:\t{GpuClockText}");
                break;
        }

        return sb.ToString().TrimEnd();
    }
}
