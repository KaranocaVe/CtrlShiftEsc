mod ecosystem;
mod hwmon_drm;
mod procfs;
mod storage;

use std::collections::{HashMap, HashSet};
use std::fs;
use std::path::{Path, PathBuf};
use std::process::Command;
use std::time::Duration;

use ::procfs::Current as _;
use ctrlshiftesc_core::{
    ArchId, CoreError, CoreTier, CpuCoreSnapshot, CpuSnapshot, HostInfo, MemoryPressureLevel,
    MemorySnapshot, MetricAvailability, MetricValue, PlatformCapabilities, PlatformId,
    PlatformProvider, PriorityLevel, PrivilegeLevel, ProcessAction, ProcessIdentity,
    ProcessSnapshot, ProcessTier, SampleContext, SamplingMask, ServiceAction, ServicesBackendKind,
    StartupAction, SystemSnapshot, normalize_cpu_pct, safe_counter_rate,
};
use nix::sched::{CpuSet, sched_setaffinity};
use nix::sys::signal::{Signal, kill};
use nix::unistd::Pid as NixPid;
use nvml_wrapper::Nvml;
use sysinfo::System;

use crate::common::{
    SysinfoBase, collect_descendants_bottom_up, map_process_status, run_command_with_timeout,
};

use self::ecosystem::{
    classify_linux_process, collect_desktop_app_binaries, collect_linux_users,
    collect_systemd_services, collect_xdg_autostart, set_desktop_entry_enabled,
    xdg_autostart_user_dir,
};
use self::hwmon_drm::{
    collect_linux_gpus, has_awake_nvidia_pci_device, has_drm_gpu_card, read_linux_cpu_temperature,
};
use self::procfs::{
    CacheSizes, PrevProcIo, ProcStatSnapshot, count_linux_processes, detect_container_runtime,
    read_cgroup_memory_limit, read_linux_cache_sizes, read_linux_cpu_flags,
    read_linux_cpu_max_freqs, read_linux_cpu_model_fallback, read_linux_open_fds,
    read_linux_socket_count, read_linux_thread_count, read_proc_cpuinfo_mhz, read_proc_io,
    read_proc_stat_fields, read_proc_stat_snapshot, read_sysfs_cpu_freq_mhz,
};
use self::storage::{PrevDiskStat, collect_linux_disks};

struct CachedLinuxProcMeta {
    exe_path: Option<String>,
    command_line: Option<String>,
    tier: ProcessTier,
    io_denied: bool,
}

/// Native Linux telemetry & control provider.
pub struct LinuxProvider {
    base: SysinfoBase,
    cache_sizes: CacheSizes,
    virtualization_enabled: Option<bool>,
    is_vm: bool,
    has_systemd: bool,
    has_cpu_temperature: bool,
    has_mem_pressure: bool,
    has_diskstats: bool,
    has_drm_gpu: bool,
    has_cpufreq_cur: bool,
    has_cpuinfo_mhz: bool,
    sockets: u32,
    cpu_max_freqs_mhz: Vec<Option<f64>>,
    max_freq_mhz: Option<f64>,
    static_host_info: HostInfo,
    clk_tck: u64,
    nvml: Option<Nvml>,
    prev_cpu_stat: Option<ProcStatSnapshot>,
    prev_disks: HashMap<String, PrevDiskStat>,
    prev_proc_io: HashMap<ProcessIdentity, PrevProcIo>,
    last_proc_monotonic_ns: Option<u64>,
    desktop_app_bins: HashSet<String>,
    proc_meta_cache: HashMap<ProcessIdentity, CachedLinuxProcMeta>,
    last_process_count: Option<u32>,
    last_thread_count: Option<u32>,
}

impl LinuxProvider {
    pub fn new() -> Result<Self, CoreError> {
        let base = SysinfoBase::new()?;
        let cache_sizes = read_linux_cache_sizes();
        let (virtualization_enabled, is_vm) = read_linux_cpu_flags();
        let container_runtime = detect_container_runtime();
        let has_systemd = Path::new("/run/systemd/system").is_dir();
        let has_cpu_temperature = read_linux_cpu_temperature().is_some();
        let has_mem_pressure = Path::new("/proc/pressure/memory").exists();
        let has_diskstats = Path::new("/proc/diskstats").exists();
        let has_drm_gpu = has_drm_gpu_card();
        let has_cpufreq_cur = Path::new("/sys/devices/system/cpu/cpu0/cpufreq/scaling_cur_freq")
            .exists()
            || Path::new("/sys/devices/system/cpu/cpu0/cpufreq/cpuinfo_cur_freq").exists();
        let has_cpuinfo_mhz = !read_proc_cpuinfo_mhz().is_empty();
        let sockets = read_linux_socket_count().unwrap_or(1);
        let logical_cores = base.logical_cores() as usize;
        let cpu_max_freqs_mhz = read_linux_cpu_max_freqs(logical_cores);
        let max_freq_mhz = cpu_max_freqs_mhz.first().copied().flatten();
        let clk_tck = ::procfs::ticks_per_second().max(1);
        let prev_cpu_stat = read_proc_stat_snapshot();

        let mut static_host_info =
            base.collect_host_info(PlatformId::Linux, Self::privilege_level());
        if static_host_info.cpu_model.is_empty() || static_host_info.cpu_model == "Unknown CPU" {
            let vendor_id = base
                .system
                .cpus()
                .first()
                .map(|c| c.vendor_id().trim())
                .unwrap_or_default();
            if let Some(model) = read_linux_cpu_model_fallback(vendor_id) {
                static_host_info.cpu_model = model;
            }
        }
        static_host_info.is_virtual_machine = is_vm;
        static_host_info.virtualization_enabled =
            virtualization_enabled.map_or_else(MetricValue::unsupported, MetricValue::available);
        static_host_info.container_runtime = container_runtime;

        // Only initialize NVML if at least one NVIDIA PCI device is present and awake (D0),
        // preventing waking sleeping hybrid/Optimus laptop dGPUs from D3cold.
        let nvml = if has_awake_nvidia_pci_device() {
            Nvml::init().ok()
        } else {
            None
        };

        let desktop_app_bins = collect_desktop_app_binaries();
        Ok(Self {
            base,
            cache_sizes,
            virtualization_enabled,
            is_vm,
            has_systemd,
            has_cpu_temperature,
            has_mem_pressure,
            has_diskstats,
            has_drm_gpu,
            has_cpufreq_cur,
            has_cpuinfo_mhz,
            sockets,
            cpu_max_freqs_mhz,
            max_freq_mhz,
            static_host_info,
            clk_tck,
            nvml,
            prev_cpu_stat,
            prev_disks: HashMap::new(),
            prev_proc_io: HashMap::new(),
            last_proc_monotonic_ns: None,
            desktop_app_bins,
            proc_meta_cache: HashMap::new(),
            last_process_count: None,
            last_thread_count: None,
        })
    }

    fn privilege_level() -> PrivilegeLevel {
        // SAFETY: geteuid() has no preconditions.
        if unsafe { libc::geteuid() } == 0 {
            PrivilegeLevel::Elevated
        } else {
            PrivilegeLevel::Standard
        }
    }

    fn collect_cpu(&mut self, mask: SamplingMask, ctx: &SampleContext) -> CpuSnapshot {
        let logical_cores = self.base.logical_cores();
        let physical_cores = self.base.physical_cores();

        let vendor_id = self
            .base
            .system
            .cpus()
            .first()
            .map(|c| c.vendor_id().trim().to_string())
            .unwrap_or_default();
        let model_name = self.static_host_info.cpu_model.clone();

        // Invalidate previous /proc/stat baseline across sleep/wake discontinuities.
        if ctx.gap_detected {
            self.prev_cpu_stat = None;
        }

        // Single /proc/stat read replaces both sysinfo::refresh_cpu() and a separate /proc/stat read.
        let curr_stat = read_proc_stat_snapshot();
        let (total_pct, user_pct, kernel_pct) = match (self.prev_cpu_stat.as_ref(), &curr_stat) {
            (Some(prev), Some(curr)) => match prev.total.usage_delta_pct(curr.total) {
                Some((t, u, k)) => (
                    MetricValue::available(t),
                    MetricValue::available(u),
                    MetricValue::available(k),
                ),
                None => (
                    MetricValue::temporarily_unavailable(),
                    MetricValue::temporarily_unavailable(),
                    MetricValue::temporarily_unavailable(),
                ),
            },
            (None, Some(_)) => (
                MetricValue::temporarily_unavailable(),
                MetricValue::temporarily_unavailable(),
                MetricValue::temporarily_unavailable(),
            ),
            _ => (
                MetricValue::unsupported(),
                MetricValue::unsupported(),
                MetricValue::unsupported(),
            ),
        };

        let core_count = logical_cores as usize;
        let mut sysfs_freqs: Vec<Option<f64>> = Vec::with_capacity(core_count);
        let mut need_cpuinfo_mhz = false;
        for idx in 0..core_count {
            let f = read_sysfs_cpu_freq_mhz(idx);
            if f.is_none() {
                need_cpuinfo_mhz = true;
            }
            sysfs_freqs.push(f);
        }
        let cpuinfo_mhz = if need_cpuinfo_mhz && self.has_cpuinfo_mhz {
            read_proc_cpuinfo_mhz()
        } else {
            Vec::new()
        };

        let want_cores = mask.contains(SamplingMask::CPU_CORES);
        let mut freq_sum = 0.0_f64;
        let mut freq_count = 0_u32;
        let mut cores = if want_cores {
            Vec::with_capacity(core_count)
        } else {
            Vec::new()
        };

        for (idx, sysfs_f) in sysfs_freqs.into_iter().enumerate() {
            let f_mhz = sysfs_f.or_else(|| cpuinfo_mhz.get(idx).copied().filter(|&v| v > 0.0));
            if let Some(f) = f_mhz {
                freq_sum += f;
                freq_count += 1;
            }
            if want_cores {
                let usage_pct = match (
                    self.prev_cpu_stat
                        .as_ref()
                        .and_then(|p| p.per_core.get(&idx)),
                    curr_stat.as_ref().and_then(|c| c.per_core.get(&idx)),
                ) {
                    (Some(prev_c), Some(curr_c)) => prev_c
                        .usage_delta_pct(*curr_c)
                        .map_or_else(MetricValue::temporarily_unavailable, |(t, _, _)| {
                            MetricValue::available(t)
                        }),
                    _ => MetricValue::temporarily_unavailable(),
                };
                let max_f = self.cpu_max_freqs_mhz.get(idx).copied().flatten();
                cores.push(CpuCoreSnapshot {
                    index: u32::try_from(idx).unwrap_or(0),
                    name: format!("CPU{idx}"),
                    tier: CoreTier::Standard,
                    usage_pct,
                    scaled_usage_pct: MetricValue::unsupported(),
                    frequency_mhz: f_mhz
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    max_frequency_mhz: max_f
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                });
            }
        }

        if let Some(curr) = curr_stat {
            self.prev_cpu_stat = Some(curr);
        }

        let current_freq = if freq_count > 0 {
            MetricValue::available(freq_sum / f64::from(freq_count))
        } else {
            MetricValue::unsupported()
        };
        let max_freq = self
            .max_freq_mhz
            .map_or_else(MetricValue::unsupported, MetricValue::available);

        let temp = if self.has_cpu_temperature {
            read_linux_cpu_temperature()
        } else {
            None
        };
        let open_fds = read_linux_open_fds();

        let live_threads = read_linux_thread_count();
        if let Some(t) = live_threads {
            self.last_thread_count = Some(t);
        }
        let live_procs = count_linux_processes()
            .or(self.last_process_count)
            .unwrap_or_else(|| u32::try_from(self.base.system.processes().len()).unwrap_or(0));
        if live_procs > 0 {
            self.last_process_count = Some(live_procs);
        }

        let mut snap = CpuSnapshot {
            model_name,
            vendor_id,
            physical_cores,
            logical_cores,
            sockets: self.sockets,
            total_usage_pct: total_pct,
            user_usage_pct: user_pct,
            kernel_usage_pct: kernel_pct,
            current_frequency_mhz: current_freq,
            base_frequency_mhz: MetricValue::unsupported(),
            max_frequency_mhz: max_freq,
            l1_cache_bytes: self
                .cache_sizes
                .l1_bytes
                .map_or_else(MetricValue::unsupported, MetricValue::available),
            l2_cache_bytes: self
                .cache_sizes
                .l2_bytes
                .map_or_else(MetricValue::unsupported, MetricValue::available),
            l3_cache_bytes: self
                .cache_sizes
                .l3_bytes
                .map_or_else(MetricValue::unsupported, MetricValue::available),
            temperature_celsius: temp.map_or_else(MetricValue::unsupported, MetricValue::available),
            power_watts: MetricValue::unsupported(),
            package_power_watts: MetricValue::unsupported(),
            system_power_watts: MetricValue::unsupported(),
            ane_power_watts: MetricValue::not_applicable(),
            dram_power_watts: MetricValue::unsupported(),
            virtualization_enabled: self
                .virtualization_enabled
                .map_or_else(MetricValue::unsupported, MetricValue::available),
            process_count: live_procs,
            thread_count: live_threads
                .or(self.last_thread_count)
                .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available),
            handle_or_fd_count: open_fds
                .map_or_else(MetricValue::unsupported, MetricValue::available),
            uptime_secs: System::uptime().unwrap_or(0),
            load_avg_1m: MetricValue::unsupported(),
            load_avg_5m: MetricValue::unsupported(),
            load_avg_15m: MetricValue::unsupported(),
            cores,
        };

        if let Ok(load) = System::load_average() {
            snap.load_avg_1m = MetricValue::available(load.one);
            snap.load_avg_5m = MetricValue::available(load.five);
            snap.load_avg_15m = MetricValue::available(load.fifteen);
        }

        snap
    }

    fn collect_memory(&mut self) -> MemorySnapshot {
        let cgroup_limit = read_cgroup_memory_limit();

        // Single /proc/meminfo read via procfs; only fall back to sysinfo::refresh_memory() on failure.
        let mut mem = if let Ok(mi) = ::procfs::Meminfo::current() {
            let available_bytes = mi.mem_available.unwrap_or_else(|| {
                mi.mem_free
                    .saturating_add(mi.buffers)
                    .saturating_add(mi.cached)
                    .min(mi.mem_total)
            });
            let used_bytes = mi.mem_total.saturating_sub(available_bytes);
            let swap_total_bytes = mi.swap_total;
            let swap_used_bytes = mi.swap_total.saturating_sub(mi.swap_free);
            let swap_used_pct = if swap_total_bytes > 0 {
                MetricValue::available(
                    (swap_used_bytes as f64 / swap_total_bytes as f64 * 100.0).clamp(0.0, 100.0),
                )
            } else {
                MetricValue::available(0.0)
            };

            MemorySnapshot {
                total_bytes: mi.mem_total,
                used_bytes,
                available_bytes,
                free_bytes: mi.mem_free,
                active_bytes: MetricValue::available(mi.active),
                wired_bytes: MetricValue::not_applicable(),
                cached_bytes: MetricValue::available(mi.cached),
                buffers_bytes: MetricValue::available(mi.buffers),
                compressed_bytes: mi
                    .z_swap
                    .map_or_else(MetricValue::unsupported, MetricValue::available),
                purgeable_bytes: MetricValue::not_applicable(),
                reclaimable_bytes: mi
                    .s_reclaimable
                    .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available),
                committed_bytes: MetricValue::available(mi.committed_as),
                commit_limit_bytes: mi
                    .commit_limit
                    .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available),
                paged_pool_bytes: MetricValue::not_applicable(),
                non_paged_pool_bytes: MetricValue::available(mi.slab),
                swap_total_bytes,
                swap_used_bytes,
                swap_used_pct,
                pressure_level: MemoryPressureLevel::Unknown,
                pressure_pct: MetricValue::unsupported(),
                speed_mts: MetricValue::unsupported(),
                slots_used: MetricValue::unsupported(),
                slots_total: MetricValue::unsupported(),
                form_factor: MetricValue::unsupported(),
                memory_type: MetricValue::unsupported(),
                cgroup_limit_bytes: cgroup_limit
                    .map_or_else(MetricValue::not_applicable, MetricValue::available),
            }
        } else {
            self.base.refresh_memory();
            let swap_total = self.base.system.total_swap();
            let swap_used = self.base.system.used_swap();
            MemorySnapshot {
                total_bytes: self.base.system.total_memory(),
                used_bytes: self.base.system.used_memory(),
                available_bytes: self.base.system.available_memory(),
                free_bytes: self.base.system.free_memory(),
                active_bytes: MetricValue::temporarily_unavailable(),
                wired_bytes: MetricValue::not_applicable(),
                cached_bytes: MetricValue::temporarily_unavailable(),
                buffers_bytes: MetricValue::temporarily_unavailable(),
                compressed_bytes: MetricValue::unsupported(),
                purgeable_bytes: MetricValue::not_applicable(),
                reclaimable_bytes: MetricValue::temporarily_unavailable(),
                committed_bytes: MetricValue::temporarily_unavailable(),
                commit_limit_bytes: MetricValue::temporarily_unavailable(),
                paged_pool_bytes: MetricValue::not_applicable(),
                non_paged_pool_bytes: MetricValue::temporarily_unavailable(),
                swap_total_bytes: swap_total,
                swap_used_bytes: swap_used,
                swap_used_pct: if swap_total > 0 {
                    MetricValue::available(
                        (swap_used as f64 / swap_total as f64 * 100.0).clamp(0.0, 100.0),
                    )
                } else {
                    MetricValue::available(0.0)
                },
                pressure_level: MemoryPressureLevel::Unknown,
                pressure_pct: MetricValue::unsupported(),
                speed_mts: MetricValue::unsupported(),
                slots_used: MetricValue::unsupported(),
                slots_total: MetricValue::unsupported(),
                form_factor: MetricValue::unsupported(),
                memory_type: MetricValue::unsupported(),
                cgroup_limit_bytes: cgroup_limit
                    .map_or_else(MetricValue::not_applicable, MetricValue::available),
            }
        };

        if self.has_mem_pressure
            && let Ok(psi) = ::procfs::MemoryPressure::current()
        {
            let avg10 = f64::from(psi.some.avg10).clamp(0.0, 100.0);
            mem.pressure_pct = MetricValue::available(avg10);
            mem.pressure_level = if psi.full.avg10 >= 5.0 || avg10 >= 40.0 {
                MemoryPressureLevel::Critical
            } else if avg10 >= 10.0 {
                MemoryPressureLevel::Warn
            } else {
                MemoryPressureLevel::Normal
            };
        }

        mem
    }

    fn collect_processes(
        &mut self,
        mask: SamplingMask,
        ctx: &SampleContext,
        proc_gpu_mem: &HashMap<u32, u64>,
    ) -> (Vec<ProcessSnapshot>, u32) {
        // Exclude sysinfo disk usage scanning so /proc/{pid}/io is read at most once per process.
        self.base
            .refresh_processes_with_kind(SysinfoBase::fast_process_refresh_kind_no_disk_io());
        let logical_cores = self.base.logical_cores();
        let include_details = mask.contains(SamplingMask::PROCESS_DETAILS);

        let proc_dt = if ctx.gap_detected {
            None
        } else {
            self.last_proc_monotonic_ns.and_then(|prev_ns| {
                let delta_ns = ctx.monotonic_ns.checked_sub(prev_ns)?;
                let dt = delta_ns as f64 / 1_000_000_000.0;
                (dt > 0.0 && dt <= 15.0).then_some(dt)
            })
        };

        let proc_count = self.base.system.processes().len();
        let mut out = Vec::with_capacity(proc_count);
        let mut next_prev = HashMap::with_capacity(proc_count);
        let mut live_identities = HashSet::with_capacity(proc_count);
        let mut total_threads: u32 = 0;

        for (pid, proc_info) in self.base.system.processes() {
            let pid_u32 = pid.as_u32();
            let stat_info = read_proc_stat_fields(pid_u32);
            let start_time_ns = stat_info
                .as_ref()
                .map(|s| s.start_time_ticks.saturating_mul(1_000_000_000) / self.clk_tck)
                .unwrap_or_else(|| proc_info.start_time().saturating_mul(1_000_000_000));

            let identity = ProcessIdentity::new(pid_u32, start_time_ns);
            live_identities.insert(identity);

            let name = proc_info.name().to_string_lossy().into_owned();
            let uid = proc_info.user_id().map(|u| **u);
            let user = proc_info
                .user_id()
                .and_then(|u| self.base.users.get_user_by_id(u))
                .map(|u| u.name().to_string());

            let meta = self.proc_meta_cache.entry(identity).or_insert_with(|| {
                let exe_path = proc_info.exe().map(|p| p.to_string_lossy().into_owned());
                let command_line = {
                    let parts: Vec<String> = proc_info
                        .cmd()
                        .iter()
                        .map(|s| s.to_string_lossy().into_owned())
                        .collect();
                    (!parts.is_empty()).then(|| parts.join(" "))
                };
                let tier = classify_linux_process(
                    pid_u32,
                    uid,
                    exe_path.as_deref(),
                    &name,
                    &self.desktop_app_bins,
                );
                CachedLinuxProcMeta {
                    exe_path,
                    command_line,
                    tier,
                    io_denied: false,
                }
            });

            let raw_cpu = f64::from(proc_info.cpu_usage());
            let norm_cpu = normalize_cpu_pct(raw_cpu, logical_cores);

            let (disk_r, disk_w) = if meta.io_denied {
                (
                    MetricValue::permission_denied(),
                    MetricValue::permission_denied(),
                )
            } else {
                match read_proc_io(pid_u32) {
                    Ok(io) => {
                        let prev = self.prev_proc_io.get(&identity).copied();
                        next_prev.insert(identity, io);
                        match (prev, proc_dt) {
                            (Some(p), Some(dt)) => (
                                safe_counter_rate(p.read_bytes, io.read_bytes, dt).map_or_else(
                                    MetricValue::temporarily_unavailable,
                                    MetricValue::available,
                                ),
                                safe_counter_rate(p.write_bytes, io.write_bytes, dt).map_or_else(
                                    MetricValue::temporarily_unavailable,
                                    MetricValue::available,
                                ),
                            ),
                            _ => (
                                MetricValue::temporarily_unavailable(),
                                MetricValue::temporarily_unavailable(),
                            ),
                        }
                    }
                    Err(avail) => {
                        if avail == MetricAvailability::PermissionDenied {
                            meta.io_denied = true;
                        }
                        (
                            MetricValue::unavailable(avail),
                            MetricValue::unavailable(avail),
                        )
                    }
                }
            };

            let thread_count =
                stat_info
                    .as_ref()
                    .map_or_else(MetricValue::temporarily_unavailable, |s| {
                        let tc = u32::try_from(s.num_threads).unwrap_or(0);
                        total_threads = total_threads.saturating_add(tc);
                        MetricValue::available(tc)
                    });

            let priority_raw = stat_info
                .as_ref()
                .map_or_else(MetricValue::temporarily_unavailable, |s| {
                    MetricValue::available(s.nice)
                });

            let handle_or_fd_count = if include_details {
                match proc_info.open_files() {
                    Some(cnt) => MetricValue::available(u32::try_from(cnt).unwrap_or(u32::MAX)),
                    None => MetricValue::permission_denied(),
                }
            } else {
                MetricValue::temporarily_unavailable()
            };

            let gpu_mem = proc_gpu_mem
                .get(&pid_u32)
                .copied()
                .map_or_else(MetricValue::unsupported, MetricValue::available);

            let rss = proc_info.memory();

            out.push(ProcessSnapshot {
                identity,
                parent_pid: proc_info.parent().map(|p| p.as_u32()),
                name: name.clone(),
                display_name: name.clone(),
                group_key: name,
                exe_path: meta.exe_path.clone(),
                command_line: meta.command_line.clone(),
                user,
                uid,
                session_id: None,
                tier: meta.tier,
                status: map_process_status(proc_info.status()),
                cpu_pct: MetricValue::available(norm_cpu),
                cpu_raw_pct: MetricValue::available(raw_cpu),
                cpu_time_ms: MetricValue::available(proc_info.accumulated_cpu_time()),
                memory_working_bytes: MetricValue::available(rss),
                memory_rss_bytes: MetricValue::available(rss),
                memory_virtual_bytes: MetricValue::available(proc_info.virtual_memory()),
                disk_read_bytes_per_sec: disk_r,
                disk_write_bytes_per_sec: disk_w,
                net_rx_bytes_per_sec: MetricValue::unsupported(),
                net_tx_bytes_per_sec: MetricValue::unsupported(),
                gpu_pct: MetricValue::unsupported(),
                gpu_memory_bytes: gpu_mem,
                gpu_engine: MetricValue::unsupported(),
                thread_count,
                handle_or_fd_count,
                priority_raw,
                efficiency_mode: stat_info
                    .as_ref()
                    .map_or_else(MetricValue::temporarily_unavailable, |s| {
                        MetricValue::available(s.nice >= 15)
                    }),
                is_elevated: uid.map_or_else(MetricValue::temporarily_unavailable, |u| {
                    MetricValue::available(u == 0)
                }),
                uac_virtualization: MetricValue::not_applicable(),
                arch: ArchId::current(),
                publisher: None,
                energy_watts: MetricValue::unsupported(),
            });
        }

        self.prev_proc_io = next_prev;
        self.last_proc_monotonic_ns = Some(ctx.monotonic_ns);
        self.proc_meta_cache
            .retain(|k, _| live_identities.contains(k));
        (out, total_threads)
    }

    fn verify_process_identity(&self, target: ProcessIdentity) -> Result<(), CoreError> {
        let Some(stat) = read_proc_stat_fields(target.pid) else {
            return Err(CoreError::NotFound(format!("PID {}", target.pid)));
        };
        let actual_start = stat.start_time_ticks.saturating_mul(1_000_000_000) / self.clk_tck;
        if target.start_time_ns != 0 && actual_start != target.start_time_ns {
            return Err(CoreError::ProcessIdentityMismatch {
                pid: target.pid,
                expected_start_ns: target.start_time_ns,
                actual_start_ns: actual_start,
            });
        }
        Ok(())
    }
}

impl PlatformProvider for LinuxProvider {
    fn capabilities(&self) -> PlatformCapabilities {
        let has_gpu = self.nvml.is_some() || self.has_drm_gpu;
        PlatformCapabilities {
            platform: PlatformId::Linux,
            arch: ArchId::current(),
            privilege_level: Self::privilege_level(),
            cpu_per_core: true,
            cpu_live_frequency: self.has_cpufreq_cur || self.has_cpuinfo_mhz,
            cpu_cache_info: self.cache_sizes.l1_bytes.is_some()
                || self.cache_sizes.l2_bytes.is_some(),
            cpu_temperature: self.has_cpu_temperature,
            cpu_power: false,
            memory_compressed: true,
            memory_pressure: self.has_mem_pressure,
            memory_hardware_info: false,
            disk_iops_latency: self.has_diskstats,
            gpu_utilization: has_gpu,
            gpu_engines: self.nvml.is_some(),
            gpu_unified_memory: false,
            gpu_temperature: has_gpu,
            gpu_power: has_gpu,
            process_gpu: self.nvml.is_some(),
            process_network: false,
            process_threads: true,
            process_handles: true,
            process_priority: true,
            process_affinity: true,
            process_suspend_resume: true,
            process_efficiency_mode: true,
            startup_apps: true,
            user_sessions: true,
            services_backend: if self.has_systemd {
                ServicesBackendKind::LinuxSystemd
            } else {
                ServicesBackendKind::None
            },
        }
    }

    fn host_info(&mut self) -> Result<HostInfo, CoreError> {
        let mut info = self.static_host_info.clone();
        info.uptime_secs = System::uptime().unwrap_or(0);
        info.is_virtual_machine = self.is_vm;
        Ok(info)
    }

    fn sample(
        &mut self,
        mask: SamplingMask,
        ctx: &SampleContext,
    ) -> Result<SystemSnapshot, CoreError> {
        let capabilities = self.capabilities();
        let host = self.host_info()?;

        let mut cpu = if mask.intersects(SamplingMask::SYSTEM_SUMMARY | SamplingMask::CPU_CORES) {
            self.collect_cpu(mask, ctx)
        } else {
            CpuSnapshot::default()
        };

        let memory = if mask.intersects(SamplingMask::SYSTEM_SUMMARY | SamplingMask::MEMORY) {
            self.collect_memory()
        } else {
            MemorySnapshot::default()
        };

        let disks = if mask.contains(SamplingMask::DISKS) {
            collect_linux_disks(&mut self.base, &mut self.prev_disks, ctx)
        } else {
            Vec::new()
        };

        let networks = if mask.contains(SamplingMask::NETWORKS) {
            let mut nets = self.base.collect_networks(ctx);
            nets.retain(|n| n.name != "bonding_masters");
            nets
        } else {
            Vec::new()
        };

        let (gpus, proc_gpu_mem) = if mask.intersects(SamplingMask::GPUS | SamplingMask::PROCESSES)
        {
            collect_linux_gpus(self.nvml.as_ref())
        } else {
            (Vec::new(), HashMap::new())
        };

        let need_procs = mask.intersects(SamplingMask::PROCESSES | SamplingMask::USERS);
        let processes = if need_procs {
            let (procs, threads) = self.collect_processes(mask, ctx, &proc_gpu_mem);
            let proc_count = u32::try_from(procs.len()).unwrap_or(0);
            if proc_count > 0 {
                cpu.process_count = proc_count;
                self.last_process_count = Some(proc_count);
            }
            if !cpu.thread_count.is_available() && threads > 0 {
                cpu.thread_count = MetricValue::available(threads);
                self.last_thread_count = Some(threads);
            }
            procs
        } else {
            Vec::new()
        };

        let startup_apps = if mask.contains(SamplingMask::STARTUP_APPS) {
            collect_xdg_autostart()
        } else {
            Vec::new()
        };

        let users = if mask.contains(SamplingMask::USERS) {
            collect_linux_users(&processes)
        } else {
            Vec::new()
        };

        let services = if mask.contains(SamplingMask::SERVICES) {
            if self.has_systemd {
                collect_systemd_services()
            } else {
                Vec::new()
            }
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
            gpus: if mask.contains(SamplingMask::GPUS) {
                gpus
            } else {
                Vec::new()
            },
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
        let pid_i32 = i32::try_from(target.pid)
            .map_err(|_| CoreError::InvalidArgument(format!("PID {} out of range", target.pid)))?;
        let nix_pid = NixPid::from_raw(pid_i32);

        match action {
            ProcessAction::Terminate => kill(nix_pid, Signal::SIGTERM).map_err(map_nix_err),
            ProcessAction::Kill => kill(nix_pid, Signal::SIGKILL).map_err(map_nix_err),
            ProcessAction::TerminateTree => {
                self.base.refresh_processes();
                let descendants = collect_descendants_bottom_up(&self.base.system, target.pid);
                for pid in descendants {
                    if let Ok(p) = i32::try_from(pid) {
                        let _ = kill(NixPid::from_raw(p), Signal::SIGTERM);
                    }
                }
                kill(nix_pid, Signal::SIGTERM).map_err(map_nix_err)
            }
            ProcessAction::Suspend => kill(nix_pid, Signal::SIGSTOP).map_err(map_nix_err),
            ProcessAction::Resume => kill(nix_pid, Signal::SIGCONT).map_err(map_nix_err),
            ProcessAction::SetPriority(level) => {
                let nice = match level {
                    PriorityLevel::Idle => 19,
                    PriorityLevel::BelowNormal => 10,
                    PriorityLevel::Normal => 0,
                    PriorityLevel::AboveNormal => -5,
                    PriorityLevel::High => -10,
                    PriorityLevel::Realtime => -20,
                };
                // SAFETY: POSIX setpriority on PRIO_PROCESS.
                let rc = unsafe { libc::setpriority(libc::PRIO_PROCESS, target.pid, nice) };
                if rc != 0 {
                    return Err(map_io_errno(std::io::Error::last_os_error(), target.pid));
                }
                Ok(())
            }
            ProcessAction::SetEfficiencyMode(enable) => {
                let nice = if enable { 19 } else { 0 };
                // SAFETY: POSIX setpriority on PRIO_PROCESS.
                let rc = unsafe { libc::setpriority(libc::PRIO_PROCESS, target.pid, nice) };
                if rc != 0 {
                    return Err(map_io_errno(std::io::Error::last_os_error(), target.pid));
                }
                Ok(())
            }
            ProcessAction::SetAffinity(mask) => {
                let mut cpuset = CpuSet::new();
                for bit in 0..64 {
                    if (mask & (1_u64 << bit)) != 0 {
                        cpuset.set(bit).map_err(map_nix_err)?;
                    }
                }
                sched_setaffinity(nix_pid, &cpuset).map_err(map_nix_err)
            }
        }
    }

    fn control_service(
        &mut self,
        name: &str,
        scope: Option<&str>,
        action: ServiceAction,
    ) -> Result<(), CoreError> {
        if !self.has_systemd {
            return Err(CoreError::NotSupported(
                "systemd is not running on this Linux host/container".to_string(),
            ));
        }
        let sub = match action {
            ServiceAction::Start => "start",
            ServiceAction::Stop => "stop",
            ServiceAction::Restart => "restart",
        };
        let mut cmd = Command::new("systemctl");
        if scope.is_some_and(|s| s.eq_ignore_ascii_case("user")) {
            cmd.arg("--user");
        }
        cmd.args(["--no-ask-password", sub, name]);
        let out = run_command_with_timeout(&mut cmd, Duration::from_secs(8))?;
        if !out.status.success() {
            let stderr = String::from_utf8_lossy(&out.stderr).trim().to_string();
            return Err(CoreError::PlatformError(format!(
                "systemctl {sub} {name} failed: {stderr}"
            )));
        }
        Ok(())
    }

    fn control_startup_app(&mut self, id: &str, action: StartupAction) -> Result<(), CoreError> {
        if id.is_empty()
            || id.contains('/')
            || id.contains('\\')
            || id.contains("..")
            || !id.ends_with(".desktop")
        {
            return Err(CoreError::InvalidArgument(format!(
                "invalid Linux desktop startup entry id '{id}'"
            )));
        }
        let user_dir = xdg_autostart_user_dir().ok_or_else(|| {
            CoreError::PlatformError("cannot resolve XDG autostart directory".to_string())
        })?;
        fs::create_dir_all(&user_dir)?;
        let user_file = user_dir.join(id);
        let sys_file = PathBuf::from("/etc/xdg/autostart").join(id);

        let content = if user_file.exists() {
            fs::read_to_string(&user_file)?
        } else if sys_file.exists() {
            fs::read_to_string(&sys_file)?
        } else {
            return Err(CoreError::NotFound(format!("startup entry '{id}'")));
        };

        let enable = matches!(action, StartupAction::Enable);
        let updated = set_desktop_entry_enabled(&content, enable);
        fs::write(&user_file, updated)?;
        Ok(())
    }
}

fn map_nix_err(err: nix::errno::Errno) -> CoreError {
    match err {
        nix::errno::Errno::ESRCH => CoreError::NotFound("process not found".to_string()),
        nix::errno::Errno::EPERM | nix::errno::Errno::EACCES => {
            CoreError::PermissionDenied(err.to_string())
        }
        nix::errno::Errno::EINVAL => CoreError::InvalidArgument(err.to_string()),
        _ => CoreError::PlatformError(err.to_string()),
    }
}

fn map_io_errno(err: std::io::Error, pid: u32) -> CoreError {
    match err.raw_os_error() {
        Some(libc::ESRCH) => CoreError::NotFound(format!("PID {pid}")),
        Some(libc::EPERM | libc::EACCES) => {
            CoreError::PermissionDenied(format!("permission denied for PID {pid}: {err}"))
        }
        _ => CoreError::Io(err),
    }
}

#[cfg(test)]
mod tests {
    use ctrlshiftesc_core::{CoreEngine, DiskSnapshot, SamplingMask};

    use super::LinuxProvider;
    use super::ecosystem::{parse_desktop_file, set_desktop_entry_enabled};
    use super::procfs::{
        count_linux_processes, parse_proc_loadavg_threads, read_linux_thread_count,
        read_proc_stat_fields,
    };
    use super::storage::{
        deduplicate_disk_available_bytes, is_physical_block_device, volume_belongs_to_block_device,
    };

    #[test]
    fn filters_physical_block_devices_accurately() {
        assert!(is_physical_block_device("vda"));
        assert!(is_physical_block_device("sda"));
        assert!(is_physical_block_device("nvme0n1"));
        assert!(is_physical_block_device("mmcblk0"));

        assert!(!is_physical_block_device("vda1"));
        assert!(!is_physical_block_device("sda12"));
        assert!(!is_physical_block_device("nvme0n1p1"));
        assert!(!is_physical_block_device("mmcblk0p2"));
        assert!(!is_physical_block_device("loop0"));
        assert!(!is_physical_block_device("ram0"));
        assert!(!is_physical_block_device("dm-0"));
        assert!(!is_physical_block_device("sr0"));
        assert!(!is_physical_block_device("zram0"));
        assert!(!is_physical_block_device("nbd0"));
    }

    #[test]
    fn matches_volumes_to_owning_block_device() {
        assert!(volume_belongs_to_block_device("/dev/vda", "vda"));
        assert!(volume_belongs_to_block_device("/dev/vda1", "vda"));
        assert!(!volume_belongs_to_block_device("/dev/vdaa1", "vda"));
        assert!(!volume_belongs_to_block_device("/dev/vdb1", "vda"));

        assert!(volume_belongs_to_block_device("/dev/nvme0n1", "nvme0n1"));
        assert!(volume_belongs_to_block_device("/dev/nvme0n1p1", "nvme0n1"));
        assert!(!volume_belongs_to_block_device(
            "/dev/nvme0n10p1",
            "nvme0n1"
        ));
    }

    #[test]
    fn deduplicates_bind_mounted_partition_available_bytes() {
        let m1 = DiskSnapshot {
            name: "/dev/vda1".to_string(),
            available_bytes: 900_000_000_000,
            ..DiskSnapshot::default()
        };
        let m2 = DiskSnapshot {
            name: "/dev/vda1".to_string(),
            available_bytes: 900_000_000_000,
            ..DiskSnapshot::default()
        };
        let m3 = DiskSnapshot {
            name: "/dev/vda2".to_string(),
            available_bytes: 50_000_000_000,
            ..DiskSnapshot::default()
        };
        let vols = vec![&m1, &m2, &m3];
        // Duplicate bind mounts of /dev/vda1 must only be counted once.
        assert_eq!(
            deduplicate_disk_available_bytes(&vols, 1_000_000_000_000),
            950_000_000_000
        );
        // Clamps to total disk capacity if reported free exceeds total.
        assert_eq!(
            deduplicate_disk_available_bytes(&vols, 920_000_000_000),
            920_000_000_000
        );
    }

    #[test]
    fn parses_self_proc_stat_fields() {
        let fields = read_proc_stat_fields(std::process::id());
        assert!(fields.is_some());
        if let Some(f) = fields {
            assert!(f.num_threads >= 1);
            assert!(f.start_time_ticks > 0);
        }
    }

    #[test]
    fn parses_proc_loadavg_and_samples_threads_without_processes_mask() {
        assert_eq!(
            parse_proc_loadavg_threads("30.35 21.25 18.74 4/1482 99123\n"),
            Some(1482)
        );
        assert_eq!(parse_proc_loadavg_threads("0.10 0.05 0.01 0/0 12"), None);
        assert!(read_linux_thread_count().is_some_and(|t| t > 0));
        assert!(count_linux_processes().is_some_and(|p| p > 0));

        let provider = match LinuxProvider::new() {
            Ok(p) => p,
            Err(e) => panic!("LinuxProvider::new failed: {e}"),
        };
        let mut engine = CoreEngine::new(provider);
        let snap = match engine.sample(SamplingMask::SYSTEM_SUMMARY | SamplingMask::CPU_CORES) {
            Ok(s) => s,
            Err(e) => panic!("summary sample failed: {e}"),
        };
        assert!(snap.cpu.process_count > 0);
        assert!(snap.cpu.thread_count.is_available());
        assert!(snap.cpu.thread_count.value > 0);
    }

    #[test]
    fn parses_desktop_entries_and_updates_enabled_in_desktop_entry_section() {
        let sample = "[Desktop Entry]\nName=Demo\nExec=/usr/bin/demo\nHidden=false\nX-GNOME-Autostart-enabled=true\n\n[Desktop Action Open]\nName=Open\nHidden=false\n";
        let (name, exec, hidden, gnome_enabled) = parse_desktop_file(sample);
        assert_eq!(name.as_deref(), Some("Demo"));
        assert_eq!(exec.as_deref(), Some("/usr/bin/demo"));
        assert!(!hidden);
        assert!(gnome_enabled);

        let disabled = set_desktop_entry_enabled(sample, false);
        let (_, _, hidden_after, gnome_after) = parse_desktop_file(&disabled);
        assert!(hidden_after);
        assert!(!gnome_after);
        assert!(
            disabled.contains("[Desktop Action Open]\nName=Open\nHidden=false"),
            "must not corrupt keys in later desktop action sections"
        );

        let reenabled = set_desktop_entry_enabled(&disabled, true);
        let (_, _, hidden_re, gnome_re) = parse_desktop_file(&reenabled);
        assert!(!hidden_re);
        assert!(gnome_re);
    }

    #[test]
    fn rejects_invalid_and_path_traversal_linux_startup_ids() {
        use ctrlshiftesc_core::{CoreError, PlatformProvider as _, StartupAction};

        let mut provider = LinuxProvider::new().expect("LinuxProvider::new must succeed");
        for bad in [
            "",
            "../evil.desktop",
            "sub/dir.desktop",
            "back\\slash.desktop",
            "plain_no_ext",
        ] {
            let err = provider.control_startup_app(bad, StartupAction::Disable);
            assert!(
                matches!(err, Err(CoreError::InvalidArgument(_))),
                "expected InvalidArgument for '{bad}', got {err:?}"
            );
        }
    }

    #[test]
    fn parses_desktop_gui_exec_and_classifies_linux_processes() {
        use std::collections::HashSet;

        use ctrlshiftesc_core::ProcessTier;

        use super::ecosystem::{classify_linux_process, parse_desktop_gui_exec_binary};

        let gui_desktop = "[Desktop Entry]\nType=Application\nExec=env FOO=1 /usr/bin/firefox %U\n";
        assert_eq!(
            parse_desktop_gui_exec_binary(gui_desktop).as_deref(),
            Some("firefox")
        );
        let term_desktop = "[Desktop Entry]\nType=Application\nTerminal=true\nExec=/usr/bin/htop\n";
        assert_eq!(parse_desktop_gui_exec_binary(term_desktop), None);
        let hidden_desktop =
            "[Desktop Entry]\nType=Application\nNoDisplay=true\nExec=/usr/bin/helper\n";
        assert_eq!(parse_desktop_gui_exec_binary(hidden_desktop), None);
        let shell_desktop = "[Desktop Entry]\nType=Application\nExec=/bin/bash -c foo\n";
        assert_eq!(parse_desktop_gui_exec_binary(shell_desktop), None);

        let mut desktop_bins = HashSet::new();
        desktop_bins.insert("firefox".to_string());
        assert_eq!(
            classify_linux_process(1, Some(0), Some("/sbin/init"), "systemd", &desktop_bins),
            ProcessTier::System
        );
        assert_eq!(
            classify_linux_process(
                500,
                Some(1000),
                Some("/usr/bin/firefox"),
                "firefox",
                &desktop_bins
            ),
            ProcessTier::App
        );
        assert_eq!(
            classify_linux_process(
                501,
                Some(1000),
                Some("/usr/bin/worker"),
                "worker",
                &desktop_bins
            ),
            ProcessTier::Background
        );
    }
}
