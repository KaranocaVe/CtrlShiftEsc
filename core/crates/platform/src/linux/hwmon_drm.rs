use std::collections::{HashMap, HashSet};
use std::fs;
use std::path::{Path, PathBuf};

use ctrlshiftesc_core::{GpuEngineSnapshot, GpuSnapshot, MetricValue};
use nvml_wrapper::Nvml;
use nvml_wrapper::enum_wrappers::device::{Clock, TemperatureSensor};
use nvml_wrapper::enums::device::UsedGpuMemory;

use super::procfs::read_sysfs_u64;

pub(super) fn read_linux_cpu_temperature() -> Option<f64> {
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
pub(super) fn is_sysfs_device_awake(device_dir: &Path) -> bool {
    let status_path = device_dir.join("power/runtime_status");
    if let Ok(status) = fs::read_to_string(status_path) {
        let trimmed = status.trim();
        if trimmed == "suspended" || trimmed == "suspending" {
            return false;
        }
    }
    let state_path = device_dir.join("power_state");
    if let Ok(state) = fs::read_to_string(state_path) {
        let trimmed = state.trim();
        if trimmed.starts_with("D3") {
            return false;
        }
    }
    true
}

pub(super) fn is_pci_device_awake(pci_addr: &str) -> bool {
    let dir = PathBuf::from("/sys/bus/pci/devices").join(pci_addr);
    if !dir.exists() {
        return true;
    }
    is_sysfs_device_awake(&dir)
}

pub(super) fn has_awake_nvidia_pci_device() -> bool {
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

pub(super) fn normalize_pci_addr(raw: &str) -> String {
    let lower = raw.trim().to_ascii_lowercase();
    if let Some(rest) = lower.strip_prefix("00000000:") {
        format!("0000:{rest}")
    } else {
        lower
    }
}

pub(super) fn read_drm_hwmon(dev_dir: &Path) -> (Option<f64>, Option<f64>, Option<f64>) {
    let hwmon_root = dev_dir.join("hwmon");
    let Ok(entries) = fs::read_dir(hwmon_root) else {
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

pub(super) fn has_drm_gpu_card() -> bool {
    let Ok(entries) = fs::read_dir("/sys/class/drm") else {
        return false;
    };
    entries.flatten().any(|entry| {
        let name = entry.file_name();
        let s = name.to_string_lossy();
        s.starts_with("card") && !s.contains('-') && entry.path().join("device").exists()
    })
}

pub(super) fn collect_linux_gpus(nvml: Option<&Nvml>) -> (Vec<GpuSnapshot>, HashMap<u32, u64>) {
    let mut gpus = Vec::new();
    let mut proc_gpu_mem: HashMap<u32, u64> = HashMap::new();
    let mut seen_pci: HashSet<String> = HashSet::new();

    // 1. NVIDIA via NVML (strictly checking ACPI D3 runtime status per device!).
    if let Some(nvml) = nvml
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
                    name: "Video Encode".to_string(),
                    usage_pct: engine_enc,
                });
            }
            if engine_dec.is_available() {
                engines.push(GpuEngineSnapshot {
                    name: "Video Decode".to_string(),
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
                    if let UsedGpuMemory::Used(bytes) = info.used_gpu_memory {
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
                driver_date: MetricValue::unsupported(),
                graphics_api: MetricValue::available("Vulkan / DRM".to_string()),
                pci_bus_id: pci_bus.map_or_else(MetricValue::unsupported, MetricValue::available),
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
                hardware_reserved_memory_bytes: MetricValue::unsupported(),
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
            let vram_total = read_sysfs_u64(&dev_dir.join("mem_info_vram_total").to_string_lossy());
            let vram_used = read_sysfs_u64(&dev_dir.join("mem_info_vram_used").to_string_lossy());
            let gtt_total = read_sysfs_u64(&dev_dir.join("mem_info_gtt_total").to_string_lossy());
            let gtt_used = read_sysfs_u64(&dev_dir.join("mem_info_gtt_used").to_string_lossy());

            let (temp, power, clock) = read_drm_hwmon(&dev_dir);

            gpus.push(GpuSnapshot {
                id: name.clone(),
                name: format!("{vendor} Graphics ({name})"),
                vendor,
                driver_version: MetricValue::unsupported(),
                driver_date: MetricValue::unsupported(),
                graphics_api: MetricValue::available("Vulkan / DRM".to_string()),
                pci_bus_id: pci_addr.map_or_else(MetricValue::unsupported, MetricValue::available),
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
                hardware_reserved_memory_bytes: MetricValue::unsupported(),
                temperature_celsius: temp
                    .map_or_else(MetricValue::unsupported, MetricValue::available),
                power_watts: power.map_or_else(MetricValue::unsupported, MetricValue::available),
                core_clock_mhz: clock.map_or_else(MetricValue::unsupported, MetricValue::available),
                memory_clock_mhz: MetricValue::unsupported(),
            });
        }
    }

    (gpus, proc_gpu_mem)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn normalizes_pci_addresses() {
        assert_eq!(normalize_pci_addr("00000000:01:00.0"), "0000:01:00.0");
        assert_eq!(normalize_pci_addr("  0000:AB:00.1 "), "0000:ab:00.1");
    }

    #[test]
    fn detects_sysfs_d3cold_and_runtime_suspended_devices() {
        let root = std::env::temp_dir().join(format!("cse-sysfs-test-{}", std::process::id()));
        let power_dir = root.join("power");
        fs::create_dir_all(&power_dir).expect("create temp sysfs dir");

        assert!(is_sysfs_device_awake(&root));

        fs::write(power_dir.join("runtime_status"), "suspended\n").expect("write runtime_status");
        assert!(!is_sysfs_device_awake(&root));

        fs::write(power_dir.join("runtime_status"), "active\n").expect("write active");
        fs::write(root.join("power_state"), "D3cold\n").expect("write D3cold");
        assert!(!is_sysfs_device_awake(&root));

        fs::write(root.join("power_state"), "D0\n").expect("write D0");
        assert!(is_sysfs_device_awake(&root));

        let _ = fs::remove_dir_all(&root);
    }
}
