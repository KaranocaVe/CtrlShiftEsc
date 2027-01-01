using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using CtrlShiftEsc.Managed.Interop;
using CtrlShiftEsc.Managed.Models;
using CtrlShiftEsc.Managed.SafeHandles;

namespace CtrlShiftEsc.Managed;

/// <summary>
/// Zero-copy, bounds-checked decoder for CtrlShiftEsc flat binary arena snapshots
/// (both live <see cref="SnapshotSafeHandle"/> buffers and persisted <c>.csesnap</c> fixture files).
/// </summary>
public static unsafe class ArenaReader
{
    /// <summary>
    /// Packed C ABI version (<c>(MAJOR &lt;&lt; 16) | MINOR</c>) expected by the managed FFI reader.
    /// </summary>
    public const uint CurrentAbiVersion = NativeMethods.CSE_ABI_VERSION;

    [ThreadStatic]
    private static Dictionary<ulong, string>? s_stringCache;

    private const int InternSlotCount = 8192;
    private const int InternSlotMask = InternSlotCount - 1;
    private const int MaxInternUtf8Bytes = 512;

    private struct InternSlot
    {
        public ulong Hash;
        public byte[]? Utf8;
        public string? Value;
    }

    [ThreadStatic]
    private static InternSlot[]? s_internTable;

    [ThreadStatic]
    private static uint s_internEvictToggle;

    private static string DecodeInternedUtf8(ReadOnlySpan<byte> span)
    {
        if (span.IsEmpty)
        {
            return string.Empty;
        }

        if (span.Length > MaxInternUtf8Bytes)
        {
            return Encoding.UTF8.GetString(span);
        }

        InternSlot[]? table = s_internTable;
        if (table is null)
        {
            table = new InternSlot[InternSlotCount];
            s_internTable = table;
        }

        // 64-bit FNV-1a over raw UTF-8 bytes with 2-way set-associative lookup
        ulong hash = 14695981039346656037UL;
        for (int i = 0; i < span.Length; i++)
        {
            hash ^= span[i];
            hash *= 1099511628211UL;
        }

        int idx1 = (int)(hash & InternSlotMask);
        ref InternSlot s1 = ref table[idx1];
        if (s1.Hash == hash && s1.Utf8 is { } b1 && span.SequenceEqual(b1))
        {
            return s1.Value!;
        }

        int idx2 = (int)((hash >> 13) & InternSlotMask);
        ref InternSlot s2 = ref table[idx2];
        if (s2.Hash == hash && s2.Utf8 is { } b2 && span.SequenceEqual(b2))
        {
            return s2.Value!;
        }

        string decoded = Encoding.UTF8.GetString(span);
        byte[] copy = span.ToArray();
        if (s1.Utf8 is null)
        {
            s1.Hash = hash;
            s1.Utf8 = copy;
            s1.Value = decoded;
        }
        else if (s2.Utf8 is null || (s_internEvictToggle++ & 1u) == 0u)
        {
            s2.Hash = hash;
            s2.Utf8 = copy;
            s2.Value = decoded;
        }
        else
        {
            s1.Hash = hash;
            s1.Utf8 = copy;
            s1.Value = decoded;
        }

        return decoded;
    }

    /// <summary>
    /// Validates and decodes a live native <see cref="SnapshotSafeHandle"/> into a managed <see cref="SystemSnapshot"/>.
    /// </summary>
    public static SystemSnapshot Parse(SnapshotSafeHandle handle)
    {
        ArgumentNullException.ThrowIfNull(handle);

        var addedRef = false;
        try
        {
            handle.DangerousAddRef(ref addedRef);
            return Parse(handle.AsReadOnlySpan());
        }
        finally
        {
            if (addedRef)
            {
                handle.DangerousRelease();
            }
        }
    }

    /// <summary>
    /// Validates and decodes raw flat binary arena bytes into a managed <see cref="SystemSnapshot"/>.
    /// </summary>
    public static SystemSnapshot Parse(ReadOnlySpan<byte> buffer)
    {
        var view = OpenView(buffer);
        ref readonly var header = ref view.Header;
        ref readonly var summary = ref view.SystemSummary;

        var strCache = s_stringCache;
        if (strCache is null)
        {
            strCache = new Dictionary<ulong, string>(capacity: Math.Max(64, view.Processes.Length * 2));
            s_stringCache = strCache;
        }
        else
        {
            strCache.Clear();
            strCache.EnsureCapacity(Math.Max(64, view.Processes.Length * 2));
        }

        var pool = view.StringPool;

        var capabilities = DecodeCapabilities(in header.capabilities);

        var host = new HostInfo(
            Hostname: ReadString(pool, summary.host_hostname, strCache),
            OsName: ReadString(pool, summary.host_os_name, strCache),
            OsVersion: ReadString(pool, summary.host_os_version, strCache),
            KernelVersion: ReadString(pool, summary.host_kernel_version, strCache),
            Platform: (PlatformId)summary.host_platform,
            Arch: (ArchId)summary.host_arch,
            PrivilegeLevel: (PrivilegeLevel)summary.host_privilege_level,
            BootTimeUnixSecs: summary.host_boot_time_unix_secs,
            UptimeSecs: summary.host_uptime_secs,
            CpuModel: ReadString(pool, summary.host_cpu_model, strCache),
            PhysicalCoreCount: summary.host_physical_core_count,
            LogicalCoreCount: summary.host_logical_core_count,
            TotalMemoryBytes: summary.host_total_memory_bytes,
            IsVirtualMachine: summary.host_is_virtual_machine != 0,
            VirtualizationEnabled: Metric(summary.host_virtualization_enabled != 0, summary.host_virtualization_enabled_avail),
            ContainerRuntime: ReadOptionalString(pool, summary.host_container_runtime, strCache));

        var coreRows = view.CpuCores;
        var cores = new CpuCoreInfo[coreRows.Length];
        for (var i = 0; i < coreRows.Length; i++)
        {
            ref readonly var row = ref coreRows[i];
            cores[i] = new CpuCoreInfo(
                Index: row.index,
                Name: ReadString(pool, row.name, strCache),
                Tier: (CoreTier)row.core_tier,
                UsagePct: Metric(row.usage_pct, row.usage_pct_avail),
                ScaledUsagePct: Metric(row.scaled_usage_pct, row.scaled_usage_pct_avail),
                FrequencyMhz: Metric(row.frequency_mhz, row.frequency_mhz_avail),
                MaxFrequencyMhz: Metric(row.max_frequency_mhz, row.max_frequency_mhz_avail));
        }

        var cpu = new CpuInfo(
            ModelName: ReadString(pool, summary.cpu_model_name, strCache),
            VendorId: ReadString(pool, summary.cpu_vendor_id, strCache),
            PhysicalCores: summary.cpu_physical_cores,
            LogicalCores: summary.cpu_logical_cores,
            Sockets: summary.cpu_sockets,
            TotalUsagePct: Metric(summary.cpu_total_usage_pct, summary.cpu_total_usage_pct_avail),
            UserUsagePct: Metric(summary.cpu_user_usage_pct, summary.cpu_user_usage_pct_avail),
            KernelUsagePct: Metric(summary.cpu_kernel_usage_pct, summary.cpu_kernel_usage_pct_avail),
            CurrentFrequencyMhz: Metric(summary.cpu_current_frequency_mhz, summary.cpu_current_frequency_mhz_avail),
            BaseFrequencyMhz: Metric(summary.cpu_base_frequency_mhz, summary.cpu_base_frequency_mhz_avail),
            MaxFrequencyMhz: Metric(summary.cpu_max_frequency_mhz, summary.cpu_max_frequency_mhz_avail),
            L1CacheBytes: Metric(summary.cpu_l1_cache_bytes, summary.cpu_l1_cache_bytes_avail),
            L2CacheBytes: Metric(summary.cpu_l2_cache_bytes, summary.cpu_l2_cache_bytes_avail),
            L3CacheBytes: Metric(summary.cpu_l3_cache_bytes, summary.cpu_l3_cache_bytes_avail),
            TemperatureCelsius: Metric(summary.cpu_temperature_celsius, summary.cpu_temperature_celsius_avail),
            PowerWatts: Metric(summary.cpu_power_watts, summary.cpu_power_watts_avail),
            PackagePowerWatts: Metric(summary.cpu_package_power_watts, summary.cpu_package_power_watts_avail),
            SystemPowerWatts: Metric(summary.cpu_system_power_watts, summary.cpu_system_power_watts_avail),
            AnePowerWatts: Metric(summary.cpu_ane_power_watts, summary.cpu_ane_power_watts_avail),
            DramPowerWatts: Metric(summary.cpu_dram_power_watts, summary.cpu_dram_power_watts_avail),
            VirtualizationEnabled: Metric(summary.cpu_virtualization_enabled != 0, summary.cpu_virtualization_enabled_avail),
            ProcessCount: summary.cpu_process_count,
            ThreadCount: Metric(summary.cpu_thread_count, summary.cpu_thread_count_avail),
            HandleOrFdCount: Metric(summary.cpu_handle_or_fd_count, summary.cpu_handle_or_fd_count_avail),
            UptimeSecs: summary.cpu_uptime_secs,
            LoadAvg1m: Metric(summary.cpu_load_avg_1m, summary.cpu_load_avg_1m_avail),
            LoadAvg5m: Metric(summary.cpu_load_avg_5m, summary.cpu_load_avg_5m_avail),
            LoadAvg15m: Metric(summary.cpu_load_avg_15m, summary.cpu_load_avg_15m_avail),
            Cores: cores);

        var memory = new MemoryInfo(
            TotalBytes: summary.mem_total_bytes,
            UsedBytes: summary.mem_used_bytes,
            AvailableBytes: summary.mem_available_bytes,
            FreeBytes: summary.mem_free_bytes,
            ActiveBytes: Metric(summary.mem_active_bytes, summary.mem_active_bytes_avail),
            WiredBytes: Metric(summary.mem_wired_bytes, summary.mem_wired_bytes_avail),
            CachedBytes: Metric(summary.mem_cached_bytes, summary.mem_cached_bytes_avail),
            BuffersBytes: Metric(summary.mem_buffers_bytes, summary.mem_buffers_bytes_avail),
            CompressedBytes: Metric(summary.mem_compressed_bytes, summary.mem_compressed_bytes_avail),
            PurgeableBytes: Metric(summary.mem_purgeable_bytes, summary.mem_purgeable_bytes_avail),
            ReclaimableBytes: Metric(summary.mem_reclaimable_bytes, summary.mem_reclaimable_bytes_avail),
            CommittedBytes: Metric(summary.mem_committed_bytes, summary.mem_committed_bytes_avail),
            CommitLimitBytes: Metric(summary.mem_commit_limit_bytes, summary.mem_commit_limit_bytes_avail),
            PagedPoolBytes: Metric(summary.mem_paged_pool_bytes, summary.mem_paged_pool_bytes_avail),
            NonPagedPoolBytes: Metric(summary.mem_non_paged_pool_bytes, summary.mem_non_paged_pool_bytes_avail),
            SwapTotalBytes: summary.mem_swap_total_bytes,
            SwapUsedBytes: summary.mem_swap_used_bytes,
            SwapUsedPct: Metric(summary.mem_swap_used_pct, summary.mem_swap_used_pct_avail),
            PressureLevel: (MemoryPressureLevel)summary.mem_pressure_level,
            PressurePct: Metric(summary.mem_pressure_pct, summary.mem_pressure_pct_avail),
            SpeedMts: Metric(summary.mem_speed_mts, summary.mem_speed_mts_avail),
            SlotsUsed: Metric(summary.mem_slots_used, summary.mem_slots_used_avail),
            SlotsTotal: Metric(summary.mem_slots_total, summary.mem_slots_total_avail),
            FormFactor: Metric(ReadString(pool, summary.mem_form_factor, strCache), summary.mem_form_factor_avail),
            CgroupLimitBytes: Metric(summary.mem_cgroup_limit_bytes, summary.mem_cgroup_limit_bytes_avail),
            MemoryType: Metric(ReadString(pool, summary.mem_type, strCache), summary.mem_type_avail));

        var diskRows = view.Disks;
        var disks = new DiskInfo[diskRows.Length];
        for (var i = 0; i < diskRows.Length; i++)
        {
            ref readonly var row = ref diskRows[i];
            disks[i] = new DiskInfo(
                Id: ReadString(pool, row.id, strCache),
                Name: ReadString(pool, row.name, strCache),
                Model: ReadString(pool, row.model, strCache),
                MountPoints: ReadJoinedStrings(pool, row.mount_points),
                FileSystem: ReadString(pool, row.file_system, strCache),
                DiskType: (DiskType)row.disk_type,
                IsSystemDisk: (row.flags & NativeMethods.CSE_DISK_FLAG_IS_SYSTEM) != 0,
                IsRemovable: (row.flags & NativeMethods.CSE_DISK_FLAG_IS_REMOVABLE) != 0,
                TotalBytes: row.total_bytes,
                AvailableBytes: row.available_bytes,
                ReadBytesPerSec: Metric(row.read_bytes_per_sec, row.read_bytes_per_sec_avail),
                WriteBytesPerSec: Metric(row.write_bytes_per_sec, row.write_bytes_per_sec_avail),
                ActiveTimePct: Metric(row.active_time_pct, row.active_time_pct_avail),
                ReadIops: Metric(row.read_iops, row.read_iops_avail),
                WriteIops: Metric(row.write_iops, row.write_iops_avail),
                AvgLatencyMs: Metric(row.avg_latency_ms, row.avg_latency_ms_avail),
                QueueDepth: Metric(row.queue_depth, row.queue_depth_avail),
                FormattedBytes: row.formatted_mib > 0
                    ? MetricValue<ulong>.Available((ulong)row.formatted_mib * 1024UL * 1024UL)
                    : MetricValue<ulong>.Unavailable(MetricAvailability.Unsupported),
                HasPageFile: (row.flags & NativeMethods.CSE_DISK_FLAG_HAS_PAGE_FILE_AVAIL) != 0
                    ? MetricValue<bool>.Available((row.flags & NativeMethods.CSE_DISK_FLAG_HAS_PAGE_FILE) != 0)
                    : MetricValue<bool>.Unavailable(MetricAvailability.Unsupported));
        }

        var netRows = view.Networks;
        var networks = new NetworkInfo[netRows.Length];
        for (var i = 0; i < netRows.Length; i++)
        {
            ref readonly var row = ref netRows[i];
            networks[i] = new NetworkInfo(
                Name: ReadString(pool, row.name, strCache),
                Description: ReadString(pool, row.description, strCache),
                InterfaceType: (NetworkInterfaceType)row.interface_type,
                OperState: (NetworkOperState)row.oper_state,
                MacAddress: ReadString(pool, row.mac_address, strCache),
                Ipv4Addresses: ReadJoinedStrings(pool, row.ipv4_addresses),
                Ipv6Addresses: ReadJoinedStrings(pool, row.ipv6_addresses),
                Mtu: row.mtu,
                LinkSpeedRxBps: Metric(row.link_speed_rx_bps, row.link_speed_rx_bps_avail),
                LinkSpeedTxBps: Metric(row.link_speed_tx_bps, row.link_speed_tx_bps_avail),
                RxBytesPerSec: Metric(row.rx_bytes_per_sec, row.rx_bytes_per_sec_avail),
                TxBytesPerSec: Metric(row.tx_bytes_per_sec, row.tx_bytes_per_sec_avail),
                RxTotalBytes: row.rx_total_bytes,
                TxTotalBytes: row.tx_total_bytes,
                RxPacketsPerSec: Metric(row.rx_packets_per_sec, row.rx_packets_per_sec_avail),
                TxPacketsPerSec: Metric(row.tx_packets_per_sec, row.tx_packets_per_sec_avail),
                RxErrors: row.rx_errors,
                TxErrors: row.tx_errors);
        }

        var gpuRows = view.Gpus;
        var gpus = new GpuInfo[gpuRows.Length];
        for (var i = 0; i < gpuRows.Length; i++)
        {
            ref readonly var row = ref gpuRows[i];
            gpus[i] = new GpuInfo(
                Index: row.index,
                Id: ReadString(pool, row.id, strCache),
                Name: ReadString(pool, row.name, strCache),
                Vendor: ReadString(pool, row.vendor, strCache),
                DriverVersion: Metric(ReadString(pool, row.driver_version, strCache), row.driver_version_avail),
                PciBusId: Metric(ReadString(pool, row.pci_bus_id, strCache), row.pci_bus_id_avail),
                CoreCount: Metric(row.core_count, row.core_count_avail),
                IsUnifiedMemory: (row.flags & NativeMethods.CSE_GPU_FLAG_IS_UNIFIED_MEMORY) != 0,
                IsSleepingD3: (row.flags & NativeMethods.CSE_GPU_FLAG_IS_SLEEPING_D3) != 0,
                UtilizationPct: Metric(row.utilization_pct, row.utilization_pct_avail),
                ScaledUtilizationPct: Metric(row.scaled_utilization_pct, row.scaled_utilization_pct_avail),
                Engine3dPct: Metric(row.engine_3d_pct, row.engine_3d_pct_avail),
                EngineCopyPct: Metric(row.engine_copy_pct, row.engine_copy_pct_avail),
                EngineVideoDecodePct: Metric(row.engine_video_decode_pct, row.engine_video_decode_pct_avail),
                EngineVideoEncodePct: Metric(row.engine_video_encode_pct, row.engine_video_encode_pct_avail),
                EngineComputePct: Metric(row.engine_compute_pct, row.engine_compute_pct_avail),
                DedicatedMemoryTotalBytes: Metric(row.dedicated_memory_total_bytes, row.dedicated_memory_total_bytes_avail),
                DedicatedMemoryUsedBytes: Metric(row.dedicated_memory_used_bytes, row.dedicated_memory_used_bytes_avail),
                SharedMemoryTotalBytes: Metric(row.shared_memory_total_bytes, row.shared_memory_total_bytes_avail),
                SharedMemoryUsedBytes: Metric(row.shared_memory_used_bytes, row.shared_memory_used_bytes_avail),
                TemperatureCelsius: Metric(row.temperature_celsius, row.temperature_celsius_avail),
                PowerWatts: Metric(row.power_watts, row.power_watts_avail),
                CoreClockMhz: Metric(row.core_clock_mhz, row.core_clock_mhz_avail),
                MemoryClockMhz: Metric(row.memory_clock_mhz, row.memory_clock_mhz_avail),
                DriverDate: Metric(ReadString(pool, row.driver_date, strCache), row.driver_date_avail),
                GraphicsApi: Metric(ReadString(pool, row.graphics_api, strCache), row.graphics_api_avail),
                HardwareReservedMemoryBytes: Metric(row.hardware_reserved_memory_bytes, row.hardware_reserved_memory_bytes_avail),
                Engines: ParseEncodedGpuEngines(ReadJoinedStrings(pool, row.engines_encoded)));
        }

        var procRows = view.Processes;
        var processes = new ProcessInfo[procRows.Length];
        for (var i = 0; i < procRows.Length; i++)
        {
            ref readonly var row = ref procRows[i];
            processes[i] = new ProcessInfo(
                Pid: row.pid,
                ParentPid: (row.flags & NativeMethods.CSE_PROC_FLAG_HAS_PARENT_PID) != 0 ? row.parent_pid : null,
                StartTimeNs: row.start_time_ns,
                Name: ReadString(pool, row.name, strCache),
                DisplayName: ReadString(pool, row.display_name, strCache),
                GroupKey: ReadString(pool, row.group_key, strCache),
                ExePath: ReadOptionalString(pool, row.exe_path, strCache),
                CommandLine: ReadOptionalString(pool, row.command_line, strCache),
                User: ReadOptionalString(pool, row.user, strCache),
                Uid: (row.flags & NativeMethods.CSE_PROC_FLAG_HAS_UID) != 0 ? row.uid : null,
                SessionId: ReadOptionalString(pool, row.session_id, strCache),
                Publisher: ReadOptionalString(pool, row.publisher, strCache),
                Tier: (ProcessTier)row.tier,
                Status: (ProcessStatus)row.status,
                Arch: (ArchId)row.arch,
                CpuPct: Metric(row.cpu_pct, row.cpu_pct_avail),
                CpuRawPct: Metric(row.cpu_raw_pct, row.cpu_raw_pct_avail),
                CpuTimeMs: Metric(row.cpu_time_ms, row.cpu_time_ms_avail),
                MemoryWorkingBytes: Metric(row.memory_working_bytes, row.memory_working_bytes_avail),
                MemoryRssBytes: Metric(row.memory_rss_bytes, row.memory_rss_bytes_avail),
                MemoryVirtualBytes: Metric(row.memory_virtual_bytes, row.memory_virtual_bytes_avail),
                DiskReadBytesPerSec: Metric(row.disk_read_bytes_per_sec, row.disk_read_bytes_per_sec_avail),
                DiskWriteBytesPerSec: Metric(row.disk_write_bytes_per_sec, row.disk_write_bytes_per_sec_avail),
                NetRxBytesPerSec: Metric(row.net_rx_bytes_per_sec, row.net_rx_bytes_per_sec_avail),
                NetTxBytesPerSec: Metric(row.net_tx_bytes_per_sec, row.net_tx_bytes_per_sec_avail),
                GpuPct: Metric(row.gpu_pct, row.gpu_pct_avail),
                GpuMemoryBytes: Metric(row.gpu_memory_bytes, row.gpu_memory_bytes_avail),
                GpuEngine: Metric(ReadString(pool, row.gpu_engine, strCache), row.gpu_engine_avail),
                ThreadCount: Metric(row.thread_count, row.thread_count_avail),
                HandleOrFdCount: Metric(row.handle_or_fd_count, row.handle_or_fd_count_avail),
                PriorityRaw: Metric(row.priority_raw, row.priority_raw_avail),
                EfficiencyMode: Metric((row.flags & NativeMethods.CSE_PROC_FLAG_EFFICIENCY_MODE) != 0, row.efficiency_mode_avail),
                IsElevated: Metric((row.flags & NativeMethods.CSE_PROC_FLAG_IS_ELEVATED) != 0, row.is_elevated_avail),
                EnergyWatts: Metric(row.energy_watts, row.energy_watts_avail),
                UacVirtualization: (row.flags & NativeMethods.CSE_PROC_FLAG_UAC_VIRT_AVAIL) != 0
                    ? MetricValue<byte>.Available((byte)((row.flags & NativeMethods.CSE_PROC_FLAG_UAC_VIRT_MASK) >> (int)NativeMethods.CSE_PROC_FLAG_UAC_VIRT_SHIFT))
                    : MetricValue<byte>.Unavailable(MetricAvailability.Unsupported));
        }

        var startupRows = view.StartupApps;
        var startupApps = new StartupAppInfo[startupRows.Length];
        for (var i = 0; i < startupRows.Length; i++)
        {
            ref readonly var row = ref startupRows[i];
            startupApps[i] = new StartupAppInfo(
                Id: ReadString(pool, row.id, strCache),
                Name: ReadString(pool, row.name, strCache),
                Publisher: ReadOptionalString(pool, row.publisher, strCache),
                Command: ReadString(pool, row.command, strCache),
                Source: ReadString(pool, row.source, strCache),
                Enabled: (row.flags & NativeMethods.CSE_STARTUP_FLAG_ENABLED) != 0,
                CanToggle: (row.flags & NativeMethods.CSE_STARTUP_FLAG_CAN_TOGGLE) != 0,
                Impact: Metric(ReadString(pool, row.impact, strCache), row.impact_avail));
        }

        var userRows = view.Users;
        var users = new UserSessionInfo[userRows.Length];
        for (var i = 0; i < userRows.Length; i++)
        {
            ref readonly var row = ref userRows[i];
            users[i] = new UserSessionInfo(
                SessionId: ReadString(pool, row.session_id, strCache),
                Username: ReadString(pool, row.username, strCache),
                DomainOrHost: ReadOptionalString(pool, row.domain_or_host, strCache),
                Uid: (row.flags & NativeMethods.CSE_USER_FLAG_HAS_UID) != 0 ? row.uid : null,
                TtyOrStation: ReadOptionalString(pool, row.tty_or_station, strCache),
                Status: ReadString(pool, row.status, strCache),
                ProcessCount: row.process_count,
                CpuPct: Metric(row.cpu_pct, row.cpu_pct_avail),
                MemoryBytes: Metric(row.memory_bytes, row.memory_bytes_avail),
                DiskBytesPerSec: Metric(row.disk_bytes_per_sec, row.disk_bytes_per_sec_avail),
                NetworkBytesPerSec: Metric(row.network_bytes_per_sec, row.network_bytes_per_sec_avail));
        }

        var serviceRows = view.Services;
        var services = new ServiceInfo[serviceRows.Length];
        for (var i = 0; i < serviceRows.Length; i++)
        {
            ref readonly var row = ref serviceRows[i];
            services[i] = new ServiceInfo(
                Name: ReadString(pool, row.name, strCache),
                DisplayName: ReadString(pool, row.display_name, strCache),
                Description: ReadOptionalString(pool, row.description, strCache),
                Pid: (row.flags & NativeMethods.CSE_SVC_FLAG_HAS_PID) != 0 ? row.pid : null,
                Status: ReadString(pool, row.status, strCache),
                StartupType: ReadString(pool, row.startup_type, strCache),
                Domain: ReadString(pool, row.domain, strCache),
                Group: ReadOptionalString(pool, row.group, strCache),
                IsReadOnly: (row.flags & NativeMethods.CSE_SVC_FLAG_IS_READ_ONLY) != 0,
                CanStart: (row.flags & NativeMethods.CSE_SVC_FLAG_CAN_START) != 0,
                CanStop: (row.flags & NativeMethods.CSE_SVC_FLAG_CAN_STOP) != 0,
                CanRestart: (row.flags & NativeMethods.CSE_SVC_FLAG_CAN_RESTART) != 0);
        }

        return new SystemSnapshot(
            SchemaVersion: header.schema_version,
            Sequence: header.sequence,
            TimestampUnixNs: header.timestamp_unix_ns,
            MonotonicNs: header.monotonic_ns,
            ElapsedMs: header.elapsed_ms,
            GapDetected: header.gap_detected != 0,
            IncludeMask: (SamplingMask)header.include_mask,
            Capabilities: capabilities,
            Host: host,
            Cpu: cpu,
            Memory: memory,
            Disks: disks,
            Networks: networks,
            Gpus: gpus,
            Processes: processes,
            StartupApps: startupApps,
            Users: users,
            Services: services);
    }

    /// <summary>
    /// Extracts the embedded <see cref="PlatformCapabilities"/> directly from a validated arena header.
    /// </summary>
    public static PlatformCapabilities ParseCapabilities(ReadOnlySpan<byte> buffer)
    {
        var view = OpenView(buffer);
        return DecodeCapabilities(in view.Header.capabilities);
    }

    internal static PlatformCapabilities DecodeCapabilities(in CsePlatformCapabilities caps) =>
        new(
            Platform: (PlatformId)caps.platform,
            Arch: (ArchId)caps.arch,
            PrivilegeLevel: (PrivilegeLevel)caps.privilege_level,
            ServicesBackend: (ServicesBackendKind)caps.services_backend,
            CpuPerCore: caps.cpu_per_core != 0,
            CpuLiveFrequency: caps.cpu_live_frequency != 0,
            CpuCacheInfo: caps.cpu_cache_info != 0,
            CpuTemperature: caps.cpu_temperature != 0,
            CpuPower: caps.cpu_power != 0,
            MemoryCompressed: caps.memory_compressed != 0,
            MemoryPressure: caps.memory_pressure != 0,
            MemoryHardwareInfo: caps.memory_hardware_info != 0,
            DiskIopsLatency: caps.disk_iops_latency != 0,
            GpuUtilization: caps.gpu_utilization != 0,
            GpuEngines: caps.gpu_engines != 0,
            GpuUnifiedMemory: caps.gpu_unified_memory != 0,
            GpuTemperature: caps.gpu_temperature != 0,
            GpuPower: caps.gpu_power != 0,
            ProcessGpu: caps.process_gpu != 0,
            ProcessNetwork: caps.process_network != 0,
            ProcessThreads: caps.process_threads != 0,
            ProcessHandles: caps.process_handles != 0,
            ProcessPriority: caps.process_priority != 0,
            ProcessAffinity: caps.process_affinity != 0,
            ProcessSuspendResume: caps.process_suspend_resume != 0,
            ProcessEfficiencyMode: caps.process_efficiency_mode != 0,
            StartupApps: caps.startup_apps != 0,
            UserSessions: caps.user_sessions != 0);

    internal static ArenaView OpenView(ReadOnlySpan<byte> buffer)
    {
        var headerSize = sizeof(CseSnapshotHeader);
        if (buffer.Length < headerSize)
        {
            throw new InvalidDataException(
                $"Snapshot arena is truncated: expected at least {headerSize} bytes for header, got {buffer.Length}.");
        }

        var headerSpan = MemoryMarshal.Cast<byte, CseSnapshotHeader>(buffer[..headerSize]);
        ref readonly var header = ref headerSpan[0];

        if (header.magic != NativeMethods.CSE_SNAPSHOT_MAGIC)
        {
            throw new InvalidDataException(
                $"Invalid snapshot arena magic: expected 0x{NativeMethods.CSE_SNAPSHOT_MAGIC:X8}, got 0x{header.magic:X8}.");
        }

        var abiMajor = header.abi_version >> 16;
        if (abiMajor != NativeMethods.CSE_ABI_VERSION_MAJOR)
        {
            throw new InvalidDataException(
                $"Incompatible snapshot ABI major version: expected {NativeMethods.CSE_ABI_VERSION_MAJOR}, got {abiMajor} (raw 0x{header.abi_version:X8}).");
        }

        if (header.total_bytes < headerSize || header.total_bytes > (uint)buffer.Length)
        {
            throw new InvalidDataException(
                $"Invalid snapshot arena total_bytes={header.total_bytes} for buffer length {buffer.Length}.");
        }

        var arena = buffer[..(int)header.total_bytes];

        var summarySlice = SliceSection<CseSystemSummary>(arena, header.system_summary, "system_summary");
        if (summarySlice.Length != 1)
        {
            throw new InvalidDataException(
                $"Expected exactly 1 system_summary row, found {summarySlice.Length}.");
        }

        var cpuCores = SliceSection<CseCpuCoreRow>(arena, header.cpu_cores, "cpu_cores");
        var disks = SliceSection<CseDiskRow>(arena, header.disks, "disks");
        var networks = SliceSection<CseNetworkRow>(arena, header.networks, "networks");
        var gpus = SliceSection<CseGpuRow>(arena, header.gpus, "gpus");
        var processes = SliceSection<CseProcessRow>(arena, header.processes, "processes");
        var startupApps = SliceSection<CseStartupAppRow>(arena, header.startup_apps, "startup_apps");
        var users = SliceSection<CseUserSessionRow>(arena, header.users, "users");
        var services = SliceSection<CseServiceRow>(arena, header.services, "services");
        var stringPool = SliceStringPool(arena, header.string_pool);

        ValidateNonOverlappingSections((uint)headerSize, in header);

        return new ArenaView(
            headerSpan,
            summarySlice,
            cpuCores,
            disks,
            networks,
            gpus,
            processes,
            startupApps,
            users,
            services,
            stringPool);
    }

    private static ReadOnlySpan<TRow> SliceSection<TRow>(
        ReadOnlySpan<byte> arena,
        CseSliceDesc desc,
        string sectionName)
        where TRow : unmanaged
    {
        var expectedStride = (uint)sizeof(TRow);
        if (desc.stride != expectedStride)
        {
            throw new InvalidDataException(
                $"Stride mismatch in section '{sectionName}': expected {expectedStride} bytes, got {desc.stride}.");
        }

        if (desc.count == 0)
        {
            return ReadOnlySpan<TRow>.Empty;
        }

        if ((desc.offset & 7u) != 0)
        {
            throw new InvalidDataException(
                $"Section '{sectionName}' offset {desc.offset} is not 8-byte aligned.");
        }

        var byteLength = (ulong)desc.count * desc.stride;
        var endOffset = (ulong)desc.offset + byteLength;
        if (endOffset > (ulong)arena.Length || byteLength > int.MaxValue)
        {
            throw new InvalidDataException(
                $"Section '{sectionName}' range [{desc.offset}..{endOffset}) exceeds arena length {arena.Length}.");
        }

        var rawSlice = arena.Slice((int)desc.offset, (int)byteLength);
        return MemoryMarshal.Cast<byte, TRow>(rawSlice);
    }

    private static ReadOnlySpan<byte> SliceStringPool(ReadOnlySpan<byte> arena, CseSliceDesc desc)
    {
        if (desc.stride != 1)
        {
            throw new InvalidDataException($"Invalid string_pool stride {desc.stride}; expected 1.");
        }

        if (desc.count == 0)
        {
            return ReadOnlySpan<byte>.Empty;
        }

        var endOffset = (ulong)desc.offset + desc.count;
        if (endOffset > (ulong)arena.Length || desc.count > int.MaxValue)
        {
            throw new InvalidDataException(
                $"Section 'string_pool' range [{desc.offset}..{endOffset}) exceeds arena length {arena.Length}.");
        }

        return arena.Slice((int)desc.offset, (int)desc.count);
    }

    private static void ValidateNonOverlappingSections(uint headerSize, in CseSnapshotHeader header)
    {
        Span<(ulong Start, ulong End)> ranges = stackalloc (ulong, ulong)[10];
        int count = 0;

        static void AddRange(Span<(ulong Start, ulong End)> dst, ref int idx, CseSliceDesc desc, uint headerSize)
        {
            if (desc.count == 0)
            {
                return;
            }

            ulong start = desc.offset;
            ulong end = start + ((ulong)desc.count * desc.stride);
            if (start < headerSize)
            {
                throw new InvalidDataException(
                    $"Arena section [{start}..{end}) overlaps CseSnapshotHeader [0..{headerSize}).");
            }

            dst[idx++] = (start, end);
        }

        AddRange(ranges, ref count, header.system_summary, headerSize);
        AddRange(ranges, ref count, header.cpu_cores, headerSize);
        AddRange(ranges, ref count, header.disks, headerSize);
        AddRange(ranges, ref count, header.networks, headerSize);
        AddRange(ranges, ref count, header.gpus, headerSize);
        AddRange(ranges, ref count, header.processes, headerSize);
        AddRange(ranges, ref count, header.startup_apps, headerSize);
        AddRange(ranges, ref count, header.users, headerSize);
        AddRange(ranges, ref count, header.services, headerSize);
        AddRange(ranges, ref count, header.string_pool, headerSize);

        for (int i = 0; i < count; i++)
        {
            for (int j = i + 1; j < count; j++)
            {
                if (ranges[i].Start < ranges[j].End && ranges[j].Start < ranges[i].End)
                {
                    throw new InvalidDataException(
                        $"Arena sections overlap: [{ranges[i].Start}..{ranges[i].End}) and [{ranges[j].Start}..{ranges[j].End}).");
                }
            }
        }
    }

    private static string ReadString(
        ReadOnlySpan<byte> pool,
        CseStrRef strRef,
        Dictionary<ulong, string> cache)
    {
        if (strRef.len == 0)
        {
            if (strRef.offset > (uint)pool.Length)
            {
                throw new InvalidDataException(
                    $"Zero-length CseStrRef offset {strRef.offset} exceeds string pool length {pool.Length}.");
            }

            return string.Empty;
        }

        var key = ((ulong)strRef.offset << 32) | strRef.len;
        if (cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var span = SliceStrRef(pool, strRef);
        var decoded = DecodeInternedUtf8(span);
        cache.Add(key, decoded);
        return decoded;
    }

    private static string? ReadOptionalString(
        ReadOnlySpan<byte> pool,
        CseStrRef strRef,
        Dictionary<ulong, string> cache)
    {
        if (strRef.offset == NativeMethods.CSE_STR_NONE_OFFSET && strRef.len == 0)
        {
            return null;
        }

        return ReadString(pool, strRef, cache);
    }

    private static IReadOnlyList<string> ReadJoinedStrings(ReadOnlySpan<byte> pool, CseStrRef strRef)
    {
        if (strRef.len == 0)
        {
            return Array.Empty<string>();
        }

        ReadOnlySpan<byte> span = SliceStrRef(pool, strRef);
        int count = 0;
        int pos = 0;
        while (pos < span.Length)
        {
            int next = span[pos..].IndexOf((byte)0);
            int segLen = next < 0 ? span.Length - pos : next;
            if (segLen > 0)
            {
                count++;
            }

            if (next < 0)
            {
                break;
            }

            pos += segLen + 1;
        }

        if (count == 0)
        {
            return Array.Empty<string>();
        }

        var result = new string[count];
        int outIdx = 0;
        pos = 0;
        while (pos < span.Length)
        {
            int next = span[pos..].IndexOf((byte)0);
            int segLen = next < 0 ? span.Length - pos : next;
            if (segLen > 0)
            {
                result[outIdx++] = DecodeInternedUtf8(span.Slice(pos, segLen));
            }

            if (next < 0)
            {
                break;
            }

            pos += segLen + 1;
        }

        return result;
    }

    private static IReadOnlyList<GpuEngineInfo> ParseEncodedGpuEngines(IReadOnlyList<string> tokens)
    {
        if (tokens.Count < 2)
        {
            return Array.Empty<GpuEngineInfo>();
        }

        int pairCount = tokens.Count / 2;
        var list = new List<GpuEngineInfo>(pairCount);
        for (int i = 0; i + 1 < tokens.Count; i += 2)
        {
            string name = tokens[i];
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            if (double.TryParse(tokens[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out double pct) &&
                double.IsFinite(pct))
            {
                list.Add(new GpuEngineInfo(name, Math.Clamp(pct, 0.0, 100.0)));
            }
        }

        return list;
    }

    private static ReadOnlySpan<byte> SliceStrRef(ReadOnlySpan<byte> pool, CseStrRef strRef)
    {
        var end = (ulong)strRef.offset + strRef.len;
        if (end > (ulong)pool.Length || strRef.len > int.MaxValue)
        {
            throw new InvalidDataException(
                $"CseStrRef [{strRef.offset}..{end}) exceeds string pool length {pool.Length}.");
        }

        return pool.Slice((int)strRef.offset, (int)strRef.len);
    }

    private static MetricValue<T> Metric<T>(T value, byte rawAvailability)
    {
        var availability = rawAvailability <= (byte)MetricAvailability.CollectionFailed
            ? (MetricAvailability)rawAvailability
            : MetricAvailability.CollectionFailed;
        return new MetricValue<T>(value, availability);
    }

    internal readonly ref struct ArenaView
    {
        private readonly ReadOnlySpan<CseSnapshotHeader> _header;
        private readonly ReadOnlySpan<CseSystemSummary> _summary;

        public ArenaView(
            ReadOnlySpan<CseSnapshotHeader> header,
            ReadOnlySpan<CseSystemSummary> summary,
            ReadOnlySpan<CseCpuCoreRow> cpuCores,
            ReadOnlySpan<CseDiskRow> disks,
            ReadOnlySpan<CseNetworkRow> networks,
            ReadOnlySpan<CseGpuRow> gpus,
            ReadOnlySpan<CseProcessRow> processes,
            ReadOnlySpan<CseStartupAppRow> startupApps,
            ReadOnlySpan<CseUserSessionRow> users,
            ReadOnlySpan<CseServiceRow> services,
            ReadOnlySpan<byte> stringPool)
        {
            _header = header;
            _summary = summary;
            CpuCores = cpuCores;
            Disks = disks;
            Networks = networks;
            Gpus = gpus;
            Processes = processes;
            StartupApps = startupApps;
            Users = users;
            Services = services;
            StringPool = stringPool;
        }

        public ref readonly CseSnapshotHeader Header => ref _header[0];
        public ref readonly CseSystemSummary SystemSummary => ref _summary[0];
        public ReadOnlySpan<CseCpuCoreRow> CpuCores { get; }
        public ReadOnlySpan<CseDiskRow> Disks { get; }
        public ReadOnlySpan<CseNetworkRow> Networks { get; }
        public ReadOnlySpan<CseGpuRow> Gpus { get; }
        public ReadOnlySpan<CseProcessRow> Processes { get; }
        public ReadOnlySpan<CseStartupAppRow> StartupApps { get; }
        public ReadOnlySpan<CseUserSessionRow> Users { get; }
        public ReadOnlySpan<CseServiceRow> Services { get; }
        public ReadOnlySpan<byte> StringPool { get; }
    }
}
