mod actions;
mod ecosystem;
mod gpu;
mod hardware;
mod nt_process;
mod pdh;
mod win_util;

use std::collections::{HashMap, HashSet};
use std::time::{Duration, Instant};

use ctrlshiftesc_core::{
    ArchId, CoreError, CoreTier, CpuCoreSnapshot, CpuSnapshot, DEFAULT_SLEEP_JUMP_THRESHOLD_NS,
    DiskSnapshot, DiskType, HostInfo, MemoryPressureLevel, MemorySnapshot, MetricValue,
    NetworkSnapshot, PlatformCapabilities, PlatformId, PlatformProvider, PrivilegeLevel,
    ProcessAction, ProcessIdentity, ProcessSnapshot, ProcessStatus, SampleContext, SamplingMask,
    ServiceAction, ServicesBackendKind, StartupAction, SystemSnapshot, normalize_cpu_pct,
    safe_counter_delta, safe_counter_rate,
};
use nvml_wrapper::Nvml;
use sysinfo::System;
use windows::Win32::System::ProcessStatus::PERFORMANCE_INFORMATION;

use crate::common::{SysinfoBase, map_process_status, metric_pct_or_unavail};

use self::actions::{
    control_process_action, control_service_action, control_startup_app_action,
    detect_windows_privilege, enable_debug_privilege,
};
use self::ecosystem::{
    CachedServiceConfig, VisibleWindowPids, classify_windows_process_tier, collect_scm_services,
    collect_windows_startup_apps, collect_wts_sessions, enumerate_visible_window_pids,
    query_wts_process_users,
};
use self::gpu::WindowsGpuMonitor;
use self::hardware::{
    CpuTopologyInfo, PhysicalDriveHardwareInfo, SmbiosMemoryInfo, detect_windows_virtualization,
    query_cpu_topology, query_performance_info, query_physical_drive_hardware,
    query_smbios_memory_info, query_system_times, query_windows_adapter_addresses,
};
use self::nt_process::{
    NT_PROC_INITIAL_BYTES, NtProcessRecord, PeVersionInfo, extract_memory_compression_bytes,
    lookup_pe_version_info, query_pagefile_drives, query_process_session_id,
    query_system_process_information, query_windows_process_details, query_windows_process_dynamic,
    query_windows_process_static_and_dynamic,
};
use self::pdh::{PdhCollector, PdhDiskValues, PdhSample};
use self::win_util::{build_dos_device_map, query_system_drive_root};

const DISK_HW_CACHE_TTL: Duration = Duration::from_secs(60);
const PAGEFILE_CACHE_TTL: Duration = Duration::from_secs(30);

#[derive(Debug, Clone, Copy)]
struct PrevProcCounters {
    total_cpu_100ns: u64,
    read_bytes: u64,
    write_bytes: u64,
}

#[derive(Debug, Clone)]
struct CachedWinProcMeta {
    exe_path: Option<String>,
    command_line: Option<String>,
    user: Option<String>,
    display_name: String,
    publisher: Option<String>,
    is_elevated: MetricValue<bool>,
    uac_virtualization: MetricValue<u8>,
    arch: ArchId,
}

/// Native Windows telemetry & control provider.
pub struct WindowsProvider {
    base: SysinfoBase,
    pdh: Option<PdhCollector>,
    nvml: Option<Nvml>,
    gpu_monitor: WindowsGpuMonitor,
    topology: CpuTopologyInfo,
    smbios_mem: SmbiosMemoryInfo,
    system_drive_root: String,
    dos_device_map: Vec<(String, String)>,
    privilege: PrivilegeLevel,
    static_host_info: HostInfo,
    cached_capabilities: PlatformCapabilities,
    nt_proc_buf: Vec<u64>,
    prev_sys_times: Option<(u64, u64, u64)>,
    prev_proc_counters: HashMap<(u32, u64), PrevProcCounters>,
    proc_meta_cache: HashMap<(u32, u64), CachedWinProcMeta>,
    last_proc_monotonic_ns: Option<u64>,
    pe_version_cache: HashMap<String, PeVersionInfo>,
    appx_name_cache: HashMap<String, Option<String>>,
    sid_name_cache: HashMap<Vec<u8>, String>,
    disk_hw_cache: HashMap<u32, (PhysicalDriveHardwareInfo, Instant)>,
    pagefile_drives_cache: Option<(Option<Vec<String>>, Instant)>,
    service_config_cache: HashMap<String, CachedServiceConfig>,
    last_process_count: Option<u32>,
    last_thread_count: Option<u32>,
    last_handle_count: Option<u64>,
}

impl WindowsProvider {
    pub fn new() -> Result<Self, CoreError> {
        enable_debug_privilege();
        let base = SysinfoBase::new()?;
        let pdh = PdhCollector::new();
        let nvml = Nvml::init().ok();
        let topology = query_cpu_topology();
        let smbios_mem: SmbiosMemoryInfo = query_smbios_memory_info();
        let system_drive_root = query_system_drive_root();
        let dos_device_map = build_dos_device_map();
        let privilege = detect_windows_privilege();
        let (is_virtual_machine, virtualization_enabled) = detect_windows_virtualization();
        let prev_sys_times = query_system_times();

        let mut static_host_info = base.collect_host_info(PlatformId::Windows, privilege);
        if topology.physical_cores > 0 {
            static_host_info.physical_core_count = topology.physical_cores;
        }
        static_host_info.is_virtual_machine = is_virtual_machine;
        static_host_info.virtualization_enabled = virtualization_enabled;

        let has_sys_pdh = pdh.as_ref().is_some_and(PdhCollector::has_sys);
        let has_disk_pdh = pdh.as_ref().is_some_and(PdhCollector::has_disk);
        let has_gpu_pdh = pdh.as_ref().is_some_and(PdhCollector::has_gpu);

        let cached_capabilities = PlatformCapabilities {
            platform: PlatformId::Windows,
            arch: ArchId::current(),
            privilege_level: privilege,
            cpu_per_core: true,
            cpu_live_frequency: has_sys_pdh,
            cpu_cache_info: topology.l1_bytes > 0 || topology.l2_bytes > 0,
            cpu_temperature: false,
            cpu_power: false,
            memory_compressed: true,
            memory_pressure: true,
            memory_hardware_info: smbios_mem.has_any(),
            disk_iops_latency: has_disk_pdh,
            gpu_utilization: true,
            gpu_engines: true,
            gpu_unified_memory: false,
            gpu_temperature: true,
            gpu_power: nvml.is_some(),
            process_gpu: has_gpu_pdh,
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
        };

        Ok(Self {
            base,
            pdh,
            nvml,
            gpu_monitor: WindowsGpuMonitor::new(),
            topology,
            smbios_mem,
            system_drive_root,
            dos_device_map,
            privilege,
            static_host_info,
            cached_capabilities,
            nt_proc_buf: vec![0_u64; NT_PROC_INITIAL_BYTES.div_ceil(size_of::<u64>())],
            prev_sys_times,
            prev_proc_counters: HashMap::new(),
            proc_meta_cache: HashMap::new(),
            last_proc_monotonic_ns: None,
            pe_version_cache: HashMap::new(),
            appx_name_cache: HashMap::new(),
            sid_name_cache: HashMap::new(),
            disk_hw_cache: HashMap::new(),
            pagefile_drives_cache: None,
            service_config_cache: HashMap::new(),
            last_process_count: None,
            last_thread_count: None,
            last_handle_count: None,
        })
    }

    fn lookup_physical_drive_hw(&mut self, drive_num: u32) -> PhysicalDriveHardwareInfo {
        if let Some((cached, cached_at)) = self.disk_hw_cache.get(&drive_num)
            && cached_at.elapsed() < DISK_HW_CACHE_TTL
        {
            return cached.clone();
        }
        let info = query_physical_drive_hardware(drive_num);
        self.disk_hw_cache
            .insert(drive_num, (info.clone(), Instant::now()));
        info
    }

    fn lookup_pagefile_drives(&mut self) -> Option<Vec<String>> {
        if let Some((cached, cached_at)) = &self.pagefile_drives_cache
            && cached_at.elapsed() < PAGEFILE_CACHE_TTL
        {
            return cached.clone();
        }
        let fresh = query_pagefile_drives();
        self.pagefile_drives_cache = Some((fresh.clone(), Instant::now()));
        fresh
    }

    fn collect_cpu(
        &mut self,
        mask: SamplingMask,
        ctx: &SampleContext,
        pdh: &PdhSample,
        perf: Option<&PERFORMANCE_INFORMATION>,
        nt_totals: Option<(u32, u32, u64)>,
    ) -> CpuSnapshot {
        self.base.refresh_cpu();
        if ctx.gap_detected {
            self.prev_sys_times = None;
        }
        let logical_cores = self.base.logical_cores();
        let physical_cores = if self.topology.physical_cores > 0 {
            self.topology.physical_cores
        } else {
            self.base.physical_cores()
        };

        let first = self.base.system.cpus().first();
        let model_name = self.static_host_info.cpu_model.clone();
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
                    usage_pct: metric_pct_or_unavail(f64::from(cpu.usage())),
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

        let process_count = perf
            .map(|p| p.ProcessCount)
            .filter(|&v| v > 0)
            .or_else(|| nt_totals.map(|t| t.0).filter(|&v| v > 0))
            .or(self.last_process_count)
            .unwrap_or_else(|| u32::try_from(self.base.system.processes().len()).unwrap_or(0));
        if process_count > 0 {
            self.last_process_count = Some(process_count);
        }

        let thread_count = perf
            .map(|p| p.ThreadCount)
            .filter(|&v| v > 0)
            .or_else(|| nt_totals.map(|t| t.1).filter(|&v| v > 0))
            .or(self.last_thread_count);
        if let Some(v) = thread_count {
            self.last_thread_count = Some(v);
        }

        let handle_count = perf
            .map(|p| u64::from(p.HandleCount))
            .filter(|&v| v > 0)
            .or_else(|| nt_totals.map(|t| t.2).filter(|&v| v > 0))
            .or(self.last_handle_count);
        if let Some(v) = handle_count {
            self.last_handle_count = Some(v);
        }

        CpuSnapshot {
            model_name,
            vendor_id,
            physical_cores,
            logical_cores,
            sockets: self.topology.sockets.max(1),
            total_usage_pct: metric_pct_or_unavail(f64::from(self.base.system.global_cpu_usage())),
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
            virtualization_enabled: self.static_host_info.virtualization_enabled,
            process_count,
            thread_count: thread_count
                .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available),
            handle_or_fd_count: handle_count
                .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available),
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
            memory_type: self
                .smbios_mem
                .memory_type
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

        let pagefile_drives = self.lookup_pagefile_drives();
        let mut out = Vec::with_capacity(pdh.disks.len());
        let mut seen_drives = HashSet::new();
        let mut sorted: Vec<(&String, &PdhDiskValues)> = pdh.disks.iter().collect();
        sorted.sort_by(|a, b| a.0.cmp(b.0));

        for (inst, d) in sorted {
            // PDH PhysicalDisk instance names look like "0 C: D:".
            let drive_token = inst.split_whitespace().next().unwrap_or(inst);
            let hw = drive_token.parse::<u32>().ok().map(|n| {
                seen_drives.insert(n);
                self.lookup_physical_drive_hw(n)
            });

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
            let is_removable = hw.as_ref().is_some_and(|h| h.is_removable)
                || matches!(disk_type, DiskType::Removable | DiskType::UsbRemovable);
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

        self.disk_hw_cache.retain(|k, _| seen_drives.contains(k));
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

    fn collect_processes(
        &mut self,
        mask: SamplingMask,
        ctx: &SampleContext,
        pdh: &PdhSample,
        nt_procs: Option<&[NtProcessRecord]>,
    ) -> Vec<ProcessSnapshot> {
        let visible_windows = enumerate_visible_window_pids();

        let Some(records) = nt_procs else {
            // Only invoke sysinfo process refresh as fallback if NtQuerySystemInformation failed.
            self.base.refresh_processes();
            self.prev_proc_counters.clear();
            self.last_proc_monotonic_ns = None;
            return self.collect_processes_sysinfo_fallback(
                mask.contains(SamplingMask::PROCESS_DETAILS),
                ctx,
                pdh,
                &visible_windows,
            );
        };

        let logical_cores = self.base.logical_cores();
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

        let mut next_counters = HashMap::with_capacity(records.len());
        let mut live_keys = HashSet::with_capacity(records.len());
        let mut missing_user_indices: Vec<(usize, (u32, u64))> = Vec::new();
        let mut out = Vec::with_capacity(records.len());

        for rec in records {
            let pid_u32 = rec.pid;
            let key = (pid_u32, rec.start_time_ns);
            live_keys.insert(key);
            let identity = ProcessIdentity::new(pid_u32, rec.start_time_ns);
            let name = rec.image_name.clone();

            let (meta_ref, dyn_info) = if let Some(cached) = self.proc_meta_cache.get(&key) {
                let dyn_info = if pid_u32 <= 4 {
                    nt_process::WinProcDynamic {
                        efficiency_mode: MetricValue::permission_denied(),
                        priority_base: None,
                    }
                } else {
                    query_windows_process_dynamic(pid_u32)
                };
                (cached, dyn_info)
            } else {
                let (static_meta, dyn_info) = if pid_u32 <= 4 {
                    (
                        nt_process::WinProcStaticMeta {
                            exe_path: None,
                            command_line: None,
                            user: Some("NT AUTHORITY\\SYSTEM".to_string()),
                            appx_display_name: None,
                            is_elevated: MetricValue::available(true),
                            uac_virtualization: MetricValue::available(0),
                            arch: ArchId::current(),
                        },
                        nt_process::WinProcDynamic {
                            efficiency_mode: MetricValue::permission_denied(),
                            priority_base: None,
                        },
                    )
                } else {
                    query_windows_process_static_and_dynamic(
                        pid_u32,
                        &name,
                        &mut self.sid_name_cache,
                        &mut self.appx_name_cache,
                        &self.dos_device_map,
                    )
                };

                let pe_ver = static_meta
                    .exe_path
                    .as_deref()
                    .map(|p| lookup_pe_version_info(&mut self.pe_version_cache, p))
                    .unwrap_or_default();
                let display_name = static_meta
                    .appx_display_name
                    .filter(|s| !s.is_empty())
                    .or_else(|| pe_ver.file_description.filter(|s| !s.is_empty()))
                    .unwrap_or_else(|| name.clone());
                let publisher = pe_ver.company_name.filter(|s| !s.is_empty());

                let inserted = CachedWinProcMeta {
                    exe_path: static_meta.exe_path,
                    command_line: static_meta.command_line,
                    user: static_meta.user,
                    display_name,
                    publisher,
                    is_elevated: static_meta.is_elevated,
                    uac_virtualization: static_meta.uac_virtualization,
                    arch: static_meta.arch,
                };
                if inserted.user.is_none() && pid_u32 > 4 {
                    missing_user_indices.push((out.len(), key));
                }
                self.proc_meta_cache.insert(key, inserted);
                (&self.proc_meta_cache[&key], dyn_info)
            };

            let tier = classify_windows_process_tier(
                pid_u32,
                &name,
                meta_ref.exe_path.as_deref(),
                &visible_windows,
            );

            let status = if pid_u32 == 0 {
                ProcessStatus::Idle
            } else if rec.is_suspended {
                ProcessStatus::Suspended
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
            let prev = self.prev_proc_counters.get(&key).copied();
            next_counters.insert(key, curr_counters);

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

            let (gpu_pct, gpu_engine, gpu_mem) = if !pdh.gpu_collected {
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

            out.push(ProcessSnapshot {
                identity,
                parent_pid: rec.parent_pid,
                name: name.clone(),
                display_name: meta_ref.display_name.clone(),
                group_key: name,
                exe_path: meta_ref.exe_path.clone(),
                command_line: meta_ref.command_line.clone(),
                user: meta_ref.user.clone(),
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
                handle_or_fd_count: MetricValue::available(rec.handle_count),
                priority_raw: MetricValue::available(
                    dyn_info.priority_base.unwrap_or(rec.base_priority),
                ),
                efficiency_mode: dyn_info.efficiency_mode,
                is_elevated: meta_ref.is_elevated,
                uac_virtualization: meta_ref.uac_virtualization,
                arch: meta_ref.arch,
                publisher: meta_ref.publisher.clone(),
                energy_watts: MetricValue::unsupported(),
            });
        }

        // Only query WTSEnumerateProcessesW when at least one newly seen process lacked a token user.
        if !missing_user_indices.is_empty() {
            let wts_users = query_wts_process_users(&mut self.sid_name_cache);
            for (idx, key) in missing_user_indices {
                if let Some(usr) = wts_users.get(&key.0) {
                    if let Some(meta) = self.proc_meta_cache.get_mut(&key) {
                        meta.user = Some(usr.clone());
                    }
                    if let Some(snap) = out.get_mut(idx) {
                        snap.user = Some(usr.clone());
                    }
                }
            }
        }

        self.proc_meta_cache.retain(|k, _| live_keys.contains(k));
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
                .map(|p| lookup_pe_version_info(&mut self.pe_version_cache, p))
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

            let (gpu_pct, gpu_engine, gpu_mem) = if !pdh.gpu_collected {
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

    fn verify_process_identity(&self, target: ProcessIdentity) -> Result<(), CoreError> {
        let details = query_windows_process_details(target.pid, false);
        if details.not_found {
            return Err(CoreError::NotFound(format!("PID {}", target.pid)));
        }
        if target.start_time_ns != 0 {
            let Some(actual) = details.start_time_ns else {
                return Err(CoreError::PermissionDenied(format!(
                    "cannot verify start time for protected/elevated PID {}",
                    target.pid
                )));
            };
            if actual != target.start_time_ns {
                return Err(CoreError::ProcessIdentityMismatch {
                    pid: target.pid,
                    expected_start_ns: target.start_time_ns,
                    actual_start_ns: actual,
                });
            }
        }
        Ok(())
    }
}

impl PlatformProvider for WindowsProvider {
    fn capabilities(&self) -> PlatformCapabilities {
        self.cached_capabilities
    }

    fn host_info(&mut self) -> Result<HostInfo, CoreError> {
        let mut info = self.static_host_info.clone();
        info.uptime_secs = System::uptime().unwrap_or(0);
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
            .map(|pdh| pdh.collect(mask))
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
            query_system_process_information(&mut self.nt_proc_buf)
        } else {
            None
        };
        let nt_totals = nt_procs.as_ref().map(|recs| {
            let procs = u32::try_from(recs.len()).unwrap_or(u32::MAX);
            let mut threads: u32 = 0;
            let mut handles: u64 = 0;
            for rec in recs {
                threads = threads.saturating_add(rec.thread_count);
                handles = handles.saturating_add(u64::from(rec.handle_count));
            }
            (procs, threads, handles)
        });

        let compressed_bytes = nt_procs
            .as_deref()
            .and_then(extract_memory_compression_bytes);

        let cpu = if mask.intersects(SamplingMask::SYSTEM_SUMMARY | SamplingMask::CPU_CORES) {
            self.collect_cpu(mask, ctx, &pdh_sample, perf_info.as_ref(), nt_totals)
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
            self.gpu_monitor
                .collect(self.nvml.as_ref(), &pdh_sample, ctx)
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
            collect_windows_startup_apps(
                self.privilege == PrivilegeLevel::Elevated,
                &mut self.pe_version_cache,
            )
        } else {
            Vec::new()
        };

        let users = if mask.contains(SamplingMask::USERS) {
            collect_wts_sessions(&processes)
        } else {
            Vec::new()
        };

        let services = if mask.contains(SamplingMask::SERVICES) {
            collect_scm_services(&mut self.service_config_cache)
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
        control_process_action(&mut self.base, target, action)
    }

    fn control_service(
        &mut self,
        name: &str,
        _scope: Option<&str>,
        action: ServiceAction,
    ) -> Result<(), CoreError> {
        let res = control_service_action(name, action);
        self.service_config_cache.remove(&name.to_ascii_lowercase());
        res
    }

    fn control_startup_app(&mut self, id: &str, action: StartupAction) -> Result<(), CoreError> {
        control_startup_app_action(id, action)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use ctrlshiftesc_core::CoreEngine;

    #[test]
    fn windows_provider_live_smoke_and_pid_reuse_rejection() {
        let provider = WindowsProvider::new().expect("WindowsProvider::new must succeed");
        let caps = provider.capabilities();
        assert_eq!(caps.platform, PlatformId::Windows);
        assert!(caps.cpu_per_core);

        let mut engine = CoreEngine::new(provider);
        let mask = SamplingMask::SYSTEM_SUMMARY
            | SamplingMask::CPU_CORES
            | SamplingMask::MEMORY
            | SamplingMask::PROCESSES;
        let s1 = engine
            .sample(mask)
            .expect("initial Windows sample must succeed");
        assert!(s1.cpu.logical_cores >= 1);
        assert!(s1.memory.total_bytes > 0);
        assert!(!s1.processes.is_empty());

        let self_pid = std::process::id();
        assert!(s1.processes.iter().any(|p| p.identity.pid == self_pid));

        // Wrong start_time_ns on self PID must return ProcessIdentityMismatch without signaling.
        let err = engine.control_process(
            ProcessIdentity::new(self_pid, 123_456_789),
            ProcessAction::Terminate,
        );
        assert!(
            matches!(err, Err(CoreError::ProcessIdentityMismatch { .. })),
            "expected ProcessIdentityMismatch, got {err:?}"
        );

        // Empty startup value name must be rejected with InvalidArgument.
        let bad_startup = engine.control_startup_app("HKCU:", StartupAction::Disable);
        assert!(matches!(bad_startup, Err(CoreError::InvalidArgument(_))));
    }
}
