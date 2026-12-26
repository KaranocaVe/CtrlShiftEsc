use std::collections::{BTreeMap, HashMap};
use std::ffi::{CStr, CString};
use std::fs;
use std::mem::{MaybeUninit, size_of};
use std::path::{Path, PathBuf};
use std::process::Command;

use ctrlshiftesc_core::{
    ArchId, CoreError, CoreTier, CpuCoreSnapshot, CpuSnapshot, DiskSnapshot, DiskType, GpuSnapshot,
    HostInfo, MemoryPressureLevel, MemorySnapshot, MetricValue, PlatformCapabilities, PlatformId,
    PlatformProvider, PriorityLevel, PrivilegeLevel, ProcessAction, ProcessIdentity,
    ProcessSnapshot, ProcessTier, SampleContext, SamplingMask, ServiceAction, ServiceInfo,
    ServicesBackendKind, StartupAction, StartupAppInfo, SystemSnapshot, UserSessionInfo,
    normalize_cpu_pct, safe_counter_delta, safe_counter_rate,
};
use mach2::host_info::{HOST_VM_INFO64_COUNT, host_flavor_t};
use mach2::kern_return::KERN_SUCCESS;
use mach2::mach_host::host_statistics64;
use mach2::mach_init::mach_host_self;
use mach2::vm_page_size::vm_page_size;
use mach2::vm_statistics::vm_statistics64_data_t;
use objc2_core_foundation::{CFDictionary, CFNumber, CFRetained, CFString, kCFAllocatorDefault};
use objc2_io_kit::{
    IOIteratorNext, IOObjectRelease, IORegistryEntryCreateCFProperty,
    IORegistryEntryGetParentEntry, IOServiceGetMatchingServices, IOServiceMatching, io_iterator_t,
    io_registry_entry_t, kIOMainPortDefault, kIOServicePlane,
};
use sysctl::Sysctl as _;
use sysinfo::{Gpus, System};

use crate::common::{SysinfoBase, map_process_status};

/// macOS `RUSAGE_INFO_V6` flavor constant from `<sys/resource.h>`.
const RUSAGE_INFO_V6: libc::c_int = 6;
/// macOS `HOST_VM_INFO64` flavor constant from `<mach/host_info.h>`.
const HOST_VM_INFO64: host_flavor_t = 4;

/// SDK-verified ABI layout of `struct rusage_info_v6` from macOS `<sys/resource.h>`.
#[repr(C)]
#[derive(Clone, Copy)]
struct RusageInfoV6 {
    ri_uuid: [u8; 16],
    ri_user_time: u64,
    ri_system_time: u64,
    ri_pkg_idle_wkups: u64,
    ri_interrupt_wkups: u64,
    ri_pageins: u64,
    ri_wired_size: u64,
    ri_resident_size: u64,
    ri_phys_footprint: u64,
    ri_proc_start_abstime: u64,
    ri_proc_exit_abstime: u64,
    ri_child_user_time: u64,
    ri_child_system_time: u64,
    ri_child_pkg_idle_wkups: u64,
    ri_child_interrupt_wkups: u64,
    ri_child_pageins: u64,
    ri_child_elapsed_abstime: u64,
    ri_diskio_bytesread: u64,
    ri_diskio_byteswritten: u64,
    ri_cpu_time_qos_default: u64,
    ri_cpu_time_qos_maintenance: u64,
    ri_cpu_time_qos_background: u64,
    ri_cpu_time_qos_utility: u64,
    ri_cpu_time_qos_legacy: u64,
    ri_cpu_time_qos_user_initiated: u64,
    ri_cpu_time_qos_user_interactive: u64,
    ri_billed_system_time: u64,
    ri_serviced_system_time: u64,
    ri_logical_writes: u64,
    ri_lifetime_max_phys_footprint: u64,
    ri_instructions: u64,
    ri_cycles: u64,
    ri_billed_energy: u64,
    ri_serviced_energy: u64,
    ri_interval_max_phys_footprint: u64,
    ri_runnable_time: u64,
    ri_flags: u64,
    ri_user_ptime: u64,
    ri_system_ptime: u64,
    ri_pinstructions: u64,
    ri_pcycles: u64,
    ri_energy_nj: u64,
    ri_penergy_nj: u64,
    ri_secure_time_in_system: u64,
    ri_secure_ptime_in_system: u64,
    ri_neural_footprint: u64,
    ri_lifetime_max_neural_footprint: u64,
    ri_interval_max_neural_footprint: u64,
    ri_conclave_footprint: u64,
    ri_page_wait_time_mach: u64,
    ri_page_cache_hits: u64,
    ri_reserved: [u64; 6],
}

#[derive(Debug, Clone, Copy, Default)]
struct ProcRusageSample {
    phys_footprint: u64,
    disk_read_bytes: u64,
    disk_write_bytes: u64,
    energy_nj: u64,
    start_abstime: u64,
}

#[derive(Debug, Clone, Copy, Default)]
struct PrevProcCounters {
    disk_read_bytes: u64,
    disk_write_bytes: u64,
    energy_nj: u64,
}

#[derive(Debug, Clone, Copy, Default)]
struct IoDiskCounters {
    read_bytes: u64,
    write_bytes: u64,
    read_ops: u64,
    write_ops: u64,
    read_time_ns: u64,
    write_time_ns: u64,
}

#[derive(Debug, Clone)]
struct RawBlockDriverStats {
    id: String,
    model: String,
    disk_type: DiskType,
    counters: IoDiskCounters,
}

#[derive(Debug, Clone, Copy, Default)]
struct CacheSizes {
    l1_bytes: Option<u64>,
    l2_bytes: Option<u64>,
    l3_bytes: Option<u64>,
}

/// Send-safe worker wrapper owning a single-threaded `macmon::Sampler` on Apple Silicon.
///
/// `macmon::Sampler` holds non-Send CoreFoundation/IOKit handles, so pinning it on a
/// dedicated OS thread preserves thread affinity with zero `unsafe impl Send`.
#[cfg(target_arch = "aarch64")]
mod macmon_bridge {
    use std::sync::mpsc;
    use std::thread::{self, JoinHandle};

    use macmon::{Metrics, Sampler, SocInfo};

    enum Request {
        Sample(mpsc::Sender<Result<Metrics, String>>),
    }

    pub(super) struct MacmonClient {
        soc_info: SocInfo,
        tx: Option<mpsc::Sender<Request>>,
        handle: Option<JoinHandle<()>>,
    }

    impl MacmonClient {
        pub(super) fn try_new() -> Result<Self, String> {
            let (init_tx, init_rx) = mpsc::channel::<Result<SocInfo, String>>();
            let (req_tx, req_rx) = mpsc::channel::<Request>();

            let handle = thread::Builder::new()
                .name("cse-macmon".to_string())
                .spawn(move || {
                    let mut sampler = match Sampler::new() {
                        Ok(s) => s,
                        Err(e) => {
                            let _ = init_tx.send(Err(e.to_string()));
                            return;
                        }
                    };
                    let soc = sampler.get_soc_info().clone();
                    if init_tx.send(Ok(soc)).is_err() {
                        return;
                    }
                    // Prime first baseline sample immediately so subsequent get_metrics_now()
                    // calls measure clean intervals.
                    let _ = sampler.get_metrics_now();

                    while let Ok(Request::Sample(reply)) = req_rx.recv() {
                        let res = sampler.get_metrics_now().map_err(|e| e.to_string());
                        if reply.send(res).is_err() {
                            break;
                        }
                    }
                })
                .map_err(|e| format!("failed to spawn macmon worker thread: {e}"))?;

            match init_rx.recv() {
                Ok(Ok(soc_info)) => Ok(Self {
                    soc_info,
                    tx: Some(req_tx),
                    handle: Some(handle),
                }),
                Ok(Err(e)) => {
                    let _ = handle.join();
                    Err(e)
                }
                Err(e) => {
                    let _ = handle.join();
                    Err(format!("macmon init channel closed: {e}"))
                }
            }
        }

        pub(super) const fn soc_info(&self) -> &SocInfo {
            &self.soc_info
        }

        pub(super) fn sample_now(&self) -> Option<Metrics> {
            let tx = self.tx.as_ref()?;
            let (reply_tx, reply_rx) = mpsc::channel();
            tx.send(Request::Sample(reply_tx)).ok()?;
            reply_rx.recv().ok()?.ok()
        }
    }

    impl Drop for MacmonClient {
        fn drop(&mut self) {
            self.tx.take();
            if let Some(handle) = self.handle.take() {
                let _ = handle.join();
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
    boot_time_secs: u64,
    prev_proc_counters: HashMap<ProcessIdentity, PrevProcCounters>,
    prev_disk_counters: HashMap<String, IoDiskCounters>,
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

        Ok(Self {
            base,
            #[cfg(target_arch = "aarch64")]
            macmon,
            fallback_gpus,
            cache_sizes,
            hv_support,
            is_vm,
            boot_time_secs,
            prev_proc_counters: HashMap::new(),
            prev_disk_counters: HashMap::new(),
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

        #[cfg(target_arch = "aarch64")]
        let fallback_soc_name = self
            .macmon
            .as_ref()
            .map(|m| m.soc_info().chip_name.clone())
            .filter(|s| !s.is_empty());
        #[cfg(not(target_arch = "aarch64"))]
        let fallback_soc_name: Option<String> = None;

        let model_name = sysctl_string("machdep.cpu.brand_string")
            .or(fallback_soc_name)
            .unwrap_or_else(|| {
                self.base
                    .system
                    .cpus()
                    .first()
                    .map(|c| c.brand().trim().to_string())
                    .filter(|s| !s.is_empty())
                    .unwrap_or_else(|| "Apple Silicon".to_string())
            });

        let vendor_id = self
            .base
            .system
            .cpus()
            .first()
            .map(|c| c.vendor_id().trim().to_string())
            .filter(|s| !s.is_empty())
            .unwrap_or_else(|| "Apple".to_string());

        let mut snap = CpuSnapshot {
            model_name,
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
            process_count: u32::try_from(self.base.system.processes().len()).unwrap_or(0),
            thread_count: MetricValue::temporarily_unavailable(),
            handle_or_fd_count: MetricValue::temporarily_unavailable(),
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
        let total_bytes =
            sysctl_u64("hw.memsize").unwrap_or_else(|| self.base.system.total_memory());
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
        self.base.refresh_disks();
        let volumes = self.base.collect_volume_disks();

        let root_vol = volumes
            .iter()
            .find(|v| v.is_system_disk)
            .or_else(|| volumes.first());
        let raw_drivers = query_iokit_block_storage_drivers();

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
                id: drv.id.clone(),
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
                let total_ram =
                    sysctl_u64("hw.memsize").unwrap_or_else(|| self.base.system.total_memory());
                let name = if soc.chip_name.is_empty() {
                    "Apple Silicon GPU".to_string()
                } else {
                    format!("{} GPU", soc.chip_name)
                };
                return vec![GpuSnapshot {
                    id: "apple-agx-0".to_string(),
                    name,
                    vendor: "Apple".to_string(),
                    driver_version: MetricValue::available(
                        System::os_version().unwrap_or_else(|_| "macOS".to_string()),
                    ),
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

        let mut processes = Vec::with_capacity(self.base.system.processes().len());
        let mut next_prev = HashMap::with_capacity(self.base.system.processes().len());
        let mut total_threads: u32 = 0;
        let mut total_fds: u64 = 0;

        for (pid, proc_info) in self.base.system.processes() {
            let pid_u32 = pid.as_u32();
            let pid_i32 = i32::try_from(pid_u32).unwrap_or(0);

            let rusage = query_proc_rusage_v6(pid_i32);
            let bsd_info = query_proc_bsdinfo(pid_i32);
            let task_info = query_proc_taskinfo(pid_i32);

            let start_time_ns = rusage
                .map(|r| r.start_abstime)
                .filter(|&t| t > 0)
                .or_else(|| {
                    bsd_info.map(|b| {
                        b.pbi_start_tvsec
                            .saturating_mul(1_000_000_000)
                            .saturating_add(b.pbi_start_tvusec.saturating_mul(1_000))
                    })
                })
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
                if parts.is_empty() {
                    None
                } else {
                    Some(parts.join(" "))
                }
            };

            let uid = proc_info
                .user_id()
                .map(|u| **u)
                .or_else(|| bsd_info.map(|b| b.pbi_uid));
            let user = proc_info
                .user_id()
                .and_then(|u| self.base.users.get_user_by_id(u))
                .map(|u| u.name().to_string());

            let (tier, display_name, group_key) =
                classify_macos_process(pid_u32, &name, exe_path.as_deref(), uid, user.as_deref());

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

                match (prev, ctx.elapsed_secs) {
                    (Some(p), Some(dt)) if !ctx.gap_detected => {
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

            let is_elevated = uid.map_or_else(MetricValue::temporarily_unavailable, |u| {
                MetricValue::available(u == 0)
            });

            processes.push(ProcessSnapshot {
                identity,
                parent_pid: proc_info.parent().map(|p| p.as_u32()),
                name,
                display_name,
                group_key,
                exe_path,
                command_line,
                user,
                uid,
                session_id: None,
                tier,
                status: map_process_status(proc_info.status()),
                cpu_pct: MetricValue::available(norm_cpu),
                cpu_raw_pct: MetricValue::available(raw_cpu),
                cpu_time_ms: MetricValue::available(proc_info.accumulated_cpu_time()),
                memory_working_bytes: working_bytes,
                memory_rss_bytes: MetricValue::available(rss_bytes),
                memory_virtual_bytes: MetricValue::available(proc_info.virtual_memory()),
                disk_read_bytes_per_sec: disk_r_bps,
                disk_write_bytes_per_sec: disk_w_bps,
                net_rx_bytes_per_sec: MetricValue::unsupported(),
                net_tx_bytes_per_sec: MetricValue::unsupported(),
                gpu_pct: MetricValue::unsupported(),
                gpu_memory_bytes: MetricValue::unsupported(),
                gpu_engine: MetricValue::unsupported(),
                thread_count,
                handle_or_fd_count,
                priority_raw,
                efficiency_mode: MetricValue::unsupported(),
                is_elevated,
                uac_virtualization: MetricValue::not_applicable(),
                arch: ArchId::current(),
                publisher: None,
                energy_watts,
            });
        }

        self.prev_proc_counters = next_prev;
        (processes, total_threads, total_fds)
    }

    fn verify_process_identity(&self, target: ProcessIdentity) -> Result<(), CoreError> {
        let pid_i32 = i32::try_from(target.pid)
            .map_err(|_| CoreError::InvalidArgument(format!("PID {} out of range", target.pid)))?;

        // Check existence via kill(pid, 0) or proc_pidinfo.
        let rusage = query_proc_rusage_v6(pid_i32);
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
            process_network: false,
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
        let mut info = self
            .base
            .collect_host_info(PlatformId::MacOs, Self::privilege_level());
        info.boot_time_unix_secs = self.boot_time_secs;
        info.is_virtual_machine = self.is_vm;
        info.virtualization_enabled = self
            .hv_support
            .map_or_else(MetricValue::unsupported, MetricValue::available);
        if let Some(brand) = sysctl_string("machdep.cpu.brand_string") {
            info.cpu_model = brand;
        }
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
            cpu.process_count = u32::try_from(procs.len()).unwrap_or(0);
            if total_threads > 0 {
                cpu.thread_count = MetricValue::available(total_threads);
            }
            if mask.contains(SamplingMask::PROCESS_DETAILS) && total_fds > 0 {
                cpu.handle_or_fd_count = MetricValue::available(total_fds);
            }
            procs
        } else {
            Vec::new()
        };

        let startup_apps = if mask.contains(SamplingMask::STARTUP_APPS) {
            collect_startup_apps(Self::privilege_level() == PrivilegeLevel::Elevated)
        } else {
            Vec::new()
        };

        let users = if mask.contains(SamplingMask::USERS) {
            collect_user_sessions(&processes)
        } else {
            Vec::new()
        };

        let services = if mask.contains(SamplingMask::SERVICES) {
            collect_launchd_services()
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
        let services = collect_launchd_services();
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

        let output = match action {
            ServiceAction::Start => Command::new("/bin/launchctl")
                .args(["kickstart", &target])
                .output()?,
            ServiceAction::Stop => Command::new("/bin/launchctl")
                .args(["kill", "SIGTERM", &target])
                .output()?,
            ServiceAction::Restart => Command::new("/bin/launchctl")
                .args(["kickstart", "-k", &target])
                .output()?,
        };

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
        let output = Command::new("/bin/launchctl")
            .args([subcmd, &target])
            .output()?;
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

fn send_signal(pid: i32, sig: libc::c_int) -> Result<(), CoreError> {
    // SAFETY: libc::kill sends a POSIX signal to the specified PID.
    let rc = unsafe { libc::kill(pid, sig) };
    if rc != 0 {
        return Err(map_errno(
            std::io::Error::last_os_error(),
            u32::try_from(pid).unwrap_or(0),
        ));
    }
    Ok(())
}

fn map_errno(err: std::io::Error, pid: u32) -> CoreError {
    match err.raw_os_error() {
        Some(libc::ESRCH) => CoreError::NotFound(format!("PID {pid}")),
        Some(libc::EPERM | libc::EACCES) => {
            CoreError::PermissionDenied(format!("permission denied for PID {pid}: {err}"))
        }
        _ => CoreError::Io(err),
    }
}

const fn priority_to_nice(level: PriorityLevel) -> libc::c_int {
    match level {
        PriorityLevel::Idle => 19,
        PriorityLevel::BelowNormal => 10,
        PriorityLevel::Normal => 0,
        PriorityLevel::AboveNormal => -5,
        PriorityLevel::High => -10,
        PriorityLevel::Realtime => -20,
    }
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
    let mut seen = std::collections::HashSet::new();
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

fn query_proc_rusage_v6(pid: i32) -> Option<ProcRusageSample> {
    let mut buf = MaybeUninit::<RusageInfoV6>::zeroed();
    // SAFETY: proc_pid_rusage writes an RusageInfoV6 struct into the buffer when flavor == RUSAGE_INFO_V6.
    let rc = unsafe {
        libc::proc_pid_rusage(
            pid,
            RUSAGE_INFO_V6,
            buf.as_mut_ptr().cast::<libc::rusage_info_t>(),
        )
    };
    if rc == 0 {
        // SAFETY: kernel returned 0 and populated the struct.
        let info = unsafe { buf.assume_init() };
        return Some(ProcRusageSample {
            phys_footprint: info.ri_phys_footprint,
            disk_read_bytes: info.ri_diskio_bytesread,
            disk_write_bytes: info.ri_diskio_byteswritten,
            energy_nj: info.ri_energy_nj,
            start_abstime: info.ri_proc_start_abstime,
        });
    }

    // Fallback to RUSAGE_INFO_V4 on older macOS kernels.
    let mut v4 = MaybeUninit::<libc::rusage_info_v4>::zeroed();
    // SAFETY: proc_pid_rusage with RUSAGE_INFO_V4 writes into rusage_info_v4.
    let rc4 = unsafe {
        libc::proc_pid_rusage(
            pid,
            libc::RUSAGE_INFO_V4,
            v4.as_mut_ptr().cast::<libc::rusage_info_t>(),
        )
    };
    if rc4 == 0 {
        // SAFETY: kernel returned 0 and populated v4.
        let info = unsafe { v4.assume_init() };
        Some(ProcRusageSample {
            phys_footprint: info.ri_phys_footprint,
            disk_read_bytes: info.ri_diskio_bytesread,
            disk_write_bytes: info.ri_diskio_byteswritten,
            energy_nj: 0,
            start_abstime: info.ri_proc_start_abstime,
        })
    } else {
        None
    }
}

fn query_proc_taskinfo(pid: i32) -> Option<libc::proc_taskinfo> {
    let mut info = MaybeUninit::<libc::proc_taskinfo>::zeroed();
    let expected = i32::try_from(size_of::<libc::proc_taskinfo>()).ok()?;
    // SAFETY: proc_pidinfo writes at most `expected` bytes of proc_taskinfo.
    let n = unsafe {
        libc::proc_pidinfo(
            pid,
            libc::PROC_PIDTASKINFO,
            0,
            info.as_mut_ptr().cast(),
            expected,
        )
    };
    if n == expected {
        // SAFETY: kernel filled the full proc_taskinfo struct.
        Some(unsafe { info.assume_init() })
    } else {
        None
    }
}

fn query_proc_bsdinfo(pid: i32) -> Option<libc::proc_bsdinfo> {
    let mut info = MaybeUninit::<libc::proc_bsdinfo>::zeroed();
    let expected = i32::try_from(size_of::<libc::proc_bsdinfo>()).ok()?;
    // SAFETY: proc_pidinfo writes at most `expected` bytes of proc_bsdinfo.
    let n = unsafe {
        libc::proc_pidinfo(
            pid,
            libc::PROC_PIDTBSDINFO,
            0,
            info.as_mut_ptr().cast(),
            expected,
        )
    };
    if n == expected {
        // SAFETY: kernel filled the full proc_bsdinfo struct.
        Some(unsafe { info.assume_init() })
    } else {
        None
    }
}

struct MachVmStats {
    page_size: u64,
    stats: vm_statistics64_data_t,
}

fn read_mach_vm_stats() -> Option<MachVmStats> {
    let mut stats = vm_statistics64_data_t::default();
    let mut count = HOST_VM_INFO64_COUNT;
    // SAFETY: host_statistics64 fills `stats` up to `HOST_VM_INFO64_COUNT` integers.
    let kr = unsafe {
        let host = mach_host_self();
        host_statistics64(
            host,
            HOST_VM_INFO64,
            (&raw mut stats).cast(),
            &raw mut count,
        )
    };
    if kr != KERN_SUCCESS {
        return None;
    }
    // SAFETY: reading immutable kernel-initialized vm_page_size global.
    let ps = unsafe { vm_page_size } as u64;
    if ps == 0 {
        return None;
    }
    Some(MachVmStats {
        page_size: ps,
        stats,
    })
}

fn sysctl_u64(name: &str) -> Option<u64> {
    let ctl = sysctl::Ctl::new(name).ok()?;
    match ctl.value().ok()? {
        sysctl::CtlValue::U64(v) => Some(v),
        sysctl::CtlValue::S64(v) => u64::try_from(v).ok(),
        sysctl::CtlValue::Uint(v) => Some(u64::from(v)),
        sysctl::CtlValue::Int(v) => u64::try_from(v).ok(),
        sysctl::CtlValue::Ulong(v) => Some(v),
        sysctl::CtlValue::Long(v) => u64::try_from(v).ok(),
        _ => None,
    }
}

fn sysctl_i32(name: &str) -> Option<i32> {
    let ctl = sysctl::Ctl::new(name).ok()?;
    match ctl.value().ok()? {
        sysctl::CtlValue::Int(v) => Some(v),
        sysctl::CtlValue::Uint(v) => i32::try_from(v).ok(),
        sysctl::CtlValue::S64(v) => i32::try_from(v).ok(),
        sysctl::CtlValue::U64(v) => i32::try_from(v).ok(),
        _ => None,
    }
}

fn sysctl_string(name: &str) -> Option<String> {
    let ctl = sysctl::Ctl::new(name).ok()?;
    ctl.value_string()
        .ok()
        .map(|s| s.trim().to_string())
        .filter(|s| !s.is_empty())
}

fn read_boot_time_secs() -> Option<u64> {
    let mut tv = MaybeUninit::<libc::timeval>::zeroed();
    let mut len = size_of::<libc::timeval>();
    let cname = CString::new("kern.boottime").ok()?;
    // SAFETY: sysctlbyname writes a `libc::timeval` into `tv`.
    let rc = unsafe {
        libc::sysctlbyname(
            cname.as_ptr(),
            tv.as_mut_ptr().cast(),
            &raw mut len,
            std::ptr::null_mut(),
            0,
        )
    };
    if rc == 0 && len >= size_of::<libc::timeval>() {
        // SAFETY: kernel initialized `tv`.
        let tv = unsafe { tv.assume_init() };
        u64::try_from(tv.tv_sec).ok()
    } else {
        None
    }
}

fn read_swap_usage() -> Option<(u64, u64)> {
    let mut xsw = MaybeUninit::<libc::xsw_usage>::zeroed();
    let mut len = size_of::<libc::xsw_usage>();
    let cname = CString::new("vm.swapusage").ok()?;
    // SAFETY: sysctlbyname writes a `libc::xsw_usage` into `xsw`.
    let rc = unsafe {
        libc::sysctlbyname(
            cname.as_ptr(),
            xsw.as_mut_ptr().cast(),
            &raw mut len,
            std::ptr::null_mut(),
            0,
        )
    };
    if rc == 0 && len >= size_of::<libc::xsw_usage>() {
        // SAFETY: kernel initialized `xsw`.
        let xsw = unsafe { xsw.assume_init() };
        Some((xsw.xsu_total, xsw.xsu_used))
    } else {
        None
    }
}

fn read_cache_sizes() -> CacheSizes {
    // Prefer heterogeneous Apple Silicon perflevel sysctls (hw.perflevel0, hw.perflevel1, ...)
    // and aggregate total L1 (per-core L1i+L1d * cores) and total L2 (clusters * cluster L2).
    let mut total_l1: u64 = 0;
    let mut total_l2: u64 = 0;
    let mut found_perflevel = false;

    for lvl in 0..4 {
        let Some(cores) = sysctl_u64(&format!("hw.perflevel{lvl}.physicalcpu")) else {
            break;
        };
        if cores == 0 {
            continue;
        }
        found_perflevel = true;
        let l1i = sysctl_u64(&format!("hw.perflevel{lvl}.l1icachesize")).unwrap_or(0);
        let l1d = sysctl_u64(&format!("hw.perflevel{lvl}.l1dcachesize")).unwrap_or(0);
        let l2 = sysctl_u64(&format!("hw.perflevel{lvl}.l2cachesize")).unwrap_or(0);
        let cpus_per_l2 = sysctl_u64(&format!("hw.perflevel{lvl}.cpusperl2"))
            .filter(|&v| v > 0)
            .unwrap_or(cores);

        total_l1 = total_l1.saturating_add(l1i.saturating_add(l1d).saturating_mul(cores));
        let l2_clusters = cores.div_ceil(cpus_per_l2);
        total_l2 = total_l2.saturating_add(l2.saturating_mul(l2_clusters));
    }

    if !found_perflevel {
        let cores = sysctl_u64("hw.physicalcpu").unwrap_or(1).max(1);
        let l1i = sysctl_u64("hw.l1icachesize").unwrap_or(0);
        let l1d = sysctl_u64("hw.l1dcachesize").unwrap_or(0);
        total_l1 = l1i.saturating_add(l1d).saturating_mul(cores);
        total_l2 = sysctl_u64("hw.l2cachesize").unwrap_or(0);
    }

    let l3 = sysctl_u64("hw.l3cachesize").filter(|&v| v > 0);

    CacheSizes {
        l1_bytes: (total_l1 > 0).then_some(total_l1),
        l2_bytes: (total_l2 > 0).then_some(total_l2),
        l3_bytes: l3,
    }
}

/// Queries IOKit `IOBlockStorageDriver` instances for real physical disk I/O bytes, IOPS, and latency.
fn query_iokit_block_storage_drivers() -> Vec<RawBlockDriverStats> {
    let mut results = Vec::new();
    let Some(matching) =
        // SAFETY: static C string literal passed to IOServiceMatching.
        (unsafe { IOServiceMatching(c"IOBlockStorageDriver".as_ptr()) })
    else {
        return results;
    };

    let matching_dict = CFRetained::<CFDictionary>::from(&matching);
    let mut iter: io_iterator_t = 0;

    // SAFETY: IOServiceGetMatchingServices consumes one reference to `matching_dict` on macOS;
    // objc2-io-kit's safe wrapper handles retain/consumption conventions.
    let kr = unsafe {
        IOServiceGetMatchingServices(kIOMainPortDefault, Some(matching_dict), &raw mut iter)
    };
    if kr != KERN_SUCCESS || iter == 0 {
        return results;
    }

    let stats_key = CFString::from_static_str("Statistics");
    let k_bytes_read = CFString::from_static_str("Bytes (Read)");
    let k_bytes_written = CFString::from_static_str("Bytes (Write)");
    let k_ops_read = CFString::from_static_str("Operations (Read)");
    let k_ops_written = CFString::from_static_str("Operations (Write)");
    let k_time_read = CFString::from_static_str("Total Time (Read)");
    let k_time_written = CFString::from_static_str("Total Time (Write)");

    let mut idx: usize = 0;
    loop {
        let entry: io_registry_entry_t = IOIteratorNext(iter);
        if entry == 0 {
            break;
        }

        let stats_opt = unsafe {
            IORegistryEntryCreateCFProperty(entry, Some(&stats_key), kCFAllocatorDefault, 0)
        };
        if let Some(stats_prop) = stats_opt
            && let Ok(dict) = stats_prop.downcast::<CFDictionary>()
        {
            let counters = IoDiskCounters {
                read_bytes: cf_dict_u64(&dict, &k_bytes_read).unwrap_or(0),
                write_bytes: cf_dict_u64(&dict, &k_bytes_written).unwrap_or(0),
                read_ops: cf_dict_u64(&dict, &k_ops_read).unwrap_or(0),
                write_ops: cf_dict_u64(&dict, &k_ops_written).unwrap_or(0),
                read_time_ns: cf_dict_u64(&dict, &k_time_read).unwrap_or(0),
                write_time_ns: cf_dict_u64(&dict, &k_time_written).unwrap_or(0),
            };

            let (model, disk_type) = inspect_parent_block_device(entry);
            results.push(RawBlockDriverStats {
                id: format!("iokit-block-{idx}"),
                model,
                disk_type,
                counters,
            });
            idx += 1;
        }

        IOObjectRelease(entry);
    }

    IOObjectRelease(iter);
    results
}

fn inspect_parent_block_device(driver_entry: io_registry_entry_t) -> (String, DiskType) {
    let mut parent: io_registry_entry_t = 0;
    // SAFETY: query parent in kIOServicePlane.
    let kr = unsafe {
        IORegistryEntryGetParentEntry(
            driver_entry,
            kIOServicePlane.as_ptr().cast_mut().cast(),
            &raw mut parent,
        )
    };
    if kr != KERN_SUCCESS || parent == 0 {
        return ("Apple SSD".to_string(), DiskType::NvmeSsd);
    }

    let mut model = String::new();
    let mut disk_type = DiskType::Ssd;

    let dev_chars_key = CFString::from_static_str("Device Characteristics");
    if let Some(prop) = unsafe {
        IORegistryEntryCreateCFProperty(parent, Some(&dev_chars_key), kCFAllocatorDefault, 0)
    } && let Ok(dict) = prop.downcast::<CFDictionary>()
    {
        if let Some(prod) = cf_dict_string(&dict, &CFString::from_static_str("Product Name")) {
            model = prod.trim().to_string();
        }
        if let Some(medium) = cf_dict_string(&dict, &CFString::from_static_str("Medium Type")) {
            if medium.eq_ignore_ascii_case("Rotational") {
                disk_type = DiskType::Hdd;
            } else if medium.eq_ignore_ascii_case("Solid State") {
                disk_type = DiskType::Ssd;
            }
        }
    }

    let proto_key = CFString::from_static_str("Protocol Characteristics");
    if let Some(prop) =
        unsafe { IORegistryEntryCreateCFProperty(parent, Some(&proto_key), kCFAllocatorDefault, 0) }
        && let Ok(dict) = prop.downcast::<CFDictionary>()
        && let Some(interconnect) =
            cf_dict_string(&dict, &CFString::from_static_str("Physical Interconnect"))
    {
        let lower = interconnect.to_ascii_lowercase();
        if lower.contains("nvme") || lower.contains("apple fabric") || lower.contains("pci") {
            disk_type = DiskType::NvmeSsd;
        } else if lower.contains("usb") {
            disk_type = DiskType::Removable;
        }
    }

    IOObjectRelease(parent);

    if model.is_empty() {
        model = "Apple Storage".to_string();
    } else if model.eq_ignore_ascii_case("Disk Image") {
        disk_type = DiskType::Virtual;
    }
    (model, disk_type)
}

fn cf_dict_u64(dict: &CFDictionary, key: &CFString) -> Option<u64> {
    let key_ptr: *const std::ffi::c_void = std::ptr::from_ref(key).cast();
    // SAFETY: CFDictionary::value returns a borrowed CFType pointer or null.
    let val_ptr = unsafe { dict.value(key_ptr) };
    if val_ptr.is_null() {
        return None;
    }
    // SAFETY: caller expects a CFNumber value for numeric IOKit Statistics keys.
    let num = unsafe { &*val_ptr.cast::<CFNumber>() };
    num.as_i64().and_then(|v| u64::try_from(v).ok())
}

fn cf_dict_string(dict: &CFDictionary, key: &CFString) -> Option<String> {
    let key_ptr: *const std::ffi::c_void = std::ptr::from_ref(key).cast();
    // SAFETY: CFDictionary::value returns a borrowed CFType pointer or null.
    let val_ptr = unsafe { dict.value(key_ptr) };
    if val_ptr.is_null() {
        return None;
    }
    // SAFETY: caller expects a CFString value for string IOKit characteristics keys.
    let cf_str = unsafe { &*val_ptr.cast::<CFString>() };
    Some(cf_str.to_string())
}

/// Classifies a macOS process into `App`, `Background`, or `System` and derives its bundle `group_key`.
fn classify_macos_process(
    pid: u32,
    name: &str,
    exe_path: Option<&str>,
    uid: Option<u32>,
    user: Option<&str>,
) -> (ProcessTier, String, String) {
    let outer_bundle = exe_path.and_then(extract_outermost_app_bundle);
    let display_name = outer_bundle
        .as_deref()
        .map(|b| b.strip_suffix(".app").unwrap_or(b).to_string())
        .unwrap_or_else(|| name.to_string());
    let group_key = outer_bundle.clone().unwrap_or_else(|| name.to_string());

    let is_underscore_user = user.is_some_and(|u| u.starts_with('_'));
    let is_root = uid == Some(0);
    let is_system_binary = exe_path.is_some_and(|p| {
        p.starts_with("/System/Library/")
            || p.starts_with("/usr/libexec/")
            || p.starts_with("/sbin/")
            || p.starts_with("/usr/sbin/")
            || p.starts_with("/Library/Apple/")
    });

    if pid <= 1 || is_root || is_underscore_user || is_system_binary {
        return (ProcessTier::System, display_name, group_key);
    }

    let is_user_gui_app = outer_bundle.is_some()
        && exe_path.is_some_and(|p| {
            p.starts_with("/Applications/")
                || p.starts_with("/System/Applications/")
                || p.contains("/Applications/")
                || (p.contains(".app/Contents/") && !p.starts_with("/System/Library/"))
        });

    if is_user_gui_app {
        (ProcessTier::App, display_name, group_key)
    } else {
        (ProcessTier::Background, display_name, group_key)
    }
}

fn extract_outermost_app_bundle(exe_path: &str) -> Option<String> {
    for segment in exe_path.split('/') {
        if segment.ends_with(".app") && segment.len() > 4 {
            return Some(segment.to_string());
        }
    }
    None
}

fn resolve_console_gui_uid() -> u32 {
    // SAFETY: geteuid is always safe to call.
    let euid = unsafe { libc::geteuid() };
    if euid != 0 {
        return euid;
    }
    if let Ok(sudo_uid) = std::env::var("SUDO_UID")
        && let Ok(parsed) = sudo_uid.trim().parse::<u32>()
        && parsed != 0
    {
        return parsed;
    }
    #[cfg(unix)]
    {
        use std::os::unix::fs::MetadataExt;
        if let Ok(meta) = fs::metadata("/dev/console") {
            let uid = meta.uid();
            if uid != 0 {
                return uid;
            }
        }
    }
    euid
}

fn read_launchd_disabled_overrides() -> HashMap<String, bool> {
    let mut map = HashMap::new();
    let uid = resolve_console_gui_uid();
    let domain = format!("gui/{uid}");
    let Ok(output) = Command::new("/bin/launchctl")
        .args(["print-disabled", &domain])
        .output()
    else {
        return map;
    };
    if !output.status.success() {
        return map;
    }
    for line in String::from_utf8_lossy(&output.stdout).lines() {
        let trimmed = line.trim();
        let Some((lhs, rhs)) = trimmed.split_once("=>") else {
            continue;
        };
        let label = lhs.trim().trim_matches('"');
        if label.is_empty() {
            continue;
        }
        let val = rhs.trim();
        if val.starts_with("disabled") || val.starts_with("true") {
            map.insert(label.to_string(), true);
        } else if val.starts_with("enabled") || val.starts_with("false") {
            map.insert(label.to_string(), false);
        }
    }
    map
}

fn collect_startup_apps(is_elevated: bool) -> Vec<StartupAppInfo> {
    let disabled_overrides = read_launchd_disabled_overrides();
    let mut dirs: Vec<(PathBuf, &str, bool)> = Vec::new();
    if let Ok(home) = std::env::var("HOME") {
        dirs.push((
            PathBuf::from(home).join("Library/LaunchAgents"),
            "User LaunchAgent",
            true,
        ));
    }
    dirs.push((
        PathBuf::from("/Library/LaunchAgents"),
        "Global LaunchAgent",
        is_elevated,
    ));

    let mut apps = Vec::new();
    for (dir, source, can_toggle) in dirs {
        let Ok(entries) = fs::read_dir(&dir) else {
            continue;
        };
        for entry in entries.flatten() {
            let path = entry.path();
            if path.extension().and_then(|s| s.to_str()) != Some("plist") {
                continue;
            }
            if let Some(info) =
                parse_launch_agent_plist(&path, source, can_toggle, &disabled_overrides)
            {
                apps.push(info);
            }
        }
    }

    apps.sort_by(|a, b| a.name.cmp(&b.name));
    apps
}

fn parse_launch_agent_plist(
    path: &Path,
    source: &str,
    can_toggle: bool,
    disabled_overrides: &HashMap<String, bool>,
) -> Option<StartupAppInfo> {
    let val = plist::Value::from_file(path).ok()?;
    let dict = val.as_dictionary()?;
    let label = dict
        .get("Label")
        .and_then(plist::Value::as_string)
        .map(str::to_string)
        .or_else(|| {
            path.file_stem()
                .and_then(|s| s.to_str())
                .map(str::to_string)
        })?;

    let command = if let Some(args) = dict
        .get("ProgramArguments")
        .and_then(plist::Value::as_array)
    {
        args.iter()
            .filter_map(plist::Value::as_string)
            .collect::<Vec<_>>()
            .join(" ")
    } else if let Some(prog) = dict.get("Program").and_then(plist::Value::as_string) {
        prog.to_string()
    } else {
        path.to_string_lossy().into_owned()
    };

    let plist_disabled = dict
        .get("Disabled")
        .and_then(plist::Value::as_boolean)
        .unwrap_or(false);
    let run_at_load = dict
        .get("RunAtLoad")
        .and_then(plist::Value::as_boolean)
        .unwrap_or(true);
    let enabled = match disabled_overrides.get(&label) {
        Some(&override_disabled) => !override_disabled,
        None => !plist_disabled && run_at_load,
    };

    let publisher = extract_reverse_dns_publisher(&label);
    let display_name = label.rsplit('.').next().unwrap_or(&label).to_string();

    Some(StartupAppInfo {
        id: label,
        name: display_name,
        publisher,
        command,
        source: source.to_string(),
        enabled,
        can_toggle,
        impact: MetricValue::unsupported(),
    })
}

fn extract_reverse_dns_publisher(label: &str) -> Option<String> {
    let mut parts = label.split('.');
    let first = parts.next()?;
    let second = parts.next()?;
    if matches!(first, "com" | "org" | "net" | "io" | "dev" | "app") && !second.is_empty() {
        Some(second.to_string())
    } else {
        None
    }
}

fn collect_user_sessions(processes: &[ProcessSnapshot]) -> Vec<UserSessionInfo> {
    struct UserAgg {
        uid: Option<u32>,
        process_count: u32,
        cpu_pct: f64,
        memory_bytes: u64,
        disk_bps: f64,
        has_disk: bool,
    }

    let mut per_user: HashMap<String, UserAgg> = HashMap::new();
    for p in processes {
        let Some(username) = p.user.as_ref() else {
            continue;
        };
        let entry = per_user.entry(username.clone()).or_insert(UserAgg {
            uid: p.uid,
            process_count: 0,
            cpu_pct: 0.0,
            memory_bytes: 0,
            disk_bps: 0.0,
            has_disk: false,
        });
        entry.process_count = entry.process_count.saturating_add(1);
        if let Some(cpu) = p.cpu_pct.copied_value() {
            entry.cpu_pct += cpu;
        }
        if let Some(mem) = p.memory_working_bytes.copied_value() {
            entry.memory_bytes = entry.memory_bytes.saturating_add(mem);
        }
        if let Some(r) = p.disk_read_bytes_per_sec.copied_value() {
            entry.disk_bps += r;
            entry.has_disk = true;
        }
        if let Some(w) = p.disk_write_bytes_per_sec.copied_value() {
            entry.disk_bps += w;
            entry.has_disk = true;
        }
    }

    let mut sessions_by_user: BTreeMap<String, UserSessionInfo> = BTreeMap::new();

    // Read POSIX utmpx active login sessions.
    // SAFETY: setutxent/getutxent/endutxent follow standard POSIX iteration; pointer is valid
    // until the next getutxent or endutxent call.
    unsafe {
        libc::setutxent();
        loop {
            let entry = libc::getutxent();
            if entry.is_null() {
                break;
            }
            let ut = &*entry;
            if ut.ut_type != libc::USER_PROCESS {
                continue;
            }
            let username = c_char_buf_to_string(&ut.ut_user);
            if username.is_empty() {
                continue;
            }
            let line = c_char_buf_to_string(&ut.ut_line);
            let host = c_char_buf_to_string(&ut.ut_host);
            let session_id = if line.is_empty() {
                format!("tty-{}", ut.ut_pid)
            } else {
                line.clone()
            };

            sessions_by_user
                .entry(username.clone())
                .and_modify(|existing| {
                    if existing.tty_or_station.as_deref() != Some("console") && line == "console" {
                        existing.tty_or_station = Some(line.clone());
                        existing.session_id = session_id.clone();
                    }
                })
                .or_insert_with(|| {
                    let agg = per_user.get(&username);
                    UserSessionInfo {
                        session_id,
                        username: username.clone(),
                        domain_or_host: (!host.is_empty()).then_some(host),
                        uid: agg.and_then(|a| a.uid),
                        tty_or_station: (!line.is_empty()).then_some(line),
                        status: "Active".to_string(),
                        process_count: agg.map_or(0, |a| a.process_count),
                        cpu_pct: MetricValue::available(
                            agg.map_or(0.0, |a| a.cpu_pct.clamp(0.0, 100.0)),
                        ),
                        memory_bytes: MetricValue::available(agg.map_or(0, |a| a.memory_bytes)),
                        disk_bytes_per_sec: match agg {
                            Some(a) if a.has_disk => MetricValue::available(a.disk_bps),
                            _ => MetricValue::temporarily_unavailable(),
                        },
                        network_bytes_per_sec: MetricValue::unsupported(),
                    }
                });
        }
        libc::endutxent();
    }

    // Ensure the current effective user appears even in non-interactive shells without utmpx rows.
    if sessions_by_user.is_empty()
        && let Ok(current_user) = std::env::var("USER")
        && !current_user.is_empty()
    {
        let agg = per_user.get(&current_user);
        sessions_by_user.insert(
            current_user.clone(),
            UserSessionInfo {
                session_id: "current".to_string(),
                username: current_user,
                domain_or_host: None,
                uid: agg.and_then(|a| a.uid),
                tty_or_station: None,
                status: "Active".to_string(),
                process_count: agg.map_or(0, |a| a.process_count),
                cpu_pct: MetricValue::available(agg.map_or(0.0, |a| a.cpu_pct.clamp(0.0, 100.0))),
                memory_bytes: MetricValue::available(agg.map_or(0, |a| a.memory_bytes)),
                disk_bytes_per_sec: match agg {
                    Some(a) if a.has_disk => MetricValue::available(a.disk_bps),
                    _ => MetricValue::temporarily_unavailable(),
                },
                network_bytes_per_sec: MetricValue::unsupported(),
            },
        );
    }

    sessions_by_user.into_values().collect()
}

fn c_char_buf_to_string(buf: &[libc::c_char]) -> String {
    let bytes: Vec<u8> = buf
        .iter()
        .take_while(|&&c| c != 0)
        .map(|&c| c as u8)
        .collect();
    if let Ok(cstr) = CStr::from_bytes_until_nul(&[bytes.as_slice(), &[0]].concat()) {
        cstr.to_string_lossy().trim().to_string()
    } else {
        String::from_utf8_lossy(&bytes).trim().to_string()
    }
}

fn collect_launchd_services() -> Vec<ServiceInfo> {
    let uid = unsafe { libc::geteuid() };
    let user_domain = format!("gui/{uid}");
    let mut services: BTreeMap<String, ServiceInfo> = BTreeMap::new();

    // 1. Live jobs from `launchctl list`.
    if let Ok(output) = Command::new("/bin/launchctl").arg("list").output()
        && output.status.success()
    {
        let text = String::from_utf8_lossy(&output.stdout);
        for line in text.lines().skip(1) {
            let mut cols = line.split('\t');
            let Some(pid_col) = cols.next() else {
                continue;
            };
            let Some(status_col) = cols.next() else {
                continue;
            };
            let Some(label) = cols.next().map(str::trim) else {
                continue;
            };
            if label.is_empty() {
                continue;
            }
            let pid = pid_col.trim().parse::<u32>().ok();
            let status = if pid.is_some() {
                "Running".to_string()
            } else if status_col.trim() == "0" {
                "Stopped".to_string()
            } else {
                format!("Exited ({})", status_col.trim())
            };
            let is_apple =
                label.starts_with("com.apple.") || label.starts_with("application.com.apple.");
            services.insert(
                label.to_string(),
                ServiceInfo {
                    name: label.to_string(),
                    display_name: label.to_string(),
                    description: None,
                    pid,
                    status,
                    startup_type: "LaunchAgent".to_string(),
                    domain: user_domain.clone(),
                    is_read_only: is_apple,
                    can_start: !is_apple,
                    can_stop: !is_apple && pid.is_some(),
                    can_restart: !is_apple,
                    group: extract_reverse_dns_publisher(label),
                },
            );
        }
    }

    // 2. Enrich with LaunchAgents / LaunchDaemons plist metadata (including SIP /System detection).
    let mut plist_dirs: Vec<(PathBuf, &str, &str, bool)> = Vec::new();
    if let Ok(home) = std::env::var("HOME") {
        plist_dirs.push((
            PathBuf::from(home).join("Library/LaunchAgents"),
            "User LaunchAgent",
            "user",
            false,
        ));
    }
    plist_dirs.push((
        PathBuf::from("/Library/LaunchAgents"),
        "Global LaunchAgent",
        "gui",
        false,
    ));
    plist_dirs.push((
        PathBuf::from("/Library/LaunchDaemons"),
        "Global LaunchDaemon",
        "system",
        uid != 0,
    ));
    plist_dirs.push((
        PathBuf::from("/System/Library/LaunchAgents"),
        "System LaunchAgent (SIP)",
        "system",
        true,
    ));
    plist_dirs.push((
        PathBuf::from("/System/Library/LaunchDaemons"),
        "System LaunchDaemon (SIP)",
        "system",
        true,
    ));

    for (dir, kind, domain_tag, read_only) in plist_dirs {
        let Ok(entries) = fs::read_dir(&dir) else {
            continue;
        };
        for entry in entries.flatten() {
            let path = entry.path();
            if path.extension().and_then(|s| s.to_str()) != Some("plist") {
                continue;
            }
            let Ok(val) = plist::Value::from_file(&path) else {
                continue;
            };
            let Some(dict) = val.as_dictionary() else {
                continue;
            };
            let Some(label) = dict
                .get("Label")
                .and_then(plist::Value::as_string)
                .map(str::to_string)
            else {
                continue;
            };
            let prog = dict
                .get("Program")
                .and_then(plist::Value::as_string)
                .map(str::to_string)
                .or_else(|| {
                    dict.get("ProgramArguments")
                        .and_then(plist::Value::as_array)
                        .and_then(|a| a.first())
                        .and_then(plist::Value::as_string)
                        .map(str::to_string)
                });
            let domain = if domain_tag == "user" {
                user_domain.clone()
            } else {
                domain_tag.to_string()
            };

            services
                .entry(label.clone())
                .and_modify(|svc| {
                    svc.startup_type = kind.to_string();
                    svc.domain = domain.clone();
                    if svc.description.is_none() {
                        svc.description = prog.clone();
                    }
                    if read_only {
                        svc.is_read_only = true;
                        svc.can_start = false;
                        svc.can_stop = false;
                        svc.can_restart = false;
                    }
                })
                .or_insert_with(|| ServiceInfo {
                    name: label.clone(),
                    display_name: label.clone(),
                    description: prog,
                    pid: None,
                    status: "Loaded/Idle".to_string(),
                    startup_type: kind.to_string(),
                    domain,
                    is_read_only: read_only,
                    can_start: !read_only,
                    can_stop: false,
                    can_restart: !read_only,
                    group: extract_reverse_dns_publisher(&label),
                });
        }
    }

    services.into_values().collect()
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
        assert_eq!(disp, "Antigravity");
        assert_eq!(group, "Antigravity.app");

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
        assert!(snap.memory.total_bytes > 0);
        assert!(snap.memory.wired_bytes.is_available());
        assert!(snap.memory.compressed_bytes.is_available());

        // SetAffinity must honestly return NotSupported on macOS XNU.
        let pid = std::process::id();
        let err =
            engine.control_process(ProcessIdentity::new(pid, 0), ProcessAction::SetAffinity(1));
        assert!(matches!(err, Err(CoreError::NotSupported(_))));
    }
}
