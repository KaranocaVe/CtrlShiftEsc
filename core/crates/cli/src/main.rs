use std::fs;
use std::path::PathBuf;
use std::thread;
use std::time::{Duration, Instant};

use clap::{Parser, Subcommand, ValueEnum};
use ctrlshiftesc_core::{MetricValue, SamplingMask, group_processes_by_tier};
use ctrlshiftesc_ffi::{build_synthetic_desktop_snapshot, encode_snapshot};
use ctrlshiftesc_platform::create_default_engine;

#[derive(Debug, Parser)]
#[command(
    name = "cse-cli",
    version,
    about = "CtrlShiftEsc native telemetry inspection and benchmark CLI"
)]
struct Cli {
    #[command(subcommand)]
    command: Commands,
}

#[derive(Debug, Clone, Copy, ValueEnum)]
enum ProcessSort {
    Cpu,
    Mem,
}

#[derive(Debug, Subcommand)]
enum Commands {
    /// Print runtime platform capability matrix.
    Capabilities {
        #[arg(long)]
        json: bool,
    },
    /// Print static host & hardware information.
    Info {
        #[arg(long)]
        json: bool,
    },
    /// Capture a live telemetry snapshot (performs warmup + delta tick).
    Snapshot {
        #[arg(long)]
        json: bool,
        #[arg(long, default_value_t = 10)]
        top: usize,
        #[arg(long, default_value_t = 300)]
        warmup_ms: u64,
        /// Export the captured live snapshot as a `.csesnap` flat binary arena file.
        #[arg(long)]
        export_arena: Option<PathBuf>,
        /// Export a deterministic, 100% synthetic `.csesnap` fixture (zero personal/host data).
        #[arg(long)]
        export_synthetic_fixture: Option<PathBuf>,
    },
    /// List live processes sorted by CPU or memory.
    Processes {
        #[arg(long, value_enum, default_value_t = ProcessSort::Cpu)]
        sort: ProcessSort,
        #[arg(long, default_value_t = 20)]
        top: usize,
        #[arg(long)]
        json: bool,
        #[arg(long)]
        details: bool,
    },
    /// List OS services / launchd jobs / systemd units.
    Services {
        #[arg(long)]
        json: bool,
        #[arg(long, default_value_t = 30)]
        limit: usize,
    },
    /// List startup / login applications.
    Startup {
        #[arg(long)]
        json: bool,
    },
    /// List active logged-in user sessions and resource rollups.
    Users {
        #[arg(long)]
        json: bool,
    },
    /// Benchmark full-snapshot collection latency over N iterations.
    Bench {
        #[arg(long, default_value_t = 10)]
        iterations: usize,
        #[arg(long, default_value_t = 100)]
        interval_ms: u64,
        #[arg(long)]
        json: bool,
    },
}

fn main() {
    if let Err(err) = run() {
        eprintln!("error: {err}");
        std::process::exit(1);
    }
}

fn run() -> Result<(), Box<dyn std::error::Error>> {
    let cli = Cli::parse();
    let mut engine = create_default_engine()?;

    match cli.command {
        Commands::Capabilities { json } => {
            let caps = engine.capabilities();
            if json {
                println!("{}", serde_json::to_string_pretty(&caps)?);
            } else {
                println!(
                    "Platform: {:?} ({:?}) | Privilege: {:?} | Services: {:?}",
                    caps.platform, caps.arch, caps.privilege_level, caps.services_backend
                );
                println!(
                    "CPU:      per_core={} live_freq={} cache={} temp={} power={}",
                    caps.cpu_per_core,
                    caps.cpu_live_frequency,
                    caps.cpu_cache_info,
                    caps.cpu_temperature,
                    caps.cpu_power
                );
                println!(
                    "Memory:   compressed={} pressure={} hw_info={}",
                    caps.memory_compressed, caps.memory_pressure, caps.memory_hardware_info
                );
                println!("Disk:     iops_latency={}", caps.disk_iops_latency);
                println!(
                    "GPU:      util={} engines={} unified_mem={} temp={} power={}",
                    caps.gpu_utilization,
                    caps.gpu_engines,
                    caps.gpu_unified_memory,
                    caps.gpu_temperature,
                    caps.gpu_power
                );
                println!(
                    "Process:  gpu={} net={} threads={} handles={} prio={} affinity={} suspend={} eco={}",
                    caps.process_gpu,
                    caps.process_network,
                    caps.process_threads,
                    caps.process_handles,
                    caps.process_priority,
                    caps.process_affinity,
                    caps.process_suspend_resume,
                    caps.process_efficiency_mode
                );
                println!(
                    "Tabs:     startup_apps={} user_sessions={}",
                    caps.startup_apps, caps.user_sessions
                );
            }
        }
        Commands::Info { json } => {
            let info = engine.host_info()?;
            if json {
                println!("{}", serde_json::to_string_pretty(&info)?);
            } else {
                println!("Hostname:       {}", info.hostname);
                println!("OS:             {} ({})", info.os_name, info.os_version);
                println!("Kernel:         {}", info.kernel_version);
                println!(
                    "Platform/Arch:  {:?} / {:?} ({:?})",
                    info.platform, info.arch, info.privilege_level
                );
                println!(
                    "CPU:            {} ({}P / {}L cores)",
                    info.cpu_model, info.physical_core_count, info.logical_core_count
                );
                println!("Memory:         {}", format_bytes(info.total_memory_bytes));
                println!(
                    "Uptime:         {}s (boot unix: {})",
                    info.uptime_secs, info.boot_time_unix_secs
                );
                println!(
                    "VM / Virt:      is_vm={} | virt_enabled={}",
                    info.is_virtual_machine,
                    fmt_metric_bool(info.virtualization_enabled)
                );
                if let Some(rt) = &info.container_runtime {
                    println!("Container:      {rt}");
                }
            }
        }
        Commands::Snapshot {
            json,
            top,
            warmup_ms,
            export_arena,
            export_synthetic_fixture,
        } => {
            if let Some(fixture_path) = export_synthetic_fixture {
                let synthetic = build_synthetic_desktop_snapshot();
                let bytes = encode_snapshot(&synthetic)?;
                if let Some(parent) = fixture_path.parent()
                    && !parent.as_os_str().is_empty()
                {
                    fs::create_dir_all(parent)?;
                }
                fs::write(&fixture_path, &bytes)?;
                println!(
                    "Exported synthetic .csesnap fixture to {} ({} bytes, {} processes, {} CPU cores)",
                    fixture_path.display(),
                    bytes.len(),
                    synthetic.processes.len(),
                    synthetic.cpu.cores.len()
                );
                if export_arena.is_none() && !json {
                    return Ok(());
                }
            }

            let mask = SamplingMask::ALL;

            // Warmup sample establishes monotonic baseline counters.
            let _ = engine.sample(mask)?;
            thread::sleep(Duration::from_millis(warmup_ms.max(50)));
            let snap = engine.sample(mask)?;

            if let Some(arena_path) = export_arena {
                let bytes = encode_snapshot(&snap)?;
                if let Some(parent) = arena_path.parent()
                    && !parent.as_os_str().is_empty()
                {
                    fs::create_dir_all(parent)?;
                }
                fs::write(&arena_path, &bytes)?;
                eprintln!(
                    "Exported live .csesnap arena to {} ({} bytes)",
                    arena_path.display(),
                    bytes.len()
                );
            }

            if json {
                println!("{}", serde_json::to_string_pretty(&snap)?);
            } else {
                print_snapshot_human(&snap, top);
            }
        }
        Commands::Processes {
            sort,
            top,
            json,
            details,
        } => {
            let mut mask = SamplingMask::SYSTEM_SUMMARY | SamplingMask::PROCESSES;
            if details {
                mask |= SamplingMask::PROCESS_DETAILS;
            }
            let _ = engine.sample(mask)?;
            thread::sleep(Duration::from_millis(250));
            let mut snap = engine.sample(mask)?;

            match sort {
                ProcessSort::Cpu => snap.processes.sort_by(|a, b| {
                    let av = a.cpu_pct.copied_value().unwrap_or(-1.0);
                    let bv = b.cpu_pct.copied_value().unwrap_or(-1.0);
                    bv.total_cmp(&av)
                }),
                ProcessSort::Mem => snap.processes.sort_by(|a, b| {
                    let av = a.memory_working_bytes.copied_value().unwrap_or(0);
                    let bv = b.memory_working_bytes.copied_value().unwrap_or(0);
                    bv.cmp(&av)
                }),
            }

            if json {
                let slice = &snap.processes[..snap.processes.len().min(top)];
                println!("{}", serde_json::to_string_pretty(slice)?);
            } else {
                println!(
                    "Processes: {} total (showing top {} by {:?})",
                    snap.processes.len(),
                    top.min(snap.processes.len()),
                    sort
                );
                println!(
                    "{:>7} {:<10} {:>6} {:>10} {:>7} {:>10} {:<24} NAME",
                    "PID", "TIER", "CPU%", "MEMORY", "THR", "DISK R+W", "GROUP"
                );
                for p in snap.processes.iter().take(top) {
                    let disk_rw = match (
                        p.disk_read_bytes_per_sec.copied_value(),
                        p.disk_write_bytes_per_sec.copied_value(),
                    ) {
                        (Some(r), Some(w)) => format!("{}/s", format_bytes((r + w) as u64)),
                        _ => "N/A".to_string(),
                    };
                    println!(
                        "{:>7} {:<10} {:>6} {:>10} {:>7} {:>10} {:<24} {}",
                        p.identity.pid,
                        format!("{:?}", p.tier),
                        fmt_metric_pct(p.cpu_pct),
                        fmt_metric_bytes(p.memory_working_bytes),
                        fmt_metric_u32(p.thread_count),
                        disk_rw,
                        truncate(&p.group_key, 24),
                        p.name
                    );
                }
            }
        }
        Commands::Services { json, limit } => {
            let snap = engine.sample(SamplingMask::SERVICES)?;
            if json {
                println!("{}", serde_json::to_string_pretty(&snap.services)?);
            } else {
                println!(
                    "Services backend: {:?} | {} total (showing up to {})",
                    snap.capabilities.services_backend,
                    snap.services.len(),
                    limit
                );
                println!(
                    "{:>7} {:<12} {:<26} {:<4} NAME",
                    "PID", "STATUS", "TYPE", "RO"
                );
                for s in snap.services.iter().take(limit) {
                    println!(
                        "{:>7} {:<12} {:<26} {:<4} {}",
                        s.pid.map_or_else(|| "-".to_string(), |p| p.to_string()),
                        truncate(&s.status, 12),
                        truncate(&s.startup_type, 26),
                        if s.is_read_only { "yes" } else { "no" },
                        s.name
                    );
                }
            }
        }
        Commands::Startup { json } => {
            let snap = engine.sample(SamplingMask::STARTUP_APPS)?;
            if json {
                println!("{}", serde_json::to_string_pretty(&snap.startup_apps)?);
            } else {
                println!("Startup Apps: {} found", snap.startup_apps.len());
                println!("{:<8} {:<20} {:<24} COMMAND", "ENABLED", "SOURCE", "NAME");
                for app in &snap.startup_apps {
                    println!(
                        "{:<8} {:<20} {:<24} {}",
                        if app.enabled { "yes" } else { "no" },
                        truncate(&app.source, 20),
                        truncate(&app.name, 24),
                        truncate(&app.command, 64)
                    );
                }
            }
        }
        Commands::Users { json } => {
            let mask = SamplingMask::SYSTEM_SUMMARY | SamplingMask::USERS;
            let _ = engine.sample(mask)?;
            thread::sleep(Duration::from_millis(200));
            let snap = engine.sample(mask)?;
            if json {
                println!("{}", serde_json::to_string_pretty(&snap.users)?);
            } else {
                println!("Active User Sessions: {}", snap.users.len());
                println!(
                    "{:<16} {:<10} {:<10} {:>6} {:>7} {:>10}",
                    "USER", "SESSION", "STATUS", "PROCS", "CPU%", "MEMORY"
                );
                for u in &snap.users {
                    println!(
                        "{:<16} {:<10} {:<10} {:>6} {:>7} {:>10}",
                        truncate(&u.username, 16),
                        truncate(&u.session_id, 10),
                        truncate(&u.status, 10),
                        u.process_count,
                        fmt_metric_pct(u.cpu_pct),
                        fmt_metric_bytes(u.memory_bytes)
                    );
                }
            }
        }
        Commands::Bench {
            iterations,
            interval_ms,
            json,
        } => {
            let iters = iterations.max(1);
            let mask = SamplingMask::SYSTEM_SUMMARY
                | SamplingMask::CPU_CORES
                | SamplingMask::MEMORY
                | SamplingMask::DISKS
                | SamplingMask::NETWORKS
                | SamplingMask::GPUS
                | SamplingMask::PROCESSES;

            // Warmup pass.
            let _ = engine.sample(mask)?;

            let mut durations_ms = Vec::with_capacity(iters);
            let mut last_proc_count = 0_usize;
            for i in 0..iters {
                if i > 0 && interval_ms > 0 {
                    thread::sleep(Duration::from_millis(interval_ms));
                }
                let start = Instant::now();
                let snap = engine.sample(mask)?;
                let elapsed_ms = start.elapsed().as_secs_f64() * 1000.0;
                durations_ms.push(elapsed_ms);
                last_proc_count = snap.processes.len();
            }

            durations_ms.sort_by(f64::total_cmp);
            let min = durations_ms.first().copied().unwrap_or(0.0);
            let max = durations_ms.last().copied().unwrap_or(0.0);
            let mean = durations_ms.iter().sum::<f64>() / (durations_ms.len() as f64);
            let median = durations_ms[durations_ms.len() / 2];
            let p95_idx = ((durations_ms.len() as f64 * 0.95).ceil() as usize)
                .saturating_sub(1)
                .min(durations_ms.len() - 1);
            let p95 = durations_ms[p95_idx];

            if json {
                let report = serde_json::json!({
                    "iterations": iters,
                    "processes_sampled": last_proc_count,
                    "min_ms": min,
                    "median_ms": median,
                    "mean_ms": mean,
                    "p95_ms": p95,
                    "max_ms": max,
                    "samples_ms": durations_ms,
                });
                println!("{}", serde_json::to_string_pretty(&report)?);
            } else {
                println!("Benchmark ({iters} iterations, {last_proc_count} processes/tick):");
                println!(
                    "  min={min:.2} ms | median={median:.2} ms | mean={mean:.2} ms | p95={p95:.2} ms | max={max:.2} ms"
                );
            }
        }
    }

    Ok(())
}

fn print_snapshot_human(snap: &ctrlshiftesc_core::SystemSnapshot, top: usize) {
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
        .filter(|p| p.tier == ctrlshiftesc_core::ProcessTier::App)
        .count();
    let bg_cnt = snap
        .processes
        .iter()
        .filter(|p| p.tier == ctrlshiftesc_core::ProcessTier::Background)
        .count();
    let sys_cnt = snap
        .processes
        .iter()
        .filter(|p| p.tier == ctrlshiftesc_core::ProcessTier::System)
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

fn format_bytes(bytes: u64) -> String {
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

fn fmt_metric_bytes(m: MetricValue<u64>) -> String {
    m.copied_value()
        .map_or_else(|| format!("N/A({:?})", m.availability), format_bytes)
}

fn fmt_metric_pct(m: MetricValue<f64>) -> String {
    m.copied_value()
        .map_or_else(|| "N/A".to_string(), |v| format!("{v:.1}%"))
}

fn fmt_metric_mhz(m: MetricValue<f64>) -> String {
    m.copied_value()
        .map_or_else(|| "N/A".to_string(), |v| format!("{v:.0} MHz"))
}

fn fmt_metric_temp(m: MetricValue<f64>) -> String {
    m.copied_value()
        .map_or_else(|| "N/A".to_string(), |v| format!("{v:.1}°C"))
}

fn fmt_metric_watts(m: MetricValue<f64>) -> String {
    m.copied_value()
        .map_or_else(|| "N/A".to_string(), |v| format!("{v:.2} W"))
}

fn fmt_metric_rate(m: MetricValue<f64>) -> String {
    m.copied_value().map_or_else(
        || "N/A".to_string(),
        |v| format!("{}/s", format_bytes(v as u64)),
    )
}

fn fmt_metric_ms(m: MetricValue<f64>) -> String {
    m.copied_value()
        .map_or_else(|| "N/A".to_string(), |v| format!("{v:.2} ms"))
}

fn fmt_metric_f64(m: MetricValue<f64>) -> String {
    m.copied_value()
        .map_or_else(|| "N/A".to_string(), |v| format!("{v:.2}"))
}

fn fmt_metric_u32(m: MetricValue<u32>) -> String {
    m.copied_value()
        .map_or_else(|| "N/A".to_string(), |v| v.to_string())
}

fn fmt_metric_bool(m: MetricValue<bool>) -> String {
    m.copied_value()
        .map_or_else(|| format!("N/A({:?})", m.availability), |v| v.to_string())
}

fn truncate(s: &str, max_chars: usize) -> String {
    if s.chars().count() <= max_chars {
        s.to_string()
    } else {
        let mut out: String = s.chars().take(max_chars.saturating_sub(1)).collect();
        out.push('…');
        out
    }
}
