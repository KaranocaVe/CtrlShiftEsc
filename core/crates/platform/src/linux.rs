use std::collections::{BTreeMap, HashMap, HashSet};
use std::fs;
use std::path::{Path, PathBuf};
use std::process::Command;

use ctrlshiftesc_core::{
    ArchId, CoreError, CoreTier, CpuCoreSnapshot, CpuSnapshot, DiskSnapshot, DiskType,
    GpuEngineSnapshot, GpuSnapshot, HostInfo, MemoryPressureLevel, MemorySnapshot,
    MetricAvailability, MetricValue, PlatformCapabilities, PlatformId, PlatformProvider,
    PriorityLevel, PrivilegeLevel, ProcessAction, ProcessIdentity, ProcessSnapshot, ProcessTier,
    SampleContext, SamplingMask, ServiceAction, ServiceInfo, ServicesBackendKind, StartupAction,
    StartupAppInfo, SystemSnapshot, UserSessionInfo, normalize_cpu_pct, safe_counter_delta,
    safe_counter_rate,
};
use nix::sched::{CpuSet, sched_setaffinity};
use nix::sys::signal::{Signal, kill};
use nix::unistd::Pid as NixPid;
use nvml_wrapper::Nvml;
use nvml_wrapper::enum_wrappers::device::{Clock, TemperatureSensor};
use procfs::Current as _;
use sysinfo::System;

use crate::common::{SysinfoBase, map_process_status};

#[derive(Debug, Clone, Copy, Default)]
struct PrevCpuTimes {
    user: u64,
    nice: u64,
    system: u64,
    idle: u64,
    iowait: u64,
    irq: u64,
    softirq: u64,
    steal: u64,
}

impl PrevCpuTimes {
    fn total(self) -> u64 {
        self.user
            .saturating_add(self.nice)
            .saturating_add(self.system)
            .saturating_add(self.idle)
            .saturating_add(self.iowait)
            .saturating_add(self.irq)
            .saturating_add(self.softirq)
            .saturating_add(self.steal)
    }

    fn user_all(self) -> u64 {
        self.user.saturating_add(self.nice)
    }

    fn kernel_all(self) -> u64 {
        self.system
            .saturating_add(self.irq)
            .saturating_add(self.softirq)
    }
}

#[derive(Debug, Clone, Copy, Default)]
struct PrevDiskStat {
    reads: u64,
    writes: u64,
    sectors_read: u64,
    sectors_written: u64,
    time_reading_ms: u64,
    time_writing_ms: u64,
    io_time_ms: u64,
}

#[derive(Debug, Clone, Copy, Default)]
struct PrevProcIo {
    read_bytes: u64,
    write_bytes: u64,
}

#[derive(Debug, Clone, Copy, Default)]
struct CacheSizes {
    l1_bytes: Option<u64>,
    l2_bytes: Option<u64>,
    l3_bytes: Option<u64>,
}

/// Native Linux telemetry & control provider.
pub struct LinuxProvider {
    base: SysinfoBase,
    cache_sizes: CacheSizes,
    virtualization_enabled: Option<bool>,
    is_vm: bool,
    container_runtime: Option<String>,
    has_systemd: bool,
    clk_tck: u64,
    nvml: Option<Nvml>,
    prev_cpu: Option<PrevCpuTimes>,
    prev_disks: HashMap<String, PrevDiskStat>,
    prev_proc_io: HashMap<ProcessIdentity, PrevProcIo>,
}

impl LinuxProvider {
    pub fn new() -> Result<Self, CoreError> {
        let base = SysinfoBase::new()?;
        let cache_sizes = read_linux_cache_sizes();
        let (virtualization_enabled, is_vm) = read_linux_cpu_flags();
        let container_runtime = detect_container_runtime();
        let has_systemd = Path::new("/run/systemd/system").is_dir();
        let clk_tck = procfs::ticks_per_second().max(1);
        let prev_cpu = read_proc_stat_cpu();

        // Only initialize NVML if at least one NVIDIA PCI device is present and awake (D0),
        // preventing waking sleeping hybrid/Optimus laptop dGPUs from D3cold.
        let nvml = if has_awake_nvidia_pci_device() {
            Nvml::init().ok()
        } else {
            None
        };

        Ok(Self {
            base,
            cache_sizes,
            virtualization_enabled,
            is_vm,
            container_runtime,
            has_systemd,
            clk_tck,
            nvml,
            prev_cpu,
            prev_disks: HashMap::new(),
            prev_proc_io: HashMap::new(),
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

    fn collect_cpu(&mut self, mask: SamplingMask) -> CpuSnapshot {
        self.base.refresh_cpu();
        let logical_cores = self.base.logical_cores();
        let physical_cores = self.base.physical_cores();

        let first_cpu = self.base.system.cpus().first();
        let vendor_id = first_cpu
            .map(|c| c.vendor_id().trim().to_string())
            .unwrap_or_default();
        let model_name = first_cpu
            .map(|c| c.brand().trim().to_string())
            .filter(|s| !s.is_empty())
            .or_else(|| read_linux_cpu_model_fallback(&vendor_id))
            .unwrap_or_else(|| "Unknown CPU".to_string());

        let (user_pct, kernel_pct) = match (self.prev_cpu, read_proc_stat_cpu()) {
            (Some(prev), Some(curr)) => {
                self.prev_cpu = Some(curr);
                let dt = curr.total().saturating_sub(prev.total());
                if dt > 0 {
                    let u = (curr.user_all().saturating_sub(prev.user_all()) as f64 / dt as f64
                        * 100.0)
                        .clamp(0.0, 100.0);
                    let k = (curr.kernel_all().saturating_sub(prev.kernel_all()) as f64
                        / dt as f64
                        * 100.0)
                        .clamp(0.0, 100.0);
                    (MetricValue::available(u), MetricValue::available(k))
                } else {
                    (
                        MetricValue::temporarily_unavailable(),
                        MetricValue::temporarily_unavailable(),
                    )
                }
            }
            (None, Some(curr)) => {
                self.prev_cpu = Some(curr);
                (
                    MetricValue::temporarily_unavailable(),
                    MetricValue::temporarily_unavailable(),
                )
            }
            _ => (MetricValue::unsupported(), MetricValue::unsupported()),
        };

        let cpuinfo_mhz = read_proc_cpuinfo_mhz();
        let mut freq_sum = 0.0_f64;
        let mut freq_count = 0_u32;
        let mut cores = Vec::new();
        for (idx, cpu) in self.base.system.cpus().iter().enumerate() {
            let f_mhz = read_linux_cpu_freq_mhz(idx, &cpuinfo_mhz);
            if let Some(f) = f_mhz {
                freq_sum += f;
                freq_count += 1;
            }
            if mask.contains(SamplingMask::CPU_CORES) {
                let max_f = read_sysfs_u64(&format!(
                    "/sys/devices/system/cpu/cpu{idx}/cpufreq/cpuinfo_max_freq"
                ))
                .map(|khz| khz as f64 / 1000.0);
                cores.push(CpuCoreSnapshot {
                    index: u32::try_from(idx).unwrap_or(0),
                    name: format!("CPU{idx}"),
                    tier: CoreTier::Standard,
                    usage_pct: MetricValue::available(f64::from(cpu.usage()).clamp(0.0, 100.0)),
                    scaled_usage_pct: MetricValue::unsupported(),
                    frequency_mhz: f_mhz
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    max_frequency_mhz: max_f
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                });
            }
        }

        let current_freq = if freq_count > 0 {
            MetricValue::available(freq_sum / f64::from(freq_count))
        } else {
            MetricValue::unsupported()
        };
        let max_freq = read_sysfs_u64("/sys/devices/system/cpu/cpu0/cpufreq/cpuinfo_max_freq")
            .map_or_else(MetricValue::unsupported, |khz| {
                MetricValue::available(khz as f64 / 1000.0)
            });

        let temp = read_linux_cpu_temperature();
        let open_fds = read_linux_open_fds();

        let mut snap = CpuSnapshot {
            model_name,
            vendor_id,
            physical_cores,
            logical_cores,
            sockets: read_linux_socket_count().unwrap_or(1),
            total_usage_pct: MetricValue::available(
                f64::from(self.base.system.global_cpu_usage()).clamp(0.0, 100.0),
            ),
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
            process_count: u32::try_from(self.base.system.processes().len()).unwrap_or(0),
            thread_count: MetricValue::temporarily_unavailable(),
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
        self.base.refresh_memory();
        let cgroup_limit = read_cgroup_memory_limit();

        let mut mem = MemorySnapshot {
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
            swap_total_bytes: self.base.system.total_swap(),
            swap_used_bytes: self.base.system.used_swap(),
            swap_used_pct: if self.base.system.total_swap() > 0 {
                MetricValue::available(
                    (self.base.system.used_swap() as f64 / self.base.system.total_swap() as f64
                        * 100.0)
                        .clamp(0.0, 100.0),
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
            cgroup_limit_bytes: cgroup_limit
                .map_or_else(MetricValue::not_applicable, MetricValue::available),
        };

        if let Ok(mi) = procfs::Meminfo::current() {
            mem.total_bytes = mi.mem_total;
            mem.free_bytes = mi.mem_free;
            if let Some(avail) = mi.mem_available {
                mem.available_bytes = avail;
                mem.used_bytes = mi.mem_total.saturating_sub(avail);
            }
            mem.active_bytes = MetricValue::available(mi.active);
            mem.cached_bytes = MetricValue::available(mi.cached);
            mem.buffers_bytes = MetricValue::available(mi.buffers);
            if let Some(srec) = mi.s_reclaimable {
                mem.reclaimable_bytes = MetricValue::available(srec);
            }
            mem.non_paged_pool_bytes = MetricValue::available(mi.slab);
            mem.committed_bytes = MetricValue::available(mi.committed_as);
            if let Some(limit) = mi.commit_limit {
                mem.commit_limit_bytes = MetricValue::available(limit);
            }
            if let Some(zswap) = mi.z_swap {
                mem.compressed_bytes = MetricValue::available(zswap);
            }
            mem.swap_total_bytes = mi.swap_total;
            mem.swap_used_bytes = mi.swap_total.saturating_sub(mi.swap_free);
            if mem.swap_total_bytes > 0 {
                mem.swap_used_pct = MetricValue::available(
                    (mem.swap_used_bytes as f64 / mem.swap_total_bytes as f64 * 100.0)
                        .clamp(0.0, 100.0),
                );
            }
        }

        if let Ok(psi) = procfs::MemoryPressure::current() {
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

    fn collect_disks(&mut self, ctx: &SampleContext) -> Vec<DiskSnapshot> {
        self.base.refresh_disks();
        let volumes = self.base.collect_volume_disks();

        let Ok(stats) = procfs::diskstats() else {
            return volumes;
        };

        let mut out = Vec::new();
        let mut next_prev = HashMap::new();

        for ds in stats {
            if !is_physical_block_device(&ds.name) {
                continue;
            }
            let curr = PrevDiskStat {
                reads: ds.reads,
                writes: ds.writes,
                sectors_read: ds.sectors_read,
                sectors_written: ds.sectors_written,
                time_reading_ms: ds.time_reading,
                time_writing_ms: ds.time_writing,
                io_time_ms: ds.time_in_progress,
            };
            let prev = self.prev_disks.get(&ds.name).copied();
            next_prev.insert(ds.name.clone(), curr);

            let (read_bps, write_bps, read_iops, write_iops, active_pct, latency_ms) =
                match (prev, ctx.elapsed_secs) {
                    (Some(p), Some(dt)) if !ctx.gap_detected => {
                        let r_bps = safe_counter_rate(
                            p.sectors_read.saturating_mul(512),
                            curr.sectors_read.saturating_mul(512),
                            dt,
                        )
                        .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available);
                        let w_bps = safe_counter_rate(
                            p.sectors_written.saturating_mul(512),
                            curr.sectors_written.saturating_mul(512),
                            dt,
                        )
                        .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available);
                        let r_iops = safe_counter_rate(p.reads, curr.reads, dt).map_or_else(
                            MetricValue::temporarily_unavailable,
                            MetricValue::available,
                        );
                        let w_iops = safe_counter_rate(p.writes, curr.writes, dt).map_or_else(
                            MetricValue::temporarily_unavailable,
                            MetricValue::available,
                        );
                        let active = safe_counter_delta(p.io_time_ms, curr.io_time_ms)
                            .map(|d_ms| ((d_ms as f64) / (dt * 1000.0) * 100.0).clamp(0.0, 100.0))
                            .map_or_else(
                                MetricValue::temporarily_unavailable,
                                MetricValue::available,
                            );
                        let lat = match (
                            safe_counter_delta(p.reads, curr.reads),
                            safe_counter_delta(p.writes, curr.writes),
                            safe_counter_delta(p.time_reading_ms, curr.time_reading_ms),
                            safe_counter_delta(p.time_writing_ms, curr.time_writing_ms),
                        ) {
                            (Some(dr), Some(dw), Some(dtr), Some(dtw)) => {
                                let ops = dr.saturating_add(dw);
                                let ms = dtr.saturating_add(dtw);
                                let avg = if ops > 0 { ms as f64 / ops as f64 } else { 0.0 };
                                MetricValue::available(avg)
                            }
                            _ => MetricValue::temporarily_unavailable(),
                        };
                        (r_bps, w_bps, r_iops, w_iops, active, lat)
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

            let sys_block = format!("/sys/block/{}", ds.name);
            let model = fs::read_to_string(format!("{sys_block}/device/model"))
                .ok()
                .map(|s| s.trim().to_string())
                .filter(|s| !s.is_empty())
                .unwrap_or_else(|| ds.name.clone());
            let removable = read_sysfs_u64(&format!("{sys_block}/removable")).unwrap_or(0) != 0;
            let rotational =
                read_sysfs_u64(&format!("{sys_block}/queue/rotational")).unwrap_or(0) != 0;
            let total_bytes = read_sysfs_u64(&format!("{sys_block}/size"))
                .map(|sectors| sectors.saturating_mul(512))
                .unwrap_or(0);

            let disk_type = if removable {
                DiskType::Removable
            } else if ds.name.starts_with("nvme") {
                DiskType::NvmeSsd
            } else if ds.name.starts_with("vd") || ds.name.starts_with("xvd") {
                DiskType::Virtual
            } else if rotational {
                DiskType::Hdd
            } else {
                DiskType::Ssd
            };

            let matching_vols: Vec<&DiskSnapshot> = volumes
                .iter()
                .filter(|v| volume_belongs_to_block_device(&v.name, &ds.name))
                .collect();
            let mut seen_mounts = HashSet::new();
            let mount_points: Vec<String> = matching_vols
                .iter()
                .flat_map(|v| v.mount_points.iter())
                .filter(|m| seen_mounts.insert((*m).clone()))
                .cloned()
                .collect();
            let is_system_disk = mount_points.iter().any(|m| m == "/");
            let avail = deduplicate_disk_available_bytes(&matching_vols, total_bytes);
            let fs_name = matching_vols
                .first()
                .map(|v| v.file_system.clone())
                .unwrap_or_default();

            out.push(DiskSnapshot {
                id: ds.name.clone(),
                name: format!("/dev/{}", ds.name),
                model,
                mount_points,
                file_system: fs_name,
                disk_type,
                is_system_disk,
                is_removable: removable,
                total_bytes,
                available_bytes: avail,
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
                avg_latency_ms: latency_ms,
                queue_depth: MetricValue::available(ds.in_progress as f64),
            });
        }

        self.prev_disks = next_prev;
        if out.is_empty() { volumes } else { out }
    }

    fn collect_gpus(&mut self) -> (Vec<GpuSnapshot>, HashMap<u32, u64>) {
        let mut gpus = Vec::new();
        let mut proc_gpu_mem: HashMap<u32, u64> = HashMap::new();
        let mut seen_pci: HashSet<String> = HashSet::new();

        // 1. NVIDIA via NVML (strictly checking ACPI D3 runtime status per device!).
        if let Some(nvml) = &self.nvml
            && let Ok(count) = nvml.device_count()
        {
            for idx in 0..count {
                let Ok(dev) = nvml.device_by_index(idx) else {
                    continue;
                };
                let pci_bus = dev.pci_info().ok().map(|p| normalize_pci_addr(&p.bus_id));
                if let Some(ref addr) = pci_bus {
                    seen_pci.insert(addr.clone());
                    if !is_pci_device_awake(addr) {
                        gpus.push(GpuSnapshot {
                            id: format!("nvidia-{idx}"),
                            name: format!("NVIDIA GPU {idx} (Suspended D3)"),
                            vendor: "NVIDIA".to_string(),
                            pci_bus_id: MetricValue::available(addr.clone()),
                            is_sleeping_d3: true,
                            utilization_pct: MetricValue::temporarily_unavailable(),
                            dedicated_memory_total_bytes: MetricValue::temporarily_unavailable(),
                            dedicated_memory_used_bytes: MetricValue::temporarily_unavailable(),
                            temperature_celsius: MetricValue::temporarily_unavailable(),
                            power_watts: MetricValue::temporarily_unavailable(),
                            core_clock_mhz: MetricValue::temporarily_unavailable(),
                            memory_clock_mhz: MetricValue::temporarily_unavailable(),
                            ..GpuSnapshot::default()
                        });
                        continue;
                    }
                }

                let name = dev.name().unwrap_or_else(|_| format!("NVIDIA GPU {idx}"));
                let util = dev.utilization_rates().ok();
                let mem = dev.memory_info().ok();
                let temp = dev.temperature(TemperatureSensor::Gpu).ok();
                let power_mw = dev.power_usage().ok();
                let gfx_clk = dev.clock_info(Clock::Graphics).ok();
                let mem_clk = dev.clock_info(Clock::Memory).ok();
                let enc = dev.encoder_utilization().ok();
                let dec = dev.decoder_utilization().ok();

                let mut engines = Vec::new();
                let engine_3d = util.as_ref().map_or_else(MetricValue::unsupported, |u| {
                    MetricValue::available(f64::from(u.gpu).clamp(0.0, 100.0))
                });
                let engine_enc = enc.as_ref().map_or_else(MetricValue::unsupported, |e| {
                    MetricValue::available(f64::from(e.utilization).clamp(0.0, 100.0))
                });
                let engine_dec = dec.as_ref().map_or_else(MetricValue::unsupported, |d| {
                    MetricValue::available(f64::from(d.utilization).clamp(0.0, 100.0))
                });
                if engine_3d.is_available() {
                    engines.push(GpuEngineSnapshot {
                        name: "3D".to_string(),
                        usage_pct: engine_3d,
                    });
                }
                if engine_enc.is_available() {
                    engines.push(GpuEngineSnapshot {
                        name: "VideoEncode".to_string(),
                        usage_pct: engine_enc,
                    });
                }
                if engine_dec.is_available() {
                    engines.push(GpuEngineSnapshot {
                        name: "VideoDecode".to_string(),
                        usage_pct: engine_dec,
                    });
                }

                // Collect per-process GPU memory from NVML.
                for list in [
                    dev.running_graphics_processes().ok(),
                    dev.running_compute_processes().ok(),
                ]
                .into_iter()
                .flatten()
                {
                    for info in list {
                        if let nvml_wrapper::enums::device::UsedGpuMemory::Used(bytes) =
                            info.used_gpu_memory
                        {
                            *proc_gpu_mem.entry(info.pid).or_insert(0) += bytes;
                        }
                    }
                }

                gpus.push(GpuSnapshot {
                    id: format!("nvidia-{idx}"),
                    name,
                    vendor: "NVIDIA".to_string(),
                    driver_version: nvml
                        .sys_driver_version()
                        .map_or_else(|_| MetricValue::unsupported(), MetricValue::available),
                    pci_bus_id: pci_bus
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    core_count: MetricValue::unsupported(),
                    is_unified_memory: false,
                    is_sleeping_d3: false,
                    utilization_pct: engine_3d,
                    scaled_utilization_pct: MetricValue::unsupported(),
                    engine_3d_pct: engine_3d,
                    engine_copy_pct: MetricValue::unsupported(),
                    engine_video_decode_pct: engine_dec,
                    engine_video_encode_pct: engine_enc,
                    engine_compute_pct: MetricValue::unsupported(),
                    engines,
                    dedicated_memory_total_bytes: mem
                        .as_ref()
                        .map_or_else(MetricValue::unsupported, |m| {
                            MetricValue::available(m.total)
                        }),
                    dedicated_memory_used_bytes: mem
                        .as_ref()
                        .map_or_else(MetricValue::unsupported, |m| MetricValue::available(m.used)),
                    shared_memory_total_bytes: MetricValue::unsupported(),
                    shared_memory_used_bytes: MetricValue::unsupported(),
                    temperature_celsius: temp.map_or_else(MetricValue::unsupported, |t| {
                        MetricValue::available(f64::from(t))
                    }),
                    power_watts: power_mw.map_or_else(MetricValue::unsupported, |mw| {
                        MetricValue::available(f64::from(mw) / 1000.0)
                    }),
                    core_clock_mhz: gfx_clk.map_or_else(MetricValue::unsupported, |c| {
                        MetricValue::available(f64::from(c))
                    }),
                    memory_clock_mhz: mem_clk.map_or_else(MetricValue::unsupported, |c| {
                        MetricValue::available(f64::from(c))
                    }),
                });
            }
        }

        // 2. DRM sysfs cards (/sys/class/drm/card*) for AMD/Intel (MIT-safe, zero LGPL deps, D3 guarded).
        if let Ok(entries) = fs::read_dir("/sys/class/drm") {
            for entry in entries.flatten() {
                let name = entry.file_name().to_string_lossy().into_owned();
                if !name.starts_with("card") || name.contains('-') {
                    continue;
                }
                let dev_dir = entry.path().join("device");
                if !dev_dir.exists() {
                    continue;
                }
                let pci_addr = fs::read_link(&dev_dir)
                    .ok()
                    .and_then(|p| p.file_name().map(|f| f.to_string_lossy().into_owned()))
                    .map(|a| normalize_pci_addr(&a));
                if let Some(ref addr) = pci_addr
                    && seen_pci.contains(addr)
                {
                    continue;
                }

                let vendor_hex = fs::read_to_string(dev_dir.join("vendor"))
                    .ok()
                    .map(|s| s.trim().to_ascii_lowercase())
                    .unwrap_or_default();
                let vendor = match vendor_hex.as_str() {
                    "0x1002" => "AMD",
                    "0x8086" => "Intel",
                    "0x10de" => "NVIDIA",
                    _ => "Unknown",
                }
                .to_string();

                let awake = is_sysfs_device_awake(&dev_dir);
                if !awake {
                    gpus.push(GpuSnapshot {
                        id: name.clone(),
                        name: format!("{vendor} GPU ({name}, Suspended D3)"),
                        vendor,
                        pci_bus_id: pci_addr
                            .map_or_else(MetricValue::unsupported, MetricValue::available),
                        is_sleeping_d3: true,
                        utilization_pct: MetricValue::temporarily_unavailable(),
                        ..GpuSnapshot::default()
                    });
                    continue;
                }

                let gpu_busy = read_sysfs_u64(&dev_dir.join("gpu_busy_percent").to_string_lossy())
                    .map(|v| (v as f64).clamp(0.0, 100.0));
                let vram_total =
                    read_sysfs_u64(&dev_dir.join("mem_info_vram_total").to_string_lossy());
                let vram_used =
                    read_sysfs_u64(&dev_dir.join("mem_info_vram_used").to_string_lossy());
                let gtt_total =
                    read_sysfs_u64(&dev_dir.join("mem_info_gtt_total").to_string_lossy());
                let gtt_used = read_sysfs_u64(&dev_dir.join("mem_info_gtt_used").to_string_lossy());

                let (temp, power, clock) = read_drm_hwmon(&dev_dir);

                gpus.push(GpuSnapshot {
                    id: name.clone(),
                    name: format!("{vendor} Graphics ({name})"),
                    vendor,
                    driver_version: MetricValue::unsupported(),
                    pci_bus_id: pci_addr
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    core_count: MetricValue::unsupported(),
                    is_unified_memory: vram_total.is_none() && gtt_total.is_some(),
                    is_sleeping_d3: false,
                    utilization_pct: gpu_busy
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    scaled_utilization_pct: MetricValue::unsupported(),
                    engine_3d_pct: gpu_busy
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    engine_copy_pct: MetricValue::unsupported(),
                    engine_video_decode_pct: MetricValue::unsupported(),
                    engine_video_encode_pct: MetricValue::unsupported(),
                    engine_compute_pct: MetricValue::unsupported(),
                    engines: Vec::new(),
                    dedicated_memory_total_bytes: vram_total
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    dedicated_memory_used_bytes: vram_used
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    shared_memory_total_bytes: gtt_total
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    shared_memory_used_bytes: gtt_used
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    temperature_celsius: temp
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    power_watts: power
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    core_clock_mhz: clock
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    memory_clock_mhz: MetricValue::unsupported(),
                });
            }
        }

        (gpus, proc_gpu_mem)
    }

    fn collect_processes(
        &mut self,
        mask: SamplingMask,
        ctx: &SampleContext,
        proc_gpu_mem: &HashMap<u32, u64>,
    ) -> (Vec<ProcessSnapshot>, u32) {
        self.base.refresh_processes();
        let logical_cores = self.base.logical_cores();
        let include_details = mask.contains(SamplingMask::PROCESS_DETAILS);

        let mut out = Vec::with_capacity(self.base.system.processes().len());
        let mut next_prev = HashMap::with_capacity(self.base.system.processes().len());
        let mut total_threads: u32 = 0;

        for (pid, proc_info) in self.base.system.processes() {
            let pid_u32 = pid.as_u32();
            let stat_info = read_proc_stat_fields(pid_u32);
            let start_time_ns = stat_info
                .as_ref()
                .map(|s| s.start_time_ticks.saturating_mul(1_000_000_000) / self.clk_tck)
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
            let uid = proc_info.user_id().map(|u| **u);
            let user = proc_info
                .user_id()
                .and_then(|u| self.base.users.get_user_by_id(u))
                .map(|u| u.name().to_string());

            let tier = classify_linux_process(pid_u32, uid, exe_path.as_deref());

            let raw_cpu = f64::from(proc_info.cpu_usage());
            let norm_cpu = normalize_cpu_pct(raw_cpu, logical_cores);

            let (disk_r, disk_w) = match read_proc_io(pid_u32) {
                Ok(io) => {
                    let prev = self.prev_proc_io.get(&identity).copied();
                    next_prev.insert(identity, io);
                    match (prev, ctx.elapsed_secs) {
                        (Some(p), Some(dt)) if !ctx.gap_detected => (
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
                Err(avail) => (
                    MetricValue::unavailable(avail),
                    MetricValue::unavailable(avail),
                ),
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
        let has_gpu = self.nvml.is_some() || has_drm_gpu_card();
        let cpu_live_frequency = Path::new("/sys/devices/system/cpu/cpu0/cpufreq/scaling_cur_freq")
            .exists()
            || Path::new("/sys/devices/system/cpu/cpu0/cpufreq/cpuinfo_cur_freq").exists()
            || !read_proc_cpuinfo_mhz().is_empty();
        PlatformCapabilities {
            platform: PlatformId::Linux,
            arch: ArchId::current(),
            privilege_level: Self::privilege_level(),
            cpu_per_core: true,
            cpu_live_frequency,
            cpu_cache_info: self.cache_sizes.l1_bytes.is_some()
                || self.cache_sizes.l2_bytes.is_some(),
            cpu_temperature: read_linux_cpu_temperature().is_some(),
            cpu_power: false,
            memory_compressed: true,
            memory_pressure: Path::new("/proc/pressure/memory").exists(),
            memory_hardware_info: false,
            disk_iops_latency: Path::new("/proc/diskstats").exists(),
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
        let mut info = self
            .base
            .collect_host_info(PlatformId::Linux, Self::privilege_level());
        if info.cpu_model.is_empty() || info.cpu_model == "Unknown CPU" {
            let vendor_id = self
                .base
                .system
                .cpus()
                .first()
                .map(|c| c.vendor_id().trim())
                .unwrap_or_default();
            if let Some(model) = read_linux_cpu_model_fallback(vendor_id) {
                info.cpu_model = model;
            }
        }
        info.is_virtual_machine = self.is_vm;
        info.virtualization_enabled = self
            .virtualization_enabled
            .map_or_else(MetricValue::unsupported, MetricValue::available);
        info.container_runtime = self.container_runtime.clone();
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
            self.collect_cpu(mask)
        } else {
            CpuSnapshot::default()
        };

        let memory = if mask.intersects(SamplingMask::SYSTEM_SUMMARY | SamplingMask::MEMORY) {
            self.collect_memory()
        } else {
            MemorySnapshot::default()
        };

        let disks = if mask.contains(SamplingMask::DISKS) {
            self.collect_disks(ctx)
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
            self.collect_gpus()
        } else {
            (Vec::new(), HashMap::new())
        };

        let need_procs = mask.intersects(SamplingMask::PROCESSES | SamplingMask::USERS);
        let processes = if need_procs {
            let (procs, threads) = self.collect_processes(mask, ctx, &proc_gpu_mem);
            cpu.process_count = u32::try_from(procs.len()).unwrap_or(0);
            if threads > 0 {
                cpu.thread_count = MetricValue::available(threads);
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
        let out = cmd.args(["--no-ask-password", sub, name]).output()?;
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

struct ProcStatFields {
    nice: i32,
    num_threads: i64,
    start_time_ticks: u64,
}

fn read_proc_stat_fields(pid: u32) -> Option<ProcStatFields> {
    let content = fs::read_to_string(format!("/proc/{pid}/stat")).ok()?;
    let rparen = content.rfind(')')?;
    let rest = content.get(rparen + 2..)?;
    let fields: Vec<&str> = rest.split_whitespace().collect();
    // After `(comm) `, index 0 is state (field 3), so:
    // field 19 (nice) = index 16
    // field 20 (num_threads) = index 17
    // field 22 (starttime) = index 19
    let nice = fields.get(16)?.parse::<i32>().ok()?;
    let num_threads = fields.get(17)?.parse::<i64>().ok()?;
    let start_time_ticks = fields.get(19)?.parse::<u64>().ok()?;
    Some(ProcStatFields {
        nice,
        num_threads,
        start_time_ticks,
    })
}

fn read_proc_io(pid: u32) -> Result<PrevProcIo, MetricAvailability> {
    let content = match fs::read_to_string(format!("/proc/{pid}/io")) {
        Ok(c) => c,
        Err(e) => {
            return Err(match e.kind() {
                std::io::ErrorKind::PermissionDenied => MetricAvailability::PermissionDenied,
                std::io::ErrorKind::NotFound => MetricAvailability::TemporarilyUnavailable,
                _ => MetricAvailability::CollectionFailed,
            });
        }
    };
    let mut io = PrevProcIo::default();
    for line in content.lines() {
        if let Some(val) = line.strip_prefix("read_bytes:") {
            if let Ok(v) = val.trim().parse::<u64>() {
                io.read_bytes = v;
            }
        } else if let Some(val) = line.strip_prefix("write_bytes:")
            && let Ok(v) = val.trim().parse::<u64>()
        {
            io.write_bytes = v;
        }
    }
    Ok(io)
}

fn read_proc_stat_cpu() -> Option<PrevCpuTimes> {
    let content = fs::read_to_string("/proc/stat").ok()?;
    let line = content.lines().find(|l| l.starts_with("cpu "))?;
    let mut parts = line.split_whitespace().skip(1);
    let parse_next = |it: &mut std::iter::Skip<std::str::SplitWhitespace<'_>>| {
        it.next().and_then(|s| s.parse::<u64>().ok()).unwrap_or(0)
    };
    Some(PrevCpuTimes {
        user: parse_next(&mut parts),
        nice: parse_next(&mut parts),
        system: parse_next(&mut parts),
        idle: parse_next(&mut parts),
        iowait: parse_next(&mut parts),
        irq: parse_next(&mut parts),
        softirq: parse_next(&mut parts),
        steal: parse_next(&mut parts),
    })
}

fn read_linux_cache_sizes() -> CacheSizes {
    let mut l1 = 0_u64;
    let mut l2 = 0_u64;
    let mut l3 = 0_u64;
    let Ok(entries) = fs::read_dir("/sys/devices/system/cpu/cpu0/cache") else {
        return CacheSizes::default();
    };
    for entry in entries.flatten() {
        let p = entry.path();
        let Some(level) = read_sysfs_u64(&p.join("level").to_string_lossy()) else {
            continue;
        };
        let Some(size_str) = fs::read_to_string(p.join("size")).ok() else {
            continue;
        };
        let Some(bytes) = parse_size_with_suffix(&size_str) else {
            continue;
        };
        match level {
            1 => l1 = l1.saturating_add(bytes),
            2 => l2 = l2.saturating_add(bytes),
            3 => l3 = l3.saturating_add(bytes),
            _ => {}
        }
    }
    CacheSizes {
        l1_bytes: (l1 > 0).then_some(l1),
        l2_bytes: (l2 > 0).then_some(l2),
        l3_bytes: (l3 > 0).then_some(l3),
    }
}

fn parse_size_with_suffix(s: &str) -> Option<u64> {
    let trimmed = s.trim();
    if let Some(num) = trimmed.strip_suffix('K') {
        num.parse::<u64>().ok().map(|v| v.saturating_mul(1024))
    } else if let Some(num) = trimmed.strip_suffix('M') {
        num.parse::<u64>()
            .ok()
            .map(|v| v.saturating_mul(1024 * 1024))
    } else if let Some(num) = trimmed.strip_suffix('G') {
        num.parse::<u64>()
            .ok()
            .map(|v| v.saturating_mul(1024 * 1024 * 1024))
    } else {
        trimmed.parse::<u64>().ok()
    }
}

fn read_proc_cpuinfo_mhz() -> Vec<f64> {
    let Ok(content) = fs::read_to_string("/proc/cpuinfo") else {
        return Vec::new();
    };
    content
        .lines()
        .filter_map(|line| {
            let (key, val) = line.split_once(':')?;
            if key.trim().eq_ignore_ascii_case("cpu mhz") {
                val.trim().parse::<f64>().ok().filter(|&v| v > 0.0)
            } else {
                None
            }
        })
        .collect()
}

fn read_linux_cpu_freq_mhz(idx: usize, cpuinfo_mhz: &[f64]) -> Option<f64> {
    if let Some(khz) = read_sysfs_u64(&format!(
        "/sys/devices/system/cpu/cpu{idx}/cpufreq/scaling_cur_freq"
    )) && khz > 0
    {
        return Some(khz as f64 / 1000.0);
    }
    if let Some(khz) = read_sysfs_u64(&format!(
        "/sys/devices/system/cpu/cpu{idx}/cpufreq/cpuinfo_cur_freq"
    )) && khz > 0
    {
        return Some(khz as f64 / 1000.0);
    }
    cpuinfo_mhz.get(idx).copied().filter(|&v| v > 0.0)
}

fn read_linux_cpu_model_fallback(vendor_id: &str) -> Option<String> {
    let content = fs::read_to_string("/proc/cpuinfo").ok()?;
    let mut implementer: Option<String> = None;
    let mut arch: Option<String> = None;
    for line in content.lines() {
        let Some((key, val)) = line.split_once(':') else {
            continue;
        };
        let k = key.trim();
        let v = val.trim();
        if (k.eq_ignore_ascii_case("model name") || k == "Model") && !v.is_empty() {
            return Some(v.to_string());
        }
        if k == "CPU implementer" && implementer.is_none() && !v.is_empty() {
            implementer = Some(v.to_ascii_lowercase());
        } else if k == "CPU architecture" && arch.is_none() && !v.is_empty() {
            arch = Some(v.to_string());
        }
    }
    let vendor = if !vendor_id.is_empty() {
        vendor_id
    } else {
        match implementer.as_deref() {
            Some("0x41") => "ARM",
            Some("0x42") => "Broadcom",
            Some("0x43") => "Cavium",
            Some("0x4e") => "NVIDIA",
            Some("0x51") => "Qualcomm",
            Some("0x61") => "Apple",
            Some("0x69") => "Intel",
            Some("0xc0") => "Ampere",
            _ => return arch.map(|a| format!("ARMv{a} Processor")),
        }
    };
    match arch {
        Some(a) => Some(format!("{vendor} ARMv{a}")),
        None => Some(format!("{vendor} Processor")),
    }
}

fn read_linux_cpu_flags() -> (Option<bool>, bool) {
    let Ok(cpuinfo) = fs::read_to_string("/proc/cpuinfo") else {
        return (None, Path::new("/sys/hypervisor/type").exists());
    };
    let mut virt = None;
    let mut is_vm = Path::new("/sys/hypervisor/type").exists();
    for line in cpuinfo.lines() {
        if let Some(flags) = line.strip_prefix("flags") {
            let has_vmx_svm = flags.split_whitespace().any(|f| f == "vmx" || f == "svm");
            let has_hypervisor = flags.split_whitespace().any(|f| f == "hypervisor");
            virt = Some(has_vmx_svm);
            is_vm |= has_hypervisor;
            break;
        }
        if let Some(features) = line.strip_prefix("Features") {
            // ARM/ARM64 does not expose x86 vmx/svm flags in /proc/cpuinfo.
            is_vm |= features.split_whitespace().any(|f| f == "hypervisor");
            break;
        }
    }
    (virt, is_vm)
}

fn detect_container_runtime() -> Option<String> {
    if Path::new("/.dockerenv").exists() {
        return Some("docker".to_string());
    }
    if Path::new("/run/.containerenv").exists() {
        return Some("podman".to_string());
    }
    if let Ok(cg) = fs::read_to_string("/proc/1/cgroup") {
        if cg.contains("docker") {
            return Some("docker".to_string());
        }
        if cg.contains("kubepods") {
            return Some("kubernetes".to_string());
        }
        if cg.contains("lxc") {
            return Some("lxc".to_string());
        }
    }
    None
}

fn parse_cgroup_limit_file(path: &Path, max_exclusive: u64) -> Option<u64> {
    let s = fs::read_to_string(path).ok()?;
    let trimmed = s.trim();
    if trimmed == "max" {
        return None;
    }
    trimmed
        .parse::<u64>()
        .ok()
        .filter(|&v| v > 0 && v < max_exclusive)
}

fn read_cgroup_memory_limit() -> Option<u64> {
    // cgroups v2 (private cgroup namespace root)
    if let Some(v) = parse_cgroup_limit_file(Path::new("/sys/fs/cgroup/memory.max"), 1_u64 << 60) {
        return Some(v);
    }
    // cgroups v2 (nested cgroup path from /proc/self/cgroup: `0::/<relpath>`)
    if let Ok(cg) = fs::read_to_string("/proc/self/cgroup") {
        for line in cg.lines() {
            if let Some(rel) = line.strip_prefix("0::/") {
                let rel = rel.trim();
                if !rel.is_empty() {
                    let p = Path::new("/sys/fs/cgroup").join(rel).join("memory.max");
                    if let Some(v) = parse_cgroup_limit_file(&p, 1_u64 << 60) {
                        return Some(v);
                    }
                }
            }
        }
    }
    // cgroups v1
    parse_cgroup_limit_file(
        Path::new("/sys/fs/cgroup/memory/memory.limit_in_bytes"),
        1_u64 << 50,
    )
}

fn read_linux_open_fds() -> Option<u64> {
    let text = fs::read_to_string("/proc/sys/fs/file-nr").ok()?;
    let mut parts = text.split_whitespace();
    let allocated = parts.next()?.parse::<u64>().ok()?;
    let unused = parts
        .next()
        .and_then(|s| s.parse::<u64>().ok())
        .unwrap_or(0);
    Some(allocated.saturating_sub(unused))
}

fn read_linux_socket_count() -> Option<u32> {
    let mut sockets = HashSet::new();
    let entries = fs::read_dir("/sys/devices/system/cpu").ok()?;
    for entry in entries.flatten() {
        let name = entry.file_name().to_string_lossy().into_owned();
        if !name.starts_with("cpu") || !name[3..].chars().all(|c| c.is_ascii_digit()) {
            continue;
        }
        if let Some(pkg) = read_sysfs_u64(
            &entry
                .path()
                .join("topology/physical_package_id")
                .to_string_lossy(),
        ) {
            sockets.insert(pkg);
        }
    }
    u32::try_from(sockets.len()).ok().filter(|&n| n > 0)
}

fn read_linux_cpu_temperature() -> Option<f64> {
    let Ok(entries) = fs::read_dir("/sys/class/hwmon") else {
        return None;
    };
    for entry in entries.flatten() {
        let p = entry.path();
        let dev_dir = p.join("device");
        if dev_dir.exists() && !is_sysfs_device_awake(&dev_dir) {
            continue;
        }
        let name = fs::read_to_string(p.join("name"))
            .ok()
            .map(|s| s.trim().to_ascii_lowercase())
            .unwrap_or_default();
        if matches!(
            name.as_str(),
            "coretemp" | "k10temp" | "zenpower" | "cpu_thermal" | "acpitz"
        ) && let Some(millic) = read_sysfs_u64(&p.join("temp1_input").to_string_lossy())
        {
            let c = millic as f64 / 1000.0;
            if (5.0..=140.0).contains(&c) {
                return Some(c);
            }
        }
    }
    None
}

/// ACPI D3 runtime power-state guard: returns `false` if a PCI device is in runtime suspend / D3cold,
/// ensuring we NEVER wake hybrid laptop dGPUs when polling hwmon or NVML.
fn is_sysfs_device_awake(device_dir: &Path) -> bool {
    let status_path = device_dir.join("power/runtime_status");
    if let Ok(status) = fs::read_to_string(&status_path) {
        let trimmed = status.trim();
        if trimmed == "suspended" || trimmed == "suspending" {
            return false;
        }
    }
    let state_path = device_dir.join("power_state");
    if let Ok(state) = fs::read_to_string(&state_path) {
        let trimmed = state.trim();
        if trimmed.starts_with("D3") {
            return false;
        }
    }
    true
}

fn is_pci_device_awake(pci_addr: &str) -> bool {
    let dir = PathBuf::from("/sys/bus/pci/devices").join(pci_addr);
    if !dir.exists() {
        return true;
    }
    is_sysfs_device_awake(&dir)
}

fn has_awake_nvidia_pci_device() -> bool {
    let Ok(entries) = fs::read_dir("/sys/bus/pci/devices") else {
        return false;
    };
    for entry in entries.flatten() {
        let p = entry.path();
        let vendor = fs::read_to_string(p.join("vendor"))
            .ok()
            .map(|s| s.trim().to_ascii_lowercase());
        let class = fs::read_to_string(p.join("class"))
            .ok()
            .map(|s| s.trim().to_ascii_lowercase());
        if vendor.as_deref() == Some("0x10de")
            && class
                .as_deref()
                .is_some_and(|c| c.starts_with("0x0300") || c.starts_with("0x0302"))
            && is_sysfs_device_awake(&p)
        {
            return true;
        }
    }
    false
}

fn normalize_pci_addr(raw: &str) -> String {
    let lower = raw.trim().to_ascii_lowercase();
    if let Some(rest) = lower.strip_prefix("00000000:") {
        format!("0000:{rest}")
    } else {
        lower
    }
}

fn read_drm_hwmon(dev_dir: &Path) -> (Option<f64>, Option<f64>, Option<f64>) {
    let hwmon_root = dev_dir.join("hwmon");
    let Ok(entries) = fs::read_dir(&hwmon_root) else {
        return (None, None, None);
    };
    let mut temp = None;
    let mut power = None;
    let mut clock = None;
    for entry in entries.flatten() {
        let p = entry.path();
        if temp.is_none() {
            temp = read_sysfs_u64(&p.join("temp1_input").to_string_lossy())
                .map(|m| m as f64 / 1000.0)
                .filter(|&c| (5.0..=140.0).contains(&c));
        }
        if power.is_none() {
            power = read_sysfs_u64(&p.join("power1_average").to_string_lossy())
                .or_else(|| read_sysfs_u64(&p.join("power1_input").to_string_lossy()))
                .map(|uw| uw as f64 / 1_000_000.0);
        }
        if clock.is_none() {
            clock = read_sysfs_u64(&p.join("freq1_input").to_string_lossy())
                .map(|hz| hz as f64 / 1_000_000.0);
        }
        if temp.is_some() && power.is_some() && clock.is_some() {
            break;
        }
    }
    (temp, power, clock)
}

fn has_drm_gpu_card() -> bool {
    let Ok(entries) = fs::read_dir("/sys/class/drm") else {
        return false;
    };
    entries.flatten().any(|entry| {
        let name = entry.file_name();
        let s = name.to_string_lossy();
        s.starts_with("card") && !s.contains('-') && entry.path().join("device").exists()
    })
}

fn is_physical_block_device(name: &str) -> bool {
    if name.starts_with("loop")
        || name.starts_with("ram")
        || name.starts_with("dm-")
        || name.starts_with("sr")
        || name.starts_with("zram")
        || name.starts_with("nbd")
    {
        return false;
    }
    // Exclude partition devices (e.g. nvme0n1p1, mmcblk0p1, sda1, vda1).
    if name.starts_with("nvme") || name.starts_with("mmcblk") {
        !name.contains('p')
    } else {
        !name.chars().last().is_some_and(|c| c.is_ascii_digit())
    }
}

fn volume_belongs_to_block_device(vol_name: &str, dev_name: &str) -> bool {
    let base = Path::new(vol_name)
        .file_name()
        .and_then(|s| s.to_str())
        .unwrap_or(vol_name);
    if base == dev_name {
        return true;
    }
    let Some(suffix) = base.strip_prefix(dev_name) else {
        return false;
    };
    if dev_name.chars().last().is_some_and(|c| c.is_ascii_digit()) {
        suffix
            .strip_prefix('p')
            .is_some_and(|digits| !digits.is_empty() && digits.chars().all(|c| c.is_ascii_digit()))
    } else {
        !suffix.is_empty() && suffix.chars().all(|c| c.is_ascii_digit())
    }
}

fn deduplicate_disk_available_bytes(vols: &[&DiskSnapshot], total_bytes: u64) -> u64 {
    let mut by_partition: HashMap<&str, u64> = HashMap::new();
    for v in vols {
        by_partition
            .entry(v.name.as_str())
            .and_modify(|cur| *cur = (*cur).max(v.available_bytes))
            .or_insert(v.available_bytes);
    }
    let sum: u64 = by_partition
        .values()
        .copied()
        .fold(0_u64, u64::saturating_add);
    if total_bytes > 0 {
        sum.min(total_bytes)
    } else {
        sum
    }
}

fn read_sysfs_u64(path: &str) -> Option<u64> {
    fs::read_to_string(path).ok()?.trim().parse::<u64>().ok()
}

fn classify_linux_process(pid: u32, uid: Option<u32>, exe_path: Option<&str>) -> ProcessTier {
    if pid <= 2 || uid == Some(0) || exe_path.is_none() {
        return ProcessTier::System;
    }
    if let Ok(cg) = fs::read_to_string(format!("/proc/{pid}/cgroup"))
        && cg.contains("app-")
        && cg.contains(".scope")
    {
        return ProcessTier::App;
    }
    if uid.is_some_and(|u| u < 1000) {
        return ProcessTier::System;
    }
    ProcessTier::Background
}

fn xdg_autostart_user_dir() -> Option<PathBuf> {
    if let Ok(xdg) = std::env::var("XDG_CONFIG_HOME")
        && !xdg.is_empty()
    {
        return Some(PathBuf::from(xdg).join("autostart"));
    }
    std::env::var("HOME")
        .ok()
        .map(|h| PathBuf::from(h).join(".config/autostart"))
}

fn collect_xdg_autostart() -> Vec<StartupAppInfo> {
    let mut entries: BTreeMap<String, StartupAppInfo> = BTreeMap::new();
    let mut dirs = vec![(PathBuf::from("/etc/xdg/autostart"), "System XDG Autostart")];
    if let Some(user_dir) = xdg_autostart_user_dir() {
        dirs.push((user_dir, "User XDG Autostart"));
    }

    for (dir, source) in dirs {
        let Ok(rd) = fs::read_dir(&dir) else {
            continue;
        };
        for item in rd.flatten() {
            let path = item.path();
            if path.extension().and_then(|s| s.to_str()) != Some("desktop") {
                continue;
            }
            let Some(file_name) = path.file_name().and_then(|s| s.to_str()) else {
                continue;
            };
            let Ok(content) = fs::read_to_string(&path) else {
                continue;
            };
            let (name, exec, hidden, gnome_enabled) = parse_desktop_file(&content);
            entries.insert(
                file_name.to_string(),
                StartupAppInfo {
                    id: file_name.to_string(),
                    name: name
                        .unwrap_or_else(|| file_name.trim_end_matches(".desktop").to_string()),
                    publisher: None,
                    command: exec.unwrap_or_default(),
                    source: source.to_string(),
                    enabled: !hidden && gnome_enabled,
                    can_toggle: true,
                    impact: MetricValue::unsupported(),
                },
            );
        }
    }

    entries.into_values().collect()
}

fn parse_desktop_file(content: &str) -> (Option<String>, Option<String>, bool, bool) {
    let mut in_entry = false;
    let mut name = None;
    let mut exec = None;
    let mut hidden = false;
    let mut gnome_enabled = true;

    for line in content.lines() {
        let trimmed = line.trim();
        if trimmed.starts_with('[') && trimmed.ends_with(']') {
            in_entry = trimmed == "[Desktop Entry]";
            continue;
        }
        if !in_entry || trimmed.starts_with('#') {
            continue;
        }
        if let Some((k, v)) = trimmed.split_once('=') {
            match k.trim() {
                "Name" if name.is_none() => name = Some(v.trim().to_string()),
                "Exec" if exec.is_none() => exec = Some(v.trim().to_string()),
                "Hidden" => hidden = v.trim().eq_ignore_ascii_case("true"),
                "X-GNOME-Autostart-enabled" => {
                    gnome_enabled = !v.trim().eq_ignore_ascii_case("false");
                }
                _ => {}
            }
        }
    }
    (name, exec, hidden, gnome_enabled)
}

fn set_desktop_entry_enabled(content: &str, enable: bool) -> String {
    let hidden_val = if enable { "false" } else { "true" };
    let gnome_val = if enable { "true" } else { "false" };

    let mut out: Vec<String> = Vec::new();
    let mut in_entry = false;
    let mut saw_entry = false;
    let mut replaced_hidden = false;
    let mut replaced_gnome = false;

    for line in content.lines() {
        let trimmed = line.trim();
        if trimmed.starts_with('[') && trimmed.ends_with(']') {
            if in_entry {
                if !replaced_hidden {
                    out.push(format!("Hidden={hidden_val}"));
                    replaced_hidden = true;
                }
                if !replaced_gnome {
                    out.push(format!("X-GNOME-Autostart-enabled={gnome_val}"));
                    replaced_gnome = true;
                }
            }
            in_entry = trimmed == "[Desktop Entry]";
            if in_entry {
                saw_entry = true;
            }
            out.push(line.to_string());
            continue;
        }

        if in_entry && let Some((k, _)) = trimmed.split_once('=') {
            match k.trim() {
                "Hidden" => {
                    out.push(format!("Hidden={hidden_val}"));
                    replaced_hidden = true;
                    continue;
                }
                "X-GNOME-Autostart-enabled" => {
                    out.push(format!("X-GNOME-Autostart-enabled={gnome_val}"));
                    replaced_gnome = true;
                    continue;
                }
                _ => {}
            }
        }
        out.push(line.to_string());
    }

    if !saw_entry {
        out.push("[Desktop Entry]".to_string());
    }
    if in_entry || !saw_entry {
        if !replaced_hidden {
            out.push(format!("Hidden={hidden_val}"));
        }
        if !replaced_gnome {
            out.push(format!("X-GNOME-Autostart-enabled={gnome_val}"));
        }
    }

    out.join("\n") + "\n"
}

fn collect_linux_users(processes: &[ProcessSnapshot]) -> Vec<UserSessionInfo> {
    struct Agg {
        uid: Option<u32>,
        count: u32,
        cpu: f64,
        mem: u64,
        disk: f64,
        has_disk: bool,
    }
    let mut per_user: BTreeMap<String, Agg> = BTreeMap::new();
    for p in processes {
        let user = p
            .user
            .clone()
            .or_else(|| p.uid.map(|u| format!("uid:{u}")))
            .unwrap_or_else(|| "unknown".to_string());
        let e = per_user.entry(user).or_insert(Agg {
            uid: p.uid,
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

    // Try loginctl sessions first; fall back cleanly to UID process aggregation (works inside containers).
    if let Ok(out) = Command::new("loginctl")
        .args(["list-sessions", "--no-legend", "--no-pager"])
        .output()
        && out.status.success()
    {
        let mut sessions = Vec::new();
        for line in String::from_utf8_lossy(&out.stdout).lines() {
            let cols: Vec<&str> = line.split_whitespace().collect();
            if cols.len() >= 3 {
                let sid = cols[0].to_string();
                let uid = cols[1].parse::<u32>().ok();
                let username = cols[2].to_string();
                let tty = cols.get(4).map(|s| (*s).to_string());
                let agg = per_user.get(&username);
                sessions.push(UserSessionInfo {
                    session_id: sid,
                    username,
                    domain_or_host: None,
                    uid,
                    tty_or_station: tty,
                    status: "Active".to_string(),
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
        }
        if !sessions.is_empty() {
            return sessions;
        }
    }

    per_user
        .into_iter()
        .filter(|(_, a)| a.uid.is_none_or(|u| u == 0 || u >= 1000))
        .map(|(username, a)| UserSessionInfo {
            session_id: a
                .uid
                .map_or_else(|| "uid".to_string(), |u| format!("uid-{u}")),
            username,
            domain_or_host: None,
            uid: a.uid,
            tty_or_station: None,
            status: "Active".to_string(),
            process_count: a.count,
            cpu_pct: MetricValue::available(a.cpu.clamp(0.0, 100.0)),
            memory_bytes: MetricValue::available(a.mem),
            disk_bytes_per_sec: if a.has_disk {
                MetricValue::available(a.disk)
            } else {
                MetricValue::temporarily_unavailable()
            },
            network_bytes_per_sec: MetricValue::unsupported(),
        })
        .collect()
}

fn collect_systemd_services() -> Vec<ServiceInfo> {
    let mut services = Vec::new();
    collect_systemd_scope_services("system", &mut services);
    collect_systemd_scope_services("user", &mut services);
    services
}

fn collect_systemd_scope_services(scope: &str, services: &mut Vec<ServiceInfo>) {
    let mut cmd = Command::new("systemctl");
    if scope == "user" {
        cmd.arg("--user");
    }
    let Ok(out) = cmd
        .args([
            "--no-ask-password",
            "list-units",
            "--type=service",
            "--all",
            "--no-legend",
            "--no-pager",
            "--plain",
        ])
        .output()
    else {
        return;
    };
    if !out.status.success() {
        return;
    }

    for line in String::from_utf8_lossy(&out.stdout).lines() {
        let mut parts = line.split_whitespace();
        let Some(unit) = parts.next() else {
            continue;
        };
        let load = parts.next().unwrap_or("loaded");
        let active = parts.next().unwrap_or("unknown");
        let sub = parts.next().unwrap_or("");
        let desc: String = parts.collect::<Vec<_>>().join(" ");
        let running = active == "active" && sub == "running";
        let masked_or_not_found = load == "masked" || load == "not-found";

        services.push(ServiceInfo {
            name: unit.to_string(),
            display_name: unit.trim_end_matches(".service").to_string(),
            description: (!desc.is_empty()).then_some(desc),
            pid: None,
            status: if sub.is_empty() {
                active.to_string()
            } else {
                format!("{active} ({sub})")
            },
            startup_type: "systemd".to_string(),
            domain: scope.to_string(),
            is_read_only: masked_or_not_found,
            can_start: !running && !masked_or_not_found,
            can_stop: running,
            can_restart: running && !masked_or_not_found,
            group: None,
        });
    }
}

#[cfg(test)]
mod tests {
    use super::*;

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
}
