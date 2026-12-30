//! C ABI wire types for CtrlShiftEsc's single-call 8-byte-aligned flat binary arena protocol.
//!
//! All wire structs are `#[repr(C)]`, contain zero raw pointers (only relative byte offsets),
//! have zero implicit compiler padding, and are enforced by compile-time `size_of` / `align_of`
//! assertions mirrored in `CtrlShiftEsc.Managed.Tests`.

use std::mem::{align_of, size_of};

/// Little-endian ASCII `"CSE1"` (`[0x43, 0x53, 0x45, 0x31]`).
pub const CSE_SNAPSHOT_MAGIC: u32 = 0x3145_5343;

/// Major ABI version (breaking layout change).
pub const CSE_ABI_VERSION_MAJOR: u32 = 2;

/// Minor ABI version (backward-compatible extension).
pub const CSE_ABI_VERSION_MINOR: u32 = 0;

/// Packed ABI version: `(MAJOR << 16) | MINOR`.
pub const CSE_ABI_VERSION: u32 = 0x0002_0000;

/// Sentinel `CseStrRef::offset` value indicating an absent (`None` / `null`) optional string.
pub const CSE_STR_NONE_OFFSET: u32 = 0xFFFF_FFFF;

// Disk row flag bits.
pub const CSE_DISK_FLAG_IS_SYSTEM: u32 = 0x0001;
pub const CSE_DISK_FLAG_IS_REMOVABLE: u32 = 0x0002;
pub const CSE_DISK_FLAG_HAS_PAGE_FILE_AVAIL: u32 = 0x0004;
pub const CSE_DISK_FLAG_HAS_PAGE_FILE: u32 = 0x0008;

// GPU row flag bits.
pub const CSE_GPU_FLAG_IS_UNIFIED_MEMORY: u32 = 0x0001;
pub const CSE_GPU_FLAG_IS_SLEEPING_D3: u32 = 0x0002;

// Process row flag bits.
pub const CSE_PROC_FLAG_HAS_PARENT_PID: u32 = 0x0001;
pub const CSE_PROC_FLAG_HAS_UID: u32 = 0x0002;
pub const CSE_PROC_FLAG_EFFICIENCY_MODE: u32 = 0x0004;
pub const CSE_PROC_FLAG_IS_ELEVATED: u32 = 0x0008;
pub const CSE_PROC_FLAG_UAC_VIRT_AVAIL: u32 = 0x0010;
pub const CSE_PROC_FLAG_UAC_VIRT_SHIFT: u32 = 5;
pub const CSE_PROC_FLAG_UAC_VIRT_MASK: u32 = 0x0060;

// Startup app row flag bits.
pub const CSE_STARTUP_FLAG_ENABLED: u32 = 0x0001;
pub const CSE_STARTUP_FLAG_CAN_TOGGLE: u32 = 0x0002;

// User session row flag bits.
pub const CSE_USER_FLAG_HAS_UID: u32 = 0x0001;

// Service row flag bits.
pub const CSE_SVC_FLAG_HAS_PID: u32 = 0x0001;
pub const CSE_SVC_FLAG_IS_READ_ONLY: u32 = 0x0002;
pub const CSE_SVC_FLAG_CAN_START: u32 = 0x0004;
pub const CSE_SVC_FLAG_CAN_STOP: u32 = 0x0008;
pub const CSE_SVC_FLAG_CAN_RESTART: u32 = 0x0010;

/// Opaque native collector handle. Consumers must only pass pointers created by
/// `cse_collector_create` and release them via `cse_collector_destroy`.
#[repr(C)]
pub struct CseCollector {
    pub _opaque: u64,
}

/// FFI status code returned by all fallible C ABI entrypoints.
#[repr(u32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CseStatus {
    Ok = 0,
    InvalidArg = 1,
    AbiMismatch = 2,
    PermissionDenied = 3,
    NotSupported = 4,
    NotFound = 5,
    OsError = 6,
    InternalPanic = 255,
}

/// Process control action dispatched through `cse_process_action`.
#[repr(u32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CseProcessAction {
    Terminate = 0,
    Kill = 1,
    TerminateTree = 2,
    Suspend = 3,
    Resume = 4,
    SetPriority = 5,
    SetEfficiencyMode = 6,
    SetAffinity = 7,
}

/// Service lifecycle action dispatched through `cse_service_action`.
#[repr(u32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CseServiceAction {
    Start = 0,
    Stop = 1,
    Restart = 2,
}

/// Startup application action dispatched through `cse_startup_action`.
#[repr(u32)]
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CseStartupAction {
    Enable = 0,
    Disable = 1,
}

/// Owned native buffer descriptor returned by `cse_collector_sample` and released exclusively
/// via `cse_snapshot_free`.
#[repr(C)]
#[derive(Debug, Clone, Copy)]
pub struct CseSnapshotBuffer {
    pub ptr: *const u8,
    pub len: u32,
    pub cap: u32,
    pub reserved: u32,
    pub _pad: u32,
}

/// Runtime OS capability matrix exposed via `cse_collector_capabilities` and embedded in
/// `CseSnapshotHeader`. All boolean capabilities use `u8` (`0` = false, `1` = true).
#[repr(C)]
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct CsePlatformCapabilities {
    pub platform: u8,
    pub arch: u8,
    pub privilege_level: u8,
    pub services_backend: u8,
    pub cpu_per_core: u8,
    pub cpu_live_frequency: u8,
    pub cpu_cache_info: u8,
    pub cpu_temperature: u8,
    pub cpu_power: u8,
    pub memory_compressed: u8,
    pub memory_pressure: u8,
    pub memory_hardware_info: u8,
    pub disk_iops_latency: u8,
    pub gpu_utilization: u8,
    pub gpu_engines: u8,
    pub gpu_unified_memory: u8,
    pub gpu_temperature: u8,
    pub gpu_power: u8,
    pub process_gpu: u8,
    pub process_network: u8,
    pub process_threads: u8,
    pub process_handles: u8,
    pub process_priority: u8,
    pub process_affinity: u8,
    pub process_suspend_resume: u8,
    pub process_efficiency_mode: u8,
    pub startup_apps: u8,
    pub user_sessions: u8,
    pub _reserved: u32,
}

/// Relative byte-range descriptor for a typed section inside a flat binary arena.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct CseSliceDesc {
    pub offset: u32,
    pub count: u32,
    pub stride: u32,
    pub flags: u32,
}

/// Bounds-checked UTF-8 string reference into the arena's deduplicated string pool.
///
/// An absent optional string (`Option::None`) uses `offset == CSE_STR_NONE_OFFSET` and `len == 0`.
/// An empty string (`""`) uses `offset == 0` and `len == 0`.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default, PartialEq, Eq)]
pub struct CseStrRef {
    pub offset: u32,
    pub len: u32,
}

/// Fixed 256-byte header at offset `0` of every flat binary snapshot arena and `.csesnap` file.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct CseSnapshotHeader {
    pub magic: u32,
    pub abi_version: u32,
    pub total_bytes: u32,
    pub schema_version: u32,
    pub sequence: u64,
    pub timestamp_unix_ns: u64,
    pub monotonic_ns: u64,
    pub elapsed_ms: u64,
    pub platform_id: u8,
    pub arch_id: u8,
    pub privilege_level: u8,
    pub services_backend_kind: u8,
    pub gap_detected: u8,
    pub _pad0: u8,
    pub _pad1: u8,
    pub _pad2: u8,
    pub include_mask: u32,
    pub header_flags: u32,
    pub capabilities: CsePlatformCapabilities,
    pub system_summary: CseSliceDesc,
    pub cpu_cores: CseSliceDesc,
    pub disks: CseSliceDesc,
    pub networks: CseSliceDesc,
    pub gpus: CseSliceDesc,
    pub processes: CseSliceDesc,
    pub startup_apps: CseSliceDesc,
    pub users: CseSliceDesc,
    pub services: CseSliceDesc,
    pub string_pool: CseSliceDesc,
}

/// Host, aggregate CPU, and Memory telemetry section (`count == 1`).
///
/// Every optional metric carries an explicit `*_avail: u8` (`MetricAvailability`) discriminant.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct CseSystemSummary {
    // 8-byte aligned numeric fields (43 * 8 = 344 bytes)
    pub host_boot_time_unix_secs: u64,
    pub host_uptime_secs: u64,
    pub host_total_memory_bytes: u64,
    pub cpu_total_usage_pct: f64,
    pub cpu_user_usage_pct: f64,
    pub cpu_kernel_usage_pct: f64,
    pub cpu_current_frequency_mhz: f64,
    pub cpu_base_frequency_mhz: f64,
    pub cpu_max_frequency_mhz: f64,
    pub cpu_l1_cache_bytes: u64,
    pub cpu_l2_cache_bytes: u64,
    pub cpu_l3_cache_bytes: u64,
    pub cpu_temperature_celsius: f64,
    pub cpu_power_watts: f64,
    pub cpu_package_power_watts: f64,
    pub cpu_system_power_watts: f64,
    pub cpu_ane_power_watts: f64,
    pub cpu_dram_power_watts: f64,
    pub cpu_handle_or_fd_count: u64,
    pub cpu_uptime_secs: u64,
    pub cpu_load_avg_1m: f64,
    pub cpu_load_avg_5m: f64,
    pub cpu_load_avg_15m: f64,
    pub mem_total_bytes: u64,
    pub mem_used_bytes: u64,
    pub mem_available_bytes: u64,
    pub mem_free_bytes: u64,
    pub mem_active_bytes: u64,
    pub mem_wired_bytes: u64,
    pub mem_cached_bytes: u64,
    pub mem_buffers_bytes: u64,
    pub mem_compressed_bytes: u64,
    pub mem_purgeable_bytes: u64,
    pub mem_reclaimable_bytes: u64,
    pub mem_committed_bytes: u64,
    pub mem_commit_limit_bytes: u64,
    pub mem_paged_pool_bytes: u64,
    pub mem_non_paged_pool_bytes: u64,
    pub mem_swap_total_bytes: u64,
    pub mem_swap_used_bytes: u64,
    pub mem_swap_used_pct: f64,
    pub mem_pressure_pct: f64,
    pub mem_cgroup_limit_bytes: u64,

    // 4-byte aligned string references (10 * 8 = 80 bytes; offset 344..424)
    pub host_hostname: CseStrRef,
    pub host_os_name: CseStrRef,
    pub host_os_version: CseStrRef,
    pub host_kernel_version: CseStrRef,
    pub host_cpu_model: CseStrRef,
    pub host_container_runtime: CseStrRef,
    pub cpu_model_name: CseStrRef,
    pub cpu_vendor_id: CseStrRef,
    pub mem_form_factor: CseStrRef,
    pub mem_type: CseStrRef,

    // 4-byte aligned counters (10 * 4 = 40 bytes; offset 424..464)
    pub host_physical_core_count: u32,
    pub host_logical_core_count: u32,
    pub cpu_physical_cores: u32,
    pub cpu_logical_cores: u32,
    pub cpu_sockets: u32,
    pub cpu_process_count: u32,
    pub cpu_thread_count: u32,
    pub mem_speed_mts: u32,
    pub mem_slots_used: u32,
    pub mem_slots_total: u32,

    // 1-byte enums, booleans, and MetricAvailability fields (48 bytes; offset 464..512)
    pub host_platform: u8,
    pub host_arch: u8,
    pub host_privilege_level: u8,
    pub host_is_virtual_machine: u8,
    pub host_virtualization_enabled: u8,
    pub cpu_virtualization_enabled: u8,
    pub mem_pressure_level: u8,
    pub host_virtualization_enabled_avail: u8,
    pub cpu_total_usage_pct_avail: u8,
    pub cpu_user_usage_pct_avail: u8,
    pub cpu_kernel_usage_pct_avail: u8,
    pub cpu_current_frequency_mhz_avail: u8,
    pub cpu_base_frequency_mhz_avail: u8,
    pub cpu_max_frequency_mhz_avail: u8,
    pub cpu_l1_cache_bytes_avail: u8,
    pub cpu_l2_cache_bytes_avail: u8,
    pub cpu_l3_cache_bytes_avail: u8,
    pub cpu_temperature_celsius_avail: u8,
    pub cpu_power_watts_avail: u8,
    pub cpu_package_power_watts_avail: u8,
    pub cpu_system_power_watts_avail: u8,
    pub cpu_ane_power_watts_avail: u8,
    pub cpu_dram_power_watts_avail: u8,
    pub cpu_virtualization_enabled_avail: u8,
    pub cpu_thread_count_avail: u8,
    pub cpu_handle_or_fd_count_avail: u8,
    pub cpu_load_avg_1m_avail: u8,
    pub cpu_load_avg_5m_avail: u8,
    pub cpu_load_avg_15m_avail: u8,
    pub mem_active_bytes_avail: u8,
    pub mem_wired_bytes_avail: u8,
    pub mem_cached_bytes_avail: u8,
    pub mem_buffers_bytes_avail: u8,
    pub mem_compressed_bytes_avail: u8,
    pub mem_purgeable_bytes_avail: u8,
    pub mem_reclaimable_bytes_avail: u8,
    pub mem_committed_bytes_avail: u8,
    pub mem_commit_limit_bytes_avail: u8,
    pub mem_paged_pool_bytes_avail: u8,
    pub mem_non_paged_pool_bytes_avail: u8,
    pub mem_swap_used_pct_avail: u8,
    pub mem_pressure_pct_avail: u8,
    pub mem_speed_mts_avail: u8,
    pub mem_slots_used_avail: u8,
    pub mem_slots_total_avail: u8,
    pub mem_form_factor_avail: u8,
    pub mem_type_avail: u8,
    pub mem_cgroup_limit_bytes_avail: u8,
}

/// Per-logical-core CPU telemetry row.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct CseCpuCoreRow {
    pub usage_pct: f64,
    pub scaled_usage_pct: f64,
    pub frequency_mhz: f64,
    pub max_frequency_mhz: f64,
    pub name: CseStrRef,
    pub index: u32,
    pub core_tier: u8,
    pub usage_pct_avail: u8,
    pub scaled_usage_pct_avail: u8,
    pub frequency_mhz_avail: u8,
    pub max_frequency_mhz_avail: u8,
    pub _pad0: u8,
    pub _pad1: u8,
    pub _pad2: u8,
    pub _reserved: u32,
}

/// Per-disk storage telemetry row.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct CseDiskRow {
    pub total_bytes: u64,
    pub available_bytes: u64,
    pub read_bytes_per_sec: f64,
    pub write_bytes_per_sec: f64,
    pub active_time_pct: f64,
    pub read_iops: f64,
    pub write_iops: f64,
    pub avg_latency_ms: f64,
    pub queue_depth: f64,
    pub id: CseStrRef,
    pub name: CseStrRef,
    pub model: CseStrRef,
    /// NUL-delimited (`\0`) list of mount points in UTF-8.
    pub mount_points: CseStrRef,
    pub file_system: CseStrRef,
    pub flags: u32,
    pub disk_type: u8,
    pub read_bytes_per_sec_avail: u8,
    pub write_bytes_per_sec_avail: u8,
    pub active_time_pct_avail: u8,
    pub read_iops_avail: u8,
    pub write_iops_avail: u8,
    pub avg_latency_ms_avail: u8,
    pub queue_depth_avail: u8,
    /// Formatted partition capacity in MiB (`0` when unset/unavailable; preserves 128-byte ABI v1.0 layout).
    pub formatted_mib: u32,
}

/// Per-network-adapter telemetry row.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct CseNetworkRow {
    pub mtu: u64,
    pub link_speed_rx_bps: u64,
    pub link_speed_tx_bps: u64,
    pub rx_bytes_per_sec: f64,
    pub tx_bytes_per_sec: f64,
    pub rx_total_bytes: u64,
    pub tx_total_bytes: u64,
    pub rx_packets_per_sec: f64,
    pub tx_packets_per_sec: f64,
    pub rx_errors: u64,
    pub tx_errors: u64,
    pub name: CseStrRef,
    pub description: CseStrRef,
    pub mac_address: CseStrRef,
    /// NUL-delimited (`\0`) list of IPv4 addresses in UTF-8.
    pub ipv4_addresses: CseStrRef,
    /// NUL-delimited (`\0`) list of IPv6 addresses in UTF-8.
    pub ipv6_addresses: CseStrRef,
    pub interface_type: u8,
    pub oper_state: u8,
    pub link_speed_rx_bps_avail: u8,
    pub link_speed_tx_bps_avail: u8,
    pub rx_bytes_per_sec_avail: u8,
    pub tx_bytes_per_sec_avail: u8,
    pub rx_packets_per_sec_avail: u8,
    pub tx_packets_per_sec_avail: u8,
}

/// Per-GPU adapter telemetry row.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct CseGpuRow {
    pub utilization_pct: f64,
    pub scaled_utilization_pct: f64,
    pub engine_3d_pct: f64,
    pub engine_copy_pct: f64,
    pub engine_video_decode_pct: f64,
    pub engine_video_encode_pct: f64,
    pub engine_compute_pct: f64,
    pub dedicated_memory_total_bytes: u64,
    pub dedicated_memory_used_bytes: u64,
    pub shared_memory_total_bytes: u64,
    pub shared_memory_used_bytes: u64,
    pub hardware_reserved_memory_bytes: u64,
    pub temperature_celsius: f64,
    pub power_watts: f64,
    pub core_clock_mhz: f64,
    pub memory_clock_mhz: f64,
    pub id: CseStrRef,
    pub name: CseStrRef,
    pub vendor: CseStrRef,
    pub driver_version: CseStrRef,
    pub driver_date: CseStrRef,
    pub graphics_api: CseStrRef,
    pub pci_bus_id: CseStrRef,
    /// NUL-delimited (`\0`) pairs of `engine_name\0usage_pct_f64` for dynamic per-engine charts.
    pub engines_encoded: CseStrRef,
    pub index: u32,
    pub core_count: u32,
    pub flags: u32,
    pub engines_count: u32,
    pub driver_version_avail: u8,
    pub driver_date_avail: u8,
    pub graphics_api_avail: u8,
    pub pci_bus_id_avail: u8,
    pub core_count_avail: u8,
    pub utilization_pct_avail: u8,
    pub scaled_utilization_pct_avail: u8,
    pub engine_3d_pct_avail: u8,
    pub engine_copy_pct_avail: u8,
    pub engine_video_decode_pct_avail: u8,
    pub engine_video_encode_pct_avail: u8,
    pub engine_compute_pct_avail: u8,
    pub dedicated_memory_total_bytes_avail: u8,
    pub dedicated_memory_used_bytes_avail: u8,
    pub shared_memory_total_bytes_avail: u8,
    pub shared_memory_used_bytes_avail: u8,
    pub hardware_reserved_memory_bytes_avail: u8,
    pub temperature_celsius_avail: u8,
    pub power_watts_avail: u8,
    pub core_clock_mhz_avail: u8,
    pub memory_clock_mhz_avail: u8,
    pub _pad0: u8,
    pub _pad1: u8,
    pub _pad2: u8,
}

/// Per-process telemetry row.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct CseProcessRow {
    pub start_time_ns: u64,
    pub cpu_pct: f64,
    pub cpu_raw_pct: f64,
    pub cpu_time_ms: u64,
    pub memory_working_bytes: u64,
    pub memory_rss_bytes: u64,
    pub memory_virtual_bytes: u64,
    pub disk_read_bytes_per_sec: f64,
    pub disk_write_bytes_per_sec: f64,
    pub net_rx_bytes_per_sec: f64,
    pub net_tx_bytes_per_sec: f64,
    pub gpu_pct: f64,
    pub gpu_memory_bytes: u64,
    pub energy_watts: f64,
    pub name: CseStrRef,
    pub display_name: CseStrRef,
    pub group_key: CseStrRef,
    pub exe_path: CseStrRef,
    pub command_line: CseStrRef,
    pub user: CseStrRef,
    pub session_id: CseStrRef,
    pub publisher: CseStrRef,
    pub gpu_engine: CseStrRef,
    pub pid: u32,
    pub parent_pid: u32,
    pub uid: u32,
    pub thread_count: u32,
    pub handle_or_fd_count: u32,
    pub priority_raw: i32,
    pub flags: u32,
    pub tier: u8,
    pub status: u8,
    pub arch: u8,
    pub cpu_pct_avail: u8,
    pub cpu_raw_pct_avail: u8,
    pub cpu_time_ms_avail: u8,
    pub memory_working_bytes_avail: u8,
    pub memory_rss_bytes_avail: u8,
    pub memory_virtual_bytes_avail: u8,
    pub disk_read_bytes_per_sec_avail: u8,
    pub disk_write_bytes_per_sec_avail: u8,
    pub net_rx_bytes_per_sec_avail: u8,
    pub net_tx_bytes_per_sec_avail: u8,
    pub gpu_pct_avail: u8,
    pub gpu_memory_bytes_avail: u8,
    pub gpu_engine_avail: u8,
    pub thread_count_avail: u8,
    pub handle_or_fd_count_avail: u8,
    pub priority_raw_avail: u8,
    pub efficiency_mode_avail: u8,
    pub is_elevated_avail: u8,
    pub energy_watts_avail: u8,
    pub _pad0: u8,
    pub _pad1: u8,
    pub _reserved: u32,
}

/// Configured login / startup application row.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct CseStartupAppRow {
    pub id: CseStrRef,
    pub name: CseStrRef,
    pub publisher: CseStrRef,
    pub command: CseStrRef,
    pub source: CseStrRef,
    pub impact: CseStrRef,
    pub flags: u32,
    pub impact_avail: u8,
    pub _pad0: u8,
    pub _pad1: u8,
    pub _pad2: u8,
}

/// Active logged-in user session row.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct CseUserSessionRow {
    pub cpu_pct: f64,
    pub memory_bytes: u64,
    pub disk_bytes_per_sec: f64,
    pub network_bytes_per_sec: f64,
    pub session_id: CseStrRef,
    pub username: CseStrRef,
    pub domain_or_host: CseStrRef,
    pub tty_or_station: CseStrRef,
    pub status: CseStrRef,
    pub uid: u32,
    pub process_count: u32,
    pub flags: u32,
    pub cpu_pct_avail: u8,
    pub memory_bytes_avail: u8,
    pub disk_bytes_per_sec_avail: u8,
    pub network_bytes_per_sec_avail: u8,
}

/// OS background service / launchd job / systemd unit row.
#[repr(C)]
#[derive(Debug, Clone, Copy, Default)]
pub struct CseServiceRow {
    pub name: CseStrRef,
    pub display_name: CseStrRef,
    pub description: CseStrRef,
    pub status: CseStrRef,
    pub startup_type: CseStrRef,
    pub domain: CseStrRef,
    pub group: CseStrRef,
    pub pid: u32,
    pub flags: u32,
}

// Compile-time ABI layout invariants (mirrored in CtrlShiftEsc.Managed.Tests).
const _: () = {
    assert!(CSE_SNAPSHOT_MAGIC == u32::from_le_bytes(*b"CSE1"));
    assert!(CSE_ABI_VERSION == ((CSE_ABI_VERSION_MAJOR << 16) | CSE_ABI_VERSION_MINOR));
    assert!(CSE_STR_NONE_OFFSET == u32::MAX);

    #[cfg(target_pointer_width = "64")]
    {
        assert!(size_of::<CseSnapshotBuffer>() == 24);
        assert!(align_of::<CseSnapshotBuffer>() == 8);
    }

    assert!(size_of::<CsePlatformCapabilities>() == 32);
    assert!(align_of::<CsePlatformCapabilities>() == 4);

    assert!(size_of::<CseSliceDesc>() == 16);
    assert!(align_of::<CseSliceDesc>() == 4);

    assert!(size_of::<CseStrRef>() == 8);
    assert!(align_of::<CseStrRef>() == 4);

    assert!(size_of::<CseSnapshotHeader>() == 256);
    assert!(align_of::<CseSnapshotHeader>() == 8);

    assert!(size_of::<CseSystemSummary>() == 512);
    assert!(align_of::<CseSystemSummary>() == 8);

    assert!(size_of::<CseCpuCoreRow>() == 56);
    assert!(align_of::<CseCpuCoreRow>() == 8);

    assert!(size_of::<CseDiskRow>() == 128);
    assert!(align_of::<CseDiskRow>() == 8);

    assert!(size_of::<CseNetworkRow>() == 136);
    assert!(align_of::<CseNetworkRow>() == 8);

    assert!(size_of::<CseGpuRow>() == 232);
    assert!(align_of::<CseGpuRow>() == 8);

    assert!(size_of::<CseProcessRow>() == 240);
    assert!(align_of::<CseProcessRow>() == 8);

    assert!(size_of::<CseStartupAppRow>() == 56);
    assert!(align_of::<CseStartupAppRow>() == 4);

    assert!(size_of::<CseUserSessionRow>() == 88);
    assert!(align_of::<CseUserSessionRow>() == 8);

    assert!(size_of::<CseServiceRow>() == 64);
    assert!(align_of::<CseServiceRow>() == 4);

    // Every arena section row stride MUST be an exact multiple of 8 bytes.
    assert!(size_of::<CseSnapshotHeader>().is_multiple_of(8));
    assert!(size_of::<CseSystemSummary>().is_multiple_of(8));
    assert!(size_of::<CseCpuCoreRow>().is_multiple_of(8));
    assert!(size_of::<CseDiskRow>().is_multiple_of(8));
    assert!(size_of::<CseNetworkRow>().is_multiple_of(8));
    assert!(size_of::<CseGpuRow>().is_multiple_of(8));
    assert!(size_of::<CseProcessRow>().is_multiple_of(8));
    assert!(size_of::<CseStartupAppRow>().is_multiple_of(8));
    assert!(size_of::<CseUserSessionRow>().is_multiple_of(8));
    assert!(size_of::<CseServiceRow>().is_multiple_of(8));
};
