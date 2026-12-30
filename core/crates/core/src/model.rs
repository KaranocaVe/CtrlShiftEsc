use bitflags::bitflags;
use serde::{Deserialize, Serialize};

use crate::actions::ProcessIdentity;

/// Current schema version of [`SystemSnapshot`].
pub const SNAPSHOT_SCHEMA_VERSION: u32 = 1;

/// Explicit availability status for every telemetry field.
///
/// Missing, unsupported, or permission-restricted metrics MUST NEVER be disguised
/// as `0` with `Available` status.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
#[repr(u8)]
pub enum MetricAvailability {
    #[default]
    Available = 0,
    Unsupported = 1,
    PermissionDenied = 2,
    TemporarilyUnavailable = 3,
    NotApplicable = 4,
    CollectionFailed = 5,
}

/// A telemetry measurement paired with its explicit [`MetricAvailability`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub struct MetricValue<T> {
    pub value: T,
    pub availability: MetricAvailability,
}

impl<T> MetricValue<T> {
    #[must_use]
    pub const fn available(value: T) -> Self {
        Self {
            value,
            availability: MetricAvailability::Available,
        }
    }

    #[must_use]
    pub fn unavailable(availability: MetricAvailability) -> Self
    where
        T: Default,
    {
        debug_assert!(
            availability != MetricAvailability::Available,
            "use MetricValue::available for available metrics"
        );
        Self {
            value: T::default(),
            availability,
        }
    }

    #[must_use]
    pub fn unsupported() -> Self
    where
        T: Default,
    {
        Self::unavailable(MetricAvailability::Unsupported)
    }

    #[must_use]
    pub fn permission_denied() -> Self
    where
        T: Default,
    {
        Self::unavailable(MetricAvailability::PermissionDenied)
    }

    #[must_use]
    pub fn temporarily_unavailable() -> Self
    where
        T: Default,
    {
        Self::unavailable(MetricAvailability::TemporarilyUnavailable)
    }

    #[must_use]
    pub fn not_applicable() -> Self
    where
        T: Default,
    {
        Self::unavailable(MetricAvailability::NotApplicable)
    }

    #[must_use]
    pub fn collection_failed() -> Self
    where
        T: Default,
    {
        Self::unavailable(MetricAvailability::CollectionFailed)
    }

    #[must_use]
    pub const fn is_available(&self) -> bool {
        matches!(self.availability, MetricAvailability::Available)
    }

    #[must_use]
    pub const fn as_option(&self) -> Option<&T> {
        if self.is_available() {
            Some(&self.value)
        } else {
            None
        }
    }

    #[must_use]
    pub const fn copied_value(&self) -> Option<T>
    where
        T: Copy,
    {
        if self.is_available() {
            Some(self.value)
        } else {
            None
        }
    }
}

/// Host operating system identifier.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
#[repr(u8)]
pub enum PlatformId {
    #[default]
    Unknown = 0,
    Windows = 1,
    MacOs = 2,
    Linux = 3,
}

/// CPU instruction set architecture identifier.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
#[repr(u8)]
pub enum ArchId {
    #[default]
    Unknown = 0,
    X86_64 = 1,
    Aarch64 = 2,
    X86 = 3,
}

impl ArchId {
    #[must_use]
    pub const fn current() -> Self {
        #[cfg(target_arch = "x86_64")]
        {
            Self::X86_64
        }
        #[cfg(target_arch = "aarch64")]
        {
            Self::Aarch64
        }
        #[cfg(target_arch = "x86")]
        {
            Self::X86
        }
        #[cfg(not(any(target_arch = "x86_64", target_arch = "aarch64", target_arch = "x86")))]
        {
            Self::Unknown
        }
    }
}

/// Effective privilege level of the running CtrlShiftEsc process.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
#[repr(u8)]
pub enum PrivilegeLevel {
    #[default]
    Standard = 0,
    Elevated = 1,
}

/// Service management backend available on the current host.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
#[repr(u8)]
pub enum ServicesBackendKind {
    #[default]
    None = 0,
    WindowsScm = 1,
    MacOsLaunchd = 2,
    LinuxSystemd = 3,
}

/// Explicit runtime capability matrix exposed to UI and FFI consumers so unavailable
/// features can be cleanly adapted rather than failing silently.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Default, Serialize, Deserialize)]
pub struct PlatformCapabilities {
    pub platform: PlatformId,
    pub arch: ArchId,
    pub privilege_level: PrivilegeLevel,
    pub cpu_per_core: bool,
    pub cpu_live_frequency: bool,
    pub cpu_cache_info: bool,
    pub cpu_temperature: bool,
    pub cpu_power: bool,
    pub memory_compressed: bool,
    pub memory_pressure: bool,
    pub memory_hardware_info: bool,
    pub disk_iops_latency: bool,
    pub gpu_utilization: bool,
    pub gpu_engines: bool,
    pub gpu_unified_memory: bool,
    pub gpu_temperature: bool,
    pub gpu_power: bool,
    pub process_gpu: bool,
    pub process_network: bool,
    pub process_threads: bool,
    pub process_handles: bool,
    pub process_priority: bool,
    pub process_affinity: bool,
    pub process_suspend_resume: bool,
    pub process_efficiency_mode: bool,
    pub startup_apps: bool,
    pub user_sessions: bool,
    pub services_backend: ServicesBackendKind,
}

bitflags! {
    /// Demand-driven sampling mask so collectors only query subsystems visible to the caller.
    #[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Serialize, Deserialize)]
    pub struct SamplingMask: u32 {
        const SYSTEM_SUMMARY  = 1 << 0;
        const CPU_CORES       = 1 << 1;
        const MEMORY          = 1 << 2;
        const DISKS           = 1 << 3;
        const NETWORKS        = 1 << 4;
        const GPUS            = 1 << 5;
        const PROCESSES       = 1 << 6;
        const PROCESS_DETAILS = 1 << 7;
        const STARTUP_APPS    = 1 << 8;
        const USERS           = 1 << 9;
        const SERVICES        = 1 << 10;
        const ALL             = Self::SYSTEM_SUMMARY.bits()
            | Self::CPU_CORES.bits()
            | Self::MEMORY.bits()
            | Self::DISKS.bits()
            | Self::NETWORKS.bits()
            | Self::GPUS.bits()
            | Self::PROCESSES.bits()
            | Self::PROCESS_DETAILS.bits()
            | Self::STARTUP_APPS.bits()
            | Self::USERS.bits()
            | Self::SERVICES.bits();
    }
}

/// Static and slow-changing host metadata.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct HostInfo {
    pub hostname: String,
    pub os_name: String,
    pub os_version: String,
    pub kernel_version: String,
    pub platform: PlatformId,
    pub arch: ArchId,
    pub privilege_level: PrivilegeLevel,
    pub boot_time_unix_secs: u64,
    pub uptime_secs: u64,
    pub cpu_model: String,
    pub physical_core_count: u32,
    pub logical_core_count: u32,
    pub total_memory_bytes: u64,
    pub is_virtual_machine: bool,
    pub virtualization_enabled: MetricValue<bool>,
    pub container_runtime: Option<String>,
}

/// Heterogeneous core tier (homogeneous CPUs use `Standard`; Apple Silicon / hybrid x86 use E/P/S).
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
#[repr(u8)]
pub enum CoreTier {
    #[default]
    Standard = 0,
    Efficiency = 1,
    Performance = 2,
    Super = 3,
}

/// Per-logical-core CPU telemetry.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct CpuCoreSnapshot {
    pub index: u32,
    pub name: String,
    pub tier: CoreTier,
    pub usage_pct: MetricValue<f64>,
    pub scaled_usage_pct: MetricValue<f64>,
    pub frequency_mhz: MetricValue<f64>,
    pub max_frequency_mhz: MetricValue<f64>,
}

/// System-wide CPU telemetry snapshot.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct CpuSnapshot {
    pub model_name: String,
    pub vendor_id: String,
    pub physical_cores: u32,
    pub logical_cores: u32,
    pub sockets: u32,
    pub total_usage_pct: MetricValue<f64>,
    pub user_usage_pct: MetricValue<f64>,
    pub kernel_usage_pct: MetricValue<f64>,
    pub current_frequency_mhz: MetricValue<f64>,
    pub base_frequency_mhz: MetricValue<f64>,
    pub max_frequency_mhz: MetricValue<f64>,
    pub l1_cache_bytes: MetricValue<u64>,
    pub l2_cache_bytes: MetricValue<u64>,
    pub l3_cache_bytes: MetricValue<u64>,
    pub temperature_celsius: MetricValue<f64>,
    pub power_watts: MetricValue<f64>,
    pub package_power_watts: MetricValue<f64>,
    pub system_power_watts: MetricValue<f64>,
    pub ane_power_watts: MetricValue<f64>,
    pub dram_power_watts: MetricValue<f64>,
    pub virtualization_enabled: MetricValue<bool>,
    pub process_count: u32,
    pub thread_count: MetricValue<u32>,
    pub handle_or_fd_count: MetricValue<u64>,
    pub uptime_secs: u64,
    pub load_avg_1m: MetricValue<f64>,
    pub load_avg_5m: MetricValue<f64>,
    pub load_avg_15m: MetricValue<f64>,
    pub cores: Vec<CpuCoreSnapshot>,
}

/// Discrete memory pressure severity.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
#[repr(u8)]
pub enum MemoryPressureLevel {
    #[default]
    Unknown = 0,
    Normal = 1,
    Warn = 2,
    Critical = 3,
}

/// Detailed physical, virtual, compressed, and kernel memory telemetry.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct MemorySnapshot {
    pub total_bytes: u64,
    pub used_bytes: u64,
    pub available_bytes: u64,
    pub free_bytes: u64,
    pub active_bytes: MetricValue<u64>,
    pub wired_bytes: MetricValue<u64>,
    pub cached_bytes: MetricValue<u64>,
    pub buffers_bytes: MetricValue<u64>,
    pub compressed_bytes: MetricValue<u64>,
    pub purgeable_bytes: MetricValue<u64>,
    pub reclaimable_bytes: MetricValue<u64>,
    pub committed_bytes: MetricValue<u64>,
    pub commit_limit_bytes: MetricValue<u64>,
    pub paged_pool_bytes: MetricValue<u64>,
    pub non_paged_pool_bytes: MetricValue<u64>,
    pub swap_total_bytes: u64,
    pub swap_used_bytes: u64,
    pub swap_used_pct: MetricValue<f64>,
    pub pressure_level: MemoryPressureLevel,
    pub pressure_pct: MetricValue<f64>,
    pub speed_mts: MetricValue<u32>,
    pub slots_used: MetricValue<u32>,
    pub slots_total: MetricValue<u32>,
    pub form_factor: MetricValue<String>,
    pub memory_type: MetricValue<String>,
    pub cgroup_limit_bytes: MetricValue<u64>,
}

/// Physical or logical storage device classification.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
#[repr(u8)]
pub enum DiskType {
    #[default]
    Unknown = 0,
    NvmeSsd = 1,
    Ssd = 2,
    Hdd = 3,
    Removable = 4,
    Network = 5,
    Virtual = 6,
    SataSsd = 7,
    SataHdd = 8,
    UsbRemovable = 9,
    UsbSsd = 10,
    UsbHdd = 11,
    SdCard = 12,
}

/// Disk capacity and live I/O telemetry.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct DiskSnapshot {
    pub id: String,
    pub name: String,
    pub model: String,
    pub mount_points: Vec<String>,
    pub file_system: String,
    pub disk_type: DiskType,
    pub is_system_disk: bool,
    pub is_removable: bool,
    pub total_bytes: u64,
    pub available_bytes: u64,
    pub formatted_bytes: MetricValue<u64>,
    pub has_page_file: MetricValue<bool>,
    pub read_bytes_per_sec: MetricValue<f64>,
    pub write_bytes_per_sec: MetricValue<f64>,
    pub active_time_pct: MetricValue<f64>,
    pub read_iops: MetricValue<f64>,
    pub write_iops: MetricValue<f64>,
    pub avg_latency_ms: MetricValue<f64>,
    pub queue_depth: MetricValue<f64>,
}

/// Network interface link medium classification.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
#[repr(u8)]
pub enum NetworkInterfaceType {
    #[default]
    Unknown = 0,
    Ethernet = 1,
    Wifi = 2,
    Loopback = 3,
    Virtual = 4,
    Cellular = 5,
    Bluetooth = 6,
}

/// Network adapter operational state.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
#[repr(u8)]
pub enum NetworkOperState {
    #[default]
    Unknown = 0,
    Up = 1,
    Down = 2,
    Dormant = 3,
    LowerLayerDown = 4,
}

/// Per-adapter network telemetry.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct NetworkSnapshot {
    pub name: String,
    pub description: String,
    pub interface_type: NetworkInterfaceType,
    pub oper_state: NetworkOperState,
    pub mac_address: String,
    pub ipv4_addresses: Vec<String>,
    pub ipv6_addresses: Vec<String>,
    pub mtu: u64,
    pub link_speed_rx_bps: MetricValue<u64>,
    pub link_speed_tx_bps: MetricValue<u64>,
    pub rx_bytes_per_sec: MetricValue<f64>,
    pub tx_bytes_per_sec: MetricValue<f64>,
    pub rx_total_bytes: u64,
    pub tx_total_bytes: u64,
    pub rx_packets_per_sec: MetricValue<f64>,
    pub tx_packets_per_sec: MetricValue<f64>,
    pub rx_errors: u64,
    pub tx_errors: u64,
}

/// Individual GPU hardware engine telemetry (3D, Copy, VideoDecode, VideoEncode, Compute).
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct GpuEngineSnapshot {
    pub name: String,
    pub usage_pct: MetricValue<f64>,
}

/// GPU adapter telemetry snapshot.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct GpuSnapshot {
    pub id: String,
    pub name: String,
    pub vendor: String,
    pub driver_version: MetricValue<String>,
    pub driver_date: MetricValue<String>,
    pub graphics_api: MetricValue<String>,
    pub pci_bus_id: MetricValue<String>,
    pub core_count: MetricValue<u32>,
    pub is_unified_memory: bool,
    pub is_sleeping_d3: bool,
    pub utilization_pct: MetricValue<f64>,
    pub scaled_utilization_pct: MetricValue<f64>,
    pub engine_3d_pct: MetricValue<f64>,
    pub engine_copy_pct: MetricValue<f64>,
    pub engine_video_decode_pct: MetricValue<f64>,
    pub engine_video_encode_pct: MetricValue<f64>,
    pub engine_compute_pct: MetricValue<f64>,
    pub engines: Vec<GpuEngineSnapshot>,
    pub dedicated_memory_total_bytes: MetricValue<u64>,
    pub dedicated_memory_used_bytes: MetricValue<u64>,
    pub shared_memory_total_bytes: MetricValue<u64>,
    pub shared_memory_used_bytes: MetricValue<u64>,
    pub hardware_reserved_memory_bytes: MetricValue<u64>,
    pub temperature_celsius: MetricValue<f64>,
    pub power_watts: MetricValue<f64>,
    pub core_clock_mhz: MetricValue<f64>,
    pub memory_clock_mhz: MetricValue<f64>,
}

/// 3-tier Task Manager process classification.
#[derive(
    Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Hash, Default, Serialize, Deserialize,
)]
#[repr(u8)]
pub enum ProcessTier {
    App = 0,
    #[default]
    Background = 1,
    System = 2,
}

/// Normalized OS process execution state.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
#[repr(u8)]
pub enum ProcessStatus {
    #[default]
    Unknown = 0,
    Running = 1,
    Sleeping = 2,
    Idle = 3,
    Stopped = 4,
    Zombie = 5,
    Dead = 6,
    Suspended = 7,
}

/// Per-process telemetry snapshot.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct ProcessSnapshot {
    pub identity: ProcessIdentity,
    pub parent_pid: Option<u32>,
    pub name: String,
    pub display_name: String,
    pub group_key: String,
    pub exe_path: Option<String>,
    pub command_line: Option<String>,
    pub user: Option<String>,
    pub uid: Option<u32>,
    pub session_id: Option<String>,
    pub tier: ProcessTier,
    pub status: ProcessStatus,
    /// CPU utilization normalized to 0..=100% of total machine capacity (Win11 24H2/25H2 formula).
    pub cpu_pct: MetricValue<f64>,
    /// Unnormalized per-core CPU utilization (0..=N*100%) for Activity Monitor / htop parity.
    pub cpu_raw_pct: MetricValue<f64>,
    /// Cumulative process CPU time (user + kernel) in milliseconds.
    pub cpu_time_ms: MetricValue<u64>,
    /// Primary Task Manager / Activity Monitor memory column (macOS `ri_phys_footprint`,
    /// Windows private working set, Linux RSS/PSS).
    pub memory_working_bytes: MetricValue<u64>,
    pub memory_rss_bytes: MetricValue<u64>,
    pub memory_virtual_bytes: MetricValue<u64>,
    pub disk_read_bytes_per_sec: MetricValue<f64>,
    pub disk_write_bytes_per_sec: MetricValue<f64>,
    pub net_rx_bytes_per_sec: MetricValue<f64>,
    pub net_tx_bytes_per_sec: MetricValue<f64>,
    pub gpu_pct: MetricValue<f64>,
    pub gpu_memory_bytes: MetricValue<u64>,
    pub gpu_engine: MetricValue<String>,
    pub thread_count: MetricValue<u32>,
    pub handle_or_fd_count: MetricValue<u32>,
    pub priority_raw: MetricValue<i32>,
    pub efficiency_mode: MetricValue<bool>,
    pub is_elevated: MetricValue<bool>,
    /// Windows UAC virtualization status (0 = Not allowed, 1 = Disabled, 2 = Enabled).
    pub uac_virtualization: MetricValue<u8>,
    pub arch: ArchId,
    pub publisher: Option<String>,
    pub energy_watts: MetricValue<f64>,
}

/// Configured login/startup application entry.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct StartupAppInfo {
    pub id: String,
    pub name: String,
    pub publisher: Option<String>,
    pub command: String,
    pub source: String,
    pub enabled: bool,
    pub can_toggle: bool,
    pub impact: MetricValue<String>,
}

/// Active logged-in user session with aggregated resource usage.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct UserSessionInfo {
    pub session_id: String,
    pub username: String,
    pub domain_or_host: Option<String>,
    pub uid: Option<u32>,
    pub tty_or_station: Option<String>,
    pub status: String,
    pub process_count: u32,
    pub cpu_pct: MetricValue<f64>,
    pub memory_bytes: MetricValue<u64>,
    pub disk_bytes_per_sec: MetricValue<f64>,
    pub network_bytes_per_sec: MetricValue<f64>,
}

/// OS background service / launchd job / systemd unit entry.
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct ServiceInfo {
    pub name: String,
    pub display_name: String,
    pub description: Option<String>,
    pub pid: Option<u32>,
    pub status: String,
    pub startup_type: String,
    pub domain: String,
    pub is_read_only: bool,
    pub can_start: bool,
    pub can_stop: bool,
    pub can_restart: bool,
    pub group: Option<String>,
}

/// Complete telemetry snapshot produced by [`crate::engine::CoreEngine`].
#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct SystemSnapshot {
    pub schema_version: u32,
    pub sequence: u64,
    pub timestamp_unix_ms: u64,
    pub monotonic_ns: u64,
    pub elapsed_ms: u64,
    pub gap_detected: bool,
    pub capabilities: PlatformCapabilities,
    pub host: HostInfo,
    pub cpu: CpuSnapshot,
    pub memory: MemorySnapshot,
    pub disks: Vec<DiskSnapshot>,
    pub networks: Vec<NetworkSnapshot>,
    pub gpus: Vec<GpuSnapshot>,
    pub processes: Vec<ProcessSnapshot>,
    pub startup_apps: Vec<StartupAppInfo>,
    pub users: Vec<UserSessionInfo>,
    pub services: Vec<ServiceInfo>,
}

/// Normalizes a raw `0..=N*100%` process CPU percentage into the Windows 11 24H2/25H2
/// `0..=100%` total-machine-capacity scale.
#[must_use]
pub fn normalize_cpu_pct(raw_cpu_pct: f64, logical_cores: u32) -> f64 {
    if !raw_cpu_pct.is_finite() || raw_cpu_pct <= 0.0 {
        return 0.0;
    }
    let divisor = f64::from(logical_cores.max(1));
    (raw_cpu_pct / divisor).clamp(0.0, 100.0)
}
