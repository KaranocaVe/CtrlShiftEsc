use ctrlshiftesc_core::{MetricValue, ProcessTier, SystemSnapshot, group_processes_by_tier};

pub(super) fn print_snapshot_human(snap: &SystemSnapshot, top: usize) {
    println!(
        "=== {} ({} {}) | seq={} dt={}ms ===",
        snap.host.hostname, snap.host.os_name, snap.host.os_version, snap.sequence, snap.elapsed_ms
    );

    // CPU
    let cpu = &snap.cpu;
    println!(
        "\n[CPU] {} ({}P/{}L) | Usage: {} | Freq: {} (Max: {})",
        cpu.model_name,
        cpu.physical_cores,
        cpu.logical_cores,
        fmt_metric_pct(cpu.total_usage_pct),
        fmt_metric_mhz(cpu.current_frequency_mhz),
        fmt_metric_mhz(cpu.max_frequency_mhz)
    );
    println!(
        "  Cache: L1={} L2={} L3={} | Temp: {} | Power: CPU={} Chip={} ANE={} DRAM={} Sys={}",
        fmt_metric_bytes(cpu.l1_cache_bytes),
        fmt_metric_bytes(cpu.l2_cache_bytes),
        fmt_metric_bytes(cpu.l3_cache_bytes),
        fmt_metric_temp(cpu.temperature_celsius),
        fmt_metric_watts(cpu.power_watts),
        fmt_metric_watts(cpu.package_power_watts),
        fmt_metric_watts(cpu.ane_power_watts),
        fmt_metric_watts(cpu.dram_power_watts),
        fmt_metric_watts(cpu.system_power_watts),
    );
    println!(
        "  Procs: {} | Threads: {} | Load: {}, {}, {} | Virt: {}",
        cpu.process_count,
        fmt_metric_u32(cpu.thread_count),
        fmt_metric_f64(cpu.load_avg_1m),
        fmt_metric_f64(cpu.load_avg_5m),
        fmt_metric_f64(cpu.load_avg_15m),
        fmt_metric_bool(cpu.virtualization_enabled),
    );
    if !cpu.cores.is_empty() {
        let core_summary: Vec<String> = cpu
            .cores
            .iter()
            .map(|c| {
                format!(
                    "{}({:?}):{}@{}",
                    c.name,
                    c.tier,
                    fmt_metric_pct(c.usage_pct),
                    fmt_metric_mhz(c.frequency_mhz)
                )
            })
            .collect();
        println!("  Cores: {}", core_summary.join("  "));
    }

    // Memory
    let mem = &snap.memory;
    println!(
        "\n[Memory] Used: {} / {} (Avail: {}, Free: {}) | Swap: {} / {} ({})",
        format_bytes(mem.used_bytes),
        format_bytes(mem.total_bytes),
        format_bytes(mem.available_bytes),
        format_bytes(mem.free_bytes),
        format_bytes(mem.swap_used_bytes),
        format_bytes(mem.swap_total_bytes),
        fmt_metric_pct(mem.swap_used_pct),
    );
    println!(
        "  Active={} Wired={} Compressed={} Cached={} Purgeable={} | Pressure: {:?} ({})",
        fmt_metric_bytes(mem.active_bytes),
        fmt_metric_bytes(mem.wired_bytes),
        fmt_metric_bytes(mem.compressed_bytes),
        fmt_metric_bytes(mem.cached_bytes),
        fmt_metric_bytes(mem.purgeable_bytes),
        mem.pressure_level,
        fmt_metric_pct(mem.pressure_pct),
    );

    // GPUs
    println!("\n[GPUs] ({} adapters)", snap.gpus.len());
    for g in &snap.gpus {
        println!(
            "  {} [{}] cores={} unified={} | Util: {} (Scaled: {}) | Clock: {} | Temp: {} | Power: {}",
            g.name,
            g.vendor,
            fmt_metric_u32(g.core_count),
            g.is_unified_memory,
            fmt_metric_pct(g.utilization_pct),
            fmt_metric_pct(g.scaled_utilization_pct),
            fmt_metric_mhz(g.core_clock_mhz),
            fmt_metric_temp(g.temperature_celsius),
            fmt_metric_watts(g.power_watts),
        );
        println!(
            "    Dedicated VRAM: {} / {} | Shared/Unified: {} / {}",
            fmt_metric_bytes(g.dedicated_memory_used_bytes),
            fmt_metric_bytes(g.dedicated_memory_total_bytes),
            fmt_metric_bytes(g.shared_memory_used_bytes),
            fmt_metric_bytes(g.shared_memory_total_bytes),
        );
    }

    // Disks
    println!("\n[Disks] ({} devices)", snap.disks.len());
    for d in &snap.disks {
        println!(
            "  {} ({}, {:?}) Cap: {} avail / {} | R: {} W: {} | IOPS: R={} W={} | Active: {} | Lat: {}",
            d.name,
            d.model,
            d.disk_type,
            format_bytes(d.available_bytes),
            format_bytes(d.total_bytes),
            fmt_metric_rate(d.read_bytes_per_sec),
            fmt_metric_rate(d.write_bytes_per_sec),
            fmt_metric_f64(d.read_iops),
            fmt_metric_f64(d.write_iops),
            fmt_metric_pct(d.active_time_pct),
            fmt_metric_ms(d.avg_latency_ms),
        );
    }

    // Networks (show up/active adapters)
    let active_nets: Vec<_> = snap
        .networks
        .iter()
        .filter(|n| n.rx_total_bytes > 0 || n.tx_total_bytes > 0 || !n.ipv4_addresses.is_empty())
        .collect();
    println!(
        "\n[Networks] ({} active / {} total)",
        active_nets.len(),
        snap.networks.len()
    );
    for n in active_nets.iter().take(6) {
        println!(
            "  {:<8} {:?}/{:?} RX={} TX={} IPs={:?}",
            n.name,
            n.interface_type,
            n.oper_state,
            fmt_metric_rate(n.rx_bytes_per_sec),
            fmt_metric_rate(n.tx_bytes_per_sec),
            n.ipv4_addresses,
        );
    }

    // Top processes + 3-tier summary
    let groups = group_processes_by_tier(&snap.processes);
    let app_cnt = snap
        .processes
        .iter()
        .filter(|p| p.tier == ProcessTier::App)
        .count();
    let bg_cnt = snap
        .processes
        .iter()
        .filter(|p| p.tier == ProcessTier::Background)
        .count();
    let sys_cnt = snap
        .processes
        .iter()
        .filter(|p| p.tier == ProcessTier::System)
        .count();

    println!(
        "\n[Processes] {} total (Apps={}, Background={}, System={}; {} groups) — Top {} by CPU:",
        snap.processes.len(),
        app_cnt,
        bg_cnt,
        sys_cnt,
        groups.len(),
        top.min(snap.processes.len())
    );
    let mut sorted = snap.processes.clone();
    sorted.sort_by(|a, b| {
        let av = a.cpu_pct.copied_value().unwrap_or(-1.0);
        let bv = b.cpu_pct.copied_value().unwrap_or(-1.0);
        bv.total_cmp(&av)
    });
    println!(
        "  {:>7} {:<10} {:>6} {:>10} {:>5} {:<22} NAME",
        "PID", "TIER", "CPU%", "MEMORY", "THR", "GROUP"
    );
    for p in sorted.iter().take(top) {
        println!(
            "  {:>7} {:<10} {:>6} {:>10} {:>5} {:<22} {}",
            p.identity.pid,
            format!("{:?}", p.tier),
            fmt_metric_pct(p.cpu_pct),
            fmt_metric_bytes(p.memory_working_bytes),
            fmt_metric_u32(p.thread_count),
            truncate(&p.group_key, 22),
            p.name
        );
    }
}

pub(super) fn format_bytes(bytes: u64) -> String {
    const KIB: f64 = 1024.0;
    const MIB: f64 = KIB * 1024.0;
    const GIB: f64 = MIB * 1024.0;
    const TIB: f64 = GIB * 1024.0;
    let b = bytes as f64;
    if b >= TIB {
        format!("{:.2} TiB", b / TIB)
    } else if b >= GIB {
        format!("{:.2} GiB", b / GIB)
    } else if b >= MIB {
        format!("{:.1} MiB", b / MIB)
    } else if b >= KIB {
        format!("{:.1} KiB", b / KIB)
    } else {
        format!("{bytes} B")
    }
}

pub(super) fn fmt_metric_bytes(m: MetricValue<u64>) -> String {
    m.copied_value()
        .map_or_else(|| format!("N/A({:?})", m.availability), format_bytes)
}

pub(super) fn fmt_metric_pct(m: MetricValue<f64>) -> String {
    m.copied_value()
        .map_or_else(|| "N/A".to_string(), |v| format!("{v:.1}%"))
}

pub(super) fn fmt_metric_mhz(m: MetricValue<f64>) -> String {
    m.copied_value()
        .map_or_else(|| "N/A".to_string(), |v| format!("{v:.0} MHz"))
}

pub(super) fn fmt_metric_temp(m: MetricValue<f64>) -> String {
    m.copied_value()
        .map_or_else(|| "N/A".to_string(), |v| format!("{v:.1}°C"))
}

pub(super) fn fmt_metric_watts(m: MetricValue<f64>) -> String {
    m.copied_value()
        .map_or_else(|| "N/A".to_string(), |v| format!("{v:.2} W"))
}

pub(super) fn fmt_metric_rate(m: MetricValue<f64>) -> String {
    m.copied_value().map_or_else(
        || "N/A".to_string(),
        |v| {
            if !v.is_finite() || v <= 0.0 {
                "0 B/s".to_string()
            } else {
                #[allow(clippy::cast_possible_truncation, clippy::cast_sign_loss)]
                let clamped = v.min(u64::MAX as f64) as u64;
                format!("{}/s", format_bytes(clamped))
            }
        },
    )
}

pub(super) fn fmt_metric_ms(m: MetricValue<f64>) -> String {
    m.copied_value()
        .map_or_else(|| "N/A".to_string(), |v| format!("{v:.2} ms"))
}

pub(super) fn fmt_metric_f64(m: MetricValue<f64>) -> String {
    m.copied_value()
        .map_or_else(|| "N/A".to_string(), |v| format!("{v:.2}"))
}

pub(super) fn fmt_metric_u32(m: MetricValue<u32>) -> String {
    m.copied_value()
        .map_or_else(|| "N/A".to_string(), |v| v.to_string())
}

pub(super) fn fmt_metric_bool(m: MetricValue<bool>) -> String {
    m.copied_value()
        .map_or_else(|| format!("N/A({:?})", m.availability), |v| v.to_string())
}

pub(super) fn truncate(s: &str, max_chars: usize) -> String {
    if max_chars == 0 {
        return String::new();
    }
    if s.chars().count() <= max_chars {
        s.to_string()
    } else {
        let mut out: String = s.chars().take(max_chars.saturating_sub(1)).collect();
        out.push('…');
        out
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use ctrlshiftesc_core::MetricAvailability;

    #[test]
    fn format_bytes_covers_all_binary_unit_boundaries() {
        assert_eq!(format_bytes(0), "0 B");
        assert_eq!(format_bytes(1023), "1023 B");
        assert_eq!(format_bytes(1024), "1.0 KiB");
        assert_eq!(format_bytes(1024 * 1024), "1.0 MiB");
        assert_eq!(format_bytes(1024 * 1024 * 1024), "1.00 GiB");
        assert_eq!(format_bytes(1024_u64.pow(4)), "1.00 TiB");
    }

    #[test]
    fn truncate_handles_zero_one_exact_and_multibyte_utf8() {
        assert_eq!(truncate("hello", 0), "");
        assert_eq!(truncate("hello", 1), "…");
        assert_eq!(truncate("hello", 5), "hello");
        assert_eq!(truncate("hello!", 5), "hell…");
        assert_eq!(truncate("任务管理器监视器", 5), "任务管理…");
        assert_eq!(truncate("🔥✅🚀🎉", 3), "🔥✅…");
    }

    #[test]
    fn fmt_metric_rate_handles_unavailable_negative_and_non_finite() {
        assert_eq!(
            fmt_metric_rate(MetricValue::unavailable(MetricAvailability::Unsupported)),
            "N/A"
        );
        assert_eq!(fmt_metric_rate(MetricValue::available(f64::NAN)), "0 B/s");
        assert_eq!(
            fmt_metric_rate(MetricValue::available(f64::INFINITY)),
            "0 B/s"
        );
        assert_eq!(fmt_metric_rate(MetricValue::available(-42.0)), "0 B/s");
        assert_eq!(fmt_metric_rate(MetricValue::available(2048.0)), "2.0 KiB/s");
    }
}
