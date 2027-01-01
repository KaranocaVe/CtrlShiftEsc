mod ecosystem;
mod iokit_storage;
mod proc_mach;
mod proc_net;

use std::collections::{HashMap, HashSet};
use std::process::Command;
use std::time::Duration;

use ctrlshiftesc_core::{
    ArchId, CoreError, CoreTier, CpuCoreSnapshot, CpuSnapshot, DiskSnapshot, DiskType, GpuSnapshot,
    HostInfo, MemoryPressureLevel, MemorySnapshot, MetricValue, PlatformCapabilities, PlatformId,
    PlatformProvider, PrivilegeLevel, ProcessAction, ProcessIdentity, ProcessSnapshot, ProcessTier,
    SampleContext, SamplingMask, ServiceAction, ServicesBackendKind, StartupAction, SystemSnapshot,
    normalize_cpu_pct, safe_counter_delta, safe_counter_rate,
};
use sysinfo::{Gpus, System};

use crate::common::{
    SysinfoBase, collect_descendants_bottom_up, map_process_status, run_command_with_timeout,
};

use self::ecosystem::{
    PlistCache, collect_launchd_services, collect_startup_apps, collect_user_sessions,
    resolve_console_gui_uid,
};
use self::iokit_storage::{CachedBlockParent, IoDiskCounters, query_iokit_block_storage_drivers};
use self::proc_mach::{
    CacheSizes, RusageError, classify_macos_process_with_cache, count_macos_processes, map_errno,
    map_macos_bsd_status, priority_to_nice, query_proc_bsdinfo, query_proc_rusage_v6,
    query_proc_taskinfo, read_boot_time_secs, read_cache_sizes, read_mach_processor_set_load_info,
    read_mach_vm_stats, read_swap_usage, send_signal, sysctl_i32, sysctl_string, sysctl_u64,
};
#[cfg(test)]
use self::proc_mach::{classify_macos_process, is_plist_flag_truthy};
use self::proc_net::MacProcessNetSampler;

#[derive(Debug, Clone, Copy, Default)]
struct PrevProcCounters {
    disk_read_bytes: u64,
    disk_write_bytes: u64,
    energy_nj: u64,
}

#[derive(Debug, Clone)]
struct CachedMacProcMeta {
    exe_path: Option<String>,
    command_line: Option<String>,
    uid: Option<u32>,
    user: Option<String>,
    tier: ProcessTier,
    display_name: String,
    group_key: String,
    is_elevated: MetricValue<bool>,
}

/// Send-safe worker wrapper owning a single-threaded `macmon::Sampler` on Apple Silicon.
///
/// `macmon::Sampler` holds non-Send CoreFoundation/IOKit handles, so pinning it on a
/// dedicated OS thread preserves thread affinity with zero `unsafe impl Send`.
#[cfg(target_arch = "aarch64")]
mod macmon_bridge {
    use std::panic::{AssertUnwindSafe, catch_unwind};
    use std::sync::atomic::{AtomicBool, Ordering};
    use std::sync::{Arc, mpsc};
    use std::thread::{self, JoinHandle};
    use std::time::Duration;

    use macmon::{Metrics, Sampler, SocInfo};

    const MACMON_INIT_TIMEOUT: Duration = Duration::from_millis(2500);
    const MACMON_SAMPLE_TIMEOUT: Duration = Duration::from_millis(1200);

    enum Request {
        Sample(mpsc::Sender<Result<Metrics, String>>),
    }

    pub(super) struct MacmonClient {
        soc_info: SocInfo,
        tx: Option<mpsc::Sender<Request>>,
        in_flight: Arc<AtomicBool>,
        handle: Option<JoinHandle<()>>,
    }

    impl MacmonClient {
        pub(super) fn try_new() -> Result<Self, String> {
            let (init_tx, init_rx) = mpsc::channel::<Result<SocInfo, String>>();
            let (req_tx, req_rx) = mpsc::channel::<Request>();
            let in_flight = Arc::new(AtomicBool::new(false));
            let worker_in_flight = Arc::clone(&in_flight);

            let handle = thread::Builder::new()
                .name("cse-macmon".to_string())
                .spawn(move || {
                    let sampler_res = catch_unwind(AssertUnwindSafe(Sampler::new));
                    let mut sampler = match sampler_res {
                        Ok(Ok(s)) => s,
                        Ok(Err(e)) => {
                            let _ = init_tx.send(Err(e.to_string()));
                            return;
                        }
                        Err(_) => {
                            let _ = init_tx.send(Err("macmon Sampler::new panicked".to_string()));
                            return;
                        }
                    };
                    let soc = sampler.get_soc_info().clone();
                    if init_tx.send(Ok(soc)).is_err() {
                        return;
                    }
                    // Prime first baseline sample immediately so subsequent get_metrics_now()
                    // calls measure clean intervals.
                    let _ = catch_unwind(AssertUnwindSafe(|| sampler.get_metrics_now()));

                    while let Ok(Request::Sample(reply)) = req_rx.recv() {
                        let sample_res =
                            catch_unwind(AssertUnwindSafe(|| sampler.get_metrics_now()));
                        worker_in_flight.store(false, Ordering::Release);
                        match sample_res {
                            Ok(Ok(metrics)) => {
                                // Ignore send errors (caller may have timed out and moved on).
                                let _ = reply.send(Ok(metrics));
                            }
                            Ok(Err(e)) => {
                                let _ = reply.send(Err(e.to_string()));
                            }
                            Err(_) => {
                                let _ =
                                    reply.send(Err("macmon get_metrics_now panicked".to_string()));
                                // Stop worker after a panic since internal IOReport/SMC state may be corrupt.
                                break;
                            }
                        }
                    }
                    worker_in_flight.store(false, Ordering::Release);
                })
                .map_err(|e| format!("failed to spawn macmon worker thread: {e}"))?;

            match init_rx.recv_timeout(MACMON_INIT_TIMEOUT) {
                Ok(Ok(soc_info)) => Ok(Self {
                    soc_info,
                    tx: Some(req_tx),
                    in_flight,
                    handle: Some(handle),
                }),
                Ok(Err(e)) => {
                    drop(req_tx);
                    let _ = handle.join();
                    Err(e)
                }
                Err(mpsc::RecvTimeoutError::Timeout) => {
                    // Detach wedged init worker instead of blocking collector creation forever.
                    drop(req_tx);
                    Err("macmon initialization timed out".to_string())
                }
                Err(mpsc::RecvTimeoutError::Disconnected) => {
                    drop(req_tx);
                    let _ = handle.join();
                    Err("macmon init channel closed".to_string())
                }
            }
        }

        pub(super) const fn soc_info(&self) -> &SocInfo {
            &self.soc_info
        }

        pub(super) fn sample_now(&self) -> Option<Metrics> {
            let tx = self.tx.as_ref()?;
            // Skip queueing another sample if the worker is still finishing a slow kernel/IOKit call.
            if self
                .in_flight
                .compare_exchange(false, true, Ordering::AcqRel, Ordering::Acquire)
                .is_err()
            {
                return None;
            }

            let (reply_tx, reply_rx) = mpsc::channel();
            if tx.send(Request::Sample(reply_tx)).is_err() {
                self.in_flight.store(false, Ordering::Release);
                return None;
            }

            match reply_rx.recv_timeout(MACMON_SAMPLE_TIMEOUT) {
                Ok(Ok(metrics)) => Some(metrics),
                Ok(Err(_)) | Err(_) => None,
            }
        }
    }

    impl Drop for MacmonClient {
        fn drop(&mut self) {
            self.tx.take();
            if let Some(handle) = self.handle.take() {
                // Only join if the worker is idle so a wedged IOKit/SMC call cannot deadlock teardown.
                if !self.in_flight.load(Ordering::Acquire) {
                    let _ = handle.join();
                }
            }
        }
    }
}

/// Native macOS telemetry & control provider.
pub struct MacOsProvider {
    base: SysinfoBase,
    #[cfg(target_arch = "aarch64")]
    macmon: Option<macmon_bridge::MacmonClient>,
    fallback_gpus: Option<Gpus>,
    cache_sizes: CacheSizes,
    hv_support: Option<bool>,
    is_vm: bool,
    cpu_model: String,
    #[cfg(target_arch = "aarch64")]
    os_version: String,
    static_host_info: HostInfo,
    prev_proc_counters: HashMap<ProcessIdentity, PrevProcCounters>,
    last_proc_monotonic_ns: Option<u64>,
    proc_net: MacProcessNetSampler,
    proc_meta_cache: HashMap<ProcessIdentity, CachedMacProcMeta>,
    /// Tracks PIDs whose `proc_pid_rusage` returned `EPERM`, keyed to their fallback start time ns.
    rusage_denied: HashMap<u32, u64>,
    prev_disk_counters: HashMap<String, IoDiskCounters>,
    block_parent_cache: HashMap<u64, CachedBlockParent>,
    plist_cache: PlistCache,
    bundle_bg_cache: HashMap<String, bool>,
    last_process_count: Option<u32>,
    last_thread_count: Option<u32>,
    last_open_fd_count: Option<u64>,
}

impl MacOsProvider {
    pub fn new() -> Result<Self, CoreError> {
        let base = SysinfoBase::new()?;

        #[cfg(target_arch = "aarch64")]
        let macmon = macmon_bridge::MacmonClient::try_new().ok();

        let fallback_gpus = Gpus::new_with_refreshed_list().ok();
        let cache_sizes = read_cache_sizes();
        let hv_support = sysctl_i32("kern.hv_support").map(|v| v != 0);
        let is_vm = {
            let sysctl_vm = sysctl_i32("kern.hv_vmm_present").is_some_and(|v| v != 0);
            #[cfg(target_arch = "aarch64")]
            {
                sysctl_vm || macmon.as_ref().is_some_and(|m| m.soc_info().vm)
            }
            #[cfg(not(target_arch = "aarch64"))]
            {
                sysctl_vm
            }
        };
        let boot_time_secs =
            read_boot_time_secs().unwrap_or_else(|| System::boot_time().unwrap_or(0));

        #[cfg(target_arch = "aarch64")]
        let fallback_soc_name = macmon
            .as_ref()
            .map(|m| m.soc_info().chip_name.clone())
            .filter(|s| !s.is_empty());
        #[cfg(not(target_arch = "aarch64"))]
        let fallback_soc_name: Option<String> = None;

        let cpu_model = sysctl_string("machdep.cpu.brand_string")
            .or(fallback_soc_name)
            .unwrap_or_else(|| {
                base.system
                    .cpus()
                    .first()
                    .map(|c| c.brand().trim().to_string())
                    .filter(|s| !s.is_empty())
                    .unwrap_or_else(|| "Apple Silicon".to_string())
            });
        #[cfg(target_arch = "aarch64")]
        let os_version = System::os_version().unwrap_or_else(|_| "macOS".to_string());

        let mut static_host_info =
            base.collect_host_info(PlatformId::MacOs, Self::privilege_level());
        static_host_info.boot_time_unix_secs = boot_time_secs;
        static_host_info.is_virtual_machine = is_vm;
        static_host_info.virtualization_enabled =
            hv_support.map_or_else(MetricValue::unsupported, MetricValue::available);
        static_host_info.cpu_model = cpu_model.clone();

        Ok(Self {
            base,
            #[cfg(target_arch = "aarch64")]
            macmon,
            fallback_gpus,
            cache_sizes,
            hv_support,
            is_vm,
            cpu_model,
            #[cfg(target_arch = "aarch64")]
            os_version,
            static_host_info,
            prev_proc_counters: HashMap::new(),
            last_proc_monotonic_ns: None,
            proc_net: MacProcessNetSampler::new(),
            proc_meta_cache: HashMap::new(),
            rusage_denied: HashMap::new(),
            prev_disk_counters: HashMap::new(),
            block_parent_cache: HashMap::new(),
            plist_cache: PlistCache::default(),
            bundle_bg_cache: HashMap::new(),
            last_process_count: None,
            last_thread_count: None,
            last_open_fd_count: None,
        })
    }

    fn privilege_level() -> PrivilegeLevel {
        // SAFETY: geteuid() has no preconditions and always succeeds.
        if unsafe { libc::geteuid() } == 0 {
            PrivilegeLevel::Elevated
        } else {
            PrivilegeLevel::Standard
        }
    }

    #[cfg(target_arch = "aarch64")]
    fn has_apple_silicon_telemetry(&self) -> bool {
        self.macmon.as_ref().is_some_and(|m| !m.soc_info().vm)
    }

    #[cfg(not(target_arch = "aarch64"))]
    const fn has_apple_silicon_telemetry(&self) -> bool {
        false
    }

    fn collect_cpu(
        &mut self,
        mask: SamplingMask,
        #[cfg(target_arch = "aarch64")] macmon_metrics: Option<&macmon::Metrics>,
    ) -> CpuSnapshot {
        self.base.refresh_cpu();
        let logical_cores = self.base.logical_cores();
        let physical_cores = self.base.physical_cores();

        let vendor_id = self
            .base
            .system
            .cpus()
            .first()
            .map(|c| c.vendor_id().trim().to_string())
            .filter(|s| !s.is_empty())
            .unwrap_or_else(|| "Apple".to_string());

        let pset_load = read_mach_processor_set_load_info();
        if let Some((_, threads)) = pset_load {
            self.last_thread_count = Some(threads);
        }
        let live_proc_count = count_macos_processes()
            .or_else(|| pset_load.map(|(tasks, _)| tasks))
            .or(self.last_process_count)
            .unwrap_or_else(|| u32::try_from(self.base.system.processes().len()).unwrap_or(0));
        if live_proc_count > 0 {
            self.last_process_count = Some(live_proc_count);
        }
        let live_open_fds = sysctl_u64("kern.num_files").filter(|&n| n > 0);
        if let Some(fds) = live_open_fds {
            self.last_open_fd_count = Some(fds);
        }

        let mut snap = CpuSnapshot {
            model_name: self.cpu_model.clone(),
            vendor_id,
            physical_cores,
            logical_cores,
            sockets: 1,
            total_usage_pct: MetricValue::available(
                f64::from(self.base.system.global_cpu_usage()).clamp(0.0, 100.0),
            ),
            user_usage_pct: MetricValue::unsupported(),
            kernel_usage_pct: MetricValue::unsupported(),
            current_frequency_mhz: MetricValue::unsupported(),
            base_frequency_mhz: MetricValue::unsupported(),
            max_frequency_mhz: MetricValue::unsupported(),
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
                .map_or_else(MetricValue::not_applicable, MetricValue::available),
            temperature_celsius: MetricValue::unsupported(),
            power_watts: MetricValue::unsupported(),
            package_power_watts: MetricValue::unsupported(),
            system_power_watts: MetricValue::unsupported(),
            ane_power_watts: MetricValue::unsupported(),
            dram_power_watts: MetricValue::unsupported(),
            virtualization_enabled: self
                .hv_support
                .map_or_else(MetricValue::unsupported, MetricValue::available),
            process_count: live_proc_count,
            thread_count: pset_load
                .map(|(_, threads)| threads)
                .or(self.last_thread_count)
                .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available),
            handle_or_fd_count: live_open_fds
                .or(self.last_open_fd_count)
                .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available),
            uptime_secs: System::uptime().unwrap_or(0),
            load_avg_1m: MetricValue::unsupported(),
            load_avg_5m: MetricValue::unsupported(),
            load_avg_15m: MetricValue::unsupported(),
            cores: Vec::new(),
        };

        if let Ok(load) = System::load_average() {
            snap.load_avg_1m = MetricValue::available(load.one);
            snap.load_avg_5m = MetricValue::available(load.five);
            snap.load_avg_15m = MetricValue::available(load.fifteen);
        }

        #[cfg(target_arch = "aarch64")]
        if let (Some(client), Some(mm)) = (&self.macmon, macmon_metrics) {
            let soc = client.soc_info();
            if !soc.vm {
                snap.total_usage_pct = MetricValue::available(
                    (f64::from(mm.cpu_active_ratio) * 100.0).clamp(0.0, 100.0),
                );

                if let Some(t) = mm.temp.cpu_temp_avg {
                    snap.temperature_celsius = MetricValue::available(f64::from(t));
                }
                if mm.cpu_power.is_finite() && mm.cpu_power >= 0.0 {
                    snap.power_watts = MetricValue::available(f64::from(mm.cpu_power));
                }
                if mm.chip_power.is_finite() && mm.chip_power >= 0.0 {
                    snap.package_power_watts = MetricValue::available(f64::from(mm.chip_power));
                }
                if mm.sys_power.is_finite() && mm.sys_power > 0.0 {
                    snap.system_power_watts = MetricValue::available(f64::from(mm.sys_power));
                }
                if mm.ane_power.is_finite() && mm.ane_power >= 0.0 {
                    snap.ane_power_watts = MetricValue::available(f64::from(mm.ane_power));
                }
                if mm.ram_power.is_finite() && mm.ram_power >= 0.0 {
                    snap.dram_power_watts = MetricValue::available(f64::from(mm.ram_power));
                }

                // Compute max CPU frequency across tiers and weighted current frequency.
                let mut overall_max_mhz: u32 = 0;
                let mut weighted_freq_sum: f64 = 0.0;
                let mut weight_sum: f64 = 0.0;
                let mut tier_max_map: HashMap<&str, u32> = HashMap::new();

                for tier_info in &soc.cpu_tiers {
                    if let Some(&max_f) = tier_info.freqs.iter().max() {
                        tier_max_map.insert(tier_info.label.as_str(), max_f);
                        overall_max_mhz = overall_max_mhz.max(max_f);
                    }
                }
                if overall_max_mhz > 0 {
                    snap.max_frequency_mhz = MetricValue::available(f64::from(overall_max_mhz));
                }

                let mut flat_idx: u32 = 0;
                let mut cores = Vec::new();
                for tier in &mm.cpu_tiers {
                    let core_tier = map_macmon_tier(&tier.label);
                    let tier_max = tier_max_map.get(tier.label.as_str()).copied();
                    let tier_weight =
                        f64::from(tier.active_ratio).max(0.01) * (tier.cores.len().max(1) as f64);
                    if tier.freq_mhz > 0 {
                        weighted_freq_sum += f64::from(tier.freq_mhz) * tier_weight;
                        weight_sum += tier_weight;
                    }

                    if mask.contains(SamplingMask::CPU_CORES) {
                        for core in &tier.cores {
                            cores.push(CpuCoreSnapshot {
                                index: flat_idx,
                                name: format!("{}{}", tier.label, core.core_id),
                                tier: core_tier,
                                usage_pct: MetricValue::available(
                                    (f64::from(core.active_ratio) * 100.0).clamp(0.0, 100.0),
                                ),
                                scaled_usage_pct: MetricValue::available(
                                    (f64::from(core.scaled_ratio) * 100.0).clamp(0.0, 100.0),
                                ),
                                frequency_mhz: if core.freq_mhz > 0 {
                                    MetricValue::available(f64::from(core.freq_mhz))
                                } else {
                                    MetricValue::temporarily_unavailable()
                                },
                                max_frequency_mhz: tier_max
                                    .map_or_else(MetricValue::unsupported, |m| {
                                        MetricValue::available(f64::from(m))
                                    }),
                            });
                            flat_idx = flat_idx.saturating_add(1);
                        }
                    }
                }

                if weight_sum > 0.0 {
                    snap.current_frequency_mhz =
                        MetricValue::available(weighted_freq_sum / weight_sum);
                }

                if mask.contains(SamplingMask::CPU_CORES) && !cores.is_empty() {
                    snap.cores = cores;
                }
            }
        }

        // Populate fallback per-core snapshots from sysinfo if macmon wasn't available (Intel / VM).
        if mask.contains(SamplingMask::CPU_CORES) && snap.cores.is_empty() {
            for (idx, cpu) in self.base.system.cpus().iter().enumerate() {
                let freq = cpu.frequency();
                snap.cores.push(CpuCoreSnapshot {
                    index: u32::try_from(idx).unwrap_or(0),
                    name: format!("CPU{idx}"),
                    tier: CoreTier::Standard,
                    usage_pct: MetricValue::available(f64::from(cpu.usage()).clamp(0.0, 100.0)),
                    scaled_usage_pct: MetricValue::unsupported(),
                    frequency_mhz: if freq > 0 {
                        MetricValue::available(freq as f64)
                    } else {
                        MetricValue::unsupported()
                    },
                    max_frequency_mhz: MetricValue::unsupported(),
                });
            }
        }

        // Fallback temperature on Intel Macs via sysinfo Components.
        if !snap.temperature_celsius.is_available() {
            self.base.components.refresh(true);
            let cpu_temps: Vec<f64> = self
                .base
                .components
                .iter()
                .filter(|c| {
                    let l = c.label().to_ascii_lowercase();
                    l.contains("cpu")
                        || l.contains("die")
                        || l.contains("pacc")
                        || l.contains("eacc")
                })
                .filter_map(|c| c.temperature().map(f64::from))
                .filter(|&t| t > 10.0 && t < 140.0)
                .collect();
            if !cpu_temps.is_empty() {
                let avg = cpu_temps.iter().sum::<f64>() / (cpu_temps.len() as f64);
                snap.temperature_celsius = MetricValue::available(avg);
            }
        }

        snap
    }

    fn collect_memory(
        &mut self,
        #[cfg(target_arch = "aarch64")] macmon_metrics: Option<&macmon::Metrics>,
    ) -> MemorySnapshot {
        self.base.refresh_memory();
        let total_bytes = self
            .static_host_info
            .total_memory_bytes
            .max(sysctl_u64("hw.memsize").unwrap_or_else(|| self.base.system.total_memory()));
        let (swap_total, swap_used) = read_swap_usage()
            .unwrap_or((self.base.system.total_swap(), self.base.system.used_swap()));

        let mut mem = MemorySnapshot {
            total_bytes,
            used_bytes: self.base.system.used_memory(),
            available_bytes: self.base.system.available_memory(),
            free_bytes: self.base.system.free_memory(),
            active_bytes: MetricValue::temporarily_unavailable(),
            wired_bytes: MetricValue::temporarily_unavailable(),
            cached_bytes: MetricValue::temporarily_unavailable(),
            buffers_bytes: MetricValue::not_applicable(),
            compressed_bytes: MetricValue::temporarily_unavailable(),
            purgeable_bytes: MetricValue::temporarily_unavailable(),
            reclaimable_bytes: MetricValue::not_applicable(),
            committed_bytes: MetricValue::not_applicable(),
            commit_limit_bytes: MetricValue::not_applicable(),
            paged_pool_bytes: MetricValue::not_applicable(),
            non_paged_pool_bytes: MetricValue::not_applicable(),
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
            pressure_pct: MetricValue::temporarily_unavailable(),
            speed_mts: MetricValue::unsupported(),
            slots_used: MetricValue::unsupported(),
            slots_total: MetricValue::unsupported(),
            form_factor: if cfg!(target_arch = "aarch64") {
                MetricValue::available("Unified Memory".to_string())
            } else {
                MetricValue::unsupported()
            },
            memory_type: MetricValue::unsupported(),
            cgroup_limit_bytes: MetricValue::not_applicable(),
        };

        // Exact Mach VM statistics breakdown (Active, Wired, Compressed, Cached Files, Purgeable, Free).
        if let Some(vm) = read_mach_vm_stats() {
            let ps = vm.page_size;
            let wired = u64::from(vm.stats.wire_count).saturating_mul(ps);
            let compressed = u64::from(vm.stats.compressor_page_count).saturating_mul(ps);
            let purgeable = u64::from(vm.stats.purgeable_count).saturating_mul(ps);
            let external = u64::from(vm.stats.external_page_count).saturating_mul(ps);
            let internal = u64::from(vm.stats.internal_page_count).saturating_mul(ps);
            let free = u64::from(vm.stats.free_count).saturating_mul(ps);

            // Activity Monitor formula:
            // App Memory = internal - purgeable
            // Memory Used = App Memory + Wired + Compressed
            // Cached Files = external + purgeable
            let app_mem = internal.saturating_sub(purgeable);
            let used = app_mem
                .saturating_add(wired)
                .saturating_add(compressed)
                .min(total_bytes);
            let cached = external.saturating_add(purgeable);

            mem.used_bytes = used;
            mem.available_bytes = total_bytes.saturating_sub(used);
            mem.free_bytes = free;
            mem.active_bytes = MetricValue::available(app_mem);
            mem.wired_bytes = MetricValue::available(wired);
            mem.compressed_bytes = MetricValue::available(compressed);
            mem.cached_bytes = MetricValue::available(cached);
            mem.purgeable_bytes = MetricValue::available(purgeable);
        }

        // Exact macOS Activity Monitor memory pressure via sysctl.
        if let Some(level_raw) = sysctl_i32("kern.memorystatus_level") {
            let pressure = (100 - level_raw).clamp(0, 100);
            mem.pressure_pct = MetricValue::available(f64::from(pressure));
        }
        if let Some(vm_level) = sysctl_i32("kern.memorystatus_vm_pressure_level") {
            mem.pressure_level = match vm_level {
                1 => MemoryPressureLevel::Normal,
                2 => MemoryPressureLevel::Warn,
                4 => MemoryPressureLevel::Critical,
                _ => MemoryPressureLevel::Unknown,
            };
        }

        // Enrich with macmon memory metrics when available.
        #[cfg(target_arch = "aarch64")]
        if let Some(mm) = macmon_metrics {
            if let Some(w) = mm.memory.ram_wired {
                mem.wired_bytes = MetricValue::available(w);
            }
            if let Some(c) = mm.memory.ram_compressed {
                mem.compressed_bytes = MetricValue::available(c);
            }
            if let Some(pct) = mm.memory.pressure_percent {
                mem.pressure_pct = MetricValue::available(f64::from(pct));
            }
            if let Some(lvl) = mm.memory.pressure_level {
                mem.pressure_level = match lvl {
                    0 => MemoryPressureLevel::Normal,
                    1 => MemoryPressureLevel::Warn,
                    2 => MemoryPressureLevel::Critical,
                    _ => mem.pressure_level,
                };
            }
        }

        mem
    }

    fn collect_disks(&mut self, ctx: &SampleContext) -> Vec<DiskSnapshot> {
        self.base.refresh_disks_without_io();
        let volumes = self.base.collect_volume_disks();

        let root_vol = volumes
            .iter()
            .find(|v| v.is_system_disk)
            .or_else(|| volumes.first());
        let raw_drivers = query_iokit_block_storage_drivers(&mut self.block_parent_cache);

        if raw_drivers.is_empty() {
            return volumes;
        }

        let mut next_prev = HashMap::with_capacity(raw_drivers.len());
        let mut out = Vec::with_capacity(raw_drivers.len());

        for (idx, drv) in raw_drivers.into_iter().enumerate() {
            let prev = self.prev_disk_counters.get(&drv.id).copied();
            next_prev.insert(drv.id.clone(), drv.counters);

            let (read_bps, write_bps, read_iops, write_iops, avg_latency_ms, active_pct) =
                match (prev, ctx.elapsed_secs) {
                    (Some(p), Some(dt)) if !ctx.gap_detected => {
                        let r_bps = safe_counter_rate(p.read_bytes, drv.counters.read_bytes, dt)
                            .map_or_else(
                                MetricValue::temporarily_unavailable,
                                MetricValue::available,
                            );
                        let w_bps = safe_counter_rate(p.write_bytes, drv.counters.write_bytes, dt)
                            .map_or_else(
                                MetricValue::temporarily_unavailable,
                                MetricValue::available,
                            );
                        let r_iops = safe_counter_rate(p.read_ops, drv.counters.read_ops, dt)
                            .map_or_else(
                                MetricValue::temporarily_unavailable,
                                MetricValue::available,
                            );
                        let w_iops = safe_counter_rate(p.write_ops, drv.counters.write_ops, dt)
                            .map_or_else(
                                MetricValue::temporarily_unavailable,
                                MetricValue::available,
                            );

                        let d_rops = safe_counter_delta(p.read_ops, drv.counters.read_ops);
                        let d_wops = safe_counter_delta(p.write_ops, drv.counters.write_ops);
                        let d_rns = safe_counter_delta(p.read_time_ns, drv.counters.read_time_ns);
                        let d_wns = safe_counter_delta(p.write_time_ns, drv.counters.write_time_ns);

                        let (lat, act) = match (d_rops, d_wops, d_rns, d_wns) {
                            (Some(ro), Some(wo), Some(rns), Some(wns)) => {
                                let total_ops = ro.saturating_add(wo);
                                let total_ns = rns.saturating_add(wns);
                                let latency = if total_ops > 0 {
                                    (total_ns as f64) / (total_ops as f64) / 1_000_000.0
                                } else {
                                    0.0
                                };
                                let active = ((total_ns as f64) / (dt * 1_000_000_000.0) * 100.0)
                                    .clamp(0.0, 100.0);
                                (
                                    MetricValue::available(latency),
                                    MetricValue::available(active),
                                )
                            }
                            _ => (
                                MetricValue::temporarily_unavailable(),
                                MetricValue::temporarily_unavailable(),
                            ),
                        };
                        (r_bps, w_bps, r_iops, w_iops, lat, act)
                    }
                    _ => (
                        MetricValue::temporarily_unavailable(),
                        MetricValue::temporarily_unavailable(),
                        MetricValue::temporarily_unavailable(),
                        MetricValue::temporarily_unavailable(),
                        MetricValue::temporarily_unavailable(),
                        MetricValue::temporarily_unavailable(),
                    ),
                };

            let is_primary = idx == 0;
            let (mount_points, file_system, total_bytes, available_bytes) =
                if is_primary && let Some(rv) = root_vol {
                    (
                        rv.mount_points.clone(),
                        rv.file_system.clone(),
                        rv.total_bytes,
                        rv.available_bytes,
                    )
                } else {
                    (Vec::new(), String::new(), 0, 0)
                };

            out.push(DiskSnapshot {
                id: drv.id,
                name: format!("disk{idx}"),
                model: drv.model,
                mount_points,
                file_system,
                disk_type: drv.disk_type,
                is_system_disk: is_primary,
                is_removable: drv.disk_type == DiskType::Removable,
                total_bytes,
                available_bytes,
                formatted_bytes: if total_bytes > 0 {
                    MetricValue::available(total_bytes)
                } else {
                    MetricValue::unsupported()
                },
                has_page_file: MetricValue::not_applicable(),
                read_bytes_per_sec: read_bps,
                write_bytes_per_sec: write_bps,
                active_time_pct: active_pct,
                read_iops,
                write_iops,
                avg_latency_ms,
                queue_depth: MetricValue::unsupported(),
            });
        }

        self.prev_disk_counters = next_prev;
        out
    }

    fn collect_gpus(
        &mut self,
        #[cfg(target_arch = "aarch64")] macmon_metrics: Option<&macmon::Metrics>,
    ) -> Vec<GpuSnapshot> {
        #[cfg(target_arch = "aarch64")]
        if let (Some(client), Some(mm)) = (&self.macmon, macmon_metrics) {
            let soc = client.soc_info();
            if !soc.vm {
                let total_ram = self.static_host_info.total_memory_bytes;
                let name = if soc.chip_name.is_empty() {
                    "Apple Silicon GPU".to_string()
                } else {
                    format!("{} GPU", soc.chip_name)
                };
                return vec![GpuSnapshot {
                    id: "apple-agx-0".to_string(),
                    name,
                    vendor: "Apple".to_string(),
                    driver_version: MetricValue::available(self.os_version.clone()),
                    driver_date: MetricValue::not_applicable(),
                    graphics_api: MetricValue::available("Metal".to_string()),
                    pci_bus_id: MetricValue::not_applicable(),
                    core_count: if soc.gpu_cores > 0 {
                        MetricValue::available(u32::from(soc.gpu_cores))
                    } else {
                        MetricValue::unsupported()
                    },
                    is_unified_memory: true,
                    is_sleeping_d3: false,
                    utilization_pct: MetricValue::available(
                        (f64::from(mm.gpu_active_ratio) * 100.0).clamp(0.0, 100.0),
                    ),
                    scaled_utilization_pct: MetricValue::available(
                        (f64::from(mm.gpu_scaled_ratio) * 100.0).clamp(0.0, 100.0),
                    ),
                    engine_3d_pct: MetricValue::unsupported(),
                    engine_copy_pct: MetricValue::unsupported(),
                    engine_video_decode_pct: MetricValue::unsupported(),
                    engine_video_encode_pct: MetricValue::unsupported(),
                    engine_compute_pct: MetricValue::unsupported(),
                    engines: Vec::new(),
                    dedicated_memory_total_bytes: MetricValue::not_applicable(),
                    dedicated_memory_used_bytes: MetricValue::not_applicable(),
                    shared_memory_total_bytes: MetricValue::available(
                        mm.gpu_mem_alloc.unwrap_or(total_ram),
                    ),
                    shared_memory_used_bytes: mm
                        .gpu_mem_in_use
                        .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available),
                    hardware_reserved_memory_bytes: MetricValue::not_applicable(),
                    temperature_celsius: mm
                        .temp
                        .gpu_temp_avg
                        .map_or_else(MetricValue::unsupported, |t| {
                            MetricValue::available(f64::from(t))
                        }),
                    power_watts: if mm.gpu_power.is_finite() && mm.gpu_power >= 0.0 {
                        MetricValue::available(f64::from(mm.gpu_power))
                    } else {
                        MetricValue::unsupported()
                    },
                    core_clock_mhz: if mm.gpu_freq_mhz > 0 {
                        MetricValue::available(f64::from(mm.gpu_freq_mhz))
                    } else {
                        MetricValue::temporarily_unavailable()
                    },
                    memory_clock_mhz: MetricValue::not_applicable(),
                }];
            }
        }

        // Fallback for Intel Macs or Apple Silicon VMs via sysinfo::Gpus.
        let mut out = Vec::new();
        if let Some(gpus) = &mut self.fallback_gpus {
            gpus.refresh(true);
            for (idx, gpu) in gpus.iter().enumerate() {
                out.push(GpuSnapshot {
                    id: format!("gpu-{idx}"),
                    name: gpu.model().unwrap_or("macOS GPU").to_string(),
                    vendor: gpu.vendor().unwrap_or("Apple").to_string(),
                    driver_version: MetricValue::unsupported(),
                    driver_date: MetricValue::not_applicable(),
                    graphics_api: MetricValue::available("Metal".to_string()),
                    pci_bus_id: MetricValue::unsupported(),
                    core_count: MetricValue::unsupported(),
                    is_unified_memory: cfg!(target_arch = "aarch64"),
                    is_sleeping_d3: false,
                    utilization_pct: gpu.usage().map_or_else(MetricValue::unsupported, |u| {
                        MetricValue::available(f64::from(u).clamp(0.0, 100.0))
                    }),
                    scaled_utilization_pct: MetricValue::unsupported(),
                    engine_3d_pct: MetricValue::unsupported(),
                    engine_copy_pct: MetricValue::unsupported(),
                    engine_video_decode_pct: MetricValue::unsupported(),
                    engine_video_encode_pct: MetricValue::unsupported(),
                    engine_compute_pct: MetricValue::unsupported(),
                    engines: Vec::new(),
                    dedicated_memory_total_bytes: gpu
                        .total_memory()
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    dedicated_memory_used_bytes: gpu
                        .used_memory()
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    shared_memory_total_bytes: MetricValue::unsupported(),
                    shared_memory_used_bytes: MetricValue::unsupported(),
                    hardware_reserved_memory_bytes: MetricValue::not_applicable(),
                    temperature_celsius: MetricValue::unsupported(),
                    power_watts: MetricValue::unsupported(),
                    core_clock_mhz: MetricValue::unsupported(),
                    memory_clock_mhz: MetricValue::unsupported(),
                });
            }
        }
        out
    }

    fn collect_processes(
        &mut self,
        mask: SamplingMask,
        ctx: &SampleContext,
    ) -> (Vec<ProcessSnapshot>, u32, u64) {
        self.base.refresh_processes();
        let logical_cores = self.base.logical_cores();
        let include_details = mask.contains(SamplingMask::PROCESS_DETAILS);

        // Compute true elapsed seconds since the previous process enumeration (may be 2s on
        // Performance/Settings tabs even when SystemSummary ticks at 1s).
        let proc_dt = if ctx.gap_detected {
            None
        } else {
            self.last_proc_monotonic_ns.and_then(|prev_ns| {
                let delta_ns = ctx.monotonic_ns.checked_sub(prev_ns)?;
                let dt = delta_ns as f64 / 1_000_000_000.0;
                (dt > 0.0 && dt <= 15.0).then_some(dt)
            })
        };
        let proc_net_rates = self.proc_net.snapshot();

        let proc_count = self.base.system.processes().len();
        let mut processes = Vec::with_capacity(proc_count);
        let mut next_prev = HashMap::with_capacity(proc_count);
        let mut next_rusage_denied = HashMap::new();
        let mut live_identities = HashSet::with_capacity(proc_count);
        let mut total_threads: u32 = 0;
        let mut total_fds: u64 = 0;

        for (pid, proc_info) in self.base.system.processes() {
            let pid_u32 = pid.as_u32();
            let pid_i32 = i32::try_from(pid_u32).unwrap_or(0);
            let sysinfo_start_ns = proc_info.start_time().saturating_mul(1_000_000_000);

            let bsd_info = query_proc_bsdinfo(pid_i32);
            let task_info = query_proc_taskinfo(pid_i32);
            let fallback_start_ns = bsd_info
                .map(|b| {
                    b.pbi_start_tvsec
                        .saturating_mul(1_000_000_000)
                        .saturating_add(b.pbi_start_tvusec.saturating_mul(1_000))
                })
                .unwrap_or(sysinfo_start_ns);

            // Skip proc_pid_rusage completely when this exact (pid, start_time_ns) already returned EPERM.
            let rusage_skip = fallback_start_ns > 0
                && self.rusage_denied.get(&pid_u32).copied() == Some(fallback_start_ns);
            let rusage = if rusage_skip {
                next_rusage_denied.insert(pid_u32, fallback_start_ns);
                None
            } else {
                match query_proc_rusage_v6(pid_i32) {
                    Ok(sample) => Some(sample),
                    Err(RusageError::PermissionDenied) => {
                        if fallback_start_ns > 0 {
                            next_rusage_denied.insert(pid_u32, fallback_start_ns);
                        }
                        None
                    }
                    Err(_) => None,
                }
            };

            let start_time_ns = rusage
                .map(|r| r.start_abstime)
                .filter(|&t| t > 0)
                .unwrap_or(fallback_start_ns);

            let identity = ProcessIdentity::new(pid_u32, start_time_ns);
            live_identities.insert(identity);

            let name = proc_info.name().to_string_lossy().into_owned();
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
                let uid = proc_info
                    .user_id()
                    .map(|u| **u)
                    .or_else(|| bsd_info.map(|b| b.pbi_uid));
                let user = proc_info
                    .user_id()
                    .and_then(|u| self.base.users.get_user_by_id(u))
                    .map(|u| u.name().to_string());
                let (tier, display_name, group_key) = classify_macos_process_with_cache(
                    pid_u32,
                    &name,
                    exe_path.as_deref(),
                    uid,
                    user.as_deref(),
                    &mut self.bundle_bg_cache,
                );
                let is_elevated = uid.map_or_else(MetricValue::temporarily_unavailable, |u| {
                    MetricValue::available(u == 0)
                });
                CachedMacProcMeta {
                    exe_path,
                    command_line,
                    uid,
                    user,
                    tier,
                    display_name,
                    group_key,
                    is_elevated,
                }
            });

            let raw_cpu = f64::from(proc_info.cpu_usage());
            let norm_cpu = normalize_cpu_pct(raw_cpu, logical_cores);

            let rss_bytes = proc_info.memory();
            let working_bytes = rusage.map_or(
                if rss_bytes > 0 {
                    MetricValue::available(rss_bytes)
                } else {
                    MetricValue::permission_denied()
                },
                |r| MetricValue::available(r.phys_footprint),
            );

            let (disk_r_bps, disk_w_bps, energy_watts) = if let Some(r) = rusage {
                let curr = PrevProcCounters {
                    disk_read_bytes: r.disk_read_bytes,
                    disk_write_bytes: r.disk_write_bytes,
                    energy_nj: r.energy_nj,
                };
                let prev = self.prev_proc_counters.get(&identity).copied();
                next_prev.insert(identity, curr);

                match (prev, proc_dt) {
                    (Some(p), Some(dt)) => {
                        let rb = safe_counter_rate(p.disk_read_bytes, curr.disk_read_bytes, dt)
                            .map_or_else(
                                MetricValue::temporarily_unavailable,
                                MetricValue::available,
                            );
                        let wb = safe_counter_rate(p.disk_write_bytes, curr.disk_write_bytes, dt)
                            .map_or_else(
                                MetricValue::temporarily_unavailable,
                                MetricValue::available,
                            );
                        let watts = safe_counter_rate(p.energy_nj, curr.energy_nj, dt)
                            .map(|nj_per_s| nj_per_s / 1_000_000_000.0)
                            .map_or_else(
                                MetricValue::temporarily_unavailable,
                                MetricValue::available,
                            );
                        (rb, wb, watts)
                    }
                    _ => (
                        MetricValue::temporarily_unavailable(),
                        MetricValue::temporarily_unavailable(),
                        MetricValue::temporarily_unavailable(),
                    ),
                }
            } else {
                // Other-user/SIP process without elevated access: honestly report PermissionDenied.
                (
                    MetricValue::permission_denied(),
                    MetricValue::permission_denied(),
                    MetricValue::permission_denied(),
                )
            };

            let thread_count = task_info.map_or_else(MetricValue::permission_denied, |t| {
                let count = u32::try_from(t.pti_threadnum).unwrap_or(0);
                total_threads = total_threads.saturating_add(count);
                MetricValue::available(count)
            });

            let handle_or_fd_count = if include_details {
                match proc_info.open_files() {
                    Some(cnt) => {
                        let u = u32::try_from(cnt).unwrap_or(u32::MAX);
                        total_fds = total_fds.saturating_add(u64::from(u));
                        MetricValue::available(u)
                    }
                    None => MetricValue::permission_denied(),
                }
            } else {
                MetricValue::temporarily_unavailable()
            };

            let priority_raw = bsd_info.map_or_else(MetricValue::permission_denied, |b| {
                MetricValue::available(b.pbi_nice)
            });

            let (net_rx_bps, net_tx_bps) = match &proc_net_rates {
                Some(rates) => {
                    let (rx, tx) = rates.get(&pid_u32).copied().unwrap_or((0.0, 0.0));
                    (MetricValue::available(rx), MetricValue::available(tx))
                }
                None if self.proc_net.is_available() => (
                    MetricValue::temporarily_unavailable(),
                    MetricValue::temporarily_unavailable(),
                ),
                None => (MetricValue::unsupported(), MetricValue::unsupported()),
            };

            processes.push(ProcessSnapshot {
                identity,
                parent_pid: proc_info.parent().map(|p| p.as_u32()),
                name,
                display_name: meta.display_name.clone(),
                group_key: meta.group_key.clone(),
                exe_path: meta.exe_path.clone(),
                command_line: meta.command_line.clone(),
                user: meta.user.clone(),
                uid: meta.uid,
                session_id: None,
                tier: meta.tier,
                status: bsd_info.map_or_else(
                    || map_process_status(proc_info.status()),
                    |b| map_macos_bsd_status(b.pbi_status, proc_info.status()),
                ),
                cpu_pct: MetricValue::available(norm_cpu),
                cpu_raw_pct: MetricValue::available(raw_cpu),
                cpu_time_ms: MetricValue::available(proc_info.accumulated_cpu_time()),
                memory_working_bytes: working_bytes,
                memory_rss_bytes: MetricValue::available(rss_bytes),
                memory_virtual_bytes: MetricValue::available(proc_info.virtual_memory()),
                disk_read_bytes_per_sec: disk_r_bps,
                disk_write_bytes_per_sec: disk_w_bps,
                net_rx_bytes_per_sec: net_rx_bps,
                net_tx_bytes_per_sec: net_tx_bps,
                gpu_pct: MetricValue::unsupported(),
                gpu_memory_bytes: MetricValue::unsupported(),
                gpu_engine: MetricValue::unsupported(),
                thread_count,
                handle_or_fd_count,
                priority_raw,
                efficiency_mode: MetricValue::unsupported(),
                is_elevated: meta.is_elevated,
                uac_virtualization: MetricValue::not_applicable(),
                arch: ArchId::current(),
                publisher: None,
                energy_watts,
            });
        }

        self.prev_proc_counters = next_prev;
        self.last_proc_monotonic_ns = Some(ctx.monotonic_ns);
        self.rusage_denied = next_rusage_denied;
        self.proc_meta_cache
            .retain(|k, _| live_identities.contains(k));
        (processes, total_threads, total_fds)
    }

    fn verify_process_identity(&self, target: ProcessIdentity) -> Result<(), CoreError> {
        let pid_i32 = i32::try_from(target.pid)
            .map_err(|_| CoreError::InvalidArgument(format!("PID {} out of range", target.pid)))?;

        let rusage = query_proc_rusage_v6(pid_i32).ok();
        let bsd = query_proc_bsdinfo(pid_i32);

        if rusage.is_none() && bsd.is_none() {
            // Distinguish EPERM (exists, owned by someone else) from ESRCH (not found).
            // SAFETY: signal 0 only checks process existence and permissions.
            let rc = unsafe { libc::kill(pid_i32, 0) };
            if rc != 0 {
                let err = std::io::Error::last_os_error();
                if err.raw_os_error() == Some(libc::ESRCH) {
                    return Err(CoreError::NotFound(format!("PID {}", target.pid)));
                }
                if err.raw_os_error() == Some(libc::EPERM) {
                    return Err(CoreError::PermissionDenied(format!(
                        "insufficient privileges to inspect PID {}",
                        target.pid
                    )));
                }
            }
        }

        if target.start_time_ns != 0 {
            let actual_start = rusage
                .map(|r| r.start_abstime)
                .filter(|&t| t > 0)
                .or_else(|| {
                    bsd.map(|b| {
                        b.pbi_start_tvsec
                            .saturating_mul(1_000_000_000)
                            .saturating_add(b.pbi_start_tvusec.saturating_mul(1_000))
                    })
                });
            if let Some(actual) = actual_start
                && actual != target.start_time_ns
            {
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

impl PlatformProvider for MacOsProvider {
    fn capabilities(&self) -> PlatformCapabilities {
        let apple_si = self.has_apple_silicon_telemetry();
        PlatformCapabilities {
            platform: PlatformId::MacOs,
            arch: ArchId::current(),
            privilege_level: Self::privilege_level(),
            cpu_per_core: true,
            cpu_live_frequency: apple_si,
            cpu_cache_info: self.cache_sizes.l1_bytes.is_some()
                || self.cache_sizes.l2_bytes.is_some(),
            cpu_temperature: apple_si || cfg!(target_arch = "x86_64"),
            cpu_power: apple_si,
            memory_compressed: true,
            memory_pressure: true,
            memory_hardware_info: false,
            disk_iops_latency: true,
            gpu_utilization: apple_si || self.fallback_gpus.is_some(),
            gpu_engines: false,
            gpu_unified_memory: apple_si,
            gpu_temperature: apple_si,
            gpu_power: apple_si,
            process_gpu: false,
            process_network: self.proc_net.is_available(),
            process_threads: true,
            process_handles: true,
            process_priority: true,
            process_affinity: false,
            process_suspend_resume: true,
            process_efficiency_mode: false,
            startup_apps: true,
            user_sessions: true,
            services_backend: ServicesBackendKind::MacOsLaunchd,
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
        #[cfg(target_arch = "aarch64")]
        let macmon_metrics = if mask.intersects(
            SamplingMask::SYSTEM_SUMMARY
                | SamplingMask::CPU_CORES
                | SamplingMask::MEMORY
                | SamplingMask::GPUS,
        ) {
            self.macmon
                .as_ref()
                .and_then(macmon_bridge::MacmonClient::sample_now)
        } else {
            None
        };

        let capabilities = self.capabilities();
        let host = self.host_info()?;

        let mut cpu = if mask.intersects(SamplingMask::SYSTEM_SUMMARY | SamplingMask::CPU_CORES) {
            #[cfg(target_arch = "aarch64")]
            {
                self.collect_cpu(mask, macmon_metrics.as_ref())
            }
            #[cfg(not(target_arch = "aarch64"))]
            {
                self.collect_cpu(mask)
            }
        } else {
            CpuSnapshot::default()
        };

        let memory = if mask.intersects(SamplingMask::SYSTEM_SUMMARY | SamplingMask::MEMORY) {
            #[cfg(target_arch = "aarch64")]
            {
                self.collect_memory(macmon_metrics.as_ref())
            }
            #[cfg(not(target_arch = "aarch64"))]
            {
                self.collect_memory()
            }
        } else {
            MemorySnapshot::default()
        };

        let disks = if mask.contains(SamplingMask::DISKS) {
            self.collect_disks(ctx)
        } else {
            Vec::new()
        };

        let networks = if mask.contains(SamplingMask::NETWORKS) {
            self.base.collect_networks(ctx)
        } else {
            Vec::new()
        };

        let gpus = if mask.contains(SamplingMask::GPUS) {
            #[cfg(target_arch = "aarch64")]
            {
                self.collect_gpus(macmon_metrics.as_ref())
            }
            #[cfg(not(target_arch = "aarch64"))]
            {
                self.collect_gpus()
            }
        } else {
            Vec::new()
        };

        let need_procs = mask.intersects(SamplingMask::PROCESSES | SamplingMask::USERS);
        let processes = if need_procs {
            let (procs, total_threads, total_fds) = self.collect_processes(mask, ctx);
            let proc_count = u32::try_from(procs.len()).unwrap_or(0);
            if proc_count > 0 {
                cpu.process_count = proc_count;
                self.last_process_count = Some(proc_count);
            }
            if !cpu.thread_count.is_available() && total_threads > 0 {
                cpu.thread_count = MetricValue::available(total_threads);
                self.last_thread_count = Some(total_threads);
            }
            if !cpu.handle_or_fd_count.is_available()
                && mask.contains(SamplingMask::PROCESS_DETAILS)
                && total_fds > 0
            {
                cpu.handle_or_fd_count = MetricValue::available(total_fds);
                self.last_open_fd_count = Some(total_fds);
            }
            procs
        } else {
            Vec::new()
        };

        let startup_apps = if mask.contains(SamplingMask::STARTUP_APPS) {
            collect_startup_apps(
                Self::privilege_level() == PrivilegeLevel::Elevated,
                &mut self.plist_cache,
            )
        } else {
            Vec::new()
        };

        let users = if mask.contains(SamplingMask::USERS) {
            collect_user_sessions(&processes)
        } else {
            Vec::new()
        };

        let services = if mask.contains(SamplingMask::SERVICES) {
            collect_launchd_services(&mut self.plist_cache)
        } else {
            Vec::new()
        };

        let out_processes = if mask.contains(SamplingMask::PROCESSES) {
            processes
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
            processes: out_processes,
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

        match action {
            ProcessAction::Terminate => send_signal(pid_i32, libc::SIGTERM),
            ProcessAction::Kill => send_signal(pid_i32, libc::SIGKILL),
            ProcessAction::TerminateTree => {
                self.base.refresh_processes();
                let descendants = collect_descendants_bottom_up(&self.base.system, target.pid);
                for pid in descendants {
                    if let Ok(p) = i32::try_from(pid) {
                        let _ = send_signal(p, libc::SIGTERM);
                    }
                }
                send_signal(pid_i32, libc::SIGTERM)
            }
            ProcessAction::Suspend => send_signal(pid_i32, libc::SIGSTOP),
            ProcessAction::Resume => send_signal(pid_i32, libc::SIGCONT),
            ProcessAction::SetPriority(level) => {
                let nice = priority_to_nice(level);
                // SAFETY: setpriority on PRIO_PROCESS is safe for any valid PID.
                let rc = unsafe { libc::setpriority(libc::PRIO_PROCESS, target.pid, nice) };
                if rc != 0 {
                    return Err(map_errno(std::io::Error::last_os_error(), target.pid));
                }
                Ok(())
            }
            ProcessAction::SetEfficiencyMode(_) => Err(CoreError::NotSupported(
                "macOS XNU restricts PRIO_DARWIN_PROCESS background throttling to the calling process (PID 0)".to_string(),
            )),
            ProcessAction::SetAffinity(_) => Err(CoreError::NotSupported(
                "macOS XNU does not expose hard CPU core affinity pinning".to_string(),
            )),
        }
    }

    fn control_service(
        &mut self,
        name: &str,
        scope: Option<&str>,
        action: ServiceAction,
    ) -> Result<(), CoreError> {
        let services = collect_launchd_services(&mut self.plist_cache);
        let matched = services.iter().find(|s| s.name == name);
        if let Some(svc) = matched
            && svc.is_read_only
        {
            return Err(CoreError::PermissionDenied(format!(
                "service '{name}' is protected by macOS SIP or system domain"
            )));
        }

        let effective_domain = scope
            .or_else(|| matched.map(|s| s.domain.as_str()))
            .unwrap_or("user");
        let target = if effective_domain.eq_ignore_ascii_case("system") {
            format!("system/{name}")
        } else {
            let uid = resolve_console_gui_uid();
            format!("gui/{uid}/{name}")
        };

        let mut cmd = Command::new("/bin/launchctl");
        match action {
            ServiceAction::Start => {
                cmd.args(["kickstart", &target]);
            }
            ServiceAction::Stop => {
                cmd.args(["kill", "SIGTERM", &target]);
            }
            ServiceAction::Restart => {
                cmd.args(["kickstart", "-k", &target]);
            }
        }
        let output = run_command_with_timeout(&mut cmd, Duration::from_secs(8))?;

        if !output.status.success() {
            let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
            return Err(CoreError::PlatformError(format!(
                "launchctl failed for {target}: {stderr}"
            )));
        }
        Ok(())
    }

    fn control_startup_app(&mut self, id: &str, action: StartupAction) -> Result<(), CoreError> {
        let uid = resolve_console_gui_uid();
        let subcmd = match action {
            StartupAction::Enable => "enable",
            StartupAction::Disable => "disable",
        };
        let target = format!("gui/{uid}/{id}");
        let mut cmd = Command::new("/bin/launchctl");
        cmd.args([subcmd, &target]);
        let output = run_command_with_timeout(&mut cmd, Duration::from_secs(8))?;
        if !output.status.success() {
            let stderr = String::from_utf8_lossy(&output.stderr).trim().to_string();
            return Err(CoreError::PlatformError(format!(
                "launchctl {subcmd} {target} failed: {stderr}"
            )));
        }
        Ok(())
    }
}

#[cfg(target_arch = "aarch64")]
fn map_macmon_tier(label: &str) -> CoreTier {
    match label {
        "E" => CoreTier::Efficiency,
        "P" => CoreTier::Performance,
        "S" => CoreTier::Super,
        _ => CoreTier::Standard,
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use ctrlshiftesc_core::CoreEngine;

    #[test]
    fn classifies_macos_process_tiers_and_bundles() {
        let (tier, disp, group) = classify_macos_process(
            500,
            "Safari",
            Some("/System/Applications/Safari.app/Contents/MacOS/Safari"),
            Some(501),
            Some("alice"),
        );
        assert_eq!(tier, ProcessTier::App);
        assert_eq!(disp, "Safari");
        assert_eq!(group, "Safari.app");

        let (tier, disp, group) = classify_macos_process(
            501,
            "Antigravity Helper (Renderer)",
            Some(
                "/Applications/Antigravity.app/Contents/Frameworks/Helper.app/Contents/MacOS/Helper",
            ),
            Some(501),
            Some("alice"),
        );
        assert_eq!(tier, ProcessTier::App);
        assert_eq!(disp, "Helper");
        assert_eq!(group, "Antigravity.app");

        // Bundles under /Library/Application Support/ are background helpers, not user Apps.
        let (tier, disp, group) = classify_macos_process(
            502,
            "AdobeIPCBroker",
            Some(
                "/Library/Application Support/Adobe/AdobeGCClient/AdobeIPCBroker.app/Contents/MacOS/AdobeIPCBroker",
            ),
            Some(501),
            Some("alice"),
        );
        assert_eq!(tier, ProcessTier::Background);
        assert_eq!(disp, "AdobeIPCBroker");
        assert_eq!(group, "AdobeIPCBroker.app");

        // Cached LSUIElement / LSBackgroundOnly bundles classify as Background.
        let mut bg_cache = HashMap::from([("/Applications/MenuBarTool.app".to_string(), true)]);
        let (tier, disp, group) = classify_macos_process_with_cache(
            503,
            "MenuBarTool",
            Some("/Applications/MenuBarTool.app/Contents/MacOS/MenuBarTool"),
            Some(501),
            Some("alice"),
            &mut bg_cache,
        );
        assert_eq!(tier, ProcessTier::Background);
        assert_eq!(disp, "MenuBarTool");
        assert_eq!(group, "MenuBarTool.app");
        assert!(is_plist_flag_truthy(&plist::Value::Boolean(true)));
        assert!(is_plist_flag_truthy(&plist::Value::String("1".into())));
        assert!(!is_plist_flag_truthy(&plist::Value::String("0".into())));

        // App extensions (.appex) and LoginItems run independently in Background without
        // pulling their (possibly closed) host .app into Apps.
        let (tier, disp, group) = classify_macos_process(
            504,
            "CalendarWidgetExtension",
            Some(
                "/System/Applications/Calendar.app/Contents/PlugIns/CalendarWidgetExtension.appex/Contents/MacOS/CalendarWidgetExtension",
            ),
            Some(501),
            Some("alice"),
        );
        assert_eq!(tier, ProcessTier::Background);
        assert_eq!(disp, "CalendarWidgetExtension");
        assert_eq!(group, "CalendarWidgetExtension");

        let (tier, disp, group) = classify_macos_process(
            505,
            "PasswordsMenuBarExtra",
            Some(
                "/System/Applications/Passwords.app/Contents/Library/LoginItems/PasswordsMenuBarExtra.app/Contents/MacOS/PasswordsMenuBarExtra",
            ),
            Some(501),
            Some("alice"),
        );
        assert_eq!(tier, ProcessTier::Background);
        assert_eq!(disp, "PasswordsMenuBarExtra");
        assert_eq!(group, "PasswordsMenuBarExtra.app");

        let (tier, _, _) =
            classify_macos_process(600, "zsh", Some("/bin/zsh"), Some(501), Some("alice"));
        assert_eq!(tier, ProcessTier::Background);

        let (tier, _, _) =
            classify_macos_process(1, "launchd", Some("/sbin/launchd"), Some(0), Some("root"));
        assert_eq!(tier, ProcessTier::System);

        let (tier, _, _) = classify_macos_process(
            200,
            "WindowServer",
            Some("/System/Library/PrivateFrameworks/SkyLight.framework/Resources/WindowServer"),
            Some(88),
            Some("_windowserver"),
        );
        assert_eq!(tier, ProcessTier::System);
    }

    #[test]
    fn macos_provider_live_smoke_and_affinity_honesty() {
        let provider = match MacOsProvider::new() {
            Ok(p) => p,
            Err(e) => panic!("MacOsProvider::new failed: {e}"),
        };
        let caps = provider.capabilities();
        assert_eq!(caps.platform, PlatformId::MacOs);
        assert!(!caps.process_affinity);
        assert_eq!(caps.services_backend, ServicesBackendKind::MacOsLaunchd);

        let mut engine = CoreEngine::new(provider);
        let snap = match engine.sample(SamplingMask::SYSTEM_SUMMARY | SamplingMask::MEMORY) {
            Ok(s) => s,
            Err(e) => panic!("sample failed: {e}"),
        };
        assert!(snap.cpu.logical_cores >= 1);
        assert!(snap.cpu.process_count > 0);
        assert!(snap.cpu.thread_count.is_available());
        assert!(snap.cpu.thread_count.value > 0);
        assert!(snap.cpu.handle_or_fd_count.is_available());
        assert!(snap.memory.total_bytes > 0);
        assert!(snap.memory.wired_bytes.is_available());
        assert!(snap.memory.compressed_bytes.is_available());

        // Fast SYSTEM_SUMMARY process_count must stay aligned with full PROCESSES enumeration
        // (regression guard against misinterpreting proc_listallpids count as a byte length).
        let snap_procs = match engine.sample(SamplingMask::SYSTEM_SUMMARY | SamplingMask::PROCESSES)
        {
            Ok(s) => s,
            Err(e) => panic!("sample with PROCESSES failed: {e}"),
        };
        assert!(
            snap.cpu
                .process_count
                .abs_diff(snap_procs.cpu.process_count)
                <= (snap_procs.cpu.process_count / 5).max(32),
            "SYSTEM_SUMMARY process_count ({}) drifted far from PROCESSES count ({})",
            snap.cpu.process_count,
            snap_procs.cpu.process_count
        );

        // SetAffinity must honestly return NotSupported on macOS XNU.
        let pid = std::process::id();
        let err =
            engine.control_process(ProcessIdentity::new(pid, 0), ProcessAction::SetAffinity(1));
        assert!(matches!(err, Err(CoreError::NotSupported(_))));
    }
}
