//! Deterministic, 100% synthetic [`SystemSnapshot`] generator for `.csesnap` fixtures.
//!
//! Contains ZERO host/personal process names, paths, usernames, or network addresses, making it
//! safe to commit directly to `tests/fixtures/` for reproducible cross-platform UI & FFI tests.

use ctrlshiftesc_domain::{
    ArchId, CoreTier, CpuCoreSnapshot, CpuSnapshot, DiskSnapshot, DiskType, GpuEngineSnapshot,
    GpuSnapshot, HostInfo, MemoryPressureLevel, MemorySnapshot, MetricAvailability, MetricValue,
    NetworkInterfaceType, NetworkOperState, NetworkSnapshot, PlatformCapabilities, PlatformId,
    PrivilegeLevel, ProcessIdentity, ProcessSnapshot, ProcessStatus, ProcessTier,
    SNAPSHOT_SCHEMA_VERSION, ServiceInfo, ServicesBackendKind, StartupAppInfo, SystemSnapshot,
    UserSessionInfo, normalize_cpu_pct,
};

const KIB: u64 = 1024;
const MIB: u64 = KIB * 1024;
const GIB: u64 = MIB * 1024;

/// Builds a rich, realistic, 100% deterministic synthetic workstation snapshot:
/// - 10 heterogeneous CPU cores (4 Performance + 6 Efficiency)
/// - Full memory breakdown (Active, Wired, Compressed, Cached, Purgeable, Swap)
/// - 2 storage devices (NVMe system SSD + external removable SSD)
/// - 3 network adapters (Wi-Fi, Ethernet, Loopback)
/// - 1 unified-memory GPU with 3D / Copy / VideoDecode / VideoEncode / Compute engines
/// - 120 processes distributed across Apps (30), Background (54), and System (36) tiers
/// - 8 startup applications, 2 user sessions, and 16 OS services
/// - Explicit non-Available metrics (`Unsupported`, `PermissionDenied`, `NotApplicable`)
#[must_use]
pub fn build_synthetic_desktop_snapshot() -> SystemSnapshot {
    let logical_cores = 10_u32;
    let total_mem = 32 * GIB;

    let capabilities = PlatformCapabilities {
        platform: PlatformId::MacOs,
        arch: ArchId::Aarch64,
        privilege_level: PrivilegeLevel::Standard,
        cpu_per_core: true,
        cpu_live_frequency: true,
        cpu_cache_info: true,
        cpu_temperature: true,
        cpu_power: true,
        memory_compressed: true,
        memory_pressure: true,
        memory_hardware_info: false,
        disk_iops_latency: true,
        gpu_utilization: true,
        gpu_engines: true,
        gpu_unified_memory: true,
        gpu_temperature: true,
        gpu_power: true,
        process_gpu: false,
        process_network: false,
        process_threads: true,
        process_handles: true,
        process_priority: true,
        process_affinity: false,
        process_suspend_resume: true,
        process_efficiency_mode: true,
        startup_apps: true,
        user_sessions: true,
        services_backend: ServicesBackendKind::MacOsLaunchd,
    };

    let host = HostInfo {
        hostname: "workstation-demo.local".to_string(),
        os_name: "SyntheticOS Desktop".to_string(),
        os_version: "15.4.0 (24E248)".to_string(),
        kernel_version: "24.4.0".to_string(),
        platform: PlatformId::MacOs,
        arch: ArchId::Aarch64,
        privilege_level: PrivilegeLevel::Standard,
        boot_time_unix_secs: 1_766_500_000,
        uptime_secs: 172_845,
        cpu_model: "Synthetic Silicon M-Series (10-Core)".to_string(),
        physical_core_count: 10,
        logical_core_count: logical_cores,
        total_memory_bytes: total_mem,
        is_virtual_machine: false,
        virtualization_enabled: MetricValue::available(true),
        container_runtime: None,
    };

    let core_usages = [42.5, 38.0, 29.4, 24.8, 18.2, 15.6, 12.1, 10.4, 8.7, 6.3];
    let cores: Vec<CpuCoreSnapshot> = core_usages
        .iter()
        .enumerate()
        .map(|(i, &usage)| {
            let is_perf = i < 4;
            let tier = if is_perf {
                CoreTier::Performance
            } else {
                CoreTier::Efficiency
            };
            let max_freq = if is_perf { 4_420.0 } else { 2_890.0 };
            let cur_freq = if is_perf {
                3_680.0 - (i as f64) * 95.0
            } else {
                2_150.0 - ((i - 4) as f64) * 70.0
            };
            CpuCoreSnapshot {
                index: i as u32,
                name: format!("CPU {i}"),
                tier,
                usage_pct: MetricValue::available(usage),
                scaled_usage_pct: MetricValue::available(
                    (usage * (cur_freq / max_freq)).min(100.0),
                ),
                frequency_mhz: MetricValue::available(cur_freq),
                max_frequency_mhz: MetricValue::available(max_freq),
            }
        })
        .collect();

    let cpu = CpuSnapshot {
        model_name: host.cpu_model.clone(),
        vendor_id: "SyntheticSilicon".to_string(),
        physical_cores: 10,
        logical_cores,
        sockets: 1,
        total_usage_pct: MetricValue::available(20.6),
        user_usage_pct: MetricValue::available(14.8),
        kernel_usage_pct: MetricValue::available(5.8),
        current_frequency_mhz: MetricValue::available(3_120.0),
        base_frequency_mhz: MetricValue::available(2_890.0),
        max_frequency_mhz: MetricValue::available(4_420.0),
        l1_cache_bytes: MetricValue::available(320 * KIB),
        l2_cache_bytes: MetricValue::available(20 * MIB),
        l3_cache_bytes: MetricValue::not_applicable(),
        temperature_celsius: MetricValue::available(48.5),
        power_watts: MetricValue::available(7.42),
        package_power_watts: MetricValue::available(11.85),
        system_power_watts: MetricValue::available(16.40),
        ane_power_watts: MetricValue::available(0.18),
        dram_power_watts: MetricValue::available(1.35),
        virtualization_enabled: MetricValue::available(true),
        process_count: 120,
        thread_count: MetricValue::available(1_428),
        handle_or_fd_count: MetricValue::available(18_940),
        uptime_secs: host.uptime_secs,
        load_avg_1m: MetricValue::available(2.14),
        load_avg_5m: MetricValue::available(1.92),
        load_avg_15m: MetricValue::available(1.67),
        cores,
    };

    let memory = MemorySnapshot {
        total_bytes: total_mem,
        used_bytes: 18_420 * MIB,
        available_bytes: 14_348 * MIB,
        free_bytes: 4_120 * MIB,
        active_bytes: MetricValue::available(10_860 * MIB),
        wired_bytes: MetricValue::available(3_940 * MIB),
        cached_bytes: MetricValue::available(8_420 * MIB),
        buffers_bytes: MetricValue::not_applicable(),
        compressed_bytes: MetricValue::available(3_620 * MIB),
        purgeable_bytes: MetricValue::available(1_280 * MIB),
        reclaimable_bytes: MetricValue::available(1_808 * MIB),
        committed_bytes: MetricValue::not_applicable(),
        commit_limit_bytes: MetricValue::not_applicable(),
        paged_pool_bytes: MetricValue::not_applicable(),
        non_paged_pool_bytes: MetricValue::not_applicable(),
        swap_total_bytes: 4 * GIB,
        swap_used_bytes: 512 * MIB,
        swap_used_pct: MetricValue::available(12.5),
        pressure_level: MemoryPressureLevel::Normal,
        pressure_pct: MetricValue::available(28.4),
        speed_mts: MetricValue::unsupported(),
        slots_used: MetricValue::not_applicable(),
        slots_total: MetricValue::not_applicable(),
        form_factor: MetricValue::available("Unified LPDDR5X".to_string()),
        memory_type: MetricValue::available("LPDDR5X".to_string()),
        cgroup_limit_bytes: MetricValue::not_applicable(),
    };

    let disks = vec![
        DiskSnapshot {
            id: "disk0".to_string(),
            name: "System NVMe".to_string(),
            model: "SYNTHETIC AP1024Z NVMe".to_string(),
            mount_points: vec!["/".to_string(), "/System/Volumes/Data".to_string()],
            file_system: "APFS".to_string(),
            disk_type: DiskType::NvmeSsd,
            is_system_disk: true,
            is_removable: false,
            total_bytes: 1_000 * GIB,
            available_bytes: 612 * GIB,
            formatted_bytes: MetricValue::available(1_000 * GIB),
            has_page_file: MetricValue::available(true),
            read_bytes_per_sec: MetricValue::available(48.5 * MIB as f64),
            write_bytes_per_sec: MetricValue::available(19.2 * MIB as f64),
            active_time_pct: MetricValue::available(6.4),
            read_iops: MetricValue::available(1_240.0),
            write_iops: MetricValue::available(580.0),
            avg_latency_ms: MetricValue::available(0.42),
            queue_depth: MetricValue::available(2.0),
        },
        DiskSnapshot {
            id: "disk4".to_string(),
            name: "Scratch USB4 SSD".to_string(),
            model: "SYNTHETIC PRO-NVMe-2T".to_string(),
            mount_points: vec!["/Volumes/Scratch".to_string()],
            file_system: "APFS".to_string(),
            disk_type: DiskType::Removable,
            is_system_disk: false,
            is_removable: true,
            total_bytes: 2_000 * GIB,
            available_bytes: 1_540 * GIB,
            formatted_bytes: MetricValue::available(2_000 * GIB),
            has_page_file: MetricValue::available(false),
            read_bytes_per_sec: MetricValue::available(2.4 * MIB as f64),
            write_bytes_per_sec: MetricValue::available(0.6 * MIB as f64),
            active_time_pct: MetricValue::available(0.8),
            read_iops: MetricValue::available(64.0),
            write_iops: MetricValue::available(18.0),
            avg_latency_ms: MetricValue::available(0.85),
            queue_depth: MetricValue::available(1.0),
        },
    ];

    let networks = vec![
        NetworkSnapshot {
            name: "en0".to_string(),
            description: "Wi-Fi 6E Adapter".to_string(),
            interface_type: NetworkInterfaceType::Wifi,
            oper_state: NetworkOperState::Up,
            mac_address: "02:00:00:10:20:30".to_string(),
            ipv4_addresses: vec!["192.0.2.42".to_string()],
            ipv6_addresses: vec!["2001:db8::42".to_string()],
            mtu: 1500,
            link_speed_rx_bps: MetricValue::available(1_200_000_000),
            link_speed_tx_bps: MetricValue::available(866_000_000),
            rx_bytes_per_sec: MetricValue::available(3.8 * MIB as f64),
            tx_bytes_per_sec: MetricValue::available(640.0 * KIB as f64),
            rx_total_bytes: 14_280 * MIB,
            tx_total_bytes: 3_120 * MIB,
            rx_packets_per_sec: MetricValue::available(2_940.0),
            tx_packets_per_sec: MetricValue::available(1_120.0),
            rx_errors: 0,
            tx_errors: 0,
        },
        NetworkSnapshot {
            name: "en1".to_string(),
            description: "Thunderbolt 10GbE Dock".to_string(),
            interface_type: NetworkInterfaceType::Ethernet,
            oper_state: NetworkOperState::Down,
            mac_address: "02:00:00:10:20:31".to_string(),
            ipv4_addresses: Vec::new(),
            ipv6_addresses: Vec::new(),
            mtu: 1500,
            link_speed_rx_bps: MetricValue::unavailable(MetricAvailability::NotApplicable),
            link_speed_tx_bps: MetricValue::unavailable(MetricAvailability::NotApplicable),
            rx_bytes_per_sec: MetricValue::available(0.0),
            tx_bytes_per_sec: MetricValue::available(0.0),
            rx_total_bytes: 0,
            tx_total_bytes: 0,
            rx_packets_per_sec: MetricValue::available(0.0),
            tx_packets_per_sec: MetricValue::available(0.0),
            rx_errors: 0,
            tx_errors: 0,
        },
        NetworkSnapshot {
            name: "lo0".to_string(),
            description: "Loopback Interface".to_string(),
            interface_type: NetworkInterfaceType::Loopback,
            oper_state: NetworkOperState::Up,
            mac_address: String::new(),
            ipv4_addresses: vec!["127.0.0.1".to_string()],
            ipv6_addresses: vec!["::1".to_string()],
            mtu: 16384,
            link_speed_rx_bps: MetricValue::not_applicable(),
            link_speed_tx_bps: MetricValue::not_applicable(),
            rx_bytes_per_sec: MetricValue::available(24.0 * KIB as f64),
            tx_bytes_per_sec: MetricValue::available(24.0 * KIB as f64),
            rx_total_bytes: 420 * MIB,
            tx_total_bytes: 420 * MIB,
            rx_packets_per_sec: MetricValue::available(140.0),
            tx_packets_per_sec: MetricValue::available(140.0),
            rx_errors: 0,
            tx_errors: 0,
        },
    ];

    let gpus = vec![GpuSnapshot {
        id: "gpu-0".to_string(),
        name: "Synthetic Integrated GPU (16-Core)".to_string(),
        vendor: "SyntheticSilicon".to_string(),
        driver_version: MetricValue::available("Metal 3.2".to_string()),
        driver_date: MetricValue::unsupported(),
        graphics_api: MetricValue::available("Metal".to_string()),
        pci_bus_id: MetricValue::not_applicable(),
        core_count: MetricValue::available(16),
        is_unified_memory: true,
        is_sleeping_d3: false,
        utilization_pct: MetricValue::available(18.5),
        scaled_utilization_pct: MetricValue::available(11.2),
        engine_3d_pct: MetricValue::available(14.2),
        engine_copy_pct: MetricValue::available(2.1),
        engine_video_decode_pct: MetricValue::available(6.5),
        engine_video_encode_pct: MetricValue::available(0.0),
        engine_compute_pct: MetricValue::available(4.8),
        engines: vec![
            GpuEngineSnapshot {
                name: "3D".to_string(),
                usage_pct: MetricValue::available(14.2),
            },
            GpuEngineSnapshot {
                name: "Copy".to_string(),
                usage_pct: MetricValue::available(2.1),
            },
            GpuEngineSnapshot {
                name: "Video Encode".to_string(),
                usage_pct: MetricValue::available(0.0),
            },
            GpuEngineSnapshot {
                name: "Video Decode".to_string(),
                usage_pct: MetricValue::available(6.5),
            },
            GpuEngineSnapshot {
                name: "Video Processing".to_string(),
                usage_pct: MetricValue::available(1.4),
            },
            GpuEngineSnapshot {
                name: "Compute".to_string(),
                usage_pct: MetricValue::available(4.8),
            },
        ],
        dedicated_memory_total_bytes: MetricValue::not_applicable(),
        dedicated_memory_used_bytes: MetricValue::not_applicable(),
        shared_memory_total_bytes: MetricValue::available(24 * GIB),
        shared_memory_used_bytes: MetricValue::available(2_640 * MIB),
        hardware_reserved_memory_bytes: MetricValue::not_applicable(),
        temperature_celsius: MetricValue::available(44.0),
        power_watts: MetricValue::available(2.85),
        core_clock_mhz: MetricValue::available(1_120.0),
        memory_clock_mhz: MetricValue::not_applicable(),
    }];

    let processes = build_synthetic_processes(logical_cores);

    let startup_apps = vec![
        StartupAppInfo {
            id: "org.demo.clipboard-helper".to_string(),
            name: "Clipboard Sync".to_string(),
            publisher: Some("Demo Labs".to_string()),
            command: "/Applications/ClipboardSync.app/Contents/MacOS/ClipboardSync --background"
                .to_string(),
            source: "LaunchAgent (User)".to_string(),
            enabled: true,
            can_toggle: true,
            impact: MetricValue::available("Low".to_string()),
        },
        StartupAppInfo {
            id: "org.demo.cloud-drive".to_string(),
            name: "Cloud Drive Sync".to_string(),
            publisher: Some("Demo Storage Inc.".to_string()),
            command: "/Applications/CloudDrive.app/Contents/MacOS/CloudDrive".to_string(),
            source: "LaunchAgent (User)".to_string(),
            enabled: true,
            can_toggle: true,
            impact: MetricValue::available("Medium".to_string()),
        },
        StartupAppInfo {
            id: "org.demo.code-indexer".to_string(),
            name: "Workspace Indexer".to_string(),
            publisher: Some("Demo DevTools".to_string()),
            command: "/usr/local/bin/workspace-indexer --watch".to_string(),
            source: "LaunchAgent (User)".to_string(),
            enabled: true,
            can_toggle: true,
            impact: MetricValue::available("High".to_string()),
        },
        StartupAppInfo {
            id: "org.demo.window-tiler".to_string(),
            name: "Window Tiler".to_string(),
            publisher: Some("Open Utility Collective".to_string()),
            command: "/Applications/WindowTiler.app/Contents/MacOS/WindowTiler".to_string(),
            source: "Login Items".to_string(),
            enabled: true,
            can_toggle: true,
            impact: MetricValue::available("Low".to_string()),
        },
        StartupAppInfo {
            id: "org.demo.music-helper".to_string(),
            name: "Media Key Bridge".to_string(),
            publisher: Some("Demo Audio".to_string()),
            command: "/Applications/MediaBridge.app/Contents/MacOS/MediaBridge".to_string(),
            source: "LaunchAgent (User)".to_string(),
            enabled: false,
            can_toggle: true,
            impact: MetricValue::available("None".to_string()),
        },
        StartupAppInfo {
            id: "org.demo.backup-agent".to_string(),
            name: "Snapshot Backup Agent".to_string(),
            publisher: Some("Demo Storage Inc.".to_string()),
            command: "/Library/Application Support/DemoBackup/backupd".to_string(),
            source: "LaunchDaemon (Global)".to_string(),
            enabled: true,
            can_toggle: false,
            impact: MetricValue::unsupported(),
        },
        StartupAppInfo {
            id: "org.demo.font-daemon".to_string(),
            name: "Typography Cache Helper".to_string(),
            publisher: None,
            command: "/usr/local/libexec/font-cache-helper".to_string(),
            source: "LaunchAgent (User)".to_string(),
            enabled: true,
            can_toggle: true,
            impact: MetricValue::available("Low".to_string()),
        },
        StartupAppInfo {
            id: "org.demo.telemetry-optout".to_string(),
            name: "Crash Reporter Bridge".to_string(),
            publisher: Some("Demo Labs".to_string()),
            command: "/Applications/CrashBridge.app/Contents/MacOS/CrashBridge".to_string(),
            source: "LaunchAgent (User)".to_string(),
            enabled: false,
            can_toggle: true,
            impact: MetricValue::available("None".to_string()),
        },
    ];

    let users = vec![
        UserSessionInfo {
            session_id: "console-501".to_string(),
            username: "demo_user".to_string(),
            domain_or_host: Some("workstation-demo.local".to_string()),
            uid: Some(501),
            tty_or_station: Some("console".to_string()),
            status: "Active".to_string(),
            process_count: 84,
            cpu_pct: MetricValue::available(16.9),
            memory_bytes: MetricValue::available(12_480 * MIB),
            disk_bytes_per_sec: MetricValue::available(42.0 * MIB as f64),
            network_bytes_per_sec: MetricValue::unsupported(),
        },
        UserSessionInfo {
            session_id: "system-0".to_string(),
            username: "root".to_string(),
            domain_or_host: Some("localhost".to_string()),
            uid: Some(0),
            tty_or_station: None,
            status: "System".to_string(),
            process_count: 36,
            cpu_pct: MetricValue::available(3.7),
            memory_bytes: MetricValue::available(5_940 * MIB),
            disk_bytes_per_sec: MetricValue::available(6.5 * MIB as f64),
            network_bytes_per_sec: MetricValue::unsupported(),
        },
    ];

    let services = build_synthetic_services();

    SystemSnapshot {
        schema_version: SNAPSHOT_SCHEMA_VERSION,
        sequence: 42,
        timestamp_unix_ms: 1_766_672_845_000,
        monotonic_ns: 172_845_000_000_000,
        elapsed_ms: 1000,
        gap_detected: false,
        capabilities,
        host,
        cpu,
        memory,
        disks,
        networks,
        gpus,
        processes,
        startup_apps,
        users,
        services,
    }
}

fn build_synthetic_processes(logical_cores: u32) -> Vec<ProcessSnapshot> {
    let mut procs = Vec::with_capacity(120);
    let base_start_ns = 1_766_500_000_000_000_000_u64;

    // 36 System tier processes (PIDs 1, 10..=44)
    let system_specs: [(&str, &str, f64, u64, u32); 6] = [
        ("launchd", "System Service Manager", 2.4, 48 * MIB, 12),
        ("kernel_task", "OS Kernel", 18.5, 1_120 * MIB, 184),
        ("WindowServer", "Display Compositor", 14.2, 640 * MIB, 28),
        ("mds_stores", "Metadata Search Indexer", 3.1, 210 * MIB, 14),
        ("coreaudiod", "System Audio Daemon", 1.8, 56 * MIB, 9),
        ("logd", "Unified Logging Daemon", 1.2, 74 * MIB, 11),
    ];

    for i in 0..36_u32 {
        let (name, display, raw_cpu, mem_bytes, threads) = if (i as usize) < system_specs.len() {
            let s = system_specs[i as usize];
            (s.0.to_string(), s.1.to_string(), s.2, s.3, s.4)
        } else {
            let idx = i - system_specs.len() as u32 + 1;
            (
                format!("sys_daemon_{idx:02}"),
                format!("System Daemon {idx:02}"),
                0.2 + f64::from(idx % 5) * 0.15,
                (18 + u64::from(idx % 9) * 8) * MIB,
                3 + (idx % 6),
            )
        };
        let pid = if i == 0 { 1 } else { 10 + i };
        let parent_pid = if i == 0 { None } else { Some(1) };

        procs.push(ProcessSnapshot {
            identity: ProcessIdentity::new(pid, base_start_ns + u64::from(i) * 10_000_000),
            parent_pid,
            name: name.clone(),
            display_name: display,
            group_key: name,
            exe_path: Some(format!("/usr/sbin/sys_{pid}")),
            command_line: Some(format!("/usr/sbin/sys_{pid} --daemon")),
            user: Some("root".to_string()),
            uid: Some(0),
            session_id: Some("system-0".to_string()),
            tier: ProcessTier::System,
            status: ProcessStatus::Sleeping,
            cpu_pct: MetricValue::available(normalize_cpu_pct(raw_cpu, logical_cores)),
            cpu_raw_pct: MetricValue::available(raw_cpu),
            cpu_time_ms: MetricValue::available(u64::from(1_200 + i * 350)),
            memory_working_bytes: MetricValue::available(mem_bytes),
            memory_rss_bytes: MetricValue::available(mem_bytes + 12 * MIB),
            memory_virtual_bytes: MetricValue::available(mem_bytes * 4),
            disk_read_bytes_per_sec: MetricValue::available(f64::from((i % 7) * 8) * KIB as f64),
            disk_write_bytes_per_sec: MetricValue::available(f64::from((i % 5) * 4) * KIB as f64),
            net_rx_bytes_per_sec: MetricValue::unsupported(),
            net_tx_bytes_per_sec: MetricValue::unsupported(),
            gpu_pct: MetricValue::unsupported(),
            gpu_memory_bytes: MetricValue::unsupported(),
            gpu_engine: MetricValue::unsupported(),
            thread_count: MetricValue::available(threads),
            handle_or_fd_count: MetricValue::available(40 + i * 3),
            priority_raw: MetricValue::available(0),
            efficiency_mode: MetricValue::available(false),
            is_elevated: MetricValue::available(true),
            uac_virtualization: MetricValue::available(0),
            arch: ArchId::Aarch64,
            publisher: Some("SyntheticOS".to_string()),
            energy_watts: MetricValue::not_applicable(),
        });
    }

    // 30 App tier processes grouped across 6 desktop applications (PIDs 1000..1030)
    let app_groups: [(&str, &str, &str, u32, f64, u64); 6] = [
        (
            "WebBrowser.app",
            "Demo Web Browser",
            "Demo Web Foundation",
            8,
            6.5,
            280 * MIB,
        ),
        (
            "CodeStudio.app",
            "Demo Code Studio",
            "Demo DevTools",
            7,
            8.2,
            340 * MIB,
        ),
        (
            "TerminalPro.app",
            "Demo Terminal",
            "Open Utility Collective",
            4,
            1.4,
            92 * MIB,
        ),
        (
            "DesignCanvas.app",
            "Demo Design Canvas",
            "Demo Creative Labs",
            4,
            5.1,
            420 * MIB,
        ),
        (
            "NotesVault.app",
            "Demo Notes",
            "Demo Productivity",
            4,
            0.9,
            110 * MIB,
        ),
        (
            "CtrlShiftEsc.app",
            "CtrlShiftEsc",
            "CtrlShiftEsc Contributors",
            3,
            0.7,
            78 * MIB,
        ),
    ];

    let mut app_pid = 1000_u32;
    for (group_key, display, publisher, count, base_cpu, base_mem) in app_groups {
        let root_pid = app_pid;
        for member in 0..count {
            let pid = app_pid;
            app_pid += 1;
            let is_main = member == 0;
            let raw_cpu = if is_main {
                base_cpu
            } else {
                base_cpu * 0.45 / f64::from(member)
            };
            let mem_bytes = if is_main {
                base_mem
            } else {
                base_mem / 2 + u64::from(member) * 24 * MIB
            };
            let proc_name = if is_main {
                group_key.trim_end_matches(".app").to_string()
            } else {
                format!("{} Helper ({member})", group_key.trim_end_matches(".app"))
            };

            procs.push(ProcessSnapshot {
                identity: ProcessIdentity::new(pid, base_start_ns + u64::from(pid) * 1_000_000),
                parent_pid: Some(if is_main { 1 } else { root_pid }),
                name: proc_name.clone(),
                display_name: display.to_string(),
                group_key: group_key.to_string(),
                exe_path: Some(format!(
                    "/Applications/{group_key}/Contents/MacOS/{proc_name}"
                )),
                command_line: Some(format!(
                    "/Applications/{group_key}/Contents/MacOS/{proc_name} --type={}",
                    if is_main { "browser" } else { "renderer" }
                )),
                user: Some("demo_user".to_string()),
                uid: Some(501),
                session_id: Some("console-501".to_string()),
                tier: ProcessTier::App,
                status: if is_main {
                    ProcessStatus::Running
                } else {
                    ProcessStatus::Sleeping
                },
                cpu_pct: MetricValue::available(normalize_cpu_pct(raw_cpu, logical_cores)),
                cpu_raw_pct: MetricValue::available(raw_cpu),
                cpu_time_ms: MetricValue::available(u64::from(4_500 + pid * 12)),
                memory_working_bytes: MetricValue::available(mem_bytes),
                memory_rss_bytes: MetricValue::available(mem_bytes + 32 * MIB),
                memory_virtual_bytes: MetricValue::available(mem_bytes * 6),
                disk_read_bytes_per_sec: MetricValue::available(
                    if is_main { 1_250.0 } else { 180.0 } * KIB as f64,
                ),
                disk_write_bytes_per_sec: MetricValue::available(
                    if is_main { 420.0 } else { 64.0 } * KIB as f64,
                ),
                net_rx_bytes_per_sec: MetricValue::unsupported(),
                net_tx_bytes_per_sec: MetricValue::unsupported(),
                gpu_pct: MetricValue::unsupported(),
                gpu_memory_bytes: MetricValue::unsupported(),
                gpu_engine: MetricValue::unsupported(),
                thread_count: MetricValue::available(if is_main { 24 } else { 8 + member }),
                handle_or_fd_count: MetricValue::available(if is_main {
                    312
                } else {
                    96 + member * 8
                }),
                priority_raw: MetricValue::available(0),
                efficiency_mode: MetricValue::available(member >= 3),
                is_elevated: MetricValue::available(false),
                uac_virtualization: MetricValue::available(1),
                arch: ArchId::Aarch64,
                publisher: Some(publisher.to_string()),
                energy_watts: MetricValue::not_applicable(),
            });
        }
    }

    // 54 Background tier processes (PIDs 2000..2054)
    for i in 0..54_u32 {
        let pid = 2000 + i;
        let bucket = i % 9;
        let group_key = match bucket {
            0 => "workspace-indexer",
            1 => "cloud-sync-agent",
            2 => "language-server",
            3 => "git-credential-helper",
            4 => "shell-session",
            5 => "audio-bridge",
            6 => "build-worker",
            7 => "notification-relay",
            _ => "telemetry-collector",
        };
        let raw_cpu = 0.1 + f64::from(i % 11) * 0.35;
        let mem_bytes = (22 + u64::from(i % 13) * 18) * MIB;
        let is_eco = i % 4 == 0;

        procs.push(ProcessSnapshot {
            identity: ProcessIdentity::new(pid, base_start_ns + u64::from(pid) * 1_000_000),
            parent_pid: Some(if i % 3 == 0 { 1 } else { 1008 }),
            name: format!("{group_key}-{:02}", i / 9 + 1),
            display_name: format!("{group_key} worker"),
            group_key: group_key.to_string(),
            exe_path: Some(format!("/usr/local/bin/{group_key}")),
            command_line: Some(format!("/usr/local/bin/{group_key} --worker-id={i}")),
            user: Some("demo_user".to_string()),
            uid: Some(501),
            session_id: Some("console-501".to_string()),
            tier: ProcessTier::Background,
            status: if i % 15 == 0 {
                ProcessStatus::Idle
            } else {
                ProcessStatus::Sleeping
            },
            cpu_pct: MetricValue::available(normalize_cpu_pct(raw_cpu, logical_cores)),
            cpu_raw_pct: MetricValue::available(raw_cpu),
            cpu_time_ms: MetricValue::available(u64::from(1_200 + i * 350)),
            memory_working_bytes: MetricValue::available(mem_bytes),
            memory_rss_bytes: MetricValue::available(mem_bytes + 6 * MIB),
            memory_virtual_bytes: MetricValue::available(mem_bytes * 3),
            disk_read_bytes_per_sec: MetricValue::available(f64::from((i % 6) * 24) * KIB as f64),
            disk_write_bytes_per_sec: MetricValue::available(f64::from((i % 4) * 16) * KIB as f64),
            net_rx_bytes_per_sec: MetricValue::unsupported(),
            net_tx_bytes_per_sec: MetricValue::unsupported(),
            gpu_pct: MetricValue::unsupported(),
            gpu_memory_bytes: MetricValue::unsupported(),
            gpu_engine: MetricValue::unsupported(),
            thread_count: MetricValue::available(2 + (i % 8)),
            handle_or_fd_count: MetricValue::available(24 + (i % 12) * 5),
            priority_raw: MetricValue::available(if is_eco { 10 } else { 0 }),
            efficiency_mode: MetricValue::available(is_eco),
            is_elevated: MetricValue::available(false),
            uac_virtualization: MetricValue::available(1),
            arch: ArchId::Aarch64,
            publisher: None,
            energy_watts: MetricValue::not_applicable(),
        });
    }

    debug_assert_eq!(procs.len(), 120);
    procs
}

fn build_synthetic_services() -> Vec<ServiceInfo> {
    struct ServiceSpec {
        name: &'static str,
        display: &'static str,
        pid: Option<u32>,
        status: &'static str,
        startup_type: &'static str,
        domain: &'static str,
        is_ro: bool,
    }

    let entries = [
        ServiceSpec {
            name: "com.synthetic.windowserver",
            display: "Display Compositor Service",
            pid: Some(12),
            status: "Running",
            startup_type: "SystemDaemon",
            domain: "system",
            is_ro: true,
        },
        ServiceSpec {
            name: "com.synthetic.coreaudiod",
            display: "Core Audio Service",
            pid: Some(14),
            status: "Running",
            startup_type: "SystemDaemon",
            domain: "system",
            is_ro: true,
        },
        ServiceSpec {
            name: "com.synthetic.logd",
            display: "Unified Log Service",
            pid: Some(15),
            status: "Running",
            startup_type: "SystemDaemon",
            domain: "system",
            is_ro: true,
        },
        ServiceSpec {
            name: "com.synthetic.mds",
            display: "Metadata Search Daemon",
            pid: Some(13),
            status: "Running",
            startup_type: "SystemDaemon",
            domain: "system",
            is_ro: true,
        },
        ServiceSpec {
            name: "com.synthetic.networkd",
            display: "Network Configuration Service",
            pid: Some(22),
            status: "Running",
            startup_type: "SystemDaemon",
            domain: "system",
            is_ro: true,
        },
        ServiceSpec {
            name: "com.synthetic.powerd",
            display: "Power Management Service",
            pid: Some(23),
            status: "Running",
            startup_type: "SystemDaemon",
            domain: "system",
            is_ro: true,
        },
        ServiceSpec {
            name: "com.synthetic.securityd",
            display: "Keychain & Trust Service",
            pid: Some(24),
            status: "Running",
            startup_type: "SystemDaemon",
            domain: "system",
            is_ro: true,
        },
        ServiceSpec {
            name: "com.synthetic.timed",
            display: "Network Time Sync",
            pid: Some(25),
            status: "Running",
            startup_type: "SystemDaemon",
            domain: "system",
            is_ro: true,
        },
        ServiceSpec {
            name: "org.demo.clipboard-helper",
            display: "Clipboard Sync Agent",
            pid: Some(2005),
            status: "Running",
            startup_type: "UserAgent",
            domain: "gui/501",
            is_ro: false,
        },
        ServiceSpec {
            name: "org.demo.cloud-drive",
            display: "Cloud Drive Sync Agent",
            pid: Some(2001),
            status: "Running",
            startup_type: "UserAgent",
            domain: "gui/501",
            is_ro: false,
        },
        ServiceSpec {
            name: "org.demo.code-indexer",
            display: "Workspace Code Indexer",
            pid: Some(2000),
            status: "Running",
            startup_type: "UserAgent",
            domain: "gui/501",
            is_ro: false,
        },
        ServiceSpec {
            name: "org.demo.window-tiler",
            display: "Window Tiler Helper",
            pid: Some(2007),
            status: "Running",
            startup_type: "UserAgent",
            domain: "gui/501",
            is_ro: false,
        },
        ServiceSpec {
            name: "org.demo.font-daemon",
            display: "Typography Cache Helper",
            pid: Some(2012),
            status: "Running",
            startup_type: "UserAgent",
            domain: "gui/501",
            is_ro: false,
        },
        ServiceSpec {
            name: "org.demo.music-helper",
            display: "Media Key Bridge",
            pid: None,
            status: "Stopped",
            startup_type: "UserAgent",
            domain: "gui/501",
            is_ro: false,
        },
        ServiceSpec {
            name: "org.demo.crash-bridge",
            display: "Crash Reporter Bridge",
            pid: None,
            status: "Stopped",
            startup_type: "UserAgent",
            domain: "gui/501",
            is_ro: false,
        },
        ServiceSpec {
            name: "org.demo.backup-agent",
            display: "Snapshot Backup Daemon",
            pid: Some(2033),
            status: "Running",
            startup_type: "GlobalDaemon",
            domain: "system",
            is_ro: true,
        },
    ];

    entries
        .into_iter()
        .map(|s| ServiceInfo {
            name: s.name.to_string(),
            display_name: s.display.to_string(),
            description: Some(format!("Synthetic fixture entry for {}", s.display)),
            pid: s.pid,
            status: s.status.to_string(),
            startup_type: s.startup_type.to_string(),
            domain: s.domain.to_string(),
            is_read_only: s.is_ro,
            can_start: !s.is_ro && s.pid.is_none(),
            can_stop: !s.is_ro && s.pid.is_some(),
            can_restart: !s.is_ro,
            group: Some(s.domain.to_string()),
        })
        .collect()
}
