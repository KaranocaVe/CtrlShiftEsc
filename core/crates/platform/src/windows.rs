use std::collections::{BTreeMap, HashMap, HashSet};
use std::ffi::OsString;
use std::mem::{MaybeUninit, offset_of, size_of};
use std::net::{Ipv4Addr, Ipv6Addr};
use std::os::windows::ffi::{OsStrExt as _, OsStringExt as _};
use std::path::Path;

use ctrlshiftesc_core::{
    ArchId, CoreError, CoreTier, CpuCoreSnapshot, CpuSnapshot, DEFAULT_SLEEP_JUMP_THRESHOLD_NS,
    DiskSnapshot, DiskType, GpuEngineSnapshot, GpuSnapshot, HostInfo, MemoryPressureLevel,
    MemorySnapshot, MetricValue, NetworkInterfaceType, NetworkOperState, NetworkSnapshot,
    PlatformCapabilities, PlatformId, PlatformProvider, PriorityLevel, PrivilegeLevel,
    ProcessAction, ProcessIdentity, ProcessSnapshot, ProcessStatus, ProcessTier, SampleContext,
    SamplingMask, ServiceAction, ServiceInfo, ServicesBackendKind, StartupAction, StartupAppInfo,
    SystemSnapshot, UserSessionInfo, normalize_cpu_pct, safe_counter_delta, safe_counter_rate,
};
use nvml_wrapper::Nvml;
use nvml_wrapper::enum_wrappers::device::{Clock, TemperatureSensor};
use sysinfo::System;
use windows::Wdk::System::SystemInformation::{
    NtQuerySystemInformation, SYSTEM_INFORMATION_CLASS, SystemProcessInformation,
};
use windows::Win32::Foundation::{
    CloseHandle, ERROR_BUFFER_OVERFLOW, ERROR_INSUFFICIENT_BUFFER, ERROR_INVALID_PARAMETER,
    ERROR_MORE_DATA, ERROR_SUCCESS, FILETIME, GetLastError, HANDLE, HWND, LPARAM, LUID,
    UNICODE_STRING, WPARAM,
};
use windows::Win32::Globalization::GetUserDefaultUILanguage;
use windows::Win32::Graphics::Dwm::{DWMWA_CLOAKED, DwmGetWindowAttribute};
use windows::Win32::Graphics::Dxgi::{
    CreateDXGIFactory1, DXGI_MEMORY_SEGMENT_GROUP_LOCAL, DXGI_MEMORY_SEGMENT_GROUP_NON_LOCAL,
    DXGI_QUERY_VIDEO_MEMORY_INFO, IDXGIAdapter3, IDXGIDevice, IDXGIFactory6,
};
use windows::Win32::NetworkManagement::IpHelper::{
    GAA_FLAG_INCLUDE_PREFIX, GetAdaptersAddresses, IF_TYPE_ETHERNET_CSMACD, IF_TYPE_IEEE80211,
    IF_TYPE_PROP_VIRTUAL, IF_TYPE_SOFTWARE_LOOPBACK, IF_TYPE_TUNNEL, IF_TYPE_WWANPP,
    IF_TYPE_WWANPP2, IP_ADAPTER_ADDRESSES_LH,
};
use windows::Win32::NetworkManagement::Ndis::{
    IfOperStatusDormant, IfOperStatusDown, IfOperStatusLowerLayerDown, IfOperStatusUp,
};
use windows::Win32::Networking::WinSock::{
    AF_INET, AF_INET6, AF_UNSPEC, SOCKADDR_IN, SOCKADDR_IN6,
};
use windows::Win32::Security::{
    AdjustTokenPrivileges, GetLengthSid, GetTokenInformation, LUID_AND_ATTRIBUTES,
    LookupAccountSidW, LookupPrivilegeValueW, PSID, SE_DEBUG_NAME, SE_PRIVILEGE_ENABLED,
    SID_NAME_USE, TOKEN_ADJUST_PRIVILEGES, TOKEN_ELEVATION, TOKEN_PRIVILEGES, TOKEN_QUERY,
    TOKEN_USER, TokenElevation, TokenUser, TokenVirtualizationAllowed, TokenVirtualizationEnabled,
};
use windows::Win32::Storage::FileSystem::{
    BusTypeFileBackedVirtual, BusTypeNvme, BusTypeVirtual, CreateFileW, FILE_FLAGS_AND_ATTRIBUTES,
    FILE_SHARE_READ, FILE_SHARE_WRITE, FILE_VER_GET_LOCALISED, FILE_VER_GET_NEUTRAL,
    GetFileVersionInfoExW, GetFileVersionInfoSizeExW, OPEN_EXISTING, QueryDosDeviceW,
    STORAGE_BUS_TYPE, VerQueryValueW,
};
use windows::Win32::Storage::Packaging::Appx::{GetPackageFullName, GetPackagePathByFullName};
use windows::Win32::System::Environment::ExpandEnvironmentStringsW;
use windows::Win32::System::IO::DeviceIoControl;
use windows::Win32::System::Ioctl::{
    DEVICE_SEEK_PENALTY_DESCRIPTOR, GET_LENGTH_INFORMATION, IOCTL_DISK_GET_LENGTH_INFO,
    IOCTL_STORAGE_QUERY_PROPERTY, PropertyStandardQuery, STORAGE_DEVICE_DESCRIPTOR,
    STORAGE_PROPERTY_QUERY, StorageDeviceProperty, StorageDeviceSeekPenaltyProperty,
};
use windows::Win32::System::Performance::{
    PDH_FMT_COUNTERVALUE, PDH_FMT_COUNTERVALUE_ITEM_W, PDH_FMT_DOUBLE, PDH_HCOUNTER, PDH_HQUERY,
    PDH_MORE_DATA, PdhAddEnglishCounterW, PdhCloseQuery, PdhCollectQueryData,
    PdhGetFormattedCounterArrayW, PdhGetFormattedCounterValue, PdhOpenQueryW,
};
use windows::Win32::System::ProcessStatus::{K32GetPerformanceInfo, PERFORMANCE_INFORMATION};
use windows::Win32::System::Registry::{
    HKEY, HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_READ, KEY_SET_VALUE, REG_BINARY,
    REG_OPTION_NON_VOLATILE, RegCloseKey, RegCreateKeyExW, RegEnumValueW, RegOpenKeyExW,
    RegQueryValueExW, RegSetValueExW,
};
use windows::Win32::System::RemoteDesktop::{
    ProcessIdToSessionId, WTS_CONNECTSTATE_CLASS, WTS_CURRENT_SERVER_HANDLE, WTS_PROCESS_INFOW,
    WTS_SESSION_INFOW, WTSActive, WTSConnectQuery, WTSConnected, WTSDisconnected, WTSDomainName,
    WTSDown, WTSEnumerateProcessesW, WTSEnumerateSessionsW, WTSFreeMemory, WTSIdle, WTSInit,
    WTSListen, WTSQuerySessionInformationW, WTSReset, WTSShadow, WTSUserName,
};
use windows::Win32::System::Services::{
    CloseServiceHandle, ControlService, ENUM_SERVICE_STATUS_PROCESSW, ENUM_SERVICE_TYPE,
    EnumServicesStatusExW, OpenSCManagerW, OpenServiceW, QUERY_SERVICE_CONFIGW,
    QueryServiceConfig2W, QueryServiceConfigW, QueryServiceStatus, SC_ENUM_PROCESS_INFO, SC_HANDLE,
    SC_MANAGER_CONNECT, SC_MANAGER_ENUMERATE_SERVICE, SERVICE_CONFIG_DESCRIPTION,
    SERVICE_CONTROL_STOP, SERVICE_DESCRIPTIONW, SERVICE_PAUSE_CONTINUE, SERVICE_PAUSED,
    SERVICE_QUERY_CONFIG, SERVICE_QUERY_STATUS, SERVICE_RUNNING, SERVICE_START,
    SERVICE_START_PENDING, SERVICE_STATE_ALL, SERVICE_STATUS, SERVICE_STOP, SERVICE_STOP_PENDING,
    SERVICE_STOPPED, SERVICE_WIN32, StartServiceW,
};
use windows::Win32::System::SystemInformation::{
    GetLogicalProcessorInformationEx, GetSystemFirmwareTable, GetSystemWindowsDirectoryW,
    IMAGE_FILE_MACHINE, IMAGE_FILE_MACHINE_AMD64, IMAGE_FILE_MACHINE_ARM64,
    IMAGE_FILE_MACHINE_I386, IMAGE_FILE_MACHINE_UNKNOWN, RSMB, RelationAll,
    SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX,
};
use windows::Win32::System::Threading::{
    ABOVE_NORMAL_PRIORITY_CLASS, BELOW_NORMAL_PRIORITY_CLASS, GetCurrentProcess, GetPriorityClass,
    GetProcessHandleCount, GetProcessInformation, GetProcessTimes, GetSystemTimes,
    HIGH_PRIORITY_CLASS, IDLE_PRIORITY_CLASS, IsProcessorFeaturePresent, IsWow64Process2,
    NORMAL_PRIORITY_CLASS, OpenProcess, OpenProcessToken, PF_VIRT_FIRMWARE_ENABLED,
    PROCESS_NAME_WIN32, PROCESS_POWER_THROTTLING_CURRENT_VERSION,
    PROCESS_POWER_THROTTLING_EXECUTION_SPEED, PROCESS_POWER_THROTTLING_STATE,
    PROCESS_QUERY_INFORMATION, PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SET_INFORMATION,
    PROCESS_SUSPEND_RESUME, PROCESS_TERMINATE, ProcessPowerThrottling, QueryFullProcessImageNameW,
    REALTIME_PRIORITY_CLASS, SetPriorityClass, SetProcessAffinityMask, SetProcessInformation,
    TerminateProcess,
};
use windows::Win32::System::WindowsProgramming::SYSTEM_PROCESS_INFORMATION;
use windows::Win32::UI::Shell::SHLoadIndirectString;
use windows::Win32::UI::WindowsAndMessaging::{
    EnumChildWindows, EnumWindows, GW_OWNER, GWL_EXSTYLE, GetClassNameW, GetWindow,
    GetWindowLongPtrW, GetWindowTextLengthW, GetWindowThreadProcessId, IsWindowVisible,
    PostMessageW, WM_CLOSE, WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW,
};
use windows::core::{BOOL, Interface as _, PCWSTR, PWSTR};

use crate::common::{SysinfoBase, classify_interface_type, map_process_status};

#[link(name = "ntdll")]
unsafe extern "system" {
    fn NtSuspendProcess(process_handle: HANDLE) -> i32;
    fn NtResumeProcess(process_handle: HANDLE) -> i32;
}

const STATUS_INFO_LENGTH_MISMATCH: i32 = 0xC000_0004_u32 as i32;
const PE_VERSION_CACHE_MAX_ENTRIES: usize = 1024;
const SYSTEM_PAGEFILE_INFORMATION_CLASS: SYSTEM_INFORMATION_CLASS = SYSTEM_INFORMATION_CLASS(18);
const SYSTEM_PROCESS_ID_INFORMATION_CLASS: SYSTEM_INFORMATION_CLASS = SYSTEM_INFORMATION_CLASS(88);
const THREAD_STATE_WAITING: u32 = 5;
const WAIT_REASON_SUSPENDED: u32 = 5;

/// Exact Windows NT `SYSTEM_THREAD_INFORMATION` layout (WDK / `ntexapi.h`) trailing each
/// `SYSTEM_PROCESS_INFORMATION` record (`number_of_threads` entries).
#[repr(C)]
struct NtSystemThreadInformation {
    kernel_time: i64,
    user_time: i64,
    create_time: i64,
    wait_time: u32,
    #[cfg(target_pointer_width = "64")]
    _pad0: u32,
    start_address: usize,
    unique_process: HANDLE,
    unique_thread: HANDLE,
    priority: i32,
    base_priority: i32,
    context_switches: u32,
    thread_state: u32,
    wait_reason: u32,
    #[cfg(target_pointer_width = "64")]
    _pad1: u32,
}

#[cfg(target_pointer_width = "64")]
const _: () = {
    assert!(size_of::<NtSystemThreadInformation>() == 80);
};

#[repr(C)]
struct NtSystemProcessIdInformation {
    process_id: usize,
    image_name: UNICODE_STRING,
}

#[repr(C)]
struct NtSystemPageFileInformation {
    next_entry_offset: u32,
    total_size: u32,
    total_in_use: u32,
    peak_usage: u32,
    page_file_name: UNICODE_STRING,
}

/// Exact Windows NT `SYSTEM_PROCESS_INFORMATION` layout (WDK / `ntexapi.h`) with every reserved
/// region unpacked into typed fields. Verified at compile time against
/// `windows::Win32::System::WindowsProgramming::SYSTEM_PROCESS_INFORMATION`.
#[repr(C)]
struct NtSystemProcessInformation {
    next_entry_offset: u32,
    number_of_threads: u32,
    working_set_private_size: i64,
    hard_fault_count: u32,
    number_of_threads_high_watermark: u32,
    cycle_time: u64,
    create_time: i64,
    user_time: i64,
    kernel_time: i64,
    image_name: UNICODE_STRING,
    base_priority: i32,
    unique_process_id: HANDLE,
    inherited_from_unique_process_id: HANDLE,
    handle_count: u32,
    session_id: u32,
    unique_process_key: usize,
    peak_virtual_size: usize,
    virtual_size: usize,
    page_fault_count: u32,
    peak_working_set_size: usize,
    working_set_size: usize,
    quota_peak_paged_pool_usage: usize,
    quota_paged_pool_usage: usize,
    quota_peak_non_paged_pool_usage: usize,
    quota_non_paged_pool_usage: usize,
    pagefile_usage: usize,
    peak_pagefile_usage: usize,
    private_page_count: usize,
    read_operation_count: i64,
    write_operation_count: i64,
    other_operation_count: i64,
    read_transfer_count: i64,
    write_transfer_count: i64,
    other_transfer_count: i64,
}

const _: () = {
    assert!(size_of::<NtSystemProcessInformation>() == size_of::<SYSTEM_PROCESS_INFORMATION>());
    assert!(
        offset_of!(NtSystemProcessInformation, image_name)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, ImageName)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, base_priority)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, BasePriority)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, unique_process_id)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, UniqueProcessId)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, inherited_from_unique_process_id)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, Reserved2)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, handle_count)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, HandleCount)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, session_id)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, SessionId)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, virtual_size)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, VirtualSize)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, working_set_size)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, WorkingSetSize)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, private_page_count)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, PrivatePageCount)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, read_operation_count)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, Reserved7)
    );
};

#[derive(Debug, Clone)]
struct NtProcessRecord {
    pid: u32,
    parent_pid: Option<u32>,
    image_name: String,
    session_id: u32,
    thread_count: u32,
    handle_count: u32,
    base_priority: i32,
    is_suspended: bool,
    start_time_ns: u64,
    working_set_bytes: u64,
    private_working_set_bytes: u64,
    virtual_bytes: u64,
    total_cpu_100ns: u64,
    read_transfer_bytes: u64,
    write_transfer_bytes: u64,
}

#[derive(Debug, Clone, Copy)]
struct PrevProcCounters {
    total_cpu_100ns: u64,
    read_bytes: u64,
    write_bytes: u64,
}

#[derive(Debug, Clone, Default)]
struct PeVersionInfo {
    file_description: Option<String>,
    company_name: Option<String>,
}

#[derive(Debug, Clone)]
struct PhysicalDriveHardwareInfo {
    model: Option<String>,
    disk_type: DiskType,
    is_removable: bool,
    capacity_bytes: Option<u64>,
}

#[derive(Debug, Clone, Default)]
struct SmbiosMemoryInfo {
    speed_mts: Option<u32>,
    slots_used: Option<u32>,
    slots_total: Option<u32>,
    form_factor: Option<String>,
}

impl SmbiosMemoryInfo {
    fn has_any(&self) -> bool {
        self.speed_mts.is_some()
            || self.slots_used.is_some()
            || self.slots_total.is_some()
            || self.form_factor.is_some()
    }
}

#[derive(Debug, Clone, Copy, Default)]
struct CpuTopologyInfo {
    sockets: u32,
    physical_cores: u32,
    l1_bytes: u64,
    l2_bytes: u64,
    l3_bytes: u64,
}

#[derive(Debug, Default)]
struct PdhDiskValues {
    read_bps: f64,
    write_bps: f64,
    idle_pct: Option<f64>,
    disk_time_pct: Option<f64>,
    read_iops: f64,
    write_iops: f64,
    avg_latency_ms: f64,
    queue_depth: f64,
}

#[derive(Debug, Default)]
struct PdhSample {
    cpu_perf_pct: Option<f64>,
    pagefile_pct: Option<f64>,
    mem_free_zero_bytes: Option<u64>,
    mem_modified_bytes: Option<u64>,
    mem_standby_core_bytes: Option<u64>,
    mem_standby_normal_bytes: Option<u64>,
    mem_standby_reserve_bytes: Option<u64>,
    disks: HashMap<String, PdhDiskValues>,
    /// Keyed by lowercase LUID string `0x........_0x........` -> engine name -> utilization %.
    gpu_engines_by_luid: HashMap<String, HashMap<String, f64>>,
    /// Per-PID GPU utilization % and dominant engine name.
    proc_gpu_util: HashMap<u32, (f64, String)>,
    /// Per-PID GPU local + shared memory bytes.
    proc_gpu_mem: HashMap<u32, u64>,
}

/// Single persistent Windows PDH query collecting CPU Turbo %, Pagefile %, 4-segment Memory lists,
/// PhysicalDisk I/O & `% Idle Time`, wildcard GPU Engine (per-adapter, per-engine, and per-PID in
/// one pass), and GPU Process Memory.
struct PdhCollector {
    query: PDH_HQUERY,
    c_cpu_perf: Option<PDH_HCOUNTER>,
    c_pagefile: Option<PDH_HCOUNTER>,
    c_mem_free_zero: Option<PDH_HCOUNTER>,
    c_mem_modified: Option<PDH_HCOUNTER>,
    c_mem_standby_core: Option<PDH_HCOUNTER>,
    c_mem_standby_normal: Option<PDH_HCOUNTER>,
    c_mem_standby_reserve: Option<PDH_HCOUNTER>,
    c_disk_read: Option<PDH_HCOUNTER>,
    c_disk_write: Option<PDH_HCOUNTER>,
    c_disk_idle: Option<PDH_HCOUNTER>,
    c_disk_active: Option<PDH_HCOUNTER>,
    c_disk_reads: Option<PDH_HCOUNTER>,
    c_disk_writes: Option<PDH_HCOUNTER>,
    c_disk_latency: Option<PDH_HCOUNTER>,
    c_disk_queue: Option<PDH_HCOUNTER>,
    c_gpu_engine: Option<PDH_HCOUNTER>,
    c_gpu_mem_local: Option<PDH_HCOUNTER>,
    c_gpu_mem_shared: Option<PDH_HCOUNTER>,
    primed: bool,
}

// SAFETY: PDH query handles are process-global Win32 handles accessed exclusively via `&mut self`.
unsafe impl Send for PdhCollector {}

impl PdhCollector {
    fn new() -> Option<Self> {
        let mut query = PDH_HQUERY::default();
        // SAFETY: PdhOpenQueryW initializes `query`.
        if unsafe { PdhOpenQueryW(PCWSTR::null(), 0, &raw mut query) } != 0 {
            return None;
        }

        let add = |path: &str| -> Option<PDH_HCOUNTER> {
            let wide = to_wide_null(path);
            let mut h = PDH_HCOUNTER::default();
            // SAFETY: query is valid and `wide` is NUL-terminated UTF-16.
            let status =
                unsafe { PdhAddEnglishCounterW(query, PCWSTR(wide.as_ptr()), 0, &raw mut h) };
            (status == 0).then_some(h)
        };

        let mut collector = Self {
            query,
            c_cpu_perf: add(r"\Processor Information(_Total)\% Processor Performance"),
            c_pagefile: add(r"\Paging File(_Total)\% Usage"),
            c_mem_free_zero: add(r"\Memory\Free & Zero Page List Bytes"),
            c_mem_modified: add(r"\Memory\Modified Page List Bytes"),
            c_mem_standby_core: add(r"\Memory\Standby Cache Core Bytes"),
            c_mem_standby_normal: add(r"\Memory\Standby Cache Normal Priority Bytes"),
            c_mem_standby_reserve: add(r"\Memory\Standby Cache Reserve Bytes"),
            c_disk_read: add(r"\PhysicalDisk(*)\Disk Read Bytes/sec"),
            c_disk_write: add(r"\PhysicalDisk(*)\Disk Write Bytes/sec"),
            c_disk_idle: add(r"\PhysicalDisk(*)\% Idle Time"),
            c_disk_active: add(r"\PhysicalDisk(*)\% Disk Time"),
            c_disk_reads: add(r"\PhysicalDisk(*)\Disk Reads/sec"),
            c_disk_writes: add(r"\PhysicalDisk(*)\Disk Writes/sec"),
            c_disk_latency: add(r"\PhysicalDisk(*)\Avg. Disk sec/Transfer"),
            c_disk_queue: add(r"\PhysicalDisk(*)\Current Disk Queue Length"),
            c_gpu_engine: add(r"\GPU Engine(*)\Utilization Percentage"),
            c_gpu_mem_local: add(r"\GPU Process Memory(*)\Local Usage"),
            c_gpu_mem_shared: add(r"\GPU Process Memory(*)\Shared Usage"),
            primed: false,
        };

        // Prime baseline PDH sample (rate counters require 2 collections).
        // SAFETY: query is valid.
        if unsafe { PdhCollectQueryData(collector.query) } == 0 {
            collector.primed = true;
        }
        Some(collector)
    }

    fn collect(&mut self) -> PdhSample {
        let mut sample = PdhSample::default();
        // SAFETY: query is valid.
        if unsafe { PdhCollectQueryData(self.query) } != 0 {
            return sample;
        }
        if !self.primed {
            self.primed = true;
            return sample;
        }

        sample.cpu_perf_pct = self.c_cpu_perf.and_then(pdh_read_scalar);
        sample.pagefile_pct = self.c_pagefile.and_then(pdh_read_scalar);
        sample.mem_free_zero_bytes = self.c_mem_free_zero.and_then(pdh_read_scalar_u64);
        sample.mem_modified_bytes = self.c_mem_modified.and_then(pdh_read_scalar_u64);
        sample.mem_standby_core_bytes = self.c_mem_standby_core.and_then(pdh_read_scalar_u64);
        sample.mem_standby_normal_bytes = self.c_mem_standby_normal.and_then(pdh_read_scalar_u64);
        sample.mem_standby_reserve_bytes = self.c_mem_standby_reserve.and_then(pdh_read_scalar_u64);

        let mut merge_disk = |counter: Option<PDH_HCOUNTER>, f: fn(&mut PdhDiskValues, f64)| {
            if let Some(c) = counter {
                for (inst, val) in pdh_read_array(c) {
                    if inst == "_Total" {
                        continue;
                    }
                    let entry = sample.disks.entry(inst).or_default();
                    f(entry, val);
                }
            }
        };
        merge_disk(self.c_disk_read, |d, v| d.read_bps = v.max(0.0));
        merge_disk(self.c_disk_write, |d, v| d.write_bps = v.max(0.0));
        merge_disk(self.c_disk_idle, |d, v| {
            d.idle_pct = Some(v.clamp(0.0, 100.0));
        });
        merge_disk(self.c_disk_active, |d, v| {
            d.disk_time_pct = Some(v.clamp(0.0, 100.0));
        });
        merge_disk(self.c_disk_reads, |d, v| d.read_iops = v.max(0.0));
        merge_disk(self.c_disk_writes, |d, v| d.write_iops = v.max(0.0));
        merge_disk(self.c_disk_latency, |d, v| {
            d.avg_latency_ms = (v * 1000.0).max(0.0);
        });
        merge_disk(self.c_disk_queue, |d, v| d.queue_depth = v.max(0.0));

        // Single wildcard pass for GPU Engine -> adapter/engine rollup + per-PID GPU %.
        if let Some(c) = self.c_gpu_engine {
            let mut proc_engines: HashMap<u32, HashMap<String, f64>> = HashMap::new();
            for (inst, val) in pdh_read_array(c) {
                if !val.is_finite() || val < 0.0 {
                    continue;
                }
                let (pid_opt, luid_opt, eng_opt) = parse_gpu_engine_instance(&inst);
                let eng = eng_opt.unwrap_or_else(|| "Other".to_string());
                if let Some(luid) = luid_opt {
                    *sample
                        .gpu_engines_by_luid
                        .entry(luid)
                        .or_default()
                        .entry(eng.clone())
                        .or_insert(0.0) += val;
                }
                if let Some(pid) = pid_opt {
                    *proc_engines
                        .entry(pid)
                        .or_default()
                        .entry(eng)
                        .or_insert(0.0) += val;
                }
            }
            for (pid, eng_map) in proc_engines {
                let mut best_eng = String::new();
                let mut best_val = 0.0_f64;
                for (eng, val) in eng_map {
                    if val > best_val {
                        best_val = val;
                        best_eng = eng;
                    }
                }
                if best_val > 0.0 {
                    sample
                        .proc_gpu_util
                        .insert(pid, (best_val.clamp(0.0, 100.0), best_eng));
                }
            }
        }

        // Single wildcard pass for GPU Process Memory (Local + Shared).
        for counter in [self.c_gpu_mem_local, self.c_gpu_mem_shared]
            .into_iter()
            .flatten()
        {
            for (inst, val) in pdh_read_array(counter) {
                if val.is_finite()
                    && val > 0.0
                    && let Some(pid) = parse_pid_from_gpu_instance(&inst)
                {
                    *sample.proc_gpu_mem.entry(pid).or_insert(0) += val as u64;
                }
            }
        }

        sample
    }
}

impl Drop for PdhCollector {
    fn drop(&mut self) {
        // SAFETY: query was opened by PdhOpenQueryW and is closed once on Drop.
        unsafe {
            let _ = PdhCloseQuery(self.query);
        }
    }
}

/// Native Windows telemetry & control provider.
pub struct WindowsProvider {
    base: SysinfoBase,
    pdh: Option<PdhCollector>,
    nvml: Option<Nvml>,
    topology: CpuTopologyInfo,
    smbios_mem: SmbiosMemoryInfo,
    system_drive_root: String,
    dos_device_map: Vec<(String, String)>,
    privilege: PrivilegeLevel,
    is_virtual_machine: bool,
    virtualization_enabled: MetricValue<bool>,
    prev_sys_times: Option<(u64, u64, u64)>,
    prev_proc_counters: HashMap<(u32, u64), PrevProcCounters>,
    last_proc_monotonic_ns: Option<u64>,
    pe_version_cache: HashMap<String, PeVersionInfo>,
    appx_name_cache: HashMap<String, Option<String>>,
    sid_name_cache: HashMap<Vec<u8>, String>,
    disk_hw_cache: HashMap<u32, PhysicalDriveHardwareInfo>,
}

impl WindowsProvider {
    pub fn new() -> Result<Self, CoreError> {
        enable_debug_privilege();
        let base = SysinfoBase::new()?;
        let pdh = PdhCollector::new();
        let nvml = Nvml::init().ok();
        let topology = query_cpu_topology();
        let smbios_mem = query_smbios_memory_info();
        let system_drive_root = query_system_drive_root();
        let dos_device_map = build_dos_device_map();
        let privilege = detect_windows_privilege();
        let (is_virtual_machine, virtualization_enabled) = detect_windows_virtualization();
        let prev_sys_times = query_system_times();

        Ok(Self {
            base,
            pdh,
            nvml,
            topology,
            smbios_mem,
            system_drive_root,
            dos_device_map,
            privilege,
            is_virtual_machine,
            virtualization_enabled,
            prev_sys_times,
            prev_proc_counters: HashMap::new(),
            last_proc_monotonic_ns: None,
            pe_version_cache: HashMap::new(),
            appx_name_cache: HashMap::new(),
            sid_name_cache: HashMap::new(),
            disk_hw_cache: HashMap::new(),
        })
    }

    fn lookup_pe_version_info(&mut self, exe_path: &str) -> PeVersionInfo {
        let key = exe_path.to_ascii_lowercase();
        if let Some(cached) = self.pe_version_cache.get(&key) {
            return cached.clone();
        }
        let info = query_pe_version_info(exe_path);
        if self.pe_version_cache.len() >= PE_VERSION_CACHE_MAX_ENTRIES {
            self.pe_version_cache.clear();
        }
        self.pe_version_cache.insert(key, info.clone());
        info
    }

    fn lookup_physical_drive_hw(&mut self, drive_num: u32) -> PhysicalDriveHardwareInfo {
        if let Some(cached) = self.disk_hw_cache.get(&drive_num) {
            return cached.clone();
        }
        let info = query_physical_drive_hardware(drive_num);
        self.disk_hw_cache.insert(drive_num, info.clone());
        info
    }

    fn collect_cpu(
        &mut self,
        mask: SamplingMask,
        pdh: &PdhSample,
        perf: Option<&PERFORMANCE_INFORMATION>,
    ) -> CpuSnapshot {
        self.base.refresh_cpu();
        let logical_cores = self.base.logical_cores();
        let physical_cores = if self.topology.physical_cores > 0 {
            self.topology.physical_cores
        } else {
            self.base.physical_cores()
        };

        let first = self.base.system.cpus().first();
        let model_name = first
            .map(|c| c.brand().trim().to_string())
            .filter(|s| !s.is_empty())
            .unwrap_or_else(|| "Unknown CPU".to_string());
        let vendor_id = first
            .map(|c| c.vendor_id().trim().to_string())
            .unwrap_or_default();
        let base_mhz = first.map(|c| c.frequency() as f64).filter(|&f| f > 0.0);

        // Live Turbo MHz matching Task Manager: base_mhz * (% Processor Performance / 100).
        let current_mhz = match (base_mhz, pdh.cpu_perf_pct) {
            (Some(base), Some(perf_pct)) if perf_pct > 0.0 => {
                MetricValue::available(base * (perf_pct / 100.0))
            }
            (Some(base), _) => MetricValue::available(base),
            _ => MetricValue::unsupported(),
        };

        let mut cores = Vec::new();
        if mask.contains(SamplingMask::CPU_CORES) {
            for (idx, cpu) in self.base.system.cpus().iter().enumerate() {
                cores.push(CpuCoreSnapshot {
                    index: u32::try_from(idx).unwrap_or(0),
                    name: format!("CPU{idx}"),
                    tier: CoreTier::Standard,
                    usage_pct: MetricValue::available(f64::from(cpu.usage()).clamp(0.0, 100.0)),
                    scaled_usage_pct: MetricValue::unsupported(),
                    frequency_mhz: current_mhz,
                    max_frequency_mhz: base_mhz
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                });
            }
        }

        let (user_usage_pct, kernel_usage_pct) = if let Some(curr) = query_system_times() {
            let res = if let Some(prev) = self.prev_sys_times {
                let d_idle = curr.0.saturating_sub(prev.0);
                let d_kern_total = curr.1.saturating_sub(prev.1);
                let d_user = curr.2.saturating_sub(prev.2);
                let d_total = d_kern_total.saturating_add(d_user);
                if d_total > 0 {
                    let d_kern_busy = d_kern_total.saturating_sub(d_idle);
                    let u_pct = (d_user as f64 / d_total as f64 * 100.0).clamp(0.0, 100.0);
                    let k_pct = (d_kern_busy as f64 / d_total as f64 * 100.0).clamp(0.0, 100.0);
                    (MetricValue::available(u_pct), MetricValue::available(k_pct))
                } else {
                    (
                        MetricValue::temporarily_unavailable(),
                        MetricValue::temporarily_unavailable(),
                    )
                }
            } else {
                (
                    MetricValue::temporarily_unavailable(),
                    MetricValue::temporarily_unavailable(),
                )
            };
            self.prev_sys_times = Some(curr);
            res
        } else {
            (MetricValue::unsupported(), MetricValue::unsupported())
        };

        CpuSnapshot {
            model_name,
            vendor_id,
            physical_cores,
            logical_cores,
            sockets: self.topology.sockets.max(1),
            total_usage_pct: MetricValue::available(
                f64::from(self.base.system.global_cpu_usage()).clamp(0.0, 100.0),
            ),
            user_usage_pct,
            kernel_usage_pct,
            current_frequency_mhz: current_mhz,
            base_frequency_mhz: base_mhz
                .map_or_else(MetricValue::unsupported, MetricValue::available),
            max_frequency_mhz: MetricValue::unsupported(),
            l1_cache_bytes: if self.topology.l1_bytes > 0 {
                MetricValue::available(self.topology.l1_bytes)
            } else {
                MetricValue::unsupported()
            },
            l2_cache_bytes: if self.topology.l2_bytes > 0 {
                MetricValue::available(self.topology.l2_bytes)
            } else {
                MetricValue::unsupported()
            },
            l3_cache_bytes: if self.topology.l3_bytes > 0 {
                MetricValue::available(self.topology.l3_bytes)
            } else {
                MetricValue::unsupported()
            },
            temperature_celsius: MetricValue::unsupported(),
            power_watts: MetricValue::unsupported(),
            package_power_watts: MetricValue::unsupported(),
            system_power_watts: MetricValue::unsupported(),
            ane_power_watts: MetricValue::not_applicable(),
            dram_power_watts: MetricValue::unsupported(),
            virtualization_enabled: self.virtualization_enabled,
            process_count: perf.map_or(
                u32::try_from(self.base.system.processes().len()).unwrap_or(0),
                |p| p.ProcessCount,
            ),
            thread_count: perf.map_or_else(MetricValue::temporarily_unavailable, |p| {
                MetricValue::available(p.ThreadCount)
            }),
            handle_or_fd_count: perf.map_or_else(MetricValue::temporarily_unavailable, |p| {
                MetricValue::available(u64::from(p.HandleCount))
            }),
            uptime_secs: System::uptime().unwrap_or(0),
            load_avg_1m: MetricValue::not_applicable(),
            load_avg_5m: MetricValue::not_applicable(),
            load_avg_15m: MetricValue::not_applicable(),
            cores,
        }
    }

    fn collect_memory(
        &mut self,
        pdh: &PdhSample,
        perf: Option<&PERFORMANCE_INFORMATION>,
        compressed_bytes: Option<u64>,
    ) -> MemorySnapshot {
        self.base.refresh_memory();
        let total = self.base.system.total_memory();
        let avail = self.base.system.available_memory();

        // Windows GlobalMemoryStatusEx reports ullAvailPhys = Standby + Free + Zero (excluding
        // Modified). Subtracting Modified yields the true "In use" segment matching Win11 Task
        // Manager's 4-segment Memory Composition Bar: In use + Modified + Standby + Free == Total.
        let modified_opt = pdh.mem_modified_bytes;
        let used = total
            .saturating_sub(avail)
            .saturating_sub(modified_opt.unwrap_or(0));

        // Real Free & Zero Page List Bytes from PDH (never sysinfo.free_memory() which returns
        // ullAvailPhys = Standby + Free).
        let free_bytes = pdh.mem_free_zero_bytes.unwrap_or(0);

        let has_standby_pdh = pdh.mem_standby_core_bytes.is_some()
            || pdh.mem_standby_normal_bytes.is_some()
            || pdh.mem_standby_reserve_bytes.is_some();
        let cached_from_pdh = if has_standby_pdh {
            let standby = pdh
                .mem_standby_core_bytes
                .unwrap_or(0)
                .saturating_add(pdh.mem_standby_normal_bytes.unwrap_or(0))
                .saturating_add(pdh.mem_standby_reserve_bytes.unwrap_or(0));
            Some(standby.saturating_add(modified_opt.unwrap_or(0)))
        } else {
            None
        };

        let mut mem = MemorySnapshot {
            total_bytes: total,
            used_bytes: used,
            available_bytes: avail,
            free_bytes,
            active_bytes: MetricValue::unsupported(),
            wired_bytes: MetricValue::not_applicable(),
            cached_bytes: cached_from_pdh
                .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available),
            buffers_bytes: MetricValue::not_applicable(),
            compressed_bytes: compressed_bytes
                .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available),
            purgeable_bytes: modified_opt
                .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available),
            reclaimable_bytes: MetricValue::not_applicable(),
            committed_bytes: MetricValue::temporarily_unavailable(),
            commit_limit_bytes: MetricValue::temporarily_unavailable(),
            paged_pool_bytes: MetricValue::temporarily_unavailable(),
            non_paged_pool_bytes: MetricValue::temporarily_unavailable(),
            swap_total_bytes: self.base.system.total_swap(),
            swap_used_bytes: self.base.system.used_swap(),
            swap_used_pct: pdh
                .pagefile_pct
                .map_or_else(MetricValue::temporarily_unavailable, |pct| {
                    MetricValue::available(pct.clamp(0.0, 100.0))
                }),
            pressure_level: if total > 0 {
                let pct = used as f64 / total as f64 * 100.0;
                if pct >= 90.0 {
                    MemoryPressureLevel::Critical
                } else if pct >= 75.0 {
                    MemoryPressureLevel::Warn
                } else {
                    MemoryPressureLevel::Normal
                }
            } else {
                MemoryPressureLevel::Unknown
            },
            pressure_pct: if total > 0 {
                MetricValue::available((used as f64 / total as f64 * 100.0).clamp(0.0, 100.0))
            } else {
                MetricValue::temporarily_unavailable()
            },
            speed_mts: self
                .smbios_mem
                .speed_mts
                .map_or_else(MetricValue::unsupported, MetricValue::available),
            slots_used: self
                .smbios_mem
                .slots_used
                .map_or_else(MetricValue::unsupported, MetricValue::available),
            slots_total: self
                .smbios_mem
                .slots_total
                .map_or_else(MetricValue::unsupported, MetricValue::available),
            form_factor: self
                .smbios_mem
                .form_factor
                .clone()
                .map_or_else(MetricValue::unsupported, MetricValue::available),
            cgroup_limit_bytes: MetricValue::not_applicable(),
        };

        if let Some(p) = perf {
            let ps = p.PageSize as u64;
            let committed = (p.CommitTotal as u64).saturating_mul(ps);
            let commit_limit = (p.CommitLimit as u64).saturating_mul(ps);
            let sys_cache = (p.SystemCache as u64).saturating_mul(ps);
            let paged = (p.KernelPaged as u64).saturating_mul(ps);
            let non_paged = (p.KernelNonpaged as u64).saturating_mul(ps);

            mem.committed_bytes = MetricValue::available(committed);
            mem.commit_limit_bytes = MetricValue::available(commit_limit);
            if !mem.cached_bytes.is_available() {
                mem.cached_bytes = MetricValue::available(sys_cache);
            }
            mem.paged_pool_bytes = MetricValue::available(paged);
            mem.non_paged_pool_bytes = MetricValue::available(non_paged);

            // True pagefile capacity = CommitLimit - PhysicalTotal; true used via PDH % Usage.
            let phys_bytes = (p.PhysicalTotal as u64).saturating_mul(ps);
            let pagefile_total = commit_limit.saturating_sub(phys_bytes);
            if pagefile_total > 0 {
                mem.swap_total_bytes = pagefile_total;
                if let Some(pct) = pdh.pagefile_pct {
                    mem.swap_used_bytes =
                        ((pagefile_total as f64) * (pct.clamp(0.0, 100.0) / 100.0)) as u64;
                }
            }
        }

        mem
    }

    fn collect_disks(&mut self, pdh: &PdhSample) -> Vec<DiskSnapshot> {
        self.base.refresh_disks();
        let volumes = self.base.collect_volume_disks();

        if pdh.disks.is_empty() {
            return volumes;
        }

        let pagefile_drives = query_pagefile_drives();
        let mut out = Vec::with_capacity(pdh.disks.len());
        let mut sorted: Vec<(&String, &PdhDiskValues)> = pdh.disks.iter().collect();
        sorted.sort_by(|a, b| a.0.cmp(b.0));

        for (inst, d) in sorted {
            // PDH PhysicalDisk instance names look like "0 C: D:".
            let drive_token = inst.split_whitespace().next().unwrap_or(inst);
            let hw = drive_token
                .parse::<u32>()
                .ok()
                .map(|n| self.lookup_physical_drive_hw(n));

            let letters: Vec<String> = inst
                .split_whitespace()
                .skip(1)
                .map(|s| format!("{s}\\"))
                .collect();
            let matching: Vec<&DiskSnapshot> = volumes
                .iter()
                .filter(|v| {
                    v.mount_points
                        .iter()
                        .any(|m| letters.iter().any(|l| m.eq_ignore_ascii_case(l)))
                })
                .collect();

            let formatted_total: u64 = matching.iter().map(|v| v.total_bytes).sum();
            let total_bytes = hw
                .as_ref()
                .and_then(|h| h.capacity_bytes)
                .filter(|&c| c > 0)
                .unwrap_or(formatted_total);
            let formatted_bytes = if formatted_total > 0 {
                MetricValue::available(formatted_total)
            } else if total_bytes > 0 {
                MetricValue::available(total_bytes)
            } else {
                MetricValue::unsupported()
            };
            let available_bytes = matching.iter().map(|v| v.available_bytes).sum();
            let is_system = letters
                .iter()
                .any(|l| l.eq_ignore_ascii_case(&self.system_drive_root));
            let has_page_file = if let Some(ref pf_drives) = pagefile_drives {
                MetricValue::available(
                    letters
                        .iter()
                        .any(|l| pf_drives.iter().any(|pf| pf.eq_ignore_ascii_case(l))),
                )
            } else {
                MetricValue::unsupported()
            };
            let fallback_type = matching.first().map_or(DiskType::Unknown, |v| v.disk_type);
            let disk_type = match hw.as_ref() {
                Some(h) if h.disk_type != DiskType::Unknown => h.disk_type,
                _ => fallback_type,
            };
            let is_removable =
                hw.as_ref().is_some_and(|h| h.is_removable) || disk_type == DiskType::Removable;
            let model = hw.and_then(|h| h.model).unwrap_or_default();
            let fs_name = matching
                .first()
                .map(|v| v.file_system.clone())
                .unwrap_or_default();

            // Prefer `100 - % Idle Time` to match native Task Manager and avoid `% Disk Time`
            // 100% warmup spikes.
            let active_time_pct = match (d.idle_pct, d.disk_time_pct) {
                (Some(idle), _) => MetricValue::available((100.0 - idle).clamp(0.0, 100.0)),
                (None, Some(busy)) => MetricValue::available(busy.clamp(0.0, 100.0)),
                (None, None) => MetricValue::temporarily_unavailable(),
            };

            out.push(DiskSnapshot {
                id: inst.clone(),
                name: format!("Disk {drive_token}"),
                model,
                mount_points: letters,
                file_system: fs_name,
                disk_type,
                is_system_disk: is_system,
                is_removable,
                total_bytes,
                available_bytes,
                formatted_bytes,
                has_page_file,
                read_bytes_per_sec: MetricValue::available(d.read_bps),
                write_bytes_per_sec: MetricValue::available(d.write_bps),
                active_time_pct,
                read_iops: MetricValue::available(d.read_iops),
                write_iops: MetricValue::available(d.write_iops),
                avg_latency_ms: MetricValue::available(d.avg_latency_ms),
                queue_depth: MetricValue::available(d.queue_depth),
            });
        }

        out
    }

    fn collect_windows_networks(&mut self, ctx: &SampleContext) -> Vec<NetworkSnapshot> {
        let mut nets = self.base.collect_networks(ctx);
        let adapters = query_windows_adapter_addresses();
        if adapters.is_empty() {
            return nets;
        }

        let mut by_friendly: HashMap<String, usize> = HashMap::with_capacity(adapters.len());
        let mut by_mac: HashMap<String, usize> = HashMap::new();
        for (idx, adp) in adapters.iter().enumerate() {
            if !adp.friendly_name.is_empty() {
                by_friendly.insert(adp.friendly_name.to_ascii_lowercase(), idx);
            }
            if !adp.mac_address.is_empty() {
                by_mac.entry(adp.mac_address.clone()).or_insert(idx);
            }
        }

        for net in &mut nets {
            let matched = by_friendly
                .get(&net.name.to_ascii_lowercase())
                .copied()
                .or_else(|| {
                    (!net.mac_address.is_empty())
                        .then(|| by_mac.get(&net.mac_address.to_ascii_lowercase()).copied())
                        .flatten()
                });

            if let Some(adp) = matched.and_then(|idx| adapters.get(idx)) {
                if !adp.description.is_empty() {
                    net.description = adp.description.clone();
                }
                net.interface_type = adp.interface_type;
                net.oper_state = adp.oper_state;
                if adp.link_speed_rx_bps.is_available() {
                    net.link_speed_rx_bps = adp.link_speed_rx_bps;
                }
                if adp.link_speed_tx_bps.is_available() {
                    net.link_speed_tx_bps = adp.link_speed_tx_bps;
                }
                if !adp.mac_address.is_empty() {
                    net.mac_address = adp.mac_address.clone();
                }
                if !adp.ipv4_addresses.is_empty() {
                    net.ipv4_addresses = adp.ipv4_addresses.clone();
                }
                if !adp.ipv6_addresses.is_empty() {
                    net.ipv6_addresses = adp.ipv6_addresses.clone();
                }
                if adp.mtu > 0 {
                    net.mtu = adp.mtu;
                }
            }
        }

        nets
    }

    fn collect_gpus(&self, pdh: &PdhSample) -> Vec<GpuSnapshot> {
        let mut gpus = Vec::new();
        // SAFETY: CreateDXGIFactory1 initializes a DXGI factory COM object.
        let Ok(factory) = (unsafe { CreateDXGIFactory1::<IDXGIFactory6>() }) else {
            return gpus;
        };

        struct NvmlTelemetry {
            temp_c: Option<f64>,
            power_w: Option<f64>,
            gfx_mhz: Option<f64>,
            mem_mhz: Option<f64>,
        }
        let mut nvml_by_name: HashMap<String, NvmlTelemetry> = HashMap::new();
        if let Some(nvml) = &self.nvml
            && let Ok(cnt) = nvml.device_count()
        {
            for i in 0..cnt {
                if let Ok(dev) = nvml.device_by_index(i)
                    && let Ok(name) = dev.name()
                {
                    let temp = dev.temperature(TemperatureSensor::Gpu).ok().map(f64::from);
                    let power = dev.power_usage().ok().map(|mw| f64::from(mw) / 1000.0);
                    let gfx = dev.clock_info(Clock::Graphics).ok().map(f64::from);
                    let mem = dev.clock_info(Clock::Memory).ok().map(f64::from);
                    nvml_by_name.insert(
                        name.to_ascii_lowercase(),
                        NvmlTelemetry {
                            temp_c: temp,
                            power_w: power,
                            gfx_mhz: gfx,
                            mem_mhz: mem,
                        },
                    );
                }
            }
        }

        let mut idx = 0_u32;
        loop {
            // SAFETY: EnumAdapters1 returns DXGI_ERROR_NOT_FOUND when done.
            let Ok(adapter1) = (unsafe { factory.EnumAdapters1(idx) }) else {
                break;
            };
            idx += 1;

            let Ok(desc) = (unsafe { adapter1.GetDesc1() }) else {
                continue;
            };
            // Skip Microsoft Basic Render Driver (software adapter).
            if (desc.Flags & 2) != 0 {
                continue;
            }
            let name = utf16_slice_to_string(&desc.Description);
            let vendor = match desc.VendorId {
                0x10DE => "NVIDIA",
                0x1002 | 0x1022 => "AMD",
                0x8086 => "Intel",
                0x5143 => "Qualcomm",
                _ => "Unknown",
            }
            .to_string();

            // Query UMD driver version packed in a 64-bit LARGE_INTEGER (a.b.c.d).
            // SAFETY: CheckInterfaceSupport queries UMD driver version for IDXGIDevice.
            let driver_version = match unsafe { adapter1.CheckInterfaceSupport(&IDXGIDevice::IID) }
            {
                Ok(raw_ver) if raw_ver != 0 => {
                    let v = raw_ver as u64;
                    MetricValue::available(format!(
                        "{}.{}.{}.{}",
                        (v >> 48) & 0xFFFF,
                        (v >> 32) & 0xFFFF,
                        (v >> 16) & 0xFFFF,
                        v & 0xFFFF
                    ))
                }
                _ => MetricValue::unsupported(),
            };

            let luid_key = format_luid(desc.AdapterLuid);
            let mut local_used = MetricValue::unsupported();
            let mut shared_used = MetricValue::unsupported();

            if let Ok(adapter3) = adapter1.cast::<IDXGIAdapter3>() {
                let mut local_info = DXGI_QUERY_VIDEO_MEMORY_INFO::default();
                // SAFETY: QueryVideoMemoryInfo writes local segment usage.
                if unsafe {
                    adapter3.QueryVideoMemoryInfo(
                        0,
                        DXGI_MEMORY_SEGMENT_GROUP_LOCAL,
                        &raw mut local_info,
                    )
                }
                .is_ok()
                {
                    local_used = MetricValue::available(local_info.CurrentUsage);
                }

                let mut shared_info = DXGI_QUERY_VIDEO_MEMORY_INFO::default();
                // SAFETY: QueryVideoMemoryInfo writes non-local/shared segment usage.
                if unsafe {
                    adapter3.QueryVideoMemoryInfo(
                        0,
                        DXGI_MEMORY_SEGMENT_GROUP_NON_LOCAL,
                        &raw mut shared_info,
                    )
                }
                .is_ok()
                {
                    shared_used = MetricValue::available(shared_info.CurrentUsage);
                }
            }

            let mut eng_3d = MetricValue::unsupported();
            let mut eng_copy = MetricValue::unsupported();
            let mut eng_dec = MetricValue::unsupported();
            let mut eng_enc = MetricValue::unsupported();
            let mut eng_compute = MetricValue::unsupported();
            let mut engines = Vec::new();
            let mut overall = MetricValue::unsupported();

            if let Some(eng_map) = pdh.gpu_engines_by_luid.get(&luid_key) {
                let mut max_util = 0.0_f64;
                for (ename, &u) in eng_map {
                    let clamped = u.clamp(0.0, 100.0);
                    max_util = max_util.max(clamped);
                    engines.push(GpuEngineSnapshot {
                        name: ename.clone(),
                        usage_pct: MetricValue::available(clamped),
                    });
                    let lower = ename.to_ascii_lowercase();
                    if lower == "3d" {
                        eng_3d = MetricValue::available(clamped);
                    } else if lower.contains("copy") {
                        eng_copy = MetricValue::available(clamped);
                    } else if lower.contains("decode") {
                        eng_dec = MetricValue::available(clamped);
                    } else if lower.contains("encode") {
                        eng_enc = MetricValue::available(clamped);
                    } else if lower.contains("compute") {
                        eng_compute = MetricValue::available(clamped);
                    }
                }
                overall = MetricValue::available(max_util);
            }

            let nv = nvml_by_name.get(&name.to_ascii_lowercase());

            gpus.push(GpuSnapshot {
                id: luid_key,
                name,
                vendor,
                driver_version,
                pci_bus_id: MetricValue::unsupported(),
                core_count: MetricValue::unsupported(),
                is_unified_memory: desc.DedicatedVideoMemory == 0,
                is_sleeping_d3: false,
                utilization_pct: overall,
                scaled_utilization_pct: MetricValue::unsupported(),
                engine_3d_pct: eng_3d,
                engine_copy_pct: eng_copy,
                engine_video_decode_pct: eng_dec,
                engine_video_encode_pct: eng_enc,
                engine_compute_pct: eng_compute,
                engines,
                dedicated_memory_total_bytes: MetricValue::available(
                    desc.DedicatedVideoMemory as u64,
                ),
                dedicated_memory_used_bytes: local_used,
                shared_memory_total_bytes: MetricValue::available(desc.SharedSystemMemory as u64),
                shared_memory_used_bytes: shared_used,
                temperature_celsius: nv
                    .and_then(|v| v.temp_c)
                    .map_or_else(MetricValue::unsupported, MetricValue::available),
                power_watts: nv
                    .and_then(|v| v.power_w)
                    .map_or_else(MetricValue::unsupported, MetricValue::available),
                core_clock_mhz: nv
                    .and_then(|v| v.gfx_mhz)
                    .map_or_else(MetricValue::unsupported, MetricValue::available),
                memory_clock_mhz: nv
                    .and_then(|v| v.mem_mhz)
                    .map_or_else(MetricValue::unsupported, MetricValue::available),
            });
        }

        gpus
    }

    fn collect_processes(
        &mut self,
        mask: SamplingMask,
        ctx: &SampleContext,
        pdh: &PdhSample,
        nt_procs: Option<&[NtProcessRecord]>,
    ) -> Vec<ProcessSnapshot> {
        self.base.refresh_processes();
        let logical_cores = self.base.logical_cores();
        let visible_windows = enumerate_visible_window_pids();

        let proc_dt = if ctx.gap_detected {
            None
        } else if let Some(prev_ns) = self.last_proc_monotonic_ns {
            if ctx.monotonic_ns > 0 && prev_ns > 0 {
                ctx.monotonic_ns
                    .checked_sub(prev_ns)
                    .filter(|&d| d > 0 && d <= DEFAULT_SLEEP_JUMP_THRESHOLD_NS)
                    .map(|d| d as f64 / 1_000_000_000.0)
            } else {
                ctx.elapsed_secs.filter(|&dt| dt > 0.0)
            }
        } else {
            None
        };

        let Some(records) = nt_procs else {
            self.prev_proc_counters.clear();
            self.last_proc_monotonic_ns = None;
            return self.collect_processes_sysinfo_fallback(
                mask.contains(SamplingMask::PROCESS_DETAILS),
                ctx,
                pdh,
                &visible_windows,
            );
        };

        let wts_users = query_wts_process_users(&mut self.sid_name_cache);
        let mut next_counters = HashMap::with_capacity(records.len());
        let mut out = Vec::with_capacity(records.len());

        for rec in records {
            let pid_u32 = rec.pid;
            let identity = ProcessIdentity::new(pid_u32, rec.start_time_ns);
            let name = rec.image_name.clone();

            let (mut exe_path, command_line, sys_user, sys_status) = {
                let sys_proc = self.base.system.process(sysinfo::Pid::from_u32(pid_u32));
                let exe = sys_proc
                    .and_then(|p| p.exe())
                    .map(|p| p.to_string_lossy().into_owned());
                let cmd = sys_proc.and_then(|p| {
                    let parts: Vec<String> = p
                        .cmd()
                        .iter()
                        .map(|s| s.to_string_lossy().into_owned())
                        .collect();
                    (!parts.is_empty()).then(|| parts.join(" "))
                });
                let usr = sys_proc
                    .and_then(|p| p.user_id())
                    .and_then(|u| self.base.users.get_user_by_id(u))
                    .map(|u| u.name().to_string());
                let st = sys_proc.map(|p| map_process_status(p.status()));
                (exe, cmd, usr, st)
            };

            let enrichment = if pid_u32 <= 4 {
                WinProcEnrichment {
                    exe_path: None,
                    user: Some("NT AUTHORITY\\SYSTEM".to_string()),
                    appx_display_name: None,
                    efficiency_mode: MetricValue::permission_denied(),
                    is_elevated: MetricValue::available(true),
                    uac_virtualization: MetricValue::available(0),
                    arch: ArchId::current(),
                    priority_base: None,
                }
            } else {
                query_windows_process_enrichment(
                    pid_u32,
                    &name,
                    exe_path.is_none(),
                    &mut self.sid_name_cache,
                    &mut self.appx_name_cache,
                    &self.dos_device_map,
                )
            };
            if exe_path.is_none() {
                exe_path = enrichment.exe_path;
            }
            let user = enrichment
                .user
                .or_else(|| wts_users.get(&pid_u32).cloned())
                .or(sys_user);

            let pe_ver = exe_path
                .as_deref()
                .map(|p| self.lookup_pe_version_info(p))
                .unwrap_or_default();
            let display_name = enrichment
                .appx_display_name
                .filter(|s| !s.is_empty())
                .or_else(|| pe_ver.file_description.filter(|s| !s.is_empty()))
                .unwrap_or_else(|| name.clone());
            let publisher = pe_ver.company_name.filter(|s| !s.is_empty());

            let tier = classify_windows_process_tier(
                pid_u32,
                &name,
                exe_path.as_deref(),
                &visible_windows,
            );

            let status = if pid_u32 == 0 {
                ProcessStatus::Idle
            } else if rec.is_suspended {
                ProcessStatus::Suspended
            } else if let Some(st) = sys_status {
                st
            } else if rec.thread_count > 0 {
                ProcessStatus::Running
            } else {
                ProcessStatus::Unknown
            };

            let curr_counters = PrevProcCounters {
                total_cpu_100ns: rec.total_cpu_100ns,
                read_bytes: rec.read_transfer_bytes,
                write_bytes: rec.write_transfer_bytes,
            };
            let prev = self
                .prev_proc_counters
                .get(&(pid_u32, rec.start_time_ns))
                .copied();
            next_counters.insert((pid_u32, rec.start_time_ns), curr_counters);

            let (cpu_pct, cpu_raw_pct, disk_r, disk_w) = match (prev, proc_dt) {
                (Some(p), Some(dt)) if dt > 0.0 => {
                    let (norm, raw) =
                        match safe_counter_delta(p.total_cpu_100ns, rec.total_cpu_100ns) {
                            Some(delta_100ns) => {
                                let max_raw = f64::from(logical_cores) * 100.0;
                                let raw_pct = ((delta_100ns as f64) / (dt * 10_000_000.0) * 100.0)
                                    .clamp(0.0, max_raw);
                                let norm_pct = normalize_cpu_pct(raw_pct, logical_cores);
                                (
                                    MetricValue::available(norm_pct),
                                    MetricValue::available(raw_pct),
                                )
                            }
                            None => (
                                MetricValue::temporarily_unavailable(),
                                MetricValue::temporarily_unavailable(),
                            ),
                        };
                    let r = safe_counter_rate(p.read_bytes, rec.read_transfer_bytes, dt)
                        .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available);
                    let w = safe_counter_rate(p.write_bytes, rec.write_transfer_bytes, dt)
                        .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available);
                    (norm, raw, r, w)
                }
                _ => (
                    MetricValue::temporarily_unavailable(),
                    MetricValue::temporarily_unavailable(),
                    MetricValue::temporarily_unavailable(),
                    MetricValue::temporarily_unavailable(),
                ),
            };

            let (gpu_pct, gpu_engine, gpu_mem) = if self.pdh.is_none() {
                (
                    MetricValue::temporarily_unavailable(),
                    MetricValue::temporarily_unavailable(),
                    MetricValue::temporarily_unavailable(),
                )
            } else {
                let (u, eng) = match pdh.proc_gpu_util.get(&pid_u32) {
                    Some((u, eng)) => (
                        MetricValue::available(*u),
                        MetricValue::available(eng.clone()),
                    ),
                    None => (MetricValue::available(0.0), MetricValue::not_applicable()),
                };
                let mem =
                    MetricValue::available(pdh.proc_gpu_mem.get(&pid_u32).copied().unwrap_or(0));
                (u, eng, mem)
            };

            let working_bytes = if rec.private_working_set_bytes > 0 {
                rec.private_working_set_bytes
            } else {
                rec.working_set_bytes
            };

            let handle_count = MetricValue::available(rec.handle_count);

            out.push(ProcessSnapshot {
                identity,
                parent_pid: rec.parent_pid,
                name: name.clone(),
                display_name,
                group_key: name,
                exe_path,
                command_line,
                user,
                uid: None,
                session_id: Some(rec.session_id.to_string()),
                tier,
                status,
                cpu_pct,
                cpu_raw_pct,
                cpu_time_ms: MetricValue::available(rec.total_cpu_100ns / 10_000),
                memory_working_bytes: MetricValue::available(working_bytes),
                memory_rss_bytes: MetricValue::available(rec.working_set_bytes),
                memory_virtual_bytes: MetricValue::available(rec.virtual_bytes),
                disk_read_bytes_per_sec: disk_r,
                disk_write_bytes_per_sec: disk_w,
                net_rx_bytes_per_sec: MetricValue::unsupported(),
                net_tx_bytes_per_sec: MetricValue::unsupported(),
                gpu_pct,
                gpu_memory_bytes: gpu_mem,
                gpu_engine,
                thread_count: MetricValue::available(rec.thread_count),
                handle_or_fd_count: handle_count,
                priority_raw: MetricValue::available(
                    enrichment.priority_base.unwrap_or(rec.base_priority),
                ),
                efficiency_mode: enrichment.efficiency_mode,
                is_elevated: enrichment.is_elevated,
                uac_virtualization: enrichment.uac_virtualization,
                arch: enrichment.arch,
                publisher,
                energy_watts: MetricValue::unsupported(),
            });
        }

        self.prev_proc_counters = next_counters;
        self.last_proc_monotonic_ns = Some(ctx.monotonic_ns);
        out
    }

    fn collect_processes_sysinfo_fallback(
        &mut self,
        include_details: bool,
        ctx: &SampleContext,
        pdh: &PdhSample,
        visible_windows: &VisibleWindowPids,
    ) -> Vec<ProcessSnapshot> {
        let logical_cores = self.base.logical_cores();
        let pids: Vec<sysinfo::Pid> = self.base.system.processes().keys().copied().collect();
        let mut out = Vec::with_capacity(pids.len());

        for pid in pids {
            let Some(proc_info) = self.base.system.process(pid) else {
                continue;
            };
            let pid_u32 = pid.as_u32();
            let win_details = query_windows_process_details(pid_u32, include_details);
            let start_time_ns = win_details
                .start_time_ns
                .unwrap_or_else(|| proc_info.start_time().saturating_mul(1_000_000_000));
            let identity = ProcessIdentity::new(pid_u32, start_time_ns);

            let name = proc_info.name().to_string_lossy().into_owned();
            let exe_path = proc_info.exe().map(|p| p.to_string_lossy().into_owned());
            let command_line = {
                let parts: Vec<String> = proc_info
                    .cmd()
                    .iter()
                    .map(|s| s.to_string_lossy().into_owned())
                    .collect();
                (!parts.is_empty()).then(|| parts.join(" "))
            };
            let user = proc_info
                .user_id()
                .and_then(|u| self.base.users.get_user_by_id(u))
                .map(|u| u.name().to_string());
            let parent_pid = proc_info.parent().map(|p| p.as_u32());
            let status = map_process_status(proc_info.status());
            let raw_cpu = f64::from(proc_info.cpu_usage());
            let cpu_time_ms = proc_info.accumulated_cpu_time();
            let disk_usage = proc_info.disk_usage();
            let rss = proc_info.memory();
            let virt = proc_info.virtual_memory();

            let pe_ver = exe_path
                .as_deref()
                .map(|p| self.lookup_pe_version_info(p))
                .unwrap_or_default();
            let display_name = pe_ver
                .file_description
                .filter(|s| !s.is_empty())
                .unwrap_or_else(|| name.clone());
            let publisher = pe_ver.company_name.filter(|s| !s.is_empty());

            let session_id = query_process_session_id(pid_u32);
            let tier =
                classify_windows_process_tier(pid_u32, &name, exe_path.as_deref(), visible_windows);
            let norm_cpu = normalize_cpu_pct(raw_cpu, logical_cores);

            let (disk_r, disk_w) = match ctx.elapsed_secs {
                Some(dt) if dt > 0.0 && !ctx.gap_detected => (
                    MetricValue::available(disk_usage.read_bytes as f64 / dt),
                    MetricValue::available(disk_usage.written_bytes as f64 / dt),
                ),
                _ => (
                    MetricValue::temporarily_unavailable(),
                    MetricValue::temporarily_unavailable(),
                ),
            };

            let (gpu_pct, gpu_engine, gpu_mem) = if self.pdh.is_none() {
                (
                    MetricValue::temporarily_unavailable(),
                    MetricValue::temporarily_unavailable(),
                    MetricValue::temporarily_unavailable(),
                )
            } else {
                let (u, eng) = match pdh.proc_gpu_util.get(&pid_u32) {
                    Some((u, eng)) => (
                        MetricValue::available(*u),
                        MetricValue::available(eng.clone()),
                    ),
                    None => (MetricValue::available(0.0), MetricValue::not_applicable()),
                };
                let mem =
                    MetricValue::available(pdh.proc_gpu_mem.get(&pid_u32).copied().unwrap_or(0));
                (u, eng, mem)
            };

            out.push(ProcessSnapshot {
                identity,
                parent_pid,
                name: name.clone(),
                display_name,
                group_key: name,
                exe_path,
                command_line,
                user,
                uid: None,
                session_id: session_id.map(|s| s.to_string()),
                tier,
                status,
                cpu_pct: MetricValue::available(norm_cpu),
                cpu_raw_pct: MetricValue::available(raw_cpu),
                cpu_time_ms: MetricValue::available(cpu_time_ms),
                memory_working_bytes: MetricValue::available(rss),
                memory_rss_bytes: MetricValue::available(rss),
                memory_virtual_bytes: MetricValue::available(virt),
                disk_read_bytes_per_sec: disk_r,
                disk_write_bytes_per_sec: disk_w,
                net_rx_bytes_per_sec: MetricValue::unsupported(),
                net_tx_bytes_per_sec: MetricValue::unsupported(),
                gpu_pct,
                gpu_memory_bytes: gpu_mem,
                gpu_engine,
                thread_count: MetricValue::temporarily_unavailable(),
                handle_or_fd_count: win_details.handle_count,
                priority_raw: win_details.priority_base,
                efficiency_mode: win_details.efficiency_mode,
                is_elevated: win_details.is_elevated,
                uac_virtualization: MetricValue::temporarily_unavailable(),
                arch: ArchId::current(),
                publisher,
                energy_watts: MetricValue::unsupported(),
            });
        }

        out
    }

    fn collect_windows_startup_apps(&mut self, is_elevated: bool) -> Vec<StartupAppInfo> {
        let mut apps = Vec::new();
        let reg_targets = [
            (HKEY_CURRENT_USER, "HKCU", "User Registry Run", true),
            (
                HKEY_LOCAL_MACHINE,
                "HKLM",
                "Machine Registry Run",
                is_elevated,
            ),
        ];

        for (root, prefix, source, can_toggle) in reg_targets {
            let approved = read_startup_approved_map(
                root,
                r"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
            );
            let run_path = to_wide_null(r"Software\Microsoft\Windows\CurrentVersion\Run");
            let mut hkey = HKEY::default();
            // SAFETY: read-only registry enumeration.
            if unsafe {
                RegOpenKeyExW(
                    root,
                    PCWSTR(run_path.as_ptr()),
                    None,
                    KEY_READ,
                    &raw mut hkey,
                )
            } != ERROR_SUCCESS
            {
                continue;
            }

            let mut idx = 0_u32;
            loop {
                let mut name_buf = vec![0_u16; 512];
                let mut name_len = u32::try_from(name_buf.len()).unwrap_or(512);
                let mut data_buf = vec![0_u8; 2048];
                let mut data_len = u32::try_from(data_buf.len()).unwrap_or(2048);
                let mut val_type = 0_u32;
                let rc = unsafe {
                    RegEnumValueW(
                        hkey,
                        idx,
                        Some(PWSTR(name_buf.as_mut_ptr())),
                        &raw mut name_len,
                        None,
                        Some(&raw mut val_type),
                        Some(data_buf.as_mut_ptr()),
                        Some(&raw mut data_len),
                    )
                };
                if rc != ERROR_SUCCESS {
                    break;
                }
                idx += 1;

                let name = OsString::from_wide(&name_buf[..name_len as usize])
                    .to_string_lossy()
                    .into_owned();
                let u16_words: Vec<u16> = data_buf[..data_len as usize]
                    .as_chunks::<2>()
                    .0
                    .iter()
                    .map(|c| u16::from_le_bytes(*c))
                    .take_while(|&w| w != 0)
                    .collect();
                let cmd = OsString::from_wide(&u16_words)
                    .to_string_lossy()
                    .into_owned();
                let enabled = approved
                    .get(&name.to_ascii_lowercase())
                    .copied()
                    .unwrap_or(true);
                let publisher = extract_executable_path(&cmd)
                    .and_then(|exe| self.lookup_pe_version_info(&exe).company_name)
                    .filter(|s| !s.is_empty());

                apps.push(StartupAppInfo {
                    id: format!("{prefix}:{name}"),
                    name,
                    publisher,
                    command: cmd,
                    source: source.to_string(),
                    enabled,
                    can_toggle,
                    impact: MetricValue::unsupported(),
                });
            }

            unsafe {
                let _ = RegCloseKey(hkey);
            }
        }

        // Scan per-user and common Startup folders merged with StartupApproved\StartupFolder.
        let user_startup_dir =
            expand_windows_env_vars(r"%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup");
        let common_startup_dir = {
            let expanded = expand_windows_env_vars(
                r"%ProgramData%\Microsoft\Windows\Start Menu\Programs\Startup",
            );
            if expanded.contains('%') {
                r"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Startup".to_string()
            } else {
                expanded
            }
        };

        let folder_targets = [
            (
                HKEY_CURRENT_USER,
                "HKCU_FOLDER",
                "User Startup Folder",
                user_startup_dir,
                true,
            ),
            (
                HKEY_LOCAL_MACHINE,
                "HKLM_FOLDER",
                "Common Startup Folder",
                common_startup_dir,
                is_elevated,
            ),
        ];

        for (root, prefix, source, dir_path, can_toggle) in folder_targets {
            let Ok(entries) = std::fs::read_dir(&dir_path) else {
                continue;
            };
            let approved = read_startup_approved_map(
                root,
                r"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder",
            );

            for entry in entries.flatten() {
                let path = entry.path();
                if !path.is_file() {
                    continue;
                }
                let file_name = entry.file_name().to_string_lossy().into_owned();
                if file_name.eq_ignore_ascii_case("desktop.ini")
                    || file_name.to_ascii_lowercase().ends_with(".ini")
                {
                    continue;
                }

                let display_name = path
                    .file_stem()
                    .map(|s| s.to_string_lossy().into_owned())
                    .filter(|s| !s.is_empty())
                    .unwrap_or_else(|| file_name.clone());
                let full_path = path.to_string_lossy().into_owned();
                let enabled = approved
                    .get(&file_name.to_ascii_lowercase())
                    .copied()
                    .unwrap_or(true);
                let publisher = if file_name.to_ascii_lowercase().ends_with(".exe") {
                    self.lookup_pe_version_info(&full_path)
                        .company_name
                        .filter(|s| !s.is_empty())
                } else {
                    None
                };

                apps.push(StartupAppInfo {
                    id: format!("{prefix}:{file_name}"),
                    name: display_name,
                    publisher,
                    command: full_path,
                    source: source.to_string(),
                    enabled,
                    can_toggle,
                    impact: MetricValue::unsupported(),
                });
            }
        }

        apps.sort_by_key(|a| a.name.to_ascii_lowercase());
        apps
    }

    fn verify_process_identity(&self, target: ProcessIdentity) -> Result<(), CoreError> {
        let details = query_windows_process_details(target.pid, false);
        if details.not_found {
            return Err(CoreError::NotFound(format!("PID {}", target.pid)));
        }
        if target.start_time_ns != 0
            && let Some(actual) = details.start_time_ns
            && actual != target.start_time_ns
        {
            return Err(CoreError::ProcessIdentityMismatch {
                pid: target.pid,
                expected_start_ns: target.start_time_ns,
                actual_start_ns: actual,
            });
        }
        Ok(())
    }
}

impl PlatformProvider for WindowsProvider {
    fn capabilities(&self) -> PlatformCapabilities {
        PlatformCapabilities {
            platform: PlatformId::Windows,
            arch: ArchId::current(),
            privilege_level: self.privilege,
            cpu_per_core: true,
            cpu_live_frequency: self.pdh.is_some(),
            cpu_cache_info: self.topology.l1_bytes > 0 || self.topology.l2_bytes > 0,
            cpu_temperature: false,
            cpu_power: false,
            memory_compressed: true,
            memory_pressure: true,
            memory_hardware_info: self.smbios_mem.has_any(),
            disk_iops_latency: self.pdh.is_some(),
            gpu_utilization: self.pdh.is_some(),
            gpu_engines: self.pdh.is_some(),
            gpu_unified_memory: false,
            gpu_temperature: self.nvml.is_some(),
            gpu_power: self.nvml.is_some(),
            process_gpu: self.pdh.is_some(),
            process_network: false,
            process_threads: true,
            process_handles: true,
            process_priority: true,
            process_affinity: true,
            process_suspend_resume: true,
            process_efficiency_mode: true,
            startup_apps: true,
            user_sessions: true,
            services_backend: ServicesBackendKind::WindowsScm,
        }
    }

    fn host_info(&mut self) -> Result<HostInfo, CoreError> {
        let mut info = self
            .base
            .collect_host_info(PlatformId::Windows, self.privilege);
        if self.topology.physical_cores > 0 {
            info.physical_core_count = self.topology.physical_cores;
        }
        info.is_virtual_machine = self.is_virtual_machine;
        info.virtualization_enabled = self.virtualization_enabled;
        Ok(info)
    }

    fn sample(
        &mut self,
        mask: SamplingMask,
        ctx: &SampleContext,
    ) -> Result<SystemSnapshot, CoreError> {
        let pdh_sample = self
            .pdh
            .as_mut()
            .map(PdhCollector::collect)
            .unwrap_or_default();
        let perf_info = query_performance_info();
        let capabilities = self.capabilities();
        let host = self.host_info()?;

        let need_nt_procs = mask.intersects(
            SamplingMask::SYSTEM_SUMMARY
                | SamplingMask::MEMORY
                | SamplingMask::PROCESSES
                | SamplingMask::USERS,
        );
        let nt_procs = if need_nt_procs {
            query_system_process_information()
        } else {
            None
        };

        let compressed_bytes = nt_procs
            .as_deref()
            .and_then(extract_memory_compression_bytes);

        let cpu = if mask.intersects(SamplingMask::SYSTEM_SUMMARY | SamplingMask::CPU_CORES) {
            self.collect_cpu(mask, &pdh_sample, perf_info.as_ref())
        } else {
            CpuSnapshot::default()
        };

        let memory = if mask.intersects(SamplingMask::SYSTEM_SUMMARY | SamplingMask::MEMORY) {
            self.collect_memory(&pdh_sample, perf_info.as_ref(), compressed_bytes)
        } else {
            MemorySnapshot::default()
        };

        let disks = if mask.contains(SamplingMask::DISKS) {
            self.collect_disks(&pdh_sample)
        } else {
            Vec::new()
        };

        let networks = if mask.contains(SamplingMask::NETWORKS) {
            self.collect_windows_networks(ctx)
        } else {
            Vec::new()
        };

        let gpus = if mask.contains(SamplingMask::GPUS) {
            self.collect_gpus(&pdh_sample)
        } else {
            Vec::new()
        };

        let need_procs = mask.intersects(SamplingMask::PROCESSES | SamplingMask::USERS);
        let processes = if need_procs {
            self.collect_processes(mask, ctx, &pdh_sample, nt_procs.as_deref())
        } else {
            Vec::new()
        };

        let startup_apps = if mask.contains(SamplingMask::STARTUP_APPS) {
            self.collect_windows_startup_apps(self.privilege == PrivilegeLevel::Elevated)
        } else {
            Vec::new()
        };

        let users = if mask.contains(SamplingMask::USERS) {
            collect_wts_sessions(&processes)
        } else {
            Vec::new()
        };

        let services = if mask.contains(SamplingMask::SERVICES) {
            collect_scm_services()
        } else {
            Vec::new()
        };

        Ok(SystemSnapshot {
            capabilities,
            host,
            cpu,
            memory,
            disks,
            networks,
            gpus,
            processes: if mask.contains(SamplingMask::PROCESSES) {
                processes
            } else {
                Vec::new()
            },
            startup_apps,
            users,
            services,
            ..SystemSnapshot::default()
        })
    }

    fn control_process(
        &mut self,
        target: ProcessIdentity,
        action: ProcessAction,
    ) -> Result<(), CoreError> {
        self.verify_process_identity(target)?;

        match action {
            ProcessAction::Terminate => {
                // Attempt graceful WM_CLOSE to top-level windows belonging to PID, then TerminateProcess.
                let closed = post_wm_close_to_pid(target.pid);
                if !closed {
                    terminate_pid_direct(target.pid)?;
                }
                Ok(())
            }
            ProcessAction::Kill => terminate_pid_direct(target.pid),
            ProcessAction::TerminateTree => {
                self.base.refresh_processes();
                let descendants = collect_descendants_bottom_up(&self.base.system, target.pid);
                for pid in descendants {
                    let _ = terminate_pid_direct(pid);
                }
                terminate_pid_direct(target.pid)
            }
            ProcessAction::Suspend => {
                let handle = open_process_checked(PROCESS_SUSPEND_RESUME, target.pid)?;
                // SAFETY: NtSuspendProcess suspends all threads of the process handle.
                let status = unsafe { NtSuspendProcess(handle) };
                unsafe {
                    let _ = CloseHandle(handle);
                }
                if status < 0 {
                    return Err(CoreError::PlatformError(format!(
                        "NtSuspendProcess failed with NTSTATUS 0x{:08x}",
                        status as u32
                    )));
                }
                Ok(())
            }
            ProcessAction::Resume => {
                let handle = open_process_checked(PROCESS_SUSPEND_RESUME, target.pid)?;
                // SAFETY: NtResumeProcess resumes all threads of the process handle.
                let status = unsafe { NtResumeProcess(handle) };
                unsafe {
                    let _ = CloseHandle(handle);
                }
                if status < 0 {
                    return Err(CoreError::PlatformError(format!(
                        "NtResumeProcess failed with NTSTATUS 0x{:08x}",
                        status as u32
                    )));
                }
                Ok(())
            }
            ProcessAction::SetPriority(level) => {
                let class = match level {
                    PriorityLevel::Idle => IDLE_PRIORITY_CLASS,
                    PriorityLevel::BelowNormal => BELOW_NORMAL_PRIORITY_CLASS,
                    PriorityLevel::Normal => NORMAL_PRIORITY_CLASS,
                    PriorityLevel::AboveNormal => ABOVE_NORMAL_PRIORITY_CLASS,
                    PriorityLevel::High => HIGH_PRIORITY_CLASS,
                    PriorityLevel::Realtime => REALTIME_PRIORITY_CLASS,
                };
                let handle = open_process_checked(PROCESS_SET_INFORMATION, target.pid)?;
                // SAFETY: SetPriorityClass operates on a valid handle with PROCESS_SET_INFORMATION.
                let res = unsafe { SetPriorityClass(handle, class) };
                unsafe {
                    let _ = CloseHandle(handle);
                }
                res.map_err(|e| CoreError::PlatformError(format!("SetPriorityClass failed: {e}")))
            }
            ProcessAction::SetEfficiencyMode(enable) => {
                let handle = open_process_checked(PROCESS_SET_INFORMATION, target.pid)?;
                let state = PROCESS_POWER_THROTTLING_STATE {
                    Version: PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                    ControlMask: PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                    StateMask: if enable {
                        PROCESS_POWER_THROTTLING_EXECUTION_SPEED
                    } else {
                        0
                    },
                };
                // SAFETY: passes valid ProcessPowerThrottling struct pointer and byte size.
                let res = unsafe {
                    SetProcessInformation(
                        handle,
                        ProcessPowerThrottling,
                        (&raw const state).cast(),
                        u32::try_from(size_of::<PROCESS_POWER_THROTTLING_STATE>()).unwrap_or(0),
                    )
                };
                if res.is_ok() {
                    let target_class = if enable {
                        IDLE_PRIORITY_CLASS
                    } else {
                        NORMAL_PRIORITY_CLASS
                    };
                    // Pair EcoQoS with Idle/Normal priority class matching Win11 Task Manager (best-effort).
                    let _ = unsafe { SetPriorityClass(handle, target_class) };
                }
                unsafe {
                    let _ = CloseHandle(handle);
                }
                res.map_err(|e| {
                    CoreError::PlatformError(format!("SetProcessInformation(EcoQoS) failed: {e}"))
                })
            }
            ProcessAction::SetAffinity(mask) => {
                let handle = open_process_checked(PROCESS_SET_INFORMATION, target.pid)?;
                // SAFETY: SetProcessAffinityMask accepts non-zero CPU mask.
                let res = unsafe { SetProcessAffinityMask(handle, mask as usize) };
                unsafe {
                    let _ = CloseHandle(handle);
                }
                res.map_err(|e| {
                    CoreError::PlatformError(format!("SetProcessAffinityMask failed: {e}"))
                })
            }
        }
    }

    fn control_service(
        &mut self,
        name: &str,
        _scope: Option<&str>,
        action: ServiceAction,
    ) -> Result<(), CoreError> {
        let wide_name = to_wide_null(name);
        let desired = match action {
            ServiceAction::Start => SERVICE_START | SERVICE_QUERY_STATUS,
            ServiceAction::Stop => SERVICE_STOP | SERVICE_QUERY_STATUS,
            ServiceAction::Restart => {
                SERVICE_START | SERVICE_STOP | SERVICE_PAUSE_CONTINUE | SERVICE_QUERY_STATUS
            }
        };
        // SAFETY: Win32 SCM open/control calls with properly closed handles.
        unsafe {
            let scm = OpenSCManagerW(PCWSTR::null(), PCWSTR::null(), SC_MANAGER_ENUMERATE_SERVICE)
                .map_err(|e| CoreError::PermissionDenied(format!("OpenSCManagerW failed: {e}")))?;
            let svc = OpenServiceW(scm, PCWSTR(wide_name.as_ptr()), desired).map_err(|e| {
                let _ = CloseServiceHandle(scm);
                CoreError::PermissionDenied(format!("OpenServiceW('{name}') failed: {e}"))
            })?;

            let res: Result<(), CoreError> = match action {
                ServiceAction::Start => StartServiceW(svc, None)
                    .map_err(|e| CoreError::PlatformError(format!("StartServiceW failed: {e}"))),
                ServiceAction::Stop => {
                    let mut status = SERVICE_STATUS::default();
                    ControlService(svc, SERVICE_CONTROL_STOP, &raw mut status).map_err(|e| {
                        CoreError::PlatformError(format!("ControlService(STOP) failed: {e}"))
                    })
                }
                ServiceAction::Restart => {
                    let mut status = SERVICE_STATUS::default();
                    let need_stop = QueryServiceStatus(svc, &raw mut status)
                        .map_or(true, |()| status.dwCurrentState != SERVICE_STOPPED);
                    let stop_res = if need_stop {
                        ControlService(svc, SERVICE_CONTROL_STOP, &raw mut status).map_err(|e| {
                            CoreError::PlatformError(format!("ControlService(STOP) failed: {e}"))
                        })
                    } else {
                        Ok(())
                    };
                    if let Err(err) = stop_res {
                        Err(err)
                    } else {
                        let deadline =
                            std::time::Instant::now() + std::time::Duration::from_secs(15);
                        let mut stopped = !need_stop || status.dwCurrentState == SERVICE_STOPPED;
                        while !stopped && std::time::Instant::now() < deadline {
                            std::thread::sleep(std::time::Duration::from_millis(150));
                            let mut cur = SERVICE_STATUS::default();
                            if QueryServiceStatus(svc, &raw mut cur).is_ok()
                                && cur.dwCurrentState == SERVICE_STOPPED
                            {
                                stopped = true;
                                break;
                            }
                        }
                        if !stopped {
                            Err(CoreError::PlatformError(format!(
                                "service '{name}' did not stop within 15s before restart"
                            )))
                        } else {
                            StartServiceW(svc, None).map_err(|e| {
                                CoreError::PlatformError(format!("StartServiceW failed: {e}"))
                            })
                        }
                    }
                }
            };

            let _ = CloseServiceHandle(svc);
            let _ = CloseServiceHandle(scm);
            res
        }
    }

    fn control_startup_app(&mut self, id: &str, action: StartupAction) -> Result<(), CoreError> {
        const RUN_KEY: &str =
            r"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        const FOLDER_KEY: &str =
            r"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

        let (root, subkey_str, value_name) = if let Some(v) = id.strip_prefix("HKCU:") {
            (HKEY_CURRENT_USER, RUN_KEY, v)
        } else if let Some(v) = id.strip_prefix("HKLM:") {
            (HKEY_LOCAL_MACHINE, RUN_KEY, v)
        } else if let Some(v) = id.strip_prefix("HKCU_FOLDER:") {
            (HKEY_CURRENT_USER, FOLDER_KEY, v)
        } else if let Some(v) = id.strip_prefix("HKLM_FOLDER:") {
            (HKEY_LOCAL_MACHINE, FOLDER_KEY, v)
        } else {
            return Err(CoreError::InvalidArgument(format!(
                "invalid Windows startup id '{id}'"
            )));
        };

        let subkey = to_wide_null(subkey_str);
        let val_wide = to_wide_null(value_name);
        let mut hkey = HKEY::default();
        // SAFETY: RegCreateKeyExW opens or creates the StartupApproved key (fresh profiles may lack it).
        let rc = unsafe {
            RegCreateKeyExW(
                root,
                PCWSTR(subkey.as_ptr()),
                None,
                PCWSTR::null(),
                REG_OPTION_NON_VOLATILE,
                KEY_SET_VALUE,
                None,
                &raw mut hkey,
                None,
            )
        };
        if rc != ERROR_SUCCESS {
            return Err(CoreError::PermissionDenied(format!(
                "cannot open {subkey_str}: error {}",
                rc.0
            )));
        }

        // Exact 12-byte StartupApproved binary format used by Windows 11 Task Manager:
        // byte 0 = 0x02 (enabled) or 0x03 (disabled), remaining bytes 0.
        let mut data = [0_u8; 12];
        data[0] = match action {
            StartupAction::Enable => 0x02,
            StartupAction::Disable => 0x03,
        };
        // SAFETY: RegSetValueExW writes the 12-byte REG_BINARY flag.
        let wrc = unsafe {
            RegSetValueExW(
                hkey,
                PCWSTR(val_wide.as_ptr()),
                None,
                REG_BINARY,
                Some(&data),
            )
        };
        unsafe {
            let _ = RegCloseKey(hkey);
        }
        if wrc != ERROR_SUCCESS {
            return Err(CoreError::PermissionDenied(format!(
                "RegSetValueExW failed: error {}",
                wrc.0
            )));
        }
        Ok(())
    }
}

fn query_system_process_information() -> Option<Vec<NtProcessRecord>> {
    const INITIAL_BYTES: usize = 256 * 1024;
    const MAX_BYTES: usize = 64 * 1024 * 1024;

    let mut cap_bytes = INITIAL_BYTES;
    let mut buf: Vec<u64>;
    let valid_len: usize;

    let mut attempt = 0_u8;
    loop {
        let words = cap_bytes.div_ceil(size_of::<u64>());
        buf = vec![0_u64; words];
        let byte_len = u32::try_from(buf.len().saturating_mul(size_of::<u64>())).ok()?;
        let mut ret_len = 0_u32;

        // SAFETY: `buf` is properly allocated and aligned for `byte_len` bytes.
        let status = unsafe {
            NtQuerySystemInformation(
                SystemProcessInformation,
                buf.as_mut_ptr().cast(),
                byte_len,
                &raw mut ret_len,
            )
        };

        if status.is_ok() {
            let max_bytes = buf.len().saturating_mul(size_of::<u64>());
            valid_len = if ret_len > 0 {
                (ret_len as usize).min(max_bytes)
            } else {
                max_bytes
            };
            break;
        }

        if status.0 == STATUS_INFO_LENGTH_MISMATCH && attempt < 8 {
            attempt += 1;
            let hinted = (ret_len as usize).saturating_add(64 * 1024);
            cap_bytes = hinted.max(cap_bytes.saturating_mul(2));
            if cap_bytes > MAX_BYTES {
                return None;
            }
            continue;
        }

        return None;
    }

    let bytes_ptr = buf.as_ptr().cast::<u8>();
    let buf_start = bytes_ptr as usize;
    let buf_end = buf_start.saturating_add(valid_len);
    let record_size = size_of::<NtSystemProcessInformation>();

    let mut out = Vec::new();
    let mut offset = 0_usize;

    while offset.saturating_add(record_size) <= valid_len {
        // SAFETY: bounds checked above; read_unaligned guards against any NextEntryOffset padding.
        let info = unsafe {
            bytes_ptr
                .add(offset)
                .cast::<NtSystemProcessInformation>()
                .read_unaligned()
        };

        let pid = info.unique_process_id.0 as usize as u32;
        let ppid_raw = info.inherited_from_unique_process_id.0 as usize as u32;
        let parent_pid = (ppid_raw != 0 && ppid_raw != pid).then_some(ppid_raw);

        let image_name = if pid == 0 {
            "System Idle Process".to_string()
        } else if pid == 4 {
            "System".to_string()
        } else {
            let parsed = extract_unicode_string_in_buf(info.image_name, buf_start, buf_end);
            if parsed.is_empty() {
                format!("PID {pid}")
            } else {
                parsed
            }
        };

        let start_time_ns = if info.create_time > 0 {
            (info.create_time as u64).saturating_mul(100)
        } else {
            0
        };
        let kernel_100ns = info.kernel_time.max(0) as u64;
        let user_100ns = info.user_time.max(0) as u64;

        let entry_end = if info.next_entry_offset == 0 {
            valid_len
        } else {
            offset
                .saturating_add(info.next_entry_offset as usize)
                .min(valid_len)
        };
        let thread_size = size_of::<NtSystemThreadInformation>();
        let threads_offset = offset.saturating_add(record_size);
        let thread_count_usize = info.number_of_threads as usize;
        let is_suspended = if pid > 4
            && thread_count_usize > 0
            && threads_offset
                .checked_add(thread_count_usize.saturating_mul(thread_size))
                .is_some_and(|end| end <= entry_end)
        {
            let mut all_suspended = true;
            for t in 0..thread_count_usize {
                // SAFETY: bounded strictly inside `entry_end <= valid_len`.
                let ti = unsafe {
                    bytes_ptr
                        .add(threads_offset + t * thread_size)
                        .cast::<NtSystemThreadInformation>()
                        .read_unaligned()
                };
                if ti.thread_state != THREAD_STATE_WAITING
                    || ti.wait_reason != WAIT_REASON_SUSPENDED
                {
                    all_suspended = false;
                    break;
                }
            }
            all_suspended
        } else {
            false
        };

        out.push(NtProcessRecord {
            pid,
            parent_pid,
            image_name,
            session_id: info.session_id,
            thread_count: info.number_of_threads,
            handle_count: info.handle_count,
            base_priority: info.base_priority,
            is_suspended,
            start_time_ns,
            working_set_bytes: info.working_set_size as u64,
            private_working_set_bytes: info.working_set_private_size.max(0) as u64,
            virtual_bytes: info.virtual_size as u64,
            total_cpu_100ns: kernel_100ns.saturating_add(user_100ns),
            read_transfer_bytes: info.read_transfer_count.max(0) as u64,
            write_transfer_bytes: info.write_transfer_count.max(0) as u64,
        });

        if info.next_entry_offset == 0 {
            break;
        }
        let step = info.next_entry_offset as usize;
        if step < record_size {
            break;
        }
        let Some(next) = offset.checked_add(step) else {
            break;
        };
        if next >= valid_len {
            break;
        }
        offset = next;
    }

    Some(out)
}

fn extract_unicode_string_in_buf(us: UNICODE_STRING, buf_start: usize, buf_end: usize) -> String {
    if us.Buffer.0.is_null() || us.Length < 2 {
        return String::new();
    }
    let byte_len = usize::from(us.Length) & !1;
    let ptr_addr = us.Buffer.0 as usize;
    if ptr_addr < buf_start || ptr_addr.saturating_add(byte_len) > buf_end {
        return String::new();
    }
    // SAFETY: pointer and byte_len are strictly within the live NtQuerySystemInformation buffer.
    let bytes = unsafe { std::slice::from_raw_parts(us.Buffer.0.cast::<u8>(), byte_len) };
    let words: Vec<u16> = bytes
        .as_chunks::<2>()
        .0
        .iter()
        .map(|c| u16::from_ne_bytes(*c))
        .take_while(|&w| w != 0)
        .collect();
    OsString::from_wide(&words)
        .to_string_lossy()
        .trim()
        .to_string()
}

fn extract_memory_compression_bytes(records: &[NtProcessRecord]) -> Option<u64> {
    records
        .iter()
        .find(|r| r.image_name.eq_ignore_ascii_case("Memory Compression"))
        .map(|r| {
            if r.private_working_set_bytes > 0 {
                r.private_working_set_bytes
            } else {
                r.working_set_bytes
            }
        })
}

fn map_win32_priority_class_to_base(priority_class: u32) -> Option<i32> {
    match priority_class {
        x if x == IDLE_PRIORITY_CLASS.0 => Some(4),
        x if x == BELOW_NORMAL_PRIORITY_CLASS.0 => Some(6),
        x if x == NORMAL_PRIORITY_CLASS.0 => Some(8),
        x if x == ABOVE_NORMAL_PRIORITY_CLASS.0 => Some(10),
        x if x == HIGH_PRIORITY_CLASS.0 => Some(13),
        x if x == REALTIME_PRIORITY_CLASS.0 => Some(24),
        _ => None,
    }
}

struct WinProcEnrichment {
    exe_path: Option<String>,
    user: Option<String>,
    appx_display_name: Option<String>,
    efficiency_mode: MetricValue<bool>,
    is_elevated: MetricValue<bool>,
    uac_virtualization: MetricValue<u8>,
    arch: ArchId,
    priority_base: Option<i32>,
}

fn query_windows_process_enrichment(
    pid: u32,
    image_name: &str,
    need_exe_path: bool,
    sid_cache: &mut HashMap<Vec<u8>, String>,
    appx_cache: &mut HashMap<String, Option<String>>,
    dos_device_map: &[(String, String)],
) -> WinProcEnrichment {
    // SAFETY: OpenProcess with PROCESS_QUERY_LIMITED_INFORMATION works unprivileged on most processes.
    let Ok(h) = (unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) }) else {
        let exe_path = if need_exe_path {
            query_process_image_path_via_nt(pid, dos_device_map)
        } else {
            None
        };
        return WinProcEnrichment {
            exe_path,
            user: None,
            appx_display_name: None,
            efficiency_mode: MetricValue::permission_denied(),
            is_elevated: MetricValue::permission_denied(),
            uac_virtualization: MetricValue::permission_denied(),
            arch: ArchId::current(),
            priority_base: None,
        };
    };

    let exe_path = if need_exe_path {
        query_process_image_path(h).or_else(|| query_process_image_path_via_nt(pid, dos_device_map))
    } else {
        None
    };
    let efficiency_mode = query_process_efficiency_mode(h);
    let (user, is_elevated, uac_virtualization) = query_process_token_info(h, sid_cache);
    let arch = query_process_arch(h);
    let priority_base = map_win32_priority_class_to_base(unsafe { GetPriorityClass(h) });
    let appx_display_name = query_process_appx_display_name(h, image_name, appx_cache);

    // SAFETY: closes handle opened above.
    unsafe {
        let _ = CloseHandle(h);
    }

    WinProcEnrichment {
        exe_path,
        user,
        appx_display_name,
        efficiency_mode,
        is_elevated,
        uac_virtualization,
        arch,
        priority_base,
    }
}

fn enable_debug_privilege() {
    let mut token = HANDLE::default();
    if unsafe {
        OpenProcessToken(
            GetCurrentProcess(),
            TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY,
            &raw mut token,
        )
    }
    .is_err()
    {
        return;
    }
    let mut luid = LUID::default();
    if unsafe { LookupPrivilegeValueW(PCWSTR::null(), SE_DEBUG_NAME, &raw mut luid) }.is_ok() {
        let tp = TOKEN_PRIVILEGES {
            PrivilegeCount: 1,
            Privileges: [LUID_AND_ATTRIBUTES {
                Luid: luid,
                Attributes: SE_PRIVILEGE_ENABLED,
            }],
        };
        let _ = unsafe { AdjustTokenPrivileges(token, false, Some(&raw const tp), 0, None, None) };
    }
    unsafe {
        let _ = CloseHandle(token);
    }
}

fn query_system_times() -> Option<(u64, u64, u64)> {
    let mut idle = FILETIME::default();
    let mut kernel = FILETIME::default();
    let mut user = FILETIME::default();
    unsafe {
        GetSystemTimes(
            Some(&raw mut idle),
            Some(&raw mut kernel),
            Some(&raw mut user),
        )
    }
    .ok()?;
    let to_u64 = |ft: FILETIME| (u64::from(ft.dwHighDateTime) << 32) | u64::from(ft.dwLowDateTime);
    Some((to_u64(idle), to_u64(kernel), to_u64(user)))
}

fn query_system_drive_root() -> String {
    let mut buf = [0_u16; 260];
    let len = unsafe { GetSystemWindowsDirectoryW(Some(&mut buf)) } as usize;
    if len >= 2 && len <= buf.len() {
        let s = OsString::from_wide(&buf[..len])
            .to_string_lossy()
            .into_owned();
        if let Some(prefix) = s.get(..2)
            && prefix.as_bytes().get(1) == Some(&b':')
        {
            return format!("{prefix}\\");
        }
    }
    "C:\\".to_string()
}

fn build_dos_device_map() -> Vec<(String, String)> {
    let mut map = Vec::new();
    let mut buf = vec![0_u16; 512];
    for letter in b'A'..=b'Z' {
        let drive = format!("{}:", letter as char);
        let drive_w = to_wide_null(&drive);
        let n = unsafe { QueryDosDeviceW(PCWSTR(drive_w.as_ptr()), Some(&mut buf)) } as usize;
        if n > 0 {
            let dev = utf16_slice_to_string(&buf[..n.min(buf.len())]);
            if !dev.is_empty() {
                map.push((dev, drive));
            }
        }
    }
    map.sort_by_key(|a| std::cmp::Reverse(a.0.len()));
    map
}

fn nt_device_path_to_win32(nt_path: &str, dos_device_map: &[(String, String)]) -> String {
    let lower = nt_path.to_ascii_lowercase();
    for (dev, drive) in dos_device_map {
        let dev_lower = dev.to_ascii_lowercase();
        if lower.starts_with(&dev_lower) {
            let rest = &nt_path[dev.len()..];
            if rest.is_empty() || rest.starts_with('\\') {
                return format!("{drive}{rest}");
            }
        }
    }
    nt_path.to_string()
}

fn query_process_image_path_via_nt(
    pid: u32,
    dos_device_map: &[(String, String)],
) -> Option<String> {
    let mut name_buf = vec![0_u16; 512];
    let max_bytes = u16::try_from(name_buf.len().saturating_mul(2)).ok()?;
    let mut info = NtSystemProcessIdInformation {
        process_id: pid as usize,
        image_name: UNICODE_STRING {
            Length: 0,
            MaximumLength: max_bytes,
            Buffer: PWSTR(name_buf.as_mut_ptr()),
        },
    };
    let mut ret_len = 0_u32;
    let status = unsafe {
        NtQuerySystemInformation(
            SYSTEM_PROCESS_ID_INFORMATION_CLASS,
            (&raw mut info).cast(),
            u32::try_from(size_of::<NtSystemProcessIdInformation>()).ok()?,
            &raw mut ret_len,
        )
    };
    if !status.is_ok() || info.image_name.Length < 2 {
        return None;
    }
    let chars = (usize::from(info.image_name.Length) / 2).min(name_buf.len());
    let nt_path = OsString::from_wide(&name_buf[..chars])
        .to_string_lossy()
        .trim()
        .to_string();
    if nt_path.is_empty() {
        return None;
    }
    Some(nt_device_path_to_win32(&nt_path, dos_device_map))
}

fn query_process_arch(handle: HANDLE) -> ArchId {
    let mut proc_machine = IMAGE_FILE_MACHINE(0);
    let mut native_machine = IMAGE_FILE_MACHINE(0);
    if unsafe { IsWow64Process2(handle, &raw mut proc_machine, Some(&raw mut native_machine)) }
        .is_err()
    {
        return ArchId::current();
    }
    let effective = if proc_machine == IMAGE_FILE_MACHINE_UNKNOWN {
        native_machine
    } else {
        proc_machine
    };
    match effective {
        m if m == IMAGE_FILE_MACHINE_I386 => ArchId::X86,
        m if m == IMAGE_FILE_MACHINE_AMD64 => ArchId::X86_64,
        m if m == IMAGE_FILE_MACHINE_ARM64 => ArchId::Aarch64,
        _ => ArchId::current(),
    }
}

fn query_process_token_info(
    handle: HANDLE,
    sid_cache: &mut HashMap<Vec<u8>, String>,
) -> (Option<String>, MetricValue<bool>, MetricValue<u8>) {
    let mut token = HANDLE::default();
    if unsafe { OpenProcessToken(handle, TOKEN_QUERY, &raw mut token) }.is_err() {
        return (
            None,
            MetricValue::permission_denied(),
            MetricValue::permission_denied(),
        );
    }

    // 1. TokenElevation
    let mut elev = TOKEN_ELEVATION::default();
    let mut ret_len = 0_u32;
    let is_elevated = if unsafe {
        GetTokenInformation(
            token,
            TokenElevation,
            Some((&raw mut elev).cast()),
            u32::try_from(size_of::<TOKEN_ELEVATION>()).unwrap_or(0),
            &raw mut ret_len,
        )
    }
    .is_ok()
    {
        MetricValue::available(elev.TokenIsElevated != 0)
    } else {
        MetricValue::permission_denied()
    };

    // 2. TokenVirtualizationAllowed + TokenVirtualizationEnabled
    let mut virt_allowed = 0_u32;
    let mut virt_ret = 0_u32;
    let uac_virt = if unsafe {
        GetTokenInformation(
            token,
            TokenVirtualizationAllowed,
            Some((&raw mut virt_allowed).cast()),
            4,
            &raw mut virt_ret,
        )
    }
    .is_ok()
    {
        if virt_allowed == 0 {
            MetricValue::available(0) // Not allowed
        } else {
            let mut virt_enabled = 0_u32;
            let mut en_ret = 0_u32;
            if unsafe {
                GetTokenInformation(
                    token,
                    TokenVirtualizationEnabled,
                    Some((&raw mut virt_enabled).cast()),
                    4,
                    &raw mut en_ret,
                )
            }
            .is_ok()
            {
                MetricValue::available(if virt_enabled != 0 { 2 } else { 1 }) // Enabled / Disabled
            } else {
                MetricValue::available(1)
            }
        }
    } else {
        MetricValue::permission_denied()
    };

    // 3. TokenUser -> cached LookupAccountSidW
    let mut user = None;
    let mut user_len = 0_u32;
    let _ = unsafe { GetTokenInformation(token, TokenUser, None, 0, &raw mut user_len) };
    if user_len >= size_of::<TOKEN_USER>() as u32 {
        let mut buf = vec![0_u8; user_len as usize];
        if unsafe {
            GetTokenInformation(
                token,
                TokenUser,
                Some(buf.as_mut_ptr().cast()),
                user_len,
                &raw mut user_len,
            )
        }
        .is_ok()
        {
            let tu = unsafe { &*buf.as_ptr().cast::<TOKEN_USER>() };
            let sid: PSID = tu.User.Sid;
            if !sid.0.is_null() {
                let sid_len = unsafe { GetLengthSid(sid) } as usize;
                if sid_len > 0 && sid_len <= 128 {
                    let key =
                        unsafe { std::slice::from_raw_parts(sid.0.cast::<u8>(), sid_len) }.to_vec();
                    if let Some(cached) = sid_cache.get(&key) {
                        user = Some(cached.clone());
                    } else if let Some(resolved) = lookup_account_sid_name(sid) {
                        if sid_cache.len() >= 512 {
                            sid_cache.clear();
                        }
                        sid_cache.insert(key, resolved.clone());
                        user = Some(resolved);
                    }
                }
            }
        }
    }

    unsafe {
        let _ = CloseHandle(token);
    }
    (user, is_elevated, uac_virt)
}

fn lookup_account_sid_name(sid: PSID) -> Option<String> {
    let mut name_buf = [0_u16; 256];
    let mut name_len = name_buf.len() as u32;
    let mut domain_buf = [0_u16; 256];
    let mut domain_len = domain_buf.len() as u32;
    let mut use_kind = SID_NAME_USE(0);
    unsafe {
        LookupAccountSidW(
            PCWSTR::null(),
            sid,
            Some(PWSTR(name_buf.as_mut_ptr())),
            &raw mut name_len,
            Some(PWSTR(domain_buf.as_mut_ptr())),
            &raw mut domain_len,
            &raw mut use_kind,
        )
    }
    .ok()?;
    let name = OsString::from_wide(&name_buf[..(name_len as usize).min(name_buf.len())])
        .to_string_lossy()
        .trim()
        .to_string();
    let domain = OsString::from_wide(&domain_buf[..(domain_len as usize).min(domain_buf.len())])
        .to_string_lossy()
        .trim()
        .to_string();
    if name.is_empty() {
        return None;
    }
    if domain.is_empty() {
        Some(name)
    } else {
        Some(format!("{domain}\\{name}"))
    }
}

fn query_wts_process_users(sid_cache: &mut HashMap<Vec<u8>, String>) -> HashMap<u32, String> {
    let mut out = HashMap::new();
    let mut ptr: *mut WTS_PROCESS_INFOW = std::ptr::null_mut();
    let mut count = 0_u32;
    if unsafe {
        WTSEnumerateProcessesW(
            Some(WTS_CURRENT_SERVER_HANDLE),
            0,
            1,
            &raw mut ptr,
            &raw mut count,
        )
    }
    .is_err()
        || ptr.is_null()
    {
        return out;
    }

    let entries = unsafe { std::slice::from_raw_parts(ptr, count as usize) };
    for entry in entries {
        let sid = entry.pUserSid;
        if sid.0.is_null() {
            continue;
        }
        let sid_len = unsafe { GetLengthSid(sid) } as usize;
        if sid_len == 0 || sid_len > 128 {
            continue;
        }
        let key = unsafe { std::slice::from_raw_parts(sid.0.cast::<u8>(), sid_len) }.to_vec();
        if let Some(cached) = sid_cache.get(&key) {
            out.insert(entry.ProcessId, cached.clone());
        } else if let Some(resolved) = lookup_account_sid_name(sid) {
            if sid_cache.len() >= 512 {
                sid_cache.clear();
            }
            sid_cache.insert(key, resolved.clone());
            out.insert(entry.ProcessId, resolved);
        }
    }

    unsafe {
        WTSFreeMemory(ptr.cast());
    }
    out
}

fn query_process_appx_display_name(
    handle: HANDLE,
    image_name: &str,
    cache: &mut HashMap<String, Option<String>>,
) -> Option<String> {
    let mut len = 0_u32;
    let rc = unsafe { GetPackageFullName(handle, &raw mut len, None) };
    if rc != ERROR_INSUFFICIENT_BUFFER || !(2..=512).contains(&len) {
        return None;
    }
    let mut pfn_buf = vec![0_u16; len as usize];
    if unsafe { GetPackageFullName(handle, &raw mut len, Some(PWSTR(pfn_buf.as_mut_ptr()))) }
        != ERROR_SUCCESS
    {
        return None;
    }
    let pfn = utf16_slice_to_string(&pfn_buf);
    if pfn.is_empty() {
        return None;
    }
    let cache_key = format!("{pfn}|{}", image_name.to_ascii_lowercase());
    if let Some(cached) = cache.get(&cache_key) {
        return cached.clone();
    }

    let resolved = resolve_appx_manifest_display_name(&pfn, image_name);
    if cache.len() >= 512 {
        cache.clear();
    }
    cache.insert(cache_key, resolved.clone());
    resolved
}

fn resolve_appx_manifest_display_name(pfn: &str, image_name: &str) -> Option<String> {
    let pfn_w = to_wide_null(pfn);
    let mut path_len = 0_u32;
    let rc = unsafe { GetPackagePathByFullName(PCWSTR(pfn_w.as_ptr()), &raw mut path_len, None) };
    if rc != ERROR_INSUFFICIENT_BUFFER || !(2..=2048).contains(&path_len) {
        return None;
    }
    let mut path_buf = vec![0_u16; path_len as usize];
    if unsafe {
        GetPackagePathByFullName(
            PCWSTR(pfn_w.as_ptr()),
            &raw mut path_len,
            Some(PWSTR(path_buf.as_mut_ptr())),
        )
    } != ERROR_SUCCESS
    {
        return None;
    }
    let pkg_dir = utf16_slice_to_string(&path_buf);
    let manifest_path = Path::new(&pkg_dir).join("AppxManifest.xml");
    let xml = std::fs::read_to_string(manifest_path).ok()?;

    // Match ONLY the <Application Executable="...image_name"> block so framework/CBS sub-processes
    // (e.g. msedgewebview2.exe, SearchHost.exe) never inherit "DesktopPackageMetadata" or another app's title.
    let raw_name = extract_appx_app_display_name(&xml, image_name)?;
    let trimmed = raw_name.trim();
    if trimmed.is_empty()
        || trimmed.eq_ignore_ascii_case("DesktopPackageMetadata")
        || trimmed.eq_ignore_ascii_case("PackageMetadata")
    {
        return None;
    }
    let resolved = if trimmed.starts_with("ms-resource:") {
        let indirect = format!("@{{{pfn}?{trimmed}}}");
        load_indirect_string(&indirect).or_else(|| {
            let suffix = trimmed.trim_start_matches("ms-resource:");
            if !suffix.starts_with("//") {
                let alt = format!(
                    "@{{{pfn}?ms-resource:///Resources/{}}}",
                    suffix.trim_start_matches('/')
                );
                load_indirect_string(&alt)
            } else {
                None
            }
        })
    } else {
        Some(trimmed.to_string())
    };
    resolved.filter(|s| {
        let t = s.trim();
        !t.is_empty()
            && !t.eq_ignore_ascii_case("DesktopPackageMetadata")
            && !t.eq_ignore_ascii_case("PackageMetadata")
    })
}

fn extract_appx_app_display_name(xml: &str, image_name: &str) -> Option<String> {
    let target_lower = image_name.to_ascii_lowercase();
    let mut pos = 0;
    while let Some(idx) = xml[pos..].find("<Application ") {
        let app_start = pos + idx;
        let open_end = xml[app_start..].find('>')? + app_start;
        let open_tag = &xml[app_start..open_end];
        let block_end = xml[open_end..]
            .find("</Application>")
            .map_or(xml.len(), |i| open_end + i);

        if let Some(exec_val) = extract_attr_value(open_tag, "Executable") {
            let exec_file = exec_val
                .rsplit(['\\', '/'])
                .next()
                .unwrap_or(&exec_val)
                .to_ascii_lowercase();
            if exec_file == target_lower {
                let block = &xml[open_end..block_end];
                if let Some(ve_name) = extract_xml_attr(block, "VisualElements", "DisplayName") {
                    return Some(ve_name);
                }
            }
        }
        pos = block_end;
    }
    None
}

fn extract_attr_value(tag: &str, attr_name: &str) -> Option<String> {
    let needle = format!("{attr_name}=\"");
    let a_idx = tag.find(&needle)?;
    let val_start = a_idx + needle.len();
    let v_end = tag[val_start..].find('"')?;
    Some(tag[val_start..val_start + v_end].to_string())
}

fn extract_xml_attr(xml: &str, element_suffix: &str, attr_name: &str) -> Option<String> {
    let mut pos = 0;
    while let Some(idx) = xml[pos..].find(element_suffix) {
        let tag_start = pos + idx;
        let tag_end = xml[tag_start..].find('>')? + tag_start;
        let tag = &xml[tag_start..tag_end];
        if let Some(val) = extract_attr_value(tag, attr_name) {
            return Some(val);
        }
        pos = tag_end + 1;
    }
    None
}

fn load_indirect_string(source: &str) -> Option<String> {
    let src_w = to_wide_null(source);
    let mut out = [0_u16; 512];
    unsafe { SHLoadIndirectString(PCWSTR(src_w.as_ptr()), &mut out, None) }.ok()?;
    let s = utf16_slice_to_string(&out);
    (!s.is_empty()).then_some(s)
}

fn query_smbios_memory_info() -> SmbiosMemoryInfo {
    let size = unsafe { GetSystemFirmwareTable(RSMB, 0, None) } as usize;
    if size <= 8 || size > 4 * 1024 * 1024 {
        return SmbiosMemoryInfo::default();
    }
    let mut buf = vec![0_u8; size];
    let written = unsafe { GetSystemFirmwareTable(RSMB, 0, Some(&mut buf)) } as usize;
    if written <= 8 {
        return SmbiosMemoryInfo::default();
    }
    // RawSMBIOSData header: 8 bytes (Used20CallingMethod, Major, Minor, DmiRevision, Length: u32).
    let table_len = u32::from_le_bytes([buf[4], buf[5], buf[6], buf[7]]) as usize;
    let end = (8 + table_len).min(written);
    let data = &buf[8..end];

    let mut slots_total = 0_u32;
    let mut slots_used = 0_u32;
    let mut speed_mts: Option<u32> = None;
    let mut form_factor: Option<String> = None;

    let mut pos = 0_usize;
    while pos + 4 <= data.len() {
        let rec_type = data[pos];
        let rec_len = usize::from(data[pos + 1]);
        if rec_len < 4 || pos + rec_len > data.len() {
            break;
        }
        let rec = &data[pos..pos + rec_len];

        if rec_type == 16 && rec_len >= 15 {
            let num_devs = u16::from_le_bytes([rec[13], rec[14]]);
            slots_total = slots_total.saturating_add(u32::from(num_devs));
        } else if rec_type == 17 && rec_len >= 21 {
            let size_word = u16::from_le_bytes([rec[12], rec[13]]);
            let installed = size_word != 0 && size_word != 0xFFFF;
            if installed {
                slots_used = slots_used.saturating_add(1);
                if form_factor.is_none() && rec_len > 14 {
                    form_factor = match rec[14] {
                        0x09 => Some("DIMM".to_string()),
                        0x0D => Some("SODIMM".to_string()),
                        0x0B => Some("RIMM".to_string()),
                        0x0F => Some("Row of chips".to_string()),
                        _ => None,
                    };
                }
                let cfg_speed = if rec_len >= 34 {
                    u16::from_le_bytes([rec[32], rec[33]])
                } else {
                    0
                };
                let max_speed = if rec_len >= 23 {
                    u16::from_le_bytes([rec[21], rec[22]])
                } else {
                    0
                };
                let picked = if cfg_speed > 0 && cfg_speed != 0xFFFF {
                    u32::from(cfg_speed)
                } else if max_speed > 0 && max_speed != 0xFFFF {
                    u32::from(max_speed)
                } else {
                    0
                };
                if picked > 0 && speed_mts.is_none() {
                    speed_mts = Some(picked);
                }
            }
        } else if rec_type == 127 {
            break;
        }

        // Skip unformatted string-set terminated by double NUL.
        let mut next = pos + rec_len;
        while next + 1 < data.len() {
            if data[next] == 0 && data[next + 1] == 0 {
                next += 2;
                break;
            }
            next += 1;
        }
        if next <= pos {
            break;
        }
        pos = next;
    }

    SmbiosMemoryInfo {
        speed_mts,
        slots_used: (slots_used > 0).then_some(slots_used),
        slots_total: (slots_total > 0).then_some(slots_total.max(slots_used)),
        form_factor,
    }
}

fn query_pagefile_drives() -> Option<Vec<String>> {
    let mut cap = 8192_usize;
    let mut ret_len = 0_u32;
    for _ in 0..4 {
        let mut buf = vec![0_u64; cap.div_ceil(size_of::<u64>())];
        let byte_len = u32::try_from(buf.len() * size_of::<u64>()).ok()?;
        let status = unsafe {
            NtQuerySystemInformation(
                SYSTEM_PAGEFILE_INFORMATION_CLASS,
                buf.as_mut_ptr().cast(),
                byte_len,
                &raw mut ret_len,
            )
        };
        if status.is_ok() {
            let valid_len = if ret_len > 0 {
                (ret_len as usize).min(buf.len() * size_of::<u64>())
            } else {
                0
            };
            let mut drives = Vec::new();
            let base_ptr = buf.as_ptr().cast::<u8>();
            let buf_start = base_ptr as usize;
            let buf_end = buf_start.saturating_add(valid_len);
            let mut offset = 0_usize;
            while offset + size_of::<NtSystemPageFileInformation>() <= valid_len {
                let info = unsafe {
                    base_ptr
                        .add(offset)
                        .cast::<NtSystemPageFileInformation>()
                        .read_unaligned()
                };
                let name = extract_unicode_string_in_buf(info.page_file_name, buf_start, buf_end);
                // Typically "\??\C:\pagefile.sys"
                let stripped = name.strip_prefix(r"\??\").unwrap_or(&name);
                if let Some(prefix) = stripped.get(..2)
                    && prefix.as_bytes().get(1) == Some(&b':')
                {
                    drives.push(format!("{prefix}\\"));
                }
                if info.next_entry_offset == 0 {
                    break;
                }
                let next = offset.saturating_add(info.next_entry_offset as usize);
                if next <= offset || next >= valid_len {
                    break;
                }
                offset = next;
            }
            return Some(drives);
        }
        if status.0 == STATUS_INFO_LENGTH_MISMATCH {
            cap = (ret_len as usize).max(cap * 2).min(1024 * 1024);
            continue;
        }
        break;
    }
    None
}

fn query_process_image_path(handle: HANDLE) -> Option<String> {
    let mut buf = vec![0_u16; 1024];
    let mut len = u32::try_from(buf.len()).unwrap_or(1024);
    // SAFETY: `buf` is valid for `len` UTF-16 code units.
    unsafe {
        QueryFullProcessImageNameW(
            handle,
            PROCESS_NAME_WIN32,
            PWSTR(buf.as_mut_ptr()),
            &raw mut len,
        )
    }
    .ok()?;
    let used = (len as usize).min(buf.len());
    let path = OsString::from_wide(&buf[..used])
        .to_string_lossy()
        .into_owned();
    (!path.is_empty()).then_some(path)
}

fn query_process_efficiency_mode(handle: HANDLE) -> MetricValue<bool> {
    let mut state = PROCESS_POWER_THROTTLING_STATE {
        Version: PROCESS_POWER_THROTTLING_CURRENT_VERSION,
        ControlMask: 0,
        StateMask: 0,
    };
    // SAFETY: queries ProcessPowerThrottling into a properly sized struct.
    let res = unsafe {
        GetProcessInformation(
            handle,
            ProcessPowerThrottling,
            (&raw mut state).cast(),
            u32::try_from(size_of::<PROCESS_POWER_THROTTLING_STATE>()).unwrap_or(0),
        )
    };
    if res.is_ok() {
        MetricValue::available(
            (state.ControlMask & state.StateMask & PROCESS_POWER_THROTTLING_EXECUTION_SPEED) != 0,
        )
    } else {
        MetricValue::temporarily_unavailable()
    }
}

fn query_process_is_elevated(handle: HANDLE) -> MetricValue<bool> {
    let mut token = HANDLE::default();
    // SAFETY: opens process token for read-only elevation query.
    if unsafe { OpenProcessToken(handle, TOKEN_QUERY, &raw mut token) }.is_err() {
        return MetricValue::permission_denied();
    }
    let mut elev = TOKEN_ELEVATION::default();
    let mut ret_len = 0_u32;
    let ok = unsafe {
        GetTokenInformation(
            token,
            TokenElevation,
            Some((&raw mut elev).cast()),
            u32::try_from(size_of::<TOKEN_ELEVATION>()).unwrap_or(0),
            &raw mut ret_len,
        )
    }
    .is_ok();
    unsafe {
        let _ = CloseHandle(token);
    }
    if ok {
        MetricValue::available(elev.TokenIsElevated != 0)
    } else {
        MetricValue::permission_denied()
    }
}

fn query_pe_version_info(exe_path: &str) -> PeVersionInfo {
    let wide_path = to_wide_null(exe_path);
    let flags = FILE_VER_GET_LOCALISED | FILE_VER_GET_NEUTRAL;
    let mut handle = 0_u32;
    // SAFETY: GetFileVersionInfoSizeExW loads MUI-localized version resource size when available.
    let size =
        unsafe { GetFileVersionInfoSizeExW(flags, PCWSTR(wide_path.as_ptr()), &raw mut handle) };
    if size == 0 {
        return PeVersionInfo::default();
    }

    let mut data = vec![0_u8; size as usize];
    // SAFETY: `data` has capacity `size` bytes.
    if unsafe {
        GetFileVersionInfoExW(
            flags,
            PCWSTR(wide_path.as_ptr()),
            None,
            size,
            data.as_mut_ptr().cast(),
        )
    }
    .is_err()
    {
        return PeVersionInfo::default();
    }

    let user_lang = unsafe { GetUserDefaultUILanguage() };
    let mut raw_lang_cps: Vec<(u16, u16)> = Vec::new();
    let trans_key = to_wide_null(r"\VarFileInfo\Translation");
    let mut trans_ptr: *mut core::ffi::c_void = std::ptr::null_mut();
    let mut trans_len = 0_u32;
    // SAFETY: VerQueryValueW returns a pointer into `data`.
    if unsafe {
        VerQueryValueW(
            data.as_ptr().cast(),
            PCWSTR(trans_key.as_ptr()),
            &raw mut trans_ptr,
            &raw mut trans_len,
        )
    }
    .as_bool()
        && !trans_ptr.is_null()
        && trans_len >= 4
    {
        // SAFETY: read bytes to avoid any alignment assumptions on version resource sub-blocks.
        let bytes =
            unsafe { std::slice::from_raw_parts(trans_ptr.cast::<u8>(), trans_len as usize) };
        for chunk in bytes.as_chunks::<4>().0 {
            let lang = u16::from_ne_bytes([chunk[0], chunk[1]]);
            let cp = u16::from_ne_bytes([chunk[2], chunk[3]]);
            if !raw_lang_cps.contains(&(lang, cp)) {
                raw_lang_cps.push((lang, cp));
            }
        }
    }

    // Prioritize active user UI language (e.g. 0x0804 zh-CN), then primary language, then neutral/en-US.
    let mut lang_cps: Vec<(u16, u16)> = Vec::with_capacity(raw_lang_cps.len() + 4);
    lang_cps.push((user_lang, 0x04B0));
    raw_lang_cps.sort_by_key(|&(lang, _)| {
        if lang == user_lang {
            0_u8
        } else if (lang & 0x03FF) == (user_lang & 0x03FF) {
            1_u8
        } else if lang == 0x0000 {
            2_u8
        } else if lang == 0x0409 {
            3_u8
        } else {
            4_u8
        }
    });
    for pair in raw_lang_cps {
        if !lang_cps.contains(&pair) {
            lang_cps.push(pair);
        }
    }
    for fallback in [(0x0409_u16, 0x04B0_u16), (0x0409_u16, 0x04E4_u16)] {
        if !lang_cps.contains(&fallback) {
            lang_cps.push(fallback);
        }
    }

    PeVersionInfo {
        file_description: ver_query_string(&data, &lang_cps, "FileDescription"),
        company_name: ver_query_string(&data, &lang_cps, "CompanyName"),
    }
}

fn ver_query_string(data: &[u8], lang_cps: &[(u16, u16)], field: &str) -> Option<String> {
    for &(lang, cp) in lang_cps {
        let subblock = to_wide_null(&format!(r"\StringFileInfo\{lang:04x}{cp:04x}\{field}"));
        let mut ptr: *mut core::ffi::c_void = std::ptr::null_mut();
        let mut len_chars = 0_u32;
        // SAFETY: VerQueryValueW returns pointer into `data` and length in UTF-16 code units.
        if unsafe {
            VerQueryValueW(
                data.as_ptr().cast(),
                PCWSTR(subblock.as_ptr()),
                &raw mut ptr,
                &raw mut len_chars,
            )
        }
        .as_bool()
            && !ptr.is_null()
            && len_chars > 0
        {
            let byte_len = (len_chars as usize).saturating_mul(2);
            // SAFETY: VerQueryValueW guarantees `len_chars` UTF-16 code units are readable.
            let bytes = unsafe { std::slice::from_raw_parts(ptr.cast::<u8>(), byte_len) };
            let words: Vec<u16> = bytes
                .as_chunks::<2>()
                .0
                .iter()
                .map(|c| u16::from_ne_bytes(*c))
                .take_while(|&w| w != 0)
                .collect();
            let s = OsString::from_wide(&words)
                .to_string_lossy()
                .trim()
                .to_string();
            if !s.is_empty() {
                return Some(s);
            }
        }
    }
    None
}

#[derive(Default)]
struct VisibleWindowPids {
    titled: HashSet<u32>,
    explorer_folders: HashSet<u32>,
    uwp_hosted: HashSet<u32>,
}

fn enumerate_visible_window_pids() -> VisibleWindowPids {
    unsafe extern "system" fn enum_child_uwp(hwnd: HWND, lparam: LPARAM) -> BOOL {
        let state = unsafe { &mut *(lparam.0 as *mut VisibleWindowPids) };
        let mut class_buf = [0_u16; 64];
        let clen = unsafe { GetClassNameW(hwnd, &mut class_buf) };
        if clen > 0 {
            let cls = OsString::from_wide(&class_buf[..clen as usize])
                .to_string_lossy()
                .into_owned();
            if cls == "Windows.UI.Core.CoreWindow" {
                let mut child_pid = 0_u32;
                unsafe {
                    let _ = GetWindowThreadProcessId(hwnd, Some(&raw mut child_pid));
                }
                if child_pid != 0 {
                    state.uwp_hosted.insert(child_pid);
                }
            }
        }
        BOOL(1)
    }

    unsafe extern "system" fn enum_proc(hwnd: HWND, lparam: LPARAM) -> BOOL {
        let state = unsafe { &mut *(lparam.0 as *mut VisibleWindowPids) };
        if !unsafe { IsWindowVisible(hwnd).as_bool() } {
            return BOOL(1);
        }

        // Ignore owned popup/helper windows.
        if unsafe { GetWindow(hwnd, GW_OWNER) }.is_ok_and(|owner| !owner.0.is_null()) {
            return BOOL(1);
        }

        let ex_style = unsafe { GetWindowLongPtrW(hwnd, GWL_EXSTYLE) } as u32;
        if (ex_style & (WS_EX_TOOLWINDOW.0 | WS_EX_NOACTIVATE.0)) != 0 {
            return BOOL(1);
        }

        let mut cloaked = 0_u32;
        let cloak_ok = unsafe {
            DwmGetWindowAttribute(
                hwnd,
                DWMWA_CLOAKED,
                (&raw mut cloaked).cast(),
                u32::try_from(size_of::<u32>()).unwrap_or(4),
            )
        }
        .is_ok();
        if cloak_ok && cloaked != 0 {
            return BOOL(1);
        }

        let mut class_buf = [0_u16; 64];
        let clen = unsafe { GetClassNameW(hwnd, &mut class_buf) };
        let class_name = if clen > 0 {
            OsString::from_wide(&class_buf[..clen as usize])
                .to_string_lossy()
                .into_owned()
        } else {
            String::new()
        };

        let mut pid = 0_u32;
        unsafe {
            let _ = GetWindowThreadProcessId(hwnd, Some(&raw mut pid));
        }
        if pid == 0 {
            return BOOL(1);
        }

        if class_name == "CabinetWClass" || class_name == "ExploreWClass" {
            state.explorer_folders.insert(pid);
            return BOOL(1);
        }
        if class_name == "Progman" || class_name == "WorkerW" || class_name == "Shell_TrayWnd" {
            return BOOL(1);
        }
        if class_name == "ApplicationFrameWindow" {
            unsafe {
                let _ = EnumChildWindows(Some(hwnd), Some(enum_child_uwp), lparam);
            }
        }

        let title_len = unsafe { GetWindowTextLengthW(hwnd) };
        if title_len > 0 {
            state.titled.insert(pid);
        }
        BOOL(1)
    }

    let mut pids = VisibleWindowPids::default();
    // SAFETY: `pids` pointer lives for the entire synchronous EnumWindows call.
    unsafe {
        let _ = EnumWindows(Some(enum_proc), LPARAM((&raw mut pids) as isize));
    }
    pids
}

fn is_windows_system_binary(name: &str) -> bool {
    const SYSTEM_BINARIES: &[&str] = &[
        "csrss.exe",
        "dwm.exe",
        "winlogon.exe",
        "sihost.exe",
        "ctfmon.exe",
        "conhost.exe",
        "taskhostw.exe",
        "svchost.exe",
        "RuntimeBroker.exe",
        "dllhost.exe",
        "fontdrvhost.exe",
        "smss.exe",
        "wininit.exe",
        "services.exe",
        "lsass.exe",
        "spoolsv.exe",
        "WUDFHost.exe",
        "audiodg.exe",
        "dasHost.exe",
        "WmiPrvSE.exe",
        "SearchIndexer.exe",
        "Registry",
        "Memory Compression",
        "Secure System",
        "System",
        "System Idle Process",
    ];
    SYSTEM_BINARIES
        .iter()
        .any(|bin| name.eq_ignore_ascii_case(bin))
}

fn classify_windows_process_tier(
    pid: u32,
    name: &str,
    _exe_path: Option<&str>,
    visible_windows: &VisibleWindowPids,
) -> ProcessTier {
    if pid <= 4 || is_windows_system_binary(name) {
        return ProcessTier::System;
    }

    if name.eq_ignore_ascii_case("explorer.exe") {
        // Put explorer.exe under Apps when any File Explorer folder window is open (matching Win11),
        // otherwise under Windows processes.
        return if !visible_windows.explorer_folders.is_empty() {
            ProcessTier::App
        } else {
            ProcessTier::System
        };
    }

    let is_app_window =
        visible_windows.titled.contains(&pid) || visible_windows.uwp_hosted.contains(&pid);
    if is_app_window {
        ProcessTier::App
    } else {
        ProcessTier::Background
    }
}

fn query_physical_drive_hardware(drive_num: u32) -> PhysicalDriveHardwareInfo {
    let path = to_wide_null(&format!(r"\\.\PhysicalDrive{drive_num}"));
    // SAFETY: dwDesiredAccess = 0 queries device metadata without requiring admin rights.
    let Ok(handle) = (unsafe {
        CreateFileW(
            PCWSTR(path.as_ptr()),
            0,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            None,
            OPEN_EXISTING,
            FILE_FLAGS_AND_ATTRIBUTES(0),
            None,
        )
    }) else {
        return PhysicalDriveHardwareInfo {
            model: None,
            disk_type: DiskType::Unknown,
            is_removable: false,
            capacity_bytes: None,
        };
    };

    let mut model = None;
    let mut bus_type = STORAGE_BUS_TYPE(0);
    let mut is_removable = false;

    let dev_query = STORAGE_PROPERTY_QUERY {
        PropertyId: StorageDeviceProperty,
        QueryType: PropertyStandardQuery,
        AdditionalParameters: [0],
    };
    let mut dev_buf = vec![0_u8; 4096];
    let mut bytes_returned = 0_u32;
    // SAFETY: passes valid STORAGE_PROPERTY_QUERY input and 4096-byte output buffer.
    if unsafe {
        DeviceIoControl(
            handle,
            IOCTL_STORAGE_QUERY_PROPERTY,
            Some((&raw const dev_query).cast()),
            u32::try_from(size_of::<STORAGE_PROPERTY_QUERY>()).unwrap_or(0),
            Some(dev_buf.as_mut_ptr().cast()),
            u32::try_from(dev_buf.len()).unwrap_or(0),
            Some(&raw mut bytes_returned),
            None,
        )
    }
    .is_ok()
        && (bytes_returned as usize) >= size_of::<STORAGE_DEVICE_DESCRIPTOR>()
    {
        let valid_len = (bytes_returned as usize).min(dev_buf.len());
        let valid_slice = &dev_buf[..valid_len];
        // SAFETY: valid_len >= size_of::<STORAGE_DEVICE_DESCRIPTOR>().
        let desc = unsafe {
            valid_slice
                .as_ptr()
                .cast::<STORAGE_DEVICE_DESCRIPTOR>()
                .read_unaligned()
        };
        bus_type = desc.BusType;
        is_removable = desc.RemovableMedia != 0;

        let vendor = read_cstr_at_offset(valid_slice, desc.VendorIdOffset);
        let product = read_cstr_at_offset(valid_slice, desc.ProductIdOffset);
        model = match (vendor, product) {
            (Some(v), Some(p)) => {
                if p.to_ascii_lowercase().starts_with(&v.to_ascii_lowercase()) {
                    Some(p)
                } else {
                    Some(format!("{v} {p}"))
                }
            }
            (None, Some(p)) => Some(p),
            (Some(v), None) => Some(v),
            (None, None) => None,
        };
    }

    let seek_query = STORAGE_PROPERTY_QUERY {
        PropertyId: StorageDeviceSeekPenaltyProperty,
        QueryType: PropertyStandardQuery,
        AdditionalParameters: [0],
    };
    let mut seek_desc = DEVICE_SEEK_PENALTY_DESCRIPTOR::default();
    let mut seek_returned = 0_u32;
    let incurs_seek_penalty = if unsafe {
        DeviceIoControl(
            handle,
            IOCTL_STORAGE_QUERY_PROPERTY,
            Some((&raw const seek_query).cast()),
            u32::try_from(size_of::<STORAGE_PROPERTY_QUERY>()).unwrap_or(0),
            Some((&raw mut seek_desc).cast()),
            u32::try_from(size_of::<DEVICE_SEEK_PENALTY_DESCRIPTOR>()).unwrap_or(0),
            Some(&raw mut seek_returned),
            None,
        )
    }
    .is_ok()
        && (seek_returned as usize) >= size_of::<DEVICE_SEEK_PENALTY_DESCRIPTOR>()
    {
        Some(seek_desc.IncursSeekPenalty != 0)
    } else {
        None
    };

    let mut len_info = GET_LENGTH_INFORMATION::default();
    let mut len_returned = 0_u32;
    let capacity_bytes = if unsafe {
        DeviceIoControl(
            handle,
            IOCTL_DISK_GET_LENGTH_INFO,
            None,
            0,
            Some((&raw mut len_info).cast()),
            u32::try_from(size_of::<GET_LENGTH_INFORMATION>()).unwrap_or(0),
            Some(&raw mut len_returned),
            None,
        )
    }
    .is_ok()
        && len_info.Length > 0
    {
        Some(len_info.Length as u64)
    } else {
        None
    };

    // SAFETY: closes handle opened by CreateFileW.
    unsafe {
        let _ = CloseHandle(handle);
    }

    let disk_type = if bus_type == BusTypeNvme {
        DiskType::NvmeSsd
    } else if bus_type == BusTypeVirtual || bus_type == BusTypeFileBackedVirtual {
        DiskType::Virtual
    } else if is_removable {
        DiskType::Removable
    } else {
        match incurs_seek_penalty {
            Some(false) => DiskType::Ssd,
            Some(true) => DiskType::Hdd,
            None => DiskType::Unknown,
        }
    };

    PhysicalDriveHardwareInfo {
        model,
        disk_type,
        is_removable,
        capacity_bytes,
    }
}

fn read_cstr_at_offset(buf: &[u8], offset: u32) -> Option<String> {
    let start = usize::try_from(offset).ok()?;
    if start == 0 || start >= buf.len() {
        return None;
    }
    let slice = &buf[start..];
    let end = slice.iter().position(|&b| b == 0).unwrap_or(slice.len());
    let text = String::from_utf8_lossy(&slice[..end]).trim().to_string();
    (!text.is_empty()).then_some(text)
}

struct WinAdapterInfo {
    friendly_name: String,
    description: String,
    interface_type: NetworkInterfaceType,
    oper_state: NetworkOperState,
    mac_address: String,
    ipv4_addresses: Vec<String>,
    ipv6_addresses: Vec<String>,
    mtu: u64,
    link_speed_rx_bps: MetricValue<u64>,
    link_speed_tx_bps: MetricValue<u64>,
}

fn query_windows_adapter_addresses() -> Vec<WinAdapterInfo> {
    let mut buf_len = 16_384_u32;
    let mut buf: Vec<u64>;

    let mut attempt = 0_u8;
    loop {
        let words = (buf_len as usize).div_ceil(size_of::<u64>());
        buf = vec![0_u64; words];
        buf_len = u32::try_from(buf.len().saturating_mul(size_of::<u64>())).unwrap_or(u32::MAX);

        // SAFETY: `buf` is 8-byte aligned with capacity `buf_len` bytes.
        let rc = unsafe {
            GetAdaptersAddresses(
                u32::from(AF_UNSPEC.0),
                GAA_FLAG_INCLUDE_PREFIX,
                None,
                Some(buf.as_mut_ptr().cast::<IP_ADAPTER_ADDRESSES_LH>()),
                &raw mut buf_len,
            )
        };

        if rc == ERROR_SUCCESS.0 {
            break;
        }
        if rc == ERROR_BUFFER_OVERFLOW.0 && attempt < 4 && buf_len > 0 {
            attempt += 1;
            continue;
        }
        return Vec::new();
    }

    let mut out = Vec::new();
    let mut cur = buf.as_ptr().cast::<IP_ADAPTER_ADDRESSES_LH>();

    while !cur.is_null() {
        // SAFETY: `cur` walks the valid linked list populated by GetAdaptersAddresses inside `buf`.
        let adapter = unsafe { &*cur };
        let friendly_name = unsafe { pwstr_to_string(adapter.FriendlyName) };
        let description = unsafe { pwstr_to_string(adapter.Description) };

        let interface_type = match adapter.IfType {
            IF_TYPE_ETHERNET_CSMACD | 62 | 69 | 117 => NetworkInterfaceType::Ethernet,
            IF_TYPE_IEEE80211 => NetworkInterfaceType::Wifi,
            IF_TYPE_SOFTWARE_LOOPBACK => NetworkInterfaceType::Loopback,
            IF_TYPE_TUNNEL | IF_TYPE_PROP_VIRTUAL => NetworkInterfaceType::Virtual,
            IF_TYPE_WWANPP | IF_TYPE_WWANPP2 => NetworkInterfaceType::Cellular,
            _ => {
                let by_name = classify_interface_type(&friendly_name);
                if by_name != NetworkInterfaceType::Unknown {
                    by_name
                } else {
                    classify_interface_type(&description)
                }
            }
        };

        let oper_state = match adapter.OperStatus {
            s if s == IfOperStatusUp => NetworkOperState::Up,
            s if s == IfOperStatusDown => NetworkOperState::Down,
            s if s == IfOperStatusDormant => NetworkOperState::Dormant,
            s if s == IfOperStatusLowerLayerDown => NetworkOperState::LowerLayerDown,
            _ => NetworkOperState::Unknown,
        };

        let mac_address = if adapter.PhysicalAddressLength > 0 {
            let len = (adapter.PhysicalAddressLength as usize).min(adapter.PhysicalAddress.len());
            adapter.PhysicalAddress[..len]
                .iter()
                .map(|b| format!("{b:02x}"))
                .collect::<Vec<_>>()
                .join(":")
        } else {
            String::new()
        };

        let mut ipv4_addresses = Vec::new();
        let mut ipv6_addresses = Vec::new();
        let mut ua_ptr = adapter.FirstUnicastAddress;
        while !ua_ptr.is_null() {
            // SAFETY: unicast address list lives inside `buf`.
            let ua = unsafe { &*ua_ptr };
            let sock = ua.Address.lpSockaddr;
            let sock_len = ua.Address.iSockaddrLength;
            if !sock.is_null() && sock_len > 0 {
                // SAFETY: `sock` points to a valid SOCKADDR header.
                let family = unsafe { (*sock).sa_family };
                if family == AF_INET && (sock_len as usize) >= size_of::<SOCKADDR_IN>() {
                    // SAFETY: family == AF_INET and length verified.
                    let sin = unsafe { sock.cast::<SOCKADDR_IN>().read_unaligned() };
                    let b = unsafe { sin.sin_addr.S_un.S_un_b };
                    let ip = Ipv4Addr::new(b.s_b1, b.s_b2, b.s_b3, b.s_b4);
                    ipv4_addresses.push(format!("{ip}/{}", ua.OnLinkPrefixLength));
                } else if family == AF_INET6 && (sock_len as usize) >= size_of::<SOCKADDR_IN6>() {
                    // SAFETY: family == AF_INET6 and length verified.
                    let sin6 = unsafe { sock.cast::<SOCKADDR_IN6>().read_unaligned() };
                    let ip = Ipv6Addr::from(unsafe { sin6.sin6_addr.u.Byte });
                    ipv6_addresses.push(format!("{ip}/{}", ua.OnLinkPrefixLength));
                }
            }
            ua_ptr = ua.Next;
        }

        // Prefer global unicast IPv6 addresses ahead of link-local (fe80::) so UI displays routable IPv6 first.
        ipv6_addresses.sort_by_key(|addr| {
            let lower = addr.to_ascii_lowercase();
            if lower.starts_with("fe80:") {
                2_u8
            } else if lower.starts_with("fc") || lower.starts_with("fd") {
                1_u8
            } else {
                0_u8
            }
        });

        let mtu = if adapter.Mtu == u32::MAX {
            0
        } else {
            u64::from(adapter.Mtu)
        };

        let link_speed_rx_bps =
            if adapter.ReceiveLinkSpeed > 0 && adapter.ReceiveLinkSpeed != u64::MAX {
                MetricValue::available(adapter.ReceiveLinkSpeed)
            } else {
                MetricValue::unsupported()
            };
        let link_speed_tx_bps =
            if adapter.TransmitLinkSpeed > 0 && adapter.TransmitLinkSpeed != u64::MAX {
                MetricValue::available(adapter.TransmitLinkSpeed)
            } else {
                MetricValue::unsupported()
            };

        out.push(WinAdapterInfo {
            friendly_name,
            description,
            interface_type,
            oper_state,
            mac_address,
            ipv4_addresses,
            ipv6_addresses,
            mtu,
            link_speed_rx_bps,
            link_speed_tx_bps,
        });

        cur = adapter.Next;
    }

    out
}

fn detect_windows_virtualization() -> (bool, MetricValue<bool>) {
    let is_vm = detect_windows_vm();
    // SAFETY: IsProcessorFeaturePresent is a safe read-only Win32 query.
    let virt_fw = unsafe { IsProcessorFeaturePresent(PF_VIRT_FIRMWARE_ENABLED) }.as_bool();
    let virtualization_enabled = if virt_fw {
        MetricValue::available(true)
    } else if is_vm || cfg!(target_arch = "aarch64") {
        // Inside VMs (or ARM64 EL1 guests without exposed EL2 virtualization), firmware feature
        // leaf is not reliably exposed; report honest Unsupported instead of misleading "Disabled".
        MetricValue::unsupported()
    } else {
        MetricValue::available(false)
    };
    (is_vm, virtualization_enabled)
}

fn detect_windows_vm() -> bool {
    let bios_keys = [
        read_hklm_string(r"HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer"),
        read_hklm_string(r"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName"),
    ];
    for val in bios_keys.into_iter().flatten() {
        let lower = val.to_ascii_lowercase();
        if lower.contains("vmware")
            || lower.contains("parallels")
            || lower.contains("virtualbox")
            || lower.contains("innotek")
            || lower.contains("qemu")
            || lower.contains("kvm")
            || lower.contains("xen")
            || lower.contains("virtual machine")
        {
            return true;
        }
    }

    #[cfg(target_arch = "x86_64")]
    {
        // CPUID leaf 1 ECX bit 31 = Hypervisor Present bit.
        // On bare-metal Win11 PCs with Hyper-V/WSL2/VBS enabled, Microsoft Hv exposes the root
        // partition with CreatePartitions (leaf 0x40000003 EBX bit 0) set — do NOT misclassify as VM.
        let leaf1 = core::arch::x86_64::__cpuid(1);
        if (leaf1.ecx & (1 << 31)) != 0 {
            let hv0 = core::arch::x86_64::__cpuid(0x4000_0000);
            let mut vendor = [0_u8; 12];
            vendor[0..4].copy_from_slice(&hv0.ebx.to_le_bytes());
            vendor[4..8].copy_from_slice(&hv0.ecx.to_le_bytes());
            vendor[8..12].copy_from_slice(&hv0.edx.to_le_bytes());
            if &vendor == b"Microsoft Hv" {
                if hv0.eax >= 0x4000_0003 {
                    let hv3 = core::arch::x86_64::__cpuid(0x4000_0003);
                    // Root partition (bare-metal host running Hyper-V/VBS) has CreatePartitions bit 0 set.
                    return (hv3.ebx & 1) == 0;
                }
                return false;
            }
            return true;
        }
    }

    false
}

fn read_hklm_string(subkey: &str, value_name: &str) -> Option<String> {
    let subkey_w = to_wide_null(subkey);
    let val_w = to_wide_null(value_name);
    let mut hkey = HKEY::default();
    // SAFETY: read-only HKLM registry lookup.
    if unsafe {
        RegOpenKeyExW(
            HKEY_LOCAL_MACHINE,
            PCWSTR(subkey_w.as_ptr()),
            None,
            KEY_READ,
            &raw mut hkey,
        )
    } != ERROR_SUCCESS
    {
        return None;
    }

    let mut buf = vec![0_u8; 512];
    let mut len = u32::try_from(buf.len()).unwrap_or(512);
    let rc = unsafe {
        RegQueryValueExW(
            hkey,
            PCWSTR(val_w.as_ptr()),
            None,
            None,
            Some(buf.as_mut_ptr()),
            Some(&raw mut len),
        )
    };
    unsafe {
        let _ = RegCloseKey(hkey);
    }
    if rc != ERROR_SUCCESS || len < 2 {
        return None;
    }
    let words: Vec<u16> = buf[..(len as usize).min(buf.len())]
        .as_chunks::<2>()
        .0
        .iter()
        .map(|c| u16::from_le_bytes(*c))
        .take_while(|&w| w != 0)
        .collect();
    let s = OsString::from_wide(&words)
        .to_string_lossy()
        .trim()
        .to_string();
    (!s.is_empty()).then_some(s)
}

fn expand_windows_env_vars(input: &str) -> String {
    if !input.contains('%') {
        return input.to_string();
    }
    let wide = to_wide_null(input);
    // SAFETY: first call with None queries required UTF-16 buffer length including NUL.
    let needed = unsafe { ExpandEnvironmentStringsW(PCWSTR(wide.as_ptr()), None) };
    if needed == 0 {
        return input.to_string();
    }
    let mut out = vec![0_u16; needed as usize];
    // SAFETY: `out` has capacity `needed` UTF-16 code units.
    let written = unsafe { ExpandEnvironmentStringsW(PCWSTR(wide.as_ptr()), Some(&mut out)) };
    if written == 0 {
        return input.to_string();
    }
    utf16_slice_to_string(&out)
}

fn extract_executable_path(raw_cmd: &str) -> Option<String> {
    let trimmed = raw_cmd.trim();
    if trimmed.is_empty() {
        return None;
    }

    let expanded = expand_windows_env_vars(trimmed);
    let candidate = if let Some(rest) = expanded.strip_prefix('"') {
        let end = rest.find('"')?;
        rest[..end].trim().to_string()
    } else if Path::new(&expanded).is_file() {
        expanded
    } else {
        let lower = expanded.to_ascii_lowercase();
        let mut found_exe = None;
        let mut search_from = 0_usize;
        while let Some(rel) = lower[search_from..].find(".exe") {
            let end = search_from + rel + 4;
            let boundary_ok = expanded
                .as_bytes()
                .get(end)
                .is_none_or(|b| b.is_ascii_whitespace() || *b == b'"');
            if boundary_ok {
                let slice = expanded[..end].trim();
                if Path::new(slice).is_file() || found_exe.is_none() {
                    found_exe = Some(slice.to_string());
                    if Path::new(slice).is_file() {
                        break;
                    }
                }
            }
            search_from = end;
        }
        match found_exe {
            Some(p) => p,
            None => expanded
                .split_whitespace()
                .next()
                .unwrap_or_default()
                .to_string(),
        }
    };

    if candidate.is_empty() {
        return None;
    }

    if !candidate.contains('\\') && !candidate.contains('/') {
        for base in [r"%SystemRoot%\System32\", r"%SystemRoot%\"] {
            let resolved = expand_windows_env_vars(&format!("{base}{candidate}"));
            if Path::new(&resolved).is_file() {
                return Some(resolved);
            }
        }
    }

    Some(candidate)
}

fn open_process_checked(
    access: windows::Win32::System::Threading::PROCESS_ACCESS_RIGHTS,
    pid: u32,
) -> Result<HANDLE, CoreError> {
    // SAFETY: OpenProcess returns a Win32 process handle or error.
    unsafe { OpenProcess(access, false, pid) }
        .map_err(|e| CoreError::PermissionDenied(format!("OpenProcess(PID {pid}) failed: {e}")))
}

fn terminate_pid_direct(pid: u32) -> Result<(), CoreError> {
    let handle = open_process_checked(PROCESS_TERMINATE, pid)?;
    // SAFETY: TerminateProcess directly terminates the process without spawning taskkill.exe.
    let res = unsafe { TerminateProcess(handle, 1) };
    unsafe {
        let _ = CloseHandle(handle);
    }
    res.map_err(|e| CoreError::PlatformError(format!("TerminateProcess(PID {pid}) failed: {e}")))
}

fn post_wm_close_to_pid(target_pid: u32) -> bool {
    struct CloseCtx {
        target_pid: u32,
        posted: bool,
    }
    unsafe extern "system" fn enum_proc(hwnd: HWND, lparam: LPARAM) -> BOOL {
        let ctx = unsafe { &mut *(lparam.0 as *mut CloseCtx) };
        let mut pid = 0_u32;
        unsafe {
            let _ = GetWindowThreadProcessId(hwnd, Some(&raw mut pid));
            if pid == ctx.target_pid
                && IsWindowVisible(hwnd).as_bool()
                && PostMessageW(Some(hwnd), WM_CLOSE, WPARAM(0), LPARAM(0)).is_ok()
            {
                ctx.posted = true;
            }
        }
        BOOL(1)
    }

    let mut ctx = CloseCtx {
        target_pid,
        posted: false,
    };
    // SAFETY: callback pointer remains valid for the duration of EnumWindows.
    unsafe {
        let _ = EnumWindows(Some(enum_proc), LPARAM((&raw mut ctx) as isize));
    }
    ctx.posted
}

fn collect_descendants_bottom_up(system: &System, root_pid: u32) -> Vec<u32> {
    let mut children_map: HashMap<u32, Vec<u32>> = HashMap::new();
    for (pid, proc_info) in system.processes() {
        if let Some(ppid) = proc_info.parent() {
            children_map
                .entry(ppid.as_u32())
                .or_default()
                .push(pid.as_u32());
        }
    }
    let mut postorder = Vec::new();
    let mut stack = vec![(root_pid, false)];
    let mut seen = HashSet::new();
    seen.insert(root_pid);
    while let Some((pid, expanded)) = stack.pop() {
        if expanded {
            if pid != root_pid {
                postorder.push(pid);
            }
            continue;
        }
        stack.push((pid, true));
        if let Some(kids) = children_map.get(&pid) {
            for &kid in kids {
                if seen.insert(kid) {
                    stack.push((kid, false));
                }
            }
        }
    }
    postorder
}

fn detect_windows_privilege() -> PrivilegeLevel {
    let mut token = HANDLE::default();
    // SAFETY: OpenProcessToken on current process pseudo-handle.
    if unsafe { OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &raw mut token) }.is_err() {
        return PrivilegeLevel::Standard;
    }
    let mut elev = TOKEN_ELEVATION::default();
    let mut ret_len = 0_u32;
    let ok = unsafe {
        GetTokenInformation(
            token,
            TokenElevation,
            Some((&raw mut elev).cast()),
            u32::try_from(size_of::<TOKEN_ELEVATION>()).unwrap_or(0),
            &raw mut ret_len,
        )
    }
    .is_ok();
    unsafe {
        let _ = CloseHandle(token);
    }
    if ok && elev.TokenIsElevated != 0 {
        PrivilegeLevel::Elevated
    } else {
        PrivilegeLevel::Standard
    }
}

fn query_performance_info() -> Option<PERFORMANCE_INFORMATION> {
    let mut pi = PERFORMANCE_INFORMATION {
        cb: u32::try_from(size_of::<PERFORMANCE_INFORMATION>()).ok()?,
        ..PERFORMANCE_INFORMATION::default()
    };
    // SAFETY: K32GetPerformanceInfo populates PERFORMANCE_INFORMATION of size `cb`.
    if !unsafe { K32GetPerformanceInfo(&raw mut pi, pi.cb) }.as_bool() {
        return None;
    }
    Some(pi)
}

fn query_cpu_topology() -> CpuTopologyInfo {
    let mut info = CpuTopologyInfo::default();
    let mut buf_len = 0_u32;
    // SAFETY: first call with null buffer queries required byte length.
    let _ = unsafe { GetLogicalProcessorInformationEx(RelationAll, None, &raw mut buf_len) };
    if buf_len == 0 {
        return info;
    }

    let mut buf = vec![0_u8; buf_len as usize];
    // SAFETY: `buf` has length `buf_len` bytes.
    if unsafe {
        GetLogicalProcessorInformationEx(
            RelationAll,
            Some(
                buf.as_mut_ptr()
                    .cast::<SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX>(),
            ),
            &raw mut buf_len,
        )
    }
    .is_err()
    {
        return info;
    }

    let mut offset = 0_usize;
    let total_len = buf_len as usize;
    while offset + 8 <= total_len {
        let rec_size = u32::from_ne_bytes([
            buf[offset + 4],
            buf[offset + 5],
            buf[offset + 6],
            buf[offset + 7],
        ]) as usize;
        if rec_size < 8 || offset.saturating_add(rec_size) > total_len {
            break;
        }
        if offset + size_of::<SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX>() <= total_len {
            // SAFETY: bounds verified against `total_len`; `read_unaligned` handles arbitrary alignment.
            let rec = unsafe {
                buf.as_ptr()
                    .add(offset)
                    .cast::<SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX>()
                    .read_unaligned()
            };
            match rec.Relationship.0 {
                0 => info.physical_cores = info.physical_cores.saturating_add(1),
                2 => {
                    let cache = unsafe { rec.Anonymous.Cache };
                    match cache.Level {
                        1 => {
                            info.l1_bytes = info.l1_bytes.saturating_add(u64::from(cache.CacheSize))
                        }
                        2 => {
                            info.l2_bytes = info.l2_bytes.saturating_add(u64::from(cache.CacheSize))
                        }
                        3 => {
                            info.l3_bytes = info.l3_bytes.saturating_add(u64::from(cache.CacheSize))
                        }
                        _ => {}
                    }
                }
                3 => info.sockets = info.sockets.saturating_add(1),
                _ => {}
            }
        }
        offset = offset.saturating_add(rec_size);
    }

    info
}

struct WinProcDetails {
    not_found: bool,
    start_time_ns: Option<u64>,
    handle_count: MetricValue<u32>,
    priority_base: MetricValue<i32>,
    efficiency_mode: MetricValue<bool>,
    is_elevated: MetricValue<bool>,
}

fn query_windows_process_details(pid: u32, include_handles: bool) -> WinProcDetails {
    // SAFETY: OpenProcess with limited query permissions works on most non-PPL processes.
    let handle = unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) }
        .or_else(|_| unsafe { OpenProcess(PROCESS_QUERY_INFORMATION, false, pid) });
    let Ok(h) = handle else {
        let not_found = unsafe { GetLastError() } == ERROR_INVALID_PARAMETER;
        return WinProcDetails {
            not_found,
            start_time_ns: None,
            handle_count: MetricValue::permission_denied(),
            priority_base: MetricValue::permission_denied(),
            efficiency_mode: MetricValue::permission_denied(),
            is_elevated: MetricValue::permission_denied(),
        };
    };

    let mut creation = FILETIME::default();
    let mut exit = FILETIME::default();
    let mut kernel = FILETIME::default();
    let mut user = FILETIME::default();
    let start_time_ns = if unsafe {
        GetProcessTimes(
            h,
            &raw mut creation,
            &raw mut exit,
            &raw mut kernel,
            &raw mut user,
        )
    }
    .is_ok()
    {
        let ticks100ns =
            (u64::from(creation.dwHighDateTime) << 32) | u64::from(creation.dwLowDateTime);
        Some(ticks100ns.saturating_mul(100))
    } else {
        None
    };

    let handle_count = if include_handles {
        let mut cnt = 0_u32;
        if unsafe { GetProcessHandleCount(h, &raw mut cnt) }.is_ok() {
            MetricValue::available(cnt)
        } else {
            MetricValue::permission_denied()
        }
    } else {
        MetricValue::temporarily_unavailable()
    };

    let prio = unsafe { GetPriorityClass(h) };
    let priority_base = map_win32_priority_class_to_base(prio)
        .map_or_else(MetricValue::permission_denied, MetricValue::available);

    let efficiency_mode = query_process_efficiency_mode(h);
    let is_elevated = query_process_is_elevated(h);

    unsafe {
        let _ = CloseHandle(h);
    }

    WinProcDetails {
        not_found: false,
        start_time_ns,
        handle_count,
        priority_base,
        efficiency_mode,
        is_elevated,
    }
}

fn query_process_session_id(pid: u32) -> Option<u32> {
    let mut sid = 0_u32;
    // SAFETY: ProcessIdToSessionId writes the WTS session ID.
    unsafe { ProcessIdToSessionId(pid, &raw mut sid) }.ok()?;
    Some(sid)
}

fn read_startup_approved_map(root: HKEY, subkey_str: &str) -> HashMap<String, bool> {
    let mut map = HashMap::new();
    let subkey = to_wide_null(subkey_str);
    let mut hkey = HKEY::default();
    if unsafe { RegOpenKeyExW(root, PCWSTR(subkey.as_ptr()), None, KEY_READ, &raw mut hkey) }
        != ERROR_SUCCESS
    {
        return map;
    }
    let mut idx = 0_u32;
    loop {
        let mut name_buf = vec![0_u16; 512];
        let mut name_len = u32::try_from(name_buf.len()).unwrap_or(512);
        let mut data_buf = [0_u8; 32];
        let mut data_len = u32::try_from(data_buf.len()).unwrap_or(32);
        let rc = unsafe {
            RegEnumValueW(
                hkey,
                idx,
                Some(PWSTR(name_buf.as_mut_ptr())),
                &raw mut name_len,
                None,
                None,
                Some(data_buf.as_mut_ptr()),
                Some(&raw mut data_len),
            )
        };
        if rc != ERROR_SUCCESS {
            break;
        }
        idx += 1;
        if data_len >= 1 {
            let name = OsString::from_wide(&name_buf[..name_len as usize])
                .to_string_lossy()
                .into_owned();
            // Even low nibble (0x02, 0x06) = enabled; odd (0x03, 0x07) = disabled.
            let enabled = (data_buf[0] & 0x01) == 0;
            map.insert(name.to_ascii_lowercase(), enabled);
        }
    }
    unsafe {
        let _ = RegCloseKey(hkey);
    }
    map
}

fn collect_wts_sessions(processes: &[ProcessSnapshot]) -> Vec<UserSessionInfo> {
    struct Agg {
        count: u32,
        cpu: f64,
        mem: u64,
        disk: f64,
        has_disk: bool,
    }
    let mut per_sid: HashMap<String, Agg> = HashMap::new();
    for p in processes {
        let Some(sid) = p.session_id.as_ref() else {
            continue;
        };
        // Exclude system/DWM/UMFD accounts from interactive user session rollups (matching Win11 Users tab).
        if let Some(ref usr) = p.user {
            let bare = usr.rsplit('\\').next().unwrap_or(usr);
            let upper = bare.to_ascii_uppercase();
            if upper == "SYSTEM"
                || upper == "LOCAL SERVICE"
                || upper == "NETWORK SERVICE"
                || upper.starts_with("DWM-")
                || upper.starts_with("UMFD-")
            {
                continue;
            }
        }
        let e = per_sid.entry(sid.clone()).or_insert(Agg {
            count: 0,
            cpu: 0.0,
            mem: 0,
            disk: 0.0,
            has_disk: false,
        });
        e.count = e.count.saturating_add(1);
        if let Some(c) = p.cpu_pct.copied_value() {
            e.cpu += c;
        }
        if let Some(m) = p.memory_working_bytes.copied_value() {
            e.mem = e.mem.saturating_add(m);
        }
        if let Some(r) = p.disk_read_bytes_per_sec.copied_value() {
            e.disk += r;
            e.has_disk = true;
        }
        if let Some(w) = p.disk_write_bytes_per_sec.copied_value() {
            e.disk += w;
            e.has_disk = true;
        }
    }

    let mut sessions = Vec::new();
    let mut p_info: *mut WTS_SESSION_INFOW = std::ptr::null_mut();
    let mut count = 0_u32;
    // SAFETY: WTSEnumerateSessionsW allocates session array freed via WTSFreeMemory.
    if unsafe {
        WTSEnumerateSessionsW(
            Some(WTS_CURRENT_SERVER_HANDLE),
            0,
            1,
            &raw mut p_info,
            &raw mut count,
        )
    }
    .is_err()
        || p_info.is_null()
    {
        return sessions;
    }

    let slice = unsafe { std::slice::from_raw_parts(p_info, count as usize) };
    for s in slice {
        let username = wts_query_string(s.SessionId, WTSUserName).unwrap_or_default();
        if username.is_empty() {
            continue;
        }
        let domain = wts_query_string(s.SessionId, WTSDomainName).filter(|d| !d.is_empty());
        let station = unsafe { pwstr_to_string(s.pWinStationName) };
        let sid_str = s.SessionId.to_string();
        let agg = per_sid.get(&sid_str);

        sessions.push(UserSessionInfo {
            session_id: sid_str,
            username,
            domain_or_host: domain,
            uid: None,
            tty_or_station: (!station.is_empty()).then_some(station),
            status: format_wts_state(s.State),
            process_count: agg.map_or(0, |a| a.count),
            cpu_pct: MetricValue::available(agg.map_or(0.0, |a| a.cpu.clamp(0.0, 100.0))),
            memory_bytes: MetricValue::available(agg.map_or(0, |a| a.mem)),
            disk_bytes_per_sec: match agg {
                Some(a) if a.has_disk => MetricValue::available(a.disk),
                _ => MetricValue::temporarily_unavailable(),
            },
            network_bytes_per_sec: MetricValue::unsupported(),
        });
    }

    unsafe {
        WTSFreeMemory(p_info.cast());
    }
    sessions
}

fn wts_query_string(
    session_id: u32,
    class: windows::Win32::System::RemoteDesktop::WTS_INFO_CLASS,
) -> Option<String> {
    let mut buf = PWSTR::null();
    let mut bytes = 0_u32;
    unsafe {
        WTSQuerySessionInformationW(
            Some(WTS_CURRENT_SERVER_HANDLE),
            session_id,
            class,
            &raw mut buf,
            &raw mut bytes,
        )
        .ok()?;
        let s = pwstr_to_string(buf);
        WTSFreeMemory(buf.0.cast());
        Some(s)
    }
}

fn format_wts_state(state: WTS_CONNECTSTATE_CLASS) -> String {
    match state {
        s if s == WTSActive => "Active".to_string(),
        s if s == WTSConnected => "Connected".to_string(),
        s if s == WTSConnectQuery => "Connecting".to_string(),
        s if s == WTSShadow => "Shadow".to_string(),
        s if s == WTSDisconnected => "Disconnected".to_string(),
        s if s == WTSIdle => "Idle".to_string(),
        s if s == WTSListen => "Listening".to_string(),
        s if s == WTSReset => "Reset".to_string(),
        s if s == WTSDown => "Down".to_string(),
        s if s == WTSInit => "Initializing".to_string(),
        other => format!("State({})", other.0),
    }
}

fn collect_scm_services() -> Vec<ServiceInfo> {
    let mut out = Vec::new();
    // SAFETY: OpenSCManagerW + EnumServicesStatusExW read-only enumeration.
    unsafe {
        let Ok(scm) = OpenSCManagerW(
            PCWSTR::null(),
            PCWSTR::null(),
            SC_MANAGER_CONNECT | SC_MANAGER_ENUMERATE_SERVICE,
        ) else {
            return out;
        };

        // Include SERVICE_USER_SERVICE (0x40) alongside SERVICE_WIN32 (0x30) for Win10/11 per-user services.
        let svc_types = ENUM_SERVICE_TYPE(SERVICE_WIN32.0 | 0x40);
        let mut bytes_needed = 0_u32;
        let mut services_returned = 0_u32;
        let mut resume_handle = 0_u32;
        let _ = EnumServicesStatusExW(
            scm,
            SC_ENUM_PROCESS_INFO,
            svc_types,
            SERVICE_STATE_ALL,
            None,
            &raw mut bytes_needed,
            &raw mut services_returned,
            Some(&raw mut resume_handle),
            PCWSTR::null(),
        );

        let mut by_name: BTreeMap<String, ServiceInfo> = BTreeMap::new();
        let mut buf_size = (bytes_needed as usize).max(64 * 1024);
        resume_handle = 0;

        for _ in 0..8 {
            let mut buf = vec![0_u8; buf_size];
            bytes_needed = 0;
            services_returned = 0;
            let enum_res = EnumServicesStatusExW(
                scm,
                SC_ENUM_PROCESS_INFO,
                svc_types,
                SERVICE_STATE_ALL,
                Some(&mut buf),
                &raw mut bytes_needed,
                &raw mut services_returned,
                Some(&raw mut resume_handle),
                PCWSTR::null(),
            );
            let more_data = enum_res.is_err() && GetLastError() == ERROR_MORE_DATA;
            if enum_res.is_ok() || more_data {
                let entries = std::slice::from_raw_parts(
                    buf.as_ptr().cast::<ENUM_SERVICE_STATUS_PROCESSW>(),
                    services_returned as usize,
                );
                for e in entries {
                    // Skip non-instanced per-user service templates (SERVICE_USER_SERVICE 0x40 without
                    // SERVICE_USERSERVICE_INSTANCE 0x100) to match native Win11 Task Manager's Services tab.
                    let st_bits = e.ServiceStatusProcess.dwServiceType.0;
                    if (st_bits & 0x40) != 0 && (st_bits & 0x100) == 0 {
                        continue;
                    }
                    let name = pwstr_to_string(e.lpServiceName);
                    let display = pwstr_to_string(e.lpDisplayName);
                    let state = e.ServiceStatusProcess.dwCurrentState;
                    let running = state == SERVICE_RUNNING;
                    let status_label = if state == SERVICE_RUNNING {
                        "Running"
                    } else if state == SERVICE_PAUSED {
                        "Paused"
                    } else if state == SERVICE_START_PENDING || state == SERVICE_STOP_PENDING {
                        "Pending"
                    } else {
                        "Stopped"
                    };
                    let pid = (e.ServiceStatusProcess.dwProcessId > 0)
                        .then_some(e.ServiceStatusProcess.dwProcessId);
                    let (startup_type, group, desc_fallback) = query_service_config(scm, &name)
                        .unwrap_or_else(|| ("Unknown".to_string(), None, None));
                    let disabled = startup_type.eq_ignore_ascii_case("Disabled");
                    let desc = if !display.is_empty() {
                        Some(display.clone())
                    } else {
                        desc_fallback
                    };

                    by_name.insert(
                        name.clone(),
                        ServiceInfo {
                            name,
                            display_name: display,
                            description: desc,
                            pid,
                            status: status_label.to_string(),
                            startup_type,
                            domain: "SCM".to_string(),
                            is_read_only: false,
                            can_start: !running && !disabled,
                            can_stop: running,
                            can_restart: running,
                            group,
                        },
                    );
                }
                if !more_data {
                    break;
                }
                if bytes_needed > 0 {
                    buf_size = (bytes_needed as usize).max(buf_size);
                }
            } else {
                break;
            }
        }
        out.extend(by_name.into_values());

        let _ = CloseServiceHandle(scm);
    }
    out
}

unsafe fn query_service_config(
    scm: SC_HANDLE,
    name: &str,
) -> Option<(String, Option<String>, Option<String>)> {
    let wide = to_wide_null(name);
    let svc = unsafe { OpenServiceW(scm, PCWSTR(wide.as_ptr()), SERVICE_QUERY_CONFIG) }.ok()?;
    let mut needed = 0_u32;
    let _ = unsafe { QueryServiceConfigW(svc, None, 0, &raw mut needed) };
    let res = if needed > 0 {
        let mut buf = vec![0_u8; needed as usize];
        if unsafe {
            QueryServiceConfigW(
                svc,
                Some(buf.as_mut_ptr().cast::<QUERY_SERVICE_CONFIGW>()),
                needed,
                &raw mut needed,
            )
        }
        .is_ok()
        {
            let cfg = unsafe { &*buf.as_ptr().cast::<QUERY_SERVICE_CONFIGW>() };
            let start_type = match cfg.dwStartType.0 {
                0 => "Boot".to_string(),
                1 => "System".to_string(),
                2 => "Automatic".to_string(),
                3 => "Manual".to_string(),
                4 => "Disabled".to_string(),
                other => format!("Type({other})"),
            };
            let bin_path = unsafe { pwstr_to_string(cfg.lpBinaryPathName) };
            let group = parse_svchost_group(&bin_path);
            let mut desc_fallback: Option<String> = None;
            let mut desc_needed = 0_u32;
            let _ = unsafe {
                QueryServiceConfig2W(svc, SERVICE_CONFIG_DESCRIPTION, None, &raw mut desc_needed)
            };
            if desc_needed >= size_of::<SERVICE_DESCRIPTIONW>() as u32 && desc_needed <= 16384 {
                let mut dbuf = vec![0_u8; desc_needed as usize];
                if unsafe {
                    QueryServiceConfig2W(
                        svc,
                        SERVICE_CONFIG_DESCRIPTION,
                        Some(&mut dbuf),
                        &raw mut desc_needed,
                    )
                }
                .is_ok()
                {
                    let sd = unsafe { &*dbuf.as_ptr().cast::<SERVICE_DESCRIPTIONW>() };
                    let s = unsafe { pwstr_to_string(sd.lpDescription) };
                    if !s.is_empty() {
                        desc_fallback = Some(s);
                    }
                }
            }
            Some((start_type, group, desc_fallback))
        } else {
            None
        }
    } else {
        None
    };
    unsafe {
        let _ = CloseServiceHandle(svc);
    }
    res
}

fn parse_svchost_group(binary_path: &str) -> Option<String> {
    let lower = binary_path.to_ascii_lowercase();
    let idx = lower.find("svchost.exe")?;
    let after_exe = &binary_path[idx + "svchost.exe".len()..];

    let mut tokens = after_exe.split_whitespace();
    while let Some(tok) = tokens.next() {
        let cleaned = tok.trim_matches('"');
        if cleaned.eq_ignore_ascii_case("-k") || cleaned.eq_ignore_ascii_case("/k") {
            let group = tokens.next()?.trim_matches('"').trim();
            if !group.is_empty() {
                return Some(group.to_string());
            }
        }
    }
    None
}

fn pdh_read_scalar(counter: PDH_HCOUNTER) -> Option<f64> {
    let mut val = MaybeUninit::<PDH_FMT_COUNTERVALUE>::zeroed();
    // SAFETY: PdhGetFormattedCounterValue writes a formatted double value.
    let status =
        unsafe { PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE, None, val.as_mut_ptr()) };
    if status != 0 {
        return None;
    }
    // SAFETY: union doubleValue is active when PDH_FMT_DOUBLE succeeds.
    let v = unsafe { val.assume_init().Anonymous.doubleValue };
    v.is_finite().then_some(v)
}

fn pdh_read_scalar_u64(counter: PDH_HCOUNTER) -> Option<u64> {
    pdh_read_scalar(counter)
        .filter(|&v| v >= 0.0)
        .map(|v| v as u64)
}

fn pdh_read_array(counter: PDH_HCOUNTER) -> Vec<(String, f64)> {
    let mut buf_size = 0_u32;
    let mut item_count = 0_u32;
    // SAFETY: first call queries required byte size.
    let st = unsafe {
        PdhGetFormattedCounterArrayW(
            counter,
            PDH_FMT_DOUBLE,
            &raw mut buf_size,
            &raw mut item_count,
            None,
        )
    };
    if st != PDH_MORE_DATA || buf_size == 0 {
        return Vec::new();
    }

    let mut buf = vec![0_u8; buf_size as usize];
    let st2 = unsafe {
        PdhGetFormattedCounterArrayW(
            counter,
            PDH_FMT_DOUBLE,
            &raw mut buf_size,
            &raw mut item_count,
            Some(buf.as_mut_ptr().cast::<PDH_FMT_COUNTERVALUE_ITEM_W>()),
        )
    };
    if st2 != 0 {
        return Vec::new();
    }

    let items = unsafe {
        std::slice::from_raw_parts(
            buf.as_ptr().cast::<PDH_FMT_COUNTERVALUE_ITEM_W>(),
            item_count as usize,
        )
    };
    let mut out = Vec::with_capacity(items.len());
    for item in items {
        let name = unsafe { pwstr_to_string(item.szName) };
        let val = unsafe { item.FmtValue.Anonymous.doubleValue };
        if !name.is_empty() && val.is_finite() {
            out.push((name, val));
        }
    }
    out
}

fn parse_gpu_engine_instance(inst: &str) -> (Option<u32>, Option<String>, Option<String>) {
    let pid = parse_pid_from_gpu_instance(inst);
    let luid = inst.find("luid_").and_then(|start| {
        let rest = &inst[start + 5..];
        let parts: Vec<&str> = rest.split('_').take(2).collect();
        (parts.len() == 2).then(|| format!("{}_{}", parts[0], parts[1]).to_ascii_lowercase())
    });
    let eng = inst
        .find("engtype_")
        .map(|start| inst[start + 8..].to_string());
    (pid, luid, eng)
}

fn parse_pid_from_gpu_instance(inst: &str) -> Option<u32> {
    let rest = inst.strip_prefix("pid_")?;
    let end = rest.find('_').unwrap_or(rest.len());
    rest[..end].parse::<u32>().ok()
}

fn format_luid(luid: LUID) -> String {
    format!("0x{:08x}_0x{:08x}", luid.HighPart as u32, luid.LowPart)
}

fn to_wide_null(s: &str) -> Vec<u16> {
    std::ffi::OsStr::new(s)
        .encode_wide()
        .chain(std::iter::once(0))
        .collect()
}

fn utf16_slice_to_string(slice: &[u16]) -> String {
    let len = slice.iter().position(|&c| c == 0).unwrap_or(slice.len());
    OsString::from_wide(&slice[..len])
        .to_string_lossy()
        .trim()
        .to_string()
}

unsafe fn pwstr_to_string(ptr: PWSTR) -> String {
    if ptr.0.is_null() {
        return String::new();
    }
    unsafe { ptr.to_string() }.unwrap_or_default()
}
