use std::collections::{BTreeMap, HashSet};
use std::fs;
use std::path::Path;

use ctrlshiftesc_core::MetricAvailability;

#[derive(Debug, Clone, Copy, Default)]
pub(super) struct PrevCpuTimes {
    pub(super) user: u64,
    pub(super) nice: u64,
    pub(super) system: u64,
    pub(super) idle: u64,
    pub(super) iowait: u64,
    pub(super) irq: u64,
    pub(super) softirq: u64,
    pub(super) steal: u64,
}

impl PrevCpuTimes {
    pub(super) fn total(self) -> u64 {
        self.user
            .saturating_add(self.nice)
            .saturating_add(self.system)
            .saturating_add(self.idle)
            .saturating_add(self.iowait)
            .saturating_add(self.irq)
            .saturating_add(self.softirq)
            .saturating_add(self.steal)
    }

    pub(super) fn user_all(self) -> u64 {
        self.user.saturating_add(self.nice)
    }

    pub(super) fn kernel_all(self) -> u64 {
        self.system
            .saturating_add(self.irq)
            .saturating_add(self.softirq)
    }

    pub(super) fn busy(self) -> u64 {
        self.user_all()
            .saturating_add(self.kernel_all())
            .saturating_add(self.steal)
    }

    pub(super) fn usage_delta_pct(self, curr: Self) -> Option<(f64, f64, f64)> {
        let dt = curr.total().checked_sub(self.total())?;
        if dt == 0 {
            return None;
        }
        // Reject counter regression on busy/user/kernel components (e.g. CPU hot-offline reset).
        let d_busy = curr.busy().checked_sub(self.busy())?;
        let d_user = curr.user_all().checked_sub(self.user_all())?;
        let d_kernel = curr.kernel_all().checked_sub(self.kernel_all())?;
        let denom = dt as f64;
        let total_pct = (d_busy as f64 / denom * 100.0).clamp(0.0, 100.0);
        let user_pct = (d_user as f64 / denom * 100.0).clamp(0.0, 100.0);
        let kernel_pct = (d_kernel as f64 / denom * 100.0).clamp(0.0, 100.0);
        Some((total_pct, user_pct, kernel_pct))
    }
}

#[derive(Debug, Clone, Default)]
pub(super) struct ProcStatSnapshot {
    pub(super) total: PrevCpuTimes,
    /// Keyed by actual `/proc/stat` `cpu<N>` index so offlined CPUs never shift metrics onto
    /// neighboring logical cores.
    pub(super) per_core: BTreeMap<usize, PrevCpuTimes>,
}

pub(super) struct ProcStatFields {
    pub(super) nice: i32,
    pub(super) num_threads: i64,
    pub(super) start_time_ticks: u64,
}

#[derive(Debug, Clone, Copy, Default)]
pub(super) struct PrevProcIo {
    pub(super) read_bytes: u64,
    pub(super) write_bytes: u64,
}

#[derive(Debug, Clone, Copy, Default)]
pub(super) struct CacheSizes {
    pub(super) l1_bytes: Option<u64>,
    pub(super) l2_bytes: Option<u64>,
    pub(super) l3_bytes: Option<u64>,
}

fn parse_cpu_times_fields(mut parts: std::str::SplitWhitespace<'_>) -> PrevCpuTimes {
    let mut next_u64 = || {
        parts
            .next()
            .and_then(|s| s.parse::<u64>().ok())
            .unwrap_or(0)
    };
    PrevCpuTimes {
        user: next_u64(),
        nice: next_u64(),
        system: next_u64(),
        idle: next_u64(),
        iowait: next_u64(),
        irq: next_u64(),
        softirq: next_u64(),
        steal: next_u64(),
    }
}

/// Parses `/proc/stat` content to capture aggregate and index-keyed per-core CPU counters.
pub(super) fn parse_proc_stat_snapshot(content: &str) -> Option<ProcStatSnapshot> {
    let mut total = None;
    let mut per_core: BTreeMap<usize, PrevCpuTimes> = BTreeMap::new();

    for line in content.lines() {
        if !line.starts_with("cpu") {
            continue;
        }
        let mut parts = line.split_whitespace();
        let Some(label) = parts.next() else {
            continue;
        };
        if label == "cpu" {
            total = Some(parse_cpu_times_fields(parts));
        } else if let Some(idx_str) = label.strip_prefix("cpu")
            && !idx_str.is_empty()
            && idx_str.chars().all(|c| c.is_ascii_digit())
            && let Ok(idx) = idx_str.parse::<usize>()
        {
            per_core.insert(idx, parse_cpu_times_fields(parts));
        }
    }

    Some(ProcStatSnapshot {
        total: total?,
        per_core,
    })
}

/// Reads `/proc/stat` once to capture both aggregate and per-core CPU counters.
pub(super) fn read_proc_stat_snapshot() -> Option<ProcStatSnapshot> {
    let content = fs::read_to_string("/proc/stat").ok()?;
    parse_proc_stat_snapshot(&content)
}

pub(super) fn read_proc_stat_fields(pid: u32) -> Option<ProcStatFields> {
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

pub(super) fn read_proc_io(pid: u32) -> Result<PrevProcIo, MetricAvailability> {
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

pub(super) fn read_linux_cache_sizes() -> CacheSizes {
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
        let Ok(size_str) = fs::read_to_string(p.join("size")) else {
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

pub(super) fn read_proc_cpuinfo_mhz() -> Vec<f64> {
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

pub(super) fn read_sysfs_cpu_freq_mhz(idx: usize) -> Option<f64> {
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
    None
}

pub(super) fn read_linux_cpu_max_freqs(logical_cores: usize) -> Vec<Option<f64>> {
    (0..logical_cores)
        .map(|idx| {
            read_sysfs_u64(&format!(
                "/sys/devices/system/cpu/cpu{idx}/cpufreq/cpuinfo_max_freq"
            ))
            .map(|khz| khz as f64 / 1000.0)
        })
        .collect()
}

pub(super) fn read_linux_cpu_model_fallback(vendor_id: &str) -> Option<String> {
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

pub(super) fn read_linux_cpu_flags() -> (Option<bool>, bool) {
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

pub(super) fn detect_container_runtime() -> Option<String> {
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

pub(super) fn read_cgroup_memory_limit() -> Option<u64> {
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

pub(super) fn read_linux_open_fds() -> Option<u64> {
    let text = fs::read_to_string("/proc/sys/fs/file-nr").ok()?;
    let mut parts = text.split_whitespace();
    let allocated = parts.next()?.parse::<u64>().ok()?;
    let unused = parts
        .next()
        .and_then(|s| s.parse::<u64>().ok())
        .unwrap_or(0);
    Some(allocated.saturating_sub(unused))
}

/// Parses the total kernel schedulable task/thread count (`nr_threads`) from `/proc/loadavg`
/// field 4 (`<runnable>/<total_threads>`).
pub(super) fn parse_proc_loadavg_threads(content: &str) -> Option<u32> {
    let entities = content.split_whitespace().nth(3)?;
    let (_, total) = entities.split_once('/')?;
    total.parse::<u32>().ok().filter(|&n| n > 0)
}

/// Reads total live OS thread count in O(1) from `/proc/loadavg` without scanning `/proc/<pid>`.
pub(super) fn read_linux_thread_count() -> Option<u32> {
    let content = fs::read_to_string("/proc/loadavg").ok()?;
    parse_proc_loadavg_threads(&content)
}

/// Counts live PID directories in `/proc` without opening per-process files.
pub(super) fn count_linux_processes() -> Option<u32> {
    let entries = fs::read_dir("/proc").ok()?;
    let mut count: u32 = 0;
    for entry in entries.flatten() {
        let name = entry.file_name();
        let bytes = name.as_encoded_bytes();
        if !bytes.is_empty() && bytes.iter().all(u8::is_ascii_digit) {
            count = count.saturating_add(1);
        }
    }
    (count > 0).then_some(count)
}

pub(super) fn read_linux_socket_count() -> Option<u32> {
    let mut sockets = HashSet::new();
    let entries = fs::read_dir("/sys/devices/system/cpu").ok()?;
    for entry in entries.flatten() {
        let name = entry.file_name().to_string_lossy().into_owned();
        if let Some(suffix) = name.strip_prefix("cpu")
            && !suffix.is_empty()
            && suffix.chars().all(|c| c.is_ascii_digit())
            && let Some(pkg) = read_sysfs_u64(
                &entry
                    .path()
                    .join("topology/physical_package_id")
                    .to_string_lossy(),
            )
        {
            sockets.insert(pkg);
        }
    }
    u32::try_from(sockets.len()).ok().filter(|&n| n > 0)
}

pub(super) fn read_sysfs_u64(path: &str) -> Option<u64> {
    fs::read_to_string(path).ok()?.trim().parse::<u64>().ok()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn prev_cpu_times_computes_deltas_and_handles_zero_and_regression() {
        let prev = PrevCpuTimes {
            user: 100,
            nice: 10,
            system: 40,
            idle: 800,
            iowait: 30,
            irq: 5,
            softirq: 10,
            steal: 5,
        };
        assert_eq!(prev.usage_delta_pct(prev), None);

        let next = PrevCpuTimes {
            user: 150,
            nice: 10,
            system: 60,
            idle: 820,
            iowait: 35,
            irq: 5,
            softirq: 15,
            steal: 5,
        };
        // total delta = 50+0+20+20+5+0+5+0 = 100; busy = 50+20+5 = 75; user = 50; kernel = 25
        let (total, user, kernel) = prev
            .usage_delta_pct(next)
            .expect("positive delta must yield percentages");
        assert!((total - 75.0).abs() < 1e-6);
        assert!((user - 50.0).abs() < 1e-6);
        assert!((kernel - 25.0).abs() < 1e-6);
    }

    #[test]
    fn parses_cpu_times_sizes_and_loadavg_edge_cases() {
        let short = parse_cpu_times_fields("1 2 3".split_whitespace());
        assert_eq!(short.user, 1);
        assert_eq!(short.nice, 2);
        assert_eq!(short.system, 3);
        assert_eq!(short.steal, 0);

        let parsed = parse_cpu_times_fields("10 2 3 40 5 1 2 3".split_whitespace());
        assert_eq!(parsed.user, 10);
        assert_eq!(parsed.steal, 3);

        assert_eq!(parse_size_with_suffix("64K"), Some(64 * 1024));
        assert_eq!(parse_size_with_suffix("2M"), Some(2 * 1024 * 1024));
        assert_eq!(parse_size_with_suffix("1G"), Some(1024 * 1024 * 1024));
        assert_eq!(parse_size_with_suffix("4096"), Some(4096));
        assert_eq!(parse_size_with_suffix(""), None);

        assert_eq!(
            parse_proc_loadavg_threads("0.10 0.20 0.30 2/512 999"),
            Some(512)
        );
        assert_eq!(parse_proc_loadavg_threads("short line"), None);
    }

    #[test]
    fn parse_proc_stat_preserves_real_indices_with_offlined_cores_and_rejects_regression() {
        let stat_text = "\
cpu  1000 100 300 8000 200 10 20 5 0 0
cpu0 500 50 150 4000 100 5 10 2 0 0
cpu2 300 30 90 2500 60 3 6 1 0 0
cpu3 200 20 60 1500 40 2 4 2 0 0
intr 12345
";
        let snap = parse_proc_stat_snapshot(stat_text).expect("must parse /proc/stat");
        assert_eq!(snap.per_core.len(), 3);
        assert!(snap.per_core.contains_key(&0));
        assert!(!snap.per_core.contains_key(&1));
        assert_eq!(snap.per_core[&2].user, 300);
        assert_eq!(snap.per_core[&3].user, 200);

        // Counter regression (total increased, but busy decreased) must return None, not 0%.
        let prev = PrevCpuTimes {
            user: 500,
            system: 200,
            idle: 1000,
            ..PrevCpuTimes::default()
        };
        let regressed = PrevCpuTimes {
            user: 400,
            system: 200,
            idle: 1500,
            ..PrevCpuTimes::default()
        };
        assert_eq!(prev.usage_delta_pct(regressed), None);
    }
}
