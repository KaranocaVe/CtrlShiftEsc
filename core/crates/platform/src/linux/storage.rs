use std::collections::{HashMap, HashSet};
use std::fs;
use std::path::Path;

use ctrlshiftesc_core::{
    DiskSnapshot, DiskType, MetricValue, SampleContext, safe_counter_delta, safe_counter_rate,
};

use crate::common::SysinfoBase;

use super::procfs::read_sysfs_u64;

#[derive(Debug, Clone, Copy, Default)]
pub(super) struct PrevDiskStat {
    reads: u64,
    writes: u64,
    sectors_read: u64,
    sectors_written: u64,
    time_reading_ms: u64,
    time_writing_ms: u64,
    io_time_ms: u64,
}

pub(super) fn collect_linux_disks(
    base: &mut SysinfoBase,
    prev_disks: &mut HashMap<String, PrevDiskStat>,
    ctx: &SampleContext,
) -> Vec<DiskSnapshot> {
    base.refresh_disks();
    let volumes = base.collect_volume_disks();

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
        let prev = prev_disks.get(&ds.name).copied();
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
                    let r_iops = safe_counter_rate(p.reads, curr.reads, dt)
                        .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available);
                    let w_iops = safe_counter_rate(p.writes, curr.writes, dt)
                        .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available);
                    let active = safe_counter_delta(p.io_time_ms, curr.io_time_ms)
                        .map(|d_ms| ((d_ms as f64) / (dt * 1000.0) * 100.0).clamp(0.0, 100.0))
                        .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available);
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
        let rotational = read_sysfs_u64(&format!("{sys_block}/queue/rotational")).unwrap_or(0) != 0;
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

    *prev_disks = next_prev;
    if out.is_empty() { volumes } else { out }
}

pub(super) fn is_physical_block_device(name: &str) -> bool {
    if name.is_empty()
        || name.starts_with("loop")
        || name.starts_with("ram")
        || name.starts_with("dm-")
        || name.starts_with("sr")
        || name.starts_with("zram")
        || name.starts_with("nbd")
    {
        return false;
    }
    // Whole-disk devices whose canonical names end in digits (e.g. nvme0n1, mmcblk0, md0,
    // pmem0, rbd0, bcache0, drbd0) use a `p<N>` suffix for partitions (e.g. nvme0n1p1, md0p1).
    if name.starts_with("nvme")
        || name.starts_with("mmcblk")
        || name.starts_with("md")
        || name.starts_with("pmem")
        || name.starts_with("rbd")
        || name.starts_with("bcache")
        || name.starts_with("drbd")
    {
        // Reject partition suffix `...<digit>p<digits>` while keeping names like `pmem0`.
        !has_p_partition_suffix(name)
    } else {
        !name.chars().last().is_some_and(|c| c.is_ascii_digit())
    }
}

fn has_p_partition_suffix(name: &str) -> bool {
    let bytes = name.as_bytes();
    let mut i = bytes.len();
    while i > 0 && bytes[i - 1].is_ascii_digit() {
        i -= 1;
    }
    if i == bytes.len() || i < 2 {
        return false;
    }
    bytes[i - 1] == b'p' && bytes[i - 2].is_ascii_digit()
}

pub(super) fn volume_belongs_to_block_device(vol_name: &str, dev_name: &str) -> bool {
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

pub(super) fn deduplicate_disk_available_bytes(vols: &[&DiskSnapshot], total_bytes: u64) -> u64 {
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

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn physical_block_device_accepts_md_pmem_rbd_and_rejects_partitions() {
        for whole in [
            "sda", "vda", "nvme0n1", "mmcblk0", "md0", "pmem0", "rbd0", "bcache0", "drbd0",
        ] {
            assert!(
                is_physical_block_device(whole),
                "expected whole device '{whole}' to be accepted"
            );
        }

        for non_physical in [
            "",
            "sda1",
            "vda2",
            "nvme0n1p1",
            "mmcblk0p2",
            "md0p1",
            "pmem0p1",
            "rbd0p1",
            "loop0",
            "ram0",
            "dm-0",
            "sr0",
            "zram0",
            "nbd0",
        ] {
            assert!(
                !is_physical_block_device(non_physical),
                "expected '{non_physical}' to be rejected"
            );
        }
    }
}
