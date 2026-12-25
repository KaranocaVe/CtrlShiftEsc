use std::collections::{BTreeMap, HashMap, HashSet};
use std::ffi::OsString;
use std::mem::{MaybeUninit, size_of};
use std::os::windows::ffi::{OsStrExt as _, OsStringExt as _};

use ctrlshiftesc_core::{
    ArchId, CoreError, CoreTier, CpuCoreSnapshot, CpuSnapshot, DiskSnapshot, DiskType,
    GpuEngineSnapshot, GpuSnapshot, HostInfo, MemoryPressureLevel, MemorySnapshot, MetricValue,
    PlatformCapabilities, PlatformId, PlatformProvider, PriorityLevel, PrivilegeLevel,
    ProcessAction, ProcessIdentity, ProcessSnapshot, ProcessTier, SampleContext, SamplingMask,
    ServiceAction, ServiceInfo, ServicesBackendKind, StartupAction, StartupAppInfo, SystemSnapshot,
    UserSessionInfo, normalize_cpu_pct,
};
use nvml_wrapper::Nvml;
use nvml_wrapper::enum_wrappers::device::{Clock, TemperatureSensor};
use sysinfo::System;
use windows::Win32::Foundation::{
    CloseHandle, ERROR_SUCCESS, FILETIME, HANDLE, HWND, LPARAM, LUID, WPARAM,
};
use windows::Win32::Graphics::Dxgi::{
    CreateDXGIFactory1, DXGI_MEMORY_SEGMENT_GROUP_LOCAL, DXGI_MEMORY_SEGMENT_GROUP_NON_LOCAL,
    DXGI_QUERY_VIDEO_MEMORY_INFO, IDXGIAdapter3, IDXGIFactory6,
};
use windows::Win32::Security::{GetTokenInformation, TOKEN_ELEVATION, TOKEN_QUERY, TokenElevation};
use windows::Win32::System::Diagnostics::ToolHelp::{
    CreateToolhelp32Snapshot, PROCESSENTRY32W, Process32FirstW, Process32NextW, TH32CS_SNAPPROCESS,
};
use windows::Win32::System::Performance::{
    PDH_FMT_COUNTERVALUE, PDH_FMT_COUNTERVALUE_ITEM_W, PDH_FMT_DOUBLE, PDH_HCOUNTER, PDH_HQUERY,
    PDH_MORE_DATA, PdhAddEnglishCounterW, PdhCloseQuery, PdhCollectQueryData,
    PdhGetFormattedCounterArrayW, PdhGetFormattedCounterValue, PdhOpenQueryW,
};
use windows::Win32::System::ProcessStatus::{K32GetPerformanceInfo, PERFORMANCE_INFORMATION};
use windows::Win32::System::Registry::{
    HKEY, HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_READ, KEY_SET_VALUE, REG_BINARY, RegCloseKey,
    RegEnumValueW, RegOpenKeyExW, RegSetValueExW,
};
use windows::Win32::System::RemoteDesktop::{
    ProcessIdToSessionId, WTS_CONNECTSTATE_CLASS, WTS_CURRENT_SERVER_HANDLE, WTS_SESSION_INFOW,
    WTSActive, WTSClientName, WTSDomainName, WTSEnumerateSessionsW, WTSFreeMemory,
    WTSQuerySessionInformationW, WTSUserName,
};
use windows::Win32::System::Services::{
    CloseServiceHandle, ControlService, ENUM_SERVICE_STATUS_PROCESSW, EnumServicesStatusExW,
    OpenSCManagerW, OpenServiceW, QUERY_SERVICE_CONFIGW, QueryServiceConfigW, SC_ENUM_PROCESS_INFO,
    SC_HANDLE, SC_MANAGER_ENUMERATE_SERVICE, SERVICE_CONTROL_STOP, SERVICE_PAUSE_CONTINUE,
    SERVICE_QUERY_CONFIG, SERVICE_RUNNING, SERVICE_START, SERVICE_STATE_ALL, SERVICE_STATUS,
    SERVICE_STOP, SERVICE_WIN32, StartServiceW,
};
use windows::Win32::System::SystemInformation::{
    GetLogicalProcessorInformationEx, RelationAll, SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX,
};
use windows::Win32::System::Threading::{
    ABOVE_NORMAL_PRIORITY_CLASS, BELOW_NORMAL_PRIORITY_CLASS, GetCurrentProcess, GetPriorityClass,
    GetProcessHandleCount, GetProcessTimes, HIGH_PRIORITY_CLASS, IDLE_PRIORITY_CLASS,
    NORMAL_PRIORITY_CLASS, OpenProcess, OpenProcessToken, PROCESS_POWER_THROTTLING_CURRENT_VERSION,
    PROCESS_POWER_THROTTLING_EXECUTION_SPEED, PROCESS_POWER_THROTTLING_STATE,
    PROCESS_QUERY_INFORMATION, PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SET_INFORMATION,
    PROCESS_SUSPEND_RESUME, PROCESS_TERMINATE, ProcessPowerThrottling, REALTIME_PRIORITY_CLASS,
    SetPriorityClass, SetProcessAffinityMask, SetProcessInformation, TerminateProcess,
};
use windows::Win32::UI::WindowsAndMessaging::{
    EnumWindows, GetWindowThreadProcessId, IsWindowVisible, PostMessageW, WM_CLOSE,
};
use windows::core::{BOOL, Interface as _, PCWSTR, PWSTR};

use crate::common::{SysinfoBase, map_process_status};

#[link(name = "ntdll")]
unsafe extern "system" {
    fn NtSuspendProcess(process_handle: HANDLE) -> i32;
    fn NtResumeProcess(process_handle: HANDLE) -> i32;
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
    active_pct: f64,
    read_iops: f64,
    write_iops: f64,
    avg_latency_ms: f64,
    queue_depth: f64,
}

#[derive(Debug, Default)]
struct PdhSample {
    cpu_perf_pct: Option<f64>,
    pagefile_pct: Option<f64>,
    disks: HashMap<String, PdhDiskValues>,
    /// Keyed by lowercase LUID string `0x........_0x........` -> engine name -> utilization %.
    gpu_engines_by_luid: HashMap<String, HashMap<String, f64>>,
    /// Per-PID GPU utilization % and dominant engine name.
    proc_gpu_util: HashMap<u32, (f64, String)>,
    /// Per-PID GPU local + shared memory bytes.
    proc_gpu_mem: HashMap<u32, u64>,
}

/// Single persistent Windows PDH query collecting CPU Turbo %, Pagefile %, PhysicalDisk I/O,
/// wildcard GPU Engine (per-adapter, per-engine, and per-PID in one pass), and GPU Process Memory.
struct PdhCollector {
    query: PDH_HQUERY,
    c_cpu_perf: Option<PDH_HCOUNTER>,
    c_pagefile: Option<PDH_HCOUNTER>,
    c_disk_read: Option<PDH_HCOUNTER>,
    c_disk_write: Option<PDH_HCOUNTER>,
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
            c_disk_read: add(r"\PhysicalDisk(*)\Disk Read Bytes/sec"),
            c_disk_write: add(r"\PhysicalDisk(*)\Disk Write Bytes/sec"),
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
        merge_disk(self.c_disk_active, |d, v| {
            d.active_pct = v.clamp(0.0, 100.0)
        });
        merge_disk(self.c_disk_reads, |d, v| d.read_iops = v.max(0.0));
        merge_disk(self.c_disk_writes, |d, v| d.write_iops = v.max(0.0));
        merge_disk(self.c_disk_latency, |d, v| {
            d.avg_latency_ms = (v * 1000.0).max(0.0)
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
    privilege: PrivilegeLevel,
}

impl WindowsProvider {
    pub fn new() -> Result<Self, CoreError> {
        let base = SysinfoBase::new()?;
        let pdh = PdhCollector::new();
        let nvml = Nvml::init().ok();
        let topology = query_cpu_topology();
        let privilege = detect_windows_privilege();

        Ok(Self {
            base,
            pdh,
            nvml,
            topology,
            privilege,
        })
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

        CpuSnapshot {
            model_name,
            vendor_id,
            physical_cores,
            logical_cores,
            sockets: self.topology.sockets.max(1),
            total_usage_pct: MetricValue::available(
                f64::from(self.base.system.global_cpu_usage()).clamp(0.0, 100.0),
            ),
            user_usage_pct: MetricValue::unsupported(),
            kernel_usage_pct: MetricValue::unsupported(),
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
            virtualization_enabled: MetricValue::unsupported(),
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
    ) -> MemorySnapshot {
        self.base.refresh_memory();
        let total = self.base.system.total_memory();
        let avail = self.base.system.available_memory();
        let used = total.saturating_sub(avail);

        let mut mem = MemorySnapshot {
            total_bytes: total,
            used_bytes: used,
            available_bytes: avail,
            free_bytes: self.base.system.free_memory(),
            active_bytes: MetricValue::unsupported(),
            wired_bytes: MetricValue::not_applicable(),
            cached_bytes: MetricValue::temporarily_unavailable(),
            buffers_bytes: MetricValue::not_applicable(),
            compressed_bytes: MetricValue::unsupported(),
            purgeable_bytes: MetricValue::not_applicable(),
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
            speed_mts: MetricValue::unsupported(),
            slots_used: MetricValue::unsupported(),
            slots_total: MetricValue::unsupported(),
            form_factor: MetricValue::unsupported(),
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
            mem.cached_bytes = MetricValue::available(sys_cache);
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

        let mut out = Vec::with_capacity(pdh.disks.len());
        let mut sorted: Vec<(&String, &PdhDiskValues)> = pdh.disks.iter().collect();
        sorted.sort_by(|a, b| a.0.cmp(b.0));

        for (inst, d) in sorted {
            // PDH PhysicalDisk instance names look like "0 C: D:".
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

            let total_bytes = matching.iter().map(|v| v.total_bytes).sum();
            let available_bytes = matching.iter().map(|v| v.available_bytes).sum();
            let is_system = letters.iter().any(|l| l.eq_ignore_ascii_case("C:\\"));
            let disk_type = matching.first().map_or(DiskType::Unknown, |v| v.disk_type);
            let fs_name = matching
                .first()
                .map(|v| v.file_system.clone())
                .unwrap_or_default();

            out.push(DiskSnapshot {
                id: inst.clone(),
                name: format!("Disk {}", inst.split_whitespace().next().unwrap_or(inst)),
                model: inst.clone(),
                mount_points: letters,
                file_system: fs_name,
                disk_type,
                is_system_disk: is_system,
                is_removable: disk_type == DiskType::Removable,
                total_bytes,
                available_bytes,
                read_bytes_per_sec: MetricValue::available(d.read_bps),
                write_bytes_per_sec: MetricValue::available(d.write_bps),
                active_time_pct: MetricValue::available(d.active_pct),
                read_iops: MetricValue::available(d.read_iops),
                write_iops: MetricValue::available(d.write_iops),
                avg_latency_ms: MetricValue::available(d.avg_latency_ms),
                queue_depth: MetricValue::available(d.queue_depth),
            });
        }

        out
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
                driver_version: MetricValue::unsupported(),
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
    ) -> Vec<ProcessSnapshot> {
        self.base.refresh_processes();
        let logical_cores = self.base.logical_cores();
        let include_details = mask.contains(SamplingMask::PROCESS_DETAILS);
        let visible_window_pids = enumerate_visible_window_pids();
        let thread_counts = enumerate_toolhelp_thread_counts();

        let mut out = Vec::with_capacity(self.base.system.processes().len());
        for (pid, proc_info) in self.base.system.processes() {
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

            let session_id = query_process_session_id(pid_u32);
            let tier = if visible_window_pids.contains(&pid_u32) {
                ProcessTier::App
            } else if pid_u32 <= 4 || session_id == Some(0) {
                ProcessTier::System
            } else {
                ProcessTier::Background
            };

            let raw_cpu = f64::from(proc_info.cpu_usage());
            let norm_cpu = normalize_cpu_pct(raw_cpu, logical_cores);

            let disk_usage = proc_info.disk_usage();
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

            let (gpu_pct, gpu_engine) = match pdh.proc_gpu_util.get(&pid_u32) {
                Some((u, eng)) => (
                    MetricValue::available(*u),
                    MetricValue::available(eng.clone()),
                ),
                None => (MetricValue::available(0.0), MetricValue::not_applicable()),
            };
            let gpu_mem =
                MetricValue::available(pdh.proc_gpu_mem.get(&pid_u32).copied().unwrap_or(0));

            let rss = proc_info.memory();

            out.push(ProcessSnapshot {
                identity,
                parent_pid: proc_info.parent().map(|p| p.as_u32()),
                name: name.clone(),
                display_name: name.clone(),
                group_key: name,
                exe_path,
                command_line,
                user,
                uid: None,
                session_id: session_id.map(|s| s.to_string()),
                tier,
                status: map_process_status(proc_info.status()),
                cpu_pct: MetricValue::available(norm_cpu),
                cpu_raw_pct: MetricValue::available(raw_cpu),
                memory_working_bytes: MetricValue::available(rss),
                memory_rss_bytes: MetricValue::available(rss),
                memory_virtual_bytes: MetricValue::available(proc_info.virtual_memory()),
                disk_read_bytes_per_sec: disk_r,
                disk_write_bytes_per_sec: disk_w,
                net_rx_bytes_per_sec: MetricValue::unsupported(),
                net_tx_bytes_per_sec: MetricValue::unsupported(),
                gpu_pct,
                gpu_memory_bytes: gpu_mem,
                gpu_engine,
                thread_count: thread_counts
                    .get(&pid_u32)
                    .copied()
                    .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available),
                handle_or_fd_count: win_details.handle_count,
                priority_raw: win_details.priority_class,
                efficiency_mode: MetricValue::temporarily_unavailable(),
                is_elevated: MetricValue::temporarily_unavailable(),
                arch: ArchId::current(),
                publisher: None,
                energy_watts: MetricValue::unsupported(),
            });
        }

        out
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
            memory_compressed: false,
            memory_pressure: true,
            memory_hardware_info: false,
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

        let cpu = if mask.intersects(SamplingMask::SYSTEM_SUMMARY | SamplingMask::CPU_CORES) {
            self.collect_cpu(mask, &pdh_sample, perf_info.as_ref())
        } else {
            CpuSnapshot::default()
        };

        let memory = if mask.intersects(SamplingMask::SYSTEM_SUMMARY | SamplingMask::MEMORY) {
            self.collect_memory(&pdh_sample, perf_info.as_ref())
        } else {
            MemorySnapshot::default()
        };

        let disks = if mask.contains(SamplingMask::DISKS) {
            self.collect_disks(&pdh_sample)
        } else {
            Vec::new()
        };

        let networks = if mask.contains(SamplingMask::NETWORKS) {
            self.base.collect_networks(ctx)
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
            self.collect_processes(mask, ctx, &pdh_sample)
        } else {
            Vec::new()
        };

        let startup_apps = if mask.contains(SamplingMask::STARTUP_APPS) {
            collect_windows_startup_apps(self.privilege == PrivilegeLevel::Elevated)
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
                let mut descendants = collect_descendants_bottom_up(&self.base.system, target.pid);
                descendants.push(target.pid);
                for pid in descendants {
                    let _ = terminate_pid_direct(pid);
                }
                Ok(())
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

    fn control_service(&mut self, name: &str, action: ServiceAction) -> Result<(), CoreError> {
        let wide_name = to_wide_null(name);
        let desired = match action {
            ServiceAction::Start => SERVICE_START,
            ServiceAction::Stop => SERVICE_STOP,
            ServiceAction::Restart => SERVICE_START | SERVICE_STOP | SERVICE_PAUSE_CONTINUE,
        };
        // SAFETY: Win32 SCM open/control calls with properly closed handles.
        unsafe {
            let scm = OpenSCManagerW(PCWSTR::null(), PCWSTR::null(), SC_MANAGER_ENUMERATE_SERVICE)
                .map_err(|e| CoreError::PermissionDenied(format!("OpenSCManagerW failed: {e}")))?;
            let svc = OpenServiceW(scm, PCWSTR(wide_name.as_ptr()), desired).map_err(|e| {
                let _ = CloseServiceHandle(scm);
                CoreError::PermissionDenied(format!("OpenServiceW('{name}') failed: {e}"))
            })?;

            let res = match action {
                ServiceAction::Start => StartServiceW(svc, None),
                ServiceAction::Stop => {
                    let mut status = SERVICE_STATUS::default();
                    ControlService(svc, SERVICE_CONTROL_STOP, &raw mut status)
                }
                ServiceAction::Restart => {
                    let mut status = SERVICE_STATUS::default();
                    let _ = ControlService(svc, SERVICE_CONTROL_STOP, &raw mut status);
                    StartServiceW(svc, None)
                }
            };

            let _ = CloseServiceHandle(svc);
            let _ = CloseServiceHandle(scm);
            res.map_err(|e| CoreError::PlatformError(format!("SCM action failed: {e}")))
        }
    }

    fn control_startup_app(&mut self, id: &str, action: StartupAction) -> Result<(), CoreError> {
        // ID format: "HKCU:<value_name>" or "HKLM:<value_name>".
        let (root, value_name) = if let Some(v) = id.strip_prefix("HKCU:") {
            (HKEY_CURRENT_USER, v)
        } else if let Some(v) = id.strip_prefix("HKLM:") {
            (HKEY_LOCAL_MACHINE, v)
        } else {
            return Err(CoreError::InvalidArgument(format!(
                "invalid Windows startup id '{id}'"
            )));
        };

        let subkey =
            to_wide_null(r"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
        let val_wide = to_wide_null(value_name);
        let mut hkey = HKEY::default();
        // SAFETY: RegOpenKeyExW opens the StartupApproved\Run key.
        let rc = unsafe {
            RegOpenKeyExW(
                root,
                PCWSTR(subkey.as_ptr()),
                None,
                KEY_SET_VALUE,
                &raw mut hkey,
            )
        };
        if rc != ERROR_SUCCESS {
            return Err(CoreError::PermissionDenied(format!(
                "cannot open StartupApproved\\Run: error {}",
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
    while offset + size_of::<u32>() * 2 <= buf_len as usize {
        // SAFETY: aligned read via read_unaligned from OS-populated variable-length records.
        let rec = unsafe {
            buf.as_ptr()
                .add(offset)
                .cast::<SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX>()
                .read_unaligned()
        };
        if rec.Size == 0 {
            break;
        }
        match rec.Relationship.0 {
            0 => info.physical_cores = info.physical_cores.saturating_add(1),
            2 => {
                // RelationCache: union field `Cache` is valid.
                let cache = unsafe { rec.Anonymous.Cache };
                match cache.Level {
                    1 => info.l1_bytes = info.l1_bytes.saturating_add(u64::from(cache.CacheSize)),
                    2 => info.l2_bytes = info.l2_bytes.saturating_add(u64::from(cache.CacheSize)),
                    3 => info.l3_bytes = info.l3_bytes.saturating_add(u64::from(cache.CacheSize)),
                    _ => {}
                }
            }
            3 => info.sockets = info.sockets.saturating_add(1),
            _ => {}
        }
        offset = offset.saturating_add(rec.Size as usize);
    }

    info
}

fn enumerate_visible_window_pids() -> HashSet<u32> {
    unsafe extern "system" fn enum_proc(hwnd: HWND, lparam: LPARAM) -> BOOL {
        let set = unsafe { &mut *(lparam.0 as *mut HashSet<u32>) };
        unsafe {
            if IsWindowVisible(hwnd).as_bool() {
                let mut pid = 0_u32;
                let _ = GetWindowThreadProcessId(hwnd, Some(&raw mut pid));
                if pid != 0 {
                    set.insert(pid);
                }
            }
        }
        BOOL(1)
    }
    let mut pids = HashSet::new();
    // SAFETY: `pids` pointer lives for the entire synchronous EnumWindows call.
    unsafe {
        let _ = EnumWindows(Some(enum_proc), LPARAM((&raw mut pids) as isize));
    }
    pids
}

fn enumerate_toolhelp_thread_counts() -> HashMap<u32, u32> {
    let mut counts = HashMap::new();
    // SAFETY: Toolhelp32 process snapshot enumeration.
    let Ok(snap) = (unsafe { CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) }) else {
        return counts;
    };
    let mut entry = PROCESSENTRY32W {
        dwSize: u32::try_from(size_of::<PROCESSENTRY32W>()).unwrap_or(0),
        ..PROCESSENTRY32W::default()
    };
    unsafe {
        if Process32FirstW(snap, &raw mut entry).is_ok() {
            loop {
                counts.insert(entry.th32ProcessID, entry.cntThreads);
                if Process32NextW(snap, &raw mut entry).is_err() {
                    break;
                }
            }
        }
        let _ = CloseHandle(snap);
    }
    counts
}

struct WinProcDetails {
    not_found: bool,
    start_time_ns: Option<u64>,
    handle_count: MetricValue<u32>,
    priority_class: MetricValue<i32>,
}

fn query_windows_process_details(pid: u32, include_handles: bool) -> WinProcDetails {
    // SAFETY: OpenProcess with limited query permissions works on most non-PPL processes.
    let handle = unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) }
        .or_else(|_| unsafe { OpenProcess(PROCESS_QUERY_INFORMATION, false, pid) });
    let Ok(h) = handle else {
        return WinProcDetails {
            not_found: false,
            start_time_ns: None,
            handle_count: MetricValue::permission_denied(),
            priority_class: MetricValue::permission_denied(),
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
    let priority_class = if prio != 0 {
        MetricValue::available(prio as i32)
    } else {
        MetricValue::permission_denied()
    };

    unsafe {
        let _ = CloseHandle(h);
    }

    WinProcDetails {
        not_found: false,
        start_time_ns,
        handle_count,
        priority_class,
    }
}

fn query_process_session_id(pid: u32) -> Option<u32> {
    let mut sid = 0_u32;
    // SAFETY: ProcessIdToSessionId writes the WTS session ID.
    unsafe { ProcessIdToSessionId(pid, &raw mut sid) }.ok()?;
    Some(sid)
}

fn collect_windows_startup_apps(is_elevated: bool) -> Vec<StartupAppInfo> {
    let mut apps = Vec::new();
    let targets = [
        (HKEY_CURRENT_USER, "HKCU", "User Registry Run", true),
        (
            HKEY_LOCAL_MACHINE,
            "HKLM",
            "Machine Registry Run",
            is_elevated,
        ),
    ];

    for (root, prefix, source, can_toggle) in targets {
        let approved = read_startup_approved_map(root);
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
            let enabled = approved.get(&name).copied().unwrap_or(true);

            apps.push(StartupAppInfo {
                id: format!("{prefix}:{name}"),
                name,
                publisher: None,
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

    apps.sort_by(|a, b| a.name.cmp(&b.name));
    apps
}

fn read_startup_approved_map(root: HKEY) -> HashMap<String, bool> {
    let mut map = HashMap::new();
    let subkey =
        to_wide_null(r"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run");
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
            map.insert(name, enabled);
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
        let client = wts_query_string(s.SessionId, WTSClientName).filter(|c| !c.is_empty());
        let station = unsafe { pwstr_to_string(s.pWinStationName) };
        let sid_str = s.SessionId.to_string();
        let agg = per_sid.get(&sid_str);

        sessions.push(UserSessionInfo {
            session_id: sid_str,
            username,
            domain_or_host: client.or(domain),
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
    if state == WTSActive {
        "Active".to_string()
    } else {
        format!("State({})", state.0)
    }
}

fn collect_scm_services() -> Vec<ServiceInfo> {
    let mut out = Vec::new();
    // SAFETY: OpenSCManagerW + EnumServicesStatusExW read-only enumeration.
    unsafe {
        let Ok(scm) = OpenSCManagerW(PCWSTR::null(), PCWSTR::null(), SC_MANAGER_ENUMERATE_SERVICE)
        else {
            return out;
        };

        let mut bytes_needed = 0_u32;
        let mut services_returned = 0_u32;
        let mut resume_handle = 0_u32;
        let _ = EnumServicesStatusExW(
            scm,
            SC_ENUM_PROCESS_INFO,
            SERVICE_WIN32,
            SERVICE_STATE_ALL,
            None,
            &raw mut bytes_needed,
            &raw mut services_returned,
            Some(&raw mut resume_handle),
            PCWSTR::null(),
        );

        if bytes_needed > 0 {
            let mut buf = vec![0_u8; bytes_needed as usize];
            if EnumServicesStatusExW(
                scm,
                SC_ENUM_PROCESS_INFO,
                SERVICE_WIN32,
                SERVICE_STATE_ALL,
                Some(&mut buf),
                &raw mut bytes_needed,
                &raw mut services_returned,
                Some(&raw mut resume_handle),
                PCWSTR::null(),
            )
            .is_ok()
            {
                let entries = std::slice::from_raw_parts(
                    buf.as_ptr().cast::<ENUM_SERVICE_STATUS_PROCESSW>(),
                    services_returned as usize,
                );
                let mut by_name: BTreeMap<String, ServiceInfo> = BTreeMap::new();
                for e in entries {
                    let name = pwstr_to_string(e.lpServiceName);
                    let display = pwstr_to_string(e.lpDisplayName);
                    let running = e.ServiceStatusProcess.dwCurrentState == SERVICE_RUNNING;
                    let pid = (e.ServiceStatusProcess.dwProcessId > 0)
                        .then_some(e.ServiceStatusProcess.dwProcessId);
                    let startup_type = query_service_start_type(scm, &name)
                        .unwrap_or_else(|| "Unknown".to_string());

                    by_name.insert(
                        name.clone(),
                        ServiceInfo {
                            name,
                            display_name: display,
                            description: None,
                            pid,
                            status: if running {
                                "Running".to_string()
                            } else {
                                "Stopped".to_string()
                            },
                            startup_type,
                            domain: "SCM".to_string(),
                            is_read_only: false,
                            can_start: !running,
                            can_stop: running,
                            can_restart: true,
                            group: None,
                        },
                    );
                }
                out.extend(by_name.into_values());
            }
        }

        let _ = CloseServiceHandle(scm);
    }
    out
}

unsafe fn query_service_start_type(scm: SC_HANDLE, name: &str) -> Option<String> {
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
            Some(match cfg.dwStartType.0 {
                0 => "Boot".to_string(),
                1 => "System".to_string(),
                2 => "Automatic".to_string(),
                3 => "Manual".to_string(),
                4 => "Disabled".to_string(),
                other => format!("Type({other})"),
            })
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
