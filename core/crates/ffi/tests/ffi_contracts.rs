#![allow(clippy::undocumented_unsafe_blocks)]

use std::mem::size_of;
use std::ptr;
use std::slice;
use std::sync::Arc;
use std::thread;

use ctrlshiftesc_core::abi::{
    CSE_ABI_VERSION, CSE_DISK_FLAG_HAS_PAGE_FILE, CSE_DISK_FLAG_HAS_PAGE_FILE_AVAIL,
    CSE_DISK_FLAG_IS_REMOVABLE, CSE_DISK_FLAG_IS_SYSTEM, CSE_GPU_FLAG_IS_SLEEPING_D3,
    CSE_GPU_FLAG_IS_UNIFIED_MEMORY, CSE_PROC_FLAG_EFFICIENCY_MODE, CSE_PROC_FLAG_HAS_PARENT_PID,
    CSE_PROC_FLAG_HAS_UID, CSE_PROC_FLAG_IS_ELEVATED, CSE_PROC_FLAG_UAC_VIRT_AVAIL,
    CSE_PROC_FLAG_UAC_VIRT_MASK, CSE_PROC_FLAG_UAC_VIRT_SHIFT, CSE_SNAPSHOT_MAGIC,
    CSE_STR_NONE_OFFSET, CseCollector, CseCpuCoreRow, CseDiskRow, CseGpuRow, CseNetworkRow,
    CsePlatformCapabilities, CseProcessAction, CseProcessRow, CseServiceAction, CseServiceRow,
    CseSliceDesc, CseSnapshotBuffer, CseSnapshotHeader, CseStartupAction, CseStartupAppRow,
    CseStatus, CseStrRef, CseSystemSummary, CseUserSessionRow,
};
use ctrlshiftesc_core::arena::encode_snapshot;
use ctrlshiftesc_core::{
    build_synthetic_desktop_snapshot, cse_abi_version, cse_collector_capabilities,
    cse_collector_create, cse_collector_destroy, cse_collector_sample, cse_last_error,
    cse_process_action, cse_service_action, cse_snapshot_free, cse_startup_action,
};
use ctrlshiftesc_domain::{
    ArchId, CoreTier, CpuCoreSnapshot, CpuSnapshot, DiskSnapshot, DiskType, GpuEngineSnapshot,
    GpuSnapshot, HostInfo, MemoryPressureLevel, MemorySnapshot, MetricAvailability, MetricValue,
    NetworkInterfaceType, NetworkOperState, NetworkSnapshot, PlatformCapabilities, PlatformId,
    PrivilegeLevel, ProcessIdentity, ProcessSnapshot, ProcessStatus, ProcessTier, SamplingMask,
    ServiceInfo, ServicesBackendKind, StartupAppInfo, SystemSnapshot, UserSessionInfo,
};

fn read_struct<T: Copy>(arena: &[u8], offset: usize) -> T {
    assert!(offset + size_of::<T>() <= arena.len());
    unsafe { ptr::read_unaligned(arena.as_ptr().add(offset).cast::<T>()) }
}

fn read_section_rows<T: Copy>(arena: &[u8], desc: CseSliceDesc) -> Vec<T> {
    if desc.count == 0 {
        return Vec::new();
    }
    assert_eq!(desc.stride as usize, size_of::<T>());
    assert_eq!(desc.offset % 8, 0);
    let mut rows = Vec::with_capacity(desc.count as usize);
    for i in 0..desc.count as usize {
        rows.push(read_struct::<T>(
            arena,
            desc.offset as usize + i * desc.stride as usize,
        ));
    }
    rows
}

fn read_str(arena: &[u8], pool: CseSliceDesc, sref: CseStrRef) -> String {
    if sref.len == 0 {
        return String::new();
    }
    let start = pool.offset as usize + sref.offset as usize;
    let end = start + sref.len as usize;
    assert!(end <= pool.offset as usize + pool.count as usize);
    std::str::from_utf8(&arena[start..end])
        .expect("arena string must be valid UTF-8")
        .to_string()
}

fn read_opt_str(arena: &[u8], pool: CseSliceDesc, sref: CseStrRef) -> Option<String> {
    if sref.offset == CSE_STR_NONE_OFFSET && sref.len == 0 {
        None
    } else {
        Some(read_str(arena, pool, sref))
    }
}

fn last_error_string() -> Option<String> {
    let mut ptr_out: *const u8 = ptr::null();
    let mut len_out: u32 = 0;
    let has = unsafe { cse_last_error(&raw mut ptr_out, &raw mut len_out) };
    if !has {
        return None;
    }
    assert!(!ptr_out.is_null());
    let bytes = unsafe { slice::from_raw_parts(ptr_out, len_out as usize) };
    Some(String::from_utf8_lossy(bytes).into_owned())
}

#[test]
fn arena_roundtrip_decodes_all_nine_sections_availabilities_and_utf8() {
    let snap = SystemSnapshot {
        schema_version: 2,
        sequence: 77,
        timestamp_unix_ms: 1_798_500_000_000,
        monotonic_ns: 9_000_000_000,
        elapsed_ms: 1000,
        gap_detected: true,
        capabilities: PlatformCapabilities {
            platform: PlatformId::MacOs,
            arch: ArchId::Aarch64,
            privilege_level: PrivilegeLevel::Elevated,
            services_backend: ServicesBackendKind::MacOsLaunchd,
            cpu_per_core: true,
            gpu_engines: true,
            ..PlatformCapabilities::default()
        },
        host: HostInfo {
            hostname: "测试主机-🖥️".to_string(),
            os_name: "macOS".to_string(),
            os_version: "27.3".to_string(),
            kernel_version: "27.3.0".to_string(),
            platform: PlatformId::MacOs,
            arch: ArchId::Aarch64,
            privilege_level: PrivilegeLevel::Elevated,
            boot_time_unix_secs: 1_700_000_000,
            uptime_secs: 42_000,
            cpu_model: "Apple M5".to_string(),
            physical_core_count: 10,
            logical_core_count: 10,
            total_memory_bytes: 32 * 1024 * 1024 * 1024,
            is_virtual_machine: false,
            virtualization_enabled: MetricValue::available(true),
            container_runtime: Some("docker".to_string()),
        },
        cpu: CpuSnapshot {
            total_usage_pct: MetricValue::available(24.5),
            user_usage_pct: MetricValue::unavailable(MetricAvailability::NotApplicable),
            kernel_usage_pct: MetricValue::available(6.5),
            current_frequency_mhz: MetricValue::unavailable(MetricAvailability::Unsupported),
            base_frequency_mhz: MetricValue::unavailable(MetricAvailability::PermissionDenied),
            max_frequency_mhz: MetricValue::unavailable(MetricAvailability::TemporarilyUnavailable),
            temperature_celsius: MetricValue::unavailable(MetricAvailability::CollectionFailed),
            sockets: 1,
            physical_cores: 10,
            logical_cores: 10,
            process_count: 420,
            thread_count: MetricValue::available(3200),
            handle_or_fd_count: MetricValue::available(18000),
            cores: vec![CpuCoreSnapshot {
                index: 0,
                name: "P0".to_string(),
                tier: CoreTier::Performance,
                usage_pct: MetricValue::available(41.25),
                frequency_mhz: MetricValue::available(4100.0),
                ..CpuCoreSnapshot::default()
            }],
            ..CpuSnapshot::default()
        },
        memory: MemorySnapshot {
            total_bytes: 32_000_000_000,
            used_bytes: 16_000_000_000,
            available_bytes: 16_000_000_000,
            pressure_level: MemoryPressureLevel::Warn,
            ..MemorySnapshot::default()
        },
        disks: vec![
            DiskSnapshot {
                id: "disk0".to_string(),
                name: "NVMe0".to_string(),
                model: "Apple SSD".to_string(),
                mount_points: vec!["/".to_string(), "/System/Volumes/Data".to_string()],
                file_system: "apfs".to_string(),
                disk_type: DiskType::NvmeSsd,
                is_system_disk: true,
                is_removable: false,
                total_bytes: 1_000_000_000_000,
                available_bytes: 500_000_000_000,
                // Small non-zero byte count rounds up to 1 MiB.
                formatted_bytes: MetricValue::available(512),
                has_page_file: MetricValue::available(true),
                ..DiskSnapshot::default()
            },
            DiskSnapshot {
                id: "disk1".to_string(),
                name: "USB".to_string(),
                model: "Flash".to_string(),
                mount_points: vec![],
                file_system: "exfat".to_string(),
                disk_type: DiskType::Removable,
                is_system_disk: false,
                is_removable: true,
                total_bytes: 16_000_000_000,
                available_bytes: 8_000_000_000,
                formatted_bytes: MetricValue::unavailable(MetricAvailability::Unsupported),
                has_page_file: MetricValue::unavailable(MetricAvailability::NotApplicable),
                ..DiskSnapshot::default()
            },
        ],
        networks: vec![NetworkSnapshot {
            name: "en0".to_string(),
            description: "Wi-Fi".to_string(),
            interface_type: NetworkInterfaceType::Wifi,
            oper_state: NetworkOperState::Up,
            mac_address: "aa:bb:cc:dd:ee:ff".to_string(),
            ipv4_addresses: vec!["192.168.1.10/24".to_string()],
            ipv6_addresses: vec!["2001:db8::1/64".to_string()],
            mtu: 1500,
            ..NetworkSnapshot::default()
        }],
        gpus: vec![GpuSnapshot {
            id: "gpu0".to_string(),
            name: "Apple M5 GPU".to_string(),
            vendor: "Apple".to_string(),
            is_unified_memory: true,
            is_sleeping_d3: true,
            utilization_pct: MetricValue::available(12.5),
            engines: vec![
                GpuEngineSnapshot {
                    name: "3D".to_string(),
                    usage_pct: MetricValue::available(12.5),
                },
                GpuEngineSnapshot {
                    name: "Bad\0Name".to_string(),
                    usage_pct: MetricValue::available(150.0),
                },
                GpuEngineSnapshot {
                    name: "NaNEngine".to_string(),
                    usage_pct: MetricValue::available(f64::NAN),
                },
                GpuEngineSnapshot {
                    name: String::new(),
                    usage_pct: MetricValue::available(10.0),
                },
                GpuEngineSnapshot {
                    name: "UnavailEngine".to_string(),
                    usage_pct: MetricValue::unavailable(MetricAvailability::Unsupported),
                },
            ],
            ..GpuSnapshot::default()
        }],
        processes: vec![
            ProcessSnapshot {
                identity: ProcessIdentity::new(1234, 99999),
                parent_pid: Some(1),
                name: "任务管理器".to_string(),
                display_name: "CtrlShiftEsc".to_string(),
                group_key: "CtrlShiftEsc.app".to_string(),
                tier: ProcessTier::App,
                status: ProcessStatus::Running,
                uid: Some(501),
                user: Some("alice".to_string()),
                exe_path: Some("/Applications/CtrlShiftEsc.app".to_string()),
                efficiency_mode: MetricValue::available(true),
                is_elevated: MetricValue::available(true),
                uac_virtualization: MetricValue::available(2),
                ..ProcessSnapshot::default()
            },
            ProcessSnapshot {
                identity: ProcessIdentity::new(2000, 88888),
                parent_pid: None,
                name: "daemon".to_string(),
                display_name: "daemon".to_string(),
                group_key: "daemon".to_string(),
                tier: ProcessTier::System,
                status: ProcessStatus::Sleeping,
                uid: None,
                user: None,
                // Unavailable bool values with `value: true` MUST NOT set wire flags.
                efficiency_mode: MetricValue {
                    value: true,
                    availability: MetricAvailability::Unsupported,
                },
                is_elevated: MetricValue {
                    value: true,
                    availability: MetricAvailability::PermissionDenied,
                },
                uac_virtualization: MetricValue::unavailable(MetricAvailability::NotApplicable),
                ..ProcessSnapshot::default()
            },
        ],
        startup_apps: vec![StartupAppInfo {
            id: "com.demo.app".to_string(),
            name: "Demo".to_string(),
            publisher: Some("Demo Inc".to_string()),
            command: "/usr/bin/demo".to_string(),
            source: "LaunchAgent".to_string(),
            enabled: true,
            can_toggle: true,
            impact: MetricValue::available("Medium".to_string()),
        }],
        users: vec![UserSessionInfo {
            session_id: "s1".to_string(),
            username: "alice".to_string(),
            domain_or_host: None,
            uid: Some(501),
            tty_or_station: Some("console".to_string()),
            status: "Active".to_string(),
            process_count: 42,
            ..UserSessionInfo::default()
        }],
        services: vec![ServiceInfo {
            name: "com.demo.svc".to_string(),
            display_name: "Demo Service".to_string(),
            description: Some("Runs demo".to_string()),
            pid: Some(777),
            status: "Running".to_string(),
            startup_type: "LaunchAgent".to_string(),
            domain: "user".to_string(),
            is_read_only: false,
            can_start: false,
            can_stop: true,
            can_restart: true,
            ..ServiceInfo::default()
        }],
    };

    let bytes = encode_snapshot(&snap).expect("encode_snapshot must succeed");
    assert_eq!(bytes.len() % 8, 0);

    let header: CseSnapshotHeader = read_struct(&bytes, 0);
    assert_eq!(header.magic, CSE_SNAPSHOT_MAGIC);
    assert_eq!(header.abi_version, CSE_ABI_VERSION);
    assert_eq!(header.total_bytes as usize, bytes.len());
    assert_eq!(header.sequence, 77);
    assert_eq!(header.gap_detected, 1);
    let pool = header.string_pool;

    // 1. SystemSummary & all 6 MetricAvailability variants
    let summaries = read_section_rows::<CseSystemSummary>(&bytes, header.system_summary);
    assert_eq!(summaries.len(), 1);
    let sum = summaries[0];
    assert_eq!(read_str(&bytes, pool, sum.host_hostname), "测试主机-🖥️");
    assert_eq!(
        read_opt_str(&bytes, pool, sum.host_container_runtime).as_deref(),
        Some("docker")
    );
    assert_eq!(
        sum.cpu_total_usage_pct_avail,
        MetricAvailability::Available as u8
    );
    assert_eq!(
        sum.cpu_user_usage_pct_avail,
        MetricAvailability::NotApplicable as u8
    );
    assert_eq!(
        sum.cpu_current_frequency_mhz_avail,
        MetricAvailability::Unsupported as u8
    );
    assert_eq!(
        sum.cpu_base_frequency_mhz_avail,
        MetricAvailability::PermissionDenied as u8
    );
    assert_eq!(
        sum.cpu_max_frequency_mhz_avail,
        MetricAvailability::TemporarilyUnavailable as u8
    );
    assert_eq!(
        sum.cpu_temperature_celsius_avail,
        MetricAvailability::CollectionFailed as u8
    );

    // 2. CPU cores
    let cores = read_section_rows::<CseCpuCoreRow>(&bytes, header.cpu_cores);
    assert_eq!(cores.len(), 1);
    assert_eq!(read_str(&bytes, pool, cores[0].name), "P0");
    assert!((cores[0].usage_pct - 41.25).abs() < 1e-6);

    // 3. Disks (formatted_mib rounding + flags)
    let disks = read_section_rows::<CseDiskRow>(&bytes, header.disks);
    assert_eq!(disks.len(), 2);
    assert_eq!(disks[0].formatted_mib, 1);
    assert_ne!(disks[0].flags & CSE_DISK_FLAG_IS_SYSTEM, 0);
    assert_ne!(disks[0].flags & CSE_DISK_FLAG_HAS_PAGE_FILE_AVAIL, 0);
    assert_ne!(disks[0].flags & CSE_DISK_FLAG_HAS_PAGE_FILE, 0);
    assert_eq!(
        read_str(&bytes, pool, disks[0].mount_points),
        "/\0/System/Volumes/Data"
    );
    assert_eq!(disks[1].formatted_mib, 0);
    assert_ne!(disks[1].flags & CSE_DISK_FLAG_IS_REMOVABLE, 0);
    assert_eq!(disks[1].flags & CSE_DISK_FLAG_HAS_PAGE_FILE_AVAIL, 0);

    // 4. Networks
    let nets = read_section_rows::<CseNetworkRow>(&bytes, header.networks);
    assert_eq!(nets.len(), 1);
    assert_eq!(read_str(&bytes, pool, nets[0].name), "en0");
    assert_eq!(nets[0].mtu, 1500);

    // 5. GPUs (NaN/empty/unavailable engines filtered, internal NUL sanitized, clamped to 100.00)
    let gpus = read_section_rows::<CseGpuRow>(&bytes, header.gpus);
    assert_eq!(gpus.len(), 1);
    assert_ne!(gpus[0].flags & CSE_GPU_FLAG_IS_UNIFIED_MEMORY, 0);
    assert_ne!(gpus[0].flags & CSE_GPU_FLAG_IS_SLEEPING_D3, 0);
    assert_eq!(gpus[0].engines_count, 2);
    assert_eq!(
        read_str(&bytes, pool, gpus[0].engines_encoded),
        "3D\x0012.50\0Bad Name\x00100.00"
    );

    // 6. Processes (UTF-8 + flags guarded by availability)
    let procs = read_section_rows::<CseProcessRow>(&bytes, header.processes);
    assert_eq!(procs.len(), 2);
    assert_eq!(read_str(&bytes, pool, procs[0].name), "任务管理器");
    assert_ne!(procs[0].flags & CSE_PROC_FLAG_HAS_PARENT_PID, 0);
    assert_ne!(procs[0].flags & CSE_PROC_FLAG_HAS_UID, 0);
    assert_ne!(procs[0].flags & CSE_PROC_FLAG_EFFICIENCY_MODE, 0);
    assert_ne!(procs[0].flags & CSE_PROC_FLAG_IS_ELEVATED, 0);
    assert_ne!(procs[0].flags & CSE_PROC_FLAG_UAC_VIRT_AVAIL, 0);
    assert_eq!(
        (procs[0].flags & CSE_PROC_FLAG_UAC_VIRT_MASK) >> CSE_PROC_FLAG_UAC_VIRT_SHIFT,
        2
    );

    assert_eq!(procs[1].flags & CSE_PROC_FLAG_HAS_PARENT_PID, 0);
    assert_eq!(procs[1].flags & CSE_PROC_FLAG_HAS_UID, 0);
    assert_eq!(procs[1].flags & CSE_PROC_FLAG_EFFICIENCY_MODE, 0);
    assert_eq!(procs[1].flags & CSE_PROC_FLAG_IS_ELEVATED, 0);
    assert_eq!(procs[1].flags & CSE_PROC_FLAG_UAC_VIRT_AVAIL, 0);
    assert_eq!(read_opt_str(&bytes, pool, procs[1].user), None);

    // 7–9. StartupApps, Users, Services
    let startups = read_section_rows::<CseStartupAppRow>(&bytes, header.startup_apps);
    assert_eq!(startups.len(), 1);
    assert_eq!(read_str(&bytes, pool, startups[0].id), "com.demo.app");

    let users = read_section_rows::<CseUserSessionRow>(&bytes, header.users);
    assert_eq!(users.len(), 1);
    assert_eq!(read_str(&bytes, pool, users[0].username), "alice");
    assert_eq!(read_opt_str(&bytes, pool, users[0].domain_or_host), None);

    let services = read_section_rows::<CseServiceRow>(&bytes, header.services);
    assert_eq!(services.len(), 1);
    assert_eq!(read_str(&bytes, pool, services[0].name), "com.demo.svc");
    assert_eq!(services[0].pid, 777);
}

#[test]
fn snapshot_free_safely_ignores_malformed_descriptors() {
    let cases = [
        CseSnapshotBuffer {
            ptr: ptr::null(),
            len: 0,
            cap: 0,
            reserved: 0,
            _pad: 0,
        },
        // Non-8-byte-aligned pointer
        CseSnapshotBuffer {
            ptr: 0x1001 as *const u8,
            len: 16,
            cap: 16,
            reserved: 0,
            _pad: 0,
        },
        // Non-multiple-of-8 length/cap
        CseSnapshotBuffer {
            ptr: 0x1008 as *const u8,
            len: 10,
            cap: 16,
            reserved: 0,
            _pad: 0,
        },
        // len > cap
        CseSnapshotBuffer {
            ptr: 0x1008 as *const u8,
            len: 32,
            cap: 16,
            reserved: 0,
            _pad: 0,
        },
    ];
    for buf in cases {
        unsafe { cse_snapshot_free(buf) };
    }
}

#[test]
fn synthetic_desktop_snapshot_is_deterministic_and_finite() {
    let a = build_synthetic_desktop_snapshot();
    let b = build_synthetic_desktop_snapshot();
    assert_eq!(a.cpu.cores.len(), 10);
    assert_eq!(a.processes.len(), 120);
    assert_eq!(a.processes.len(), b.processes.len());
    assert_eq!(a.disks.len(), b.disks.len());
    assert_eq!(a.networks.len(), b.networks.len());
    assert_eq!(a.gpus.len(), b.gpus.len());
    assert!(
        a.cpu
            .total_usage_pct
            .copied_value()
            .is_some_and(f64::is_finite)
    );
    for p in &a.processes {
        if let Some(c) = p.cpu_pct.copied_value() {
            assert!(c.is_finite());
        }
    }
}

#[test]
fn ffi_null_and_invalid_argument_contracts_and_last_error_isolation() {
    assert_eq!(cse_abi_version(), CSE_ABI_VERSION);

    // Null output pointers return InvalidArg cleanly and populate cse_last_error.
    assert_eq!(
        unsafe { cse_collector_create(ptr::null_mut()) },
        CseStatus::InvalidArg
    );
    assert!(last_error_string().is_some());

    // Null destroy / free are safe no-ops.
    unsafe { cse_collector_destroy(ptr::null_mut()) };
    unsafe {
        cse_snapshot_free(CseSnapshotBuffer {
            ptr: ptr::null(),
            len: 0,
            cap: 0,
            reserved: 0,
            _pad: 0,
        });
    }

    // Null handle defensively zeros out_buf on sample failure.
    let mut dirty_buf = CseSnapshotBuffer {
        ptr: 0x1234 as *const u8,
        len: 99,
        cap: 99,
        reserved: 1,
        _pad: 0,
    };
    assert_eq!(
        unsafe {
            cse_collector_sample(
                ptr::null_mut(),
                SamplingMask::SYSTEM_SUMMARY.bits(),
                &raw mut dirty_buf,
            )
        },
        CseStatus::InvalidArg
    );
    assert!(dirty_buf.ptr.is_null());
    assert_eq!(dirty_buf.len, 0);
    assert_eq!(dirty_buf.cap, 0);

    // Create a valid collector and verify invalid argument guards + error clearing.
    let mut handle: *mut CseCollector = ptr::null_mut();
    assert_eq!(
        unsafe { cse_collector_create(&raw mut handle) },
        CseStatus::Ok
    );
    // Successful FFI call must clear LAST_ERROR.
    assert!(last_error_string().is_none());

    assert_eq!(
        unsafe { cse_collector_capabilities(handle, ptr::null_mut()) },
        CseStatus::InvalidArg
    );
    assert_eq!(
        unsafe {
            cse_collector_sample(handle, SamplingMask::SYSTEM_SUMMARY.bits(), ptr::null_mut())
        },
        CseStatus::InvalidArg
    );

    // Invalid priority & zero affinity rejected before hitting OS.
    assert_eq!(
        unsafe { cse_process_action(handle, 1, 1, CseProcessAction::SetPriority, 99) },
        CseStatus::InvalidArg
    );
    assert_eq!(
        unsafe { cse_process_action(handle, 1, 1, CseProcessAction::SetPriority, -1) },
        CseStatus::InvalidArg
    );
    assert_eq!(
        unsafe { cse_process_action(handle, 1, 1, CseProcessAction::SetAffinity, 0) },
        CseStatus::InvalidArg
    );

    // Service / startup invalid UTF-8 and empty strings rejected cleanly.
    let bad_utf8: [u8; 2] = [0xFF, 0xFE];
    assert_eq!(
        unsafe {
            cse_service_action(
                handle,
                bad_utf8.as_ptr(),
                2,
                ptr::null(),
                0,
                CseServiceAction::Start,
            )
        },
        CseStatus::InvalidArg
    );
    assert_eq!(
        unsafe {
            cse_service_action(
                handle,
                ptr::null(),
                0,
                ptr::null(),
                0,
                CseServiceAction::Start,
            )
        },
        CseStatus::InvalidArg
    );
    assert_eq!(
        unsafe { cse_startup_action(handle, bad_utf8.as_ptr(), 2, CseStartupAction::Disable) },
        CseStatus::InvalidArg
    );
    assert_eq!(
        unsafe { cse_startup_action(handle, ptr::null(), 0, CseStartupAction::Enable) },
        CseStatus::InvalidArg
    );

    // Thread-local LAST_ERROR isolation: a fresh thread sees no error from the main thread.
    let other_thread_has_err = thread::spawn(|| last_error_string().is_some())
        .join()
        .expect("worker thread must join");
    assert!(!other_thread_has_err);

    // cse_last_error rejects null out pointers safely.
    let mut dummy_len = 123_u32;
    assert!(!unsafe { cse_last_error(ptr::null_mut(), &raw mut dummy_len) });

    unsafe { cse_collector_destroy(handle) };
}

#[test]
fn ffi_concurrent_sampling_and_varying_mask_soak() {
    struct HandlePtr(*mut CseCollector);
    // SAFETY: CseCollector synchronizes internal state behind a Mutex<CoreEngine>.
    unsafe impl Send for HandlePtr {}
    unsafe impl Sync for HandlePtr {}

    let mut raw: *mut CseCollector = ptr::null_mut();
    assert_eq!(unsafe { cse_collector_create(&raw mut raw) }, CseStatus::Ok);
    let shared = Arc::new(HandlePtr(raw));

    let masks = [
        SamplingMask::SYSTEM_SUMMARY.bits(),
        (SamplingMask::SYSTEM_SUMMARY | SamplingMask::CPU_CORES | SamplingMask::MEMORY).bits(),
        (SamplingMask::SYSTEM_SUMMARY | SamplingMask::DISKS | SamplingMask::NETWORKS).bits(),
        // Unknown high bits must be truncated safely.
        SamplingMask::SYSTEM_SUMMARY.bits() | 0xFFFF_0000,
    ];

    let mut threads = Vec::new();
    for tid in 0..4_usize {
        let h = Arc::clone(&shared);
        threads.push(thread::spawn(move || {
            for i in 0..10_usize {
                let mut caps = CsePlatformCapabilities::default();
                assert_eq!(
                    unsafe { cse_collector_capabilities(h.0, &raw mut caps) },
                    CseStatus::Ok
                );
                let mut buf = CseSnapshotBuffer {
                    ptr: ptr::null(),
                    len: 0,
                    cap: 0,
                    reserved: 0,
                    _pad: 0,
                };
                let mask = masks[(tid + i) % masks.len()];
                assert_eq!(
                    unsafe { cse_collector_sample(h.0, mask, &raw mut buf) },
                    CseStatus::Ok
                );
                assert!(!buf.ptr.is_null());
                assert_eq!(buf.len % 8, 0);
                assert!(buf.len as usize >= size_of::<CseSnapshotHeader>());
                unsafe { cse_snapshot_free(buf) };
            }
        }));
    }

    for t in threads {
        t.join().expect("concurrent sampler thread must not panic");
    }

    let final_ptr = Arc::try_unwrap(shared)
        .unwrap_or_else(|_| panic!("all worker handles must be dropped"))
        .0;
    unsafe { cse_collector_destroy(final_ptr) };
}

#[test]
fn arena_roundtrip_strips_whitespace_only_gpu_engines_and_handles_empty_snapshot() {
    let empty_bytes = encode_snapshot(&SystemSnapshot::default()).expect("empty snapshot encodes");
    assert_eq!(empty_bytes.len() % 8, 0);
    let empty_hdr: CseSnapshotHeader = read_struct(&empty_bytes, 0);
    assert_eq!(empty_hdr.processes.count, 0);
    assert_eq!(empty_hdr.gpus.count, 0);
    assert_eq!(empty_hdr.cpu_cores.count, 0);

    let mut snap = SystemSnapshot::default();
    snap.gpus.push(GpuSnapshot {
        id: "gpu0".to_string(),
        name: "Test GPU".to_string(),
        vendor: "Test".to_string(),
        engines: vec![
            GpuEngineSnapshot {
                name: "   \t  ".to_string(),
                usage_pct: MetricValue::available(50.0),
            },
            GpuEngineSnapshot {
                name: "\0\0".to_string(),
                usage_pct: MetricValue::available(40.0),
            },
            GpuEngineSnapshot {
                name: "3D".to_string(),
                usage_pct: MetricValue::available(33.5),
            },
        ],
        ..GpuSnapshot::default()
    });
    let bytes = encode_snapshot(&snap).expect("gpu snapshot encodes");
    let hdr: CseSnapshotHeader = read_struct(&bytes, 0);
    let gpus = read_section_rows::<CseGpuRow>(&bytes, hdr.gpus);
    assert_eq!(gpus.len(), 1);
    assert_eq!(gpus[0].engines_count, 1);
    assert_eq!(
        read_str(&bytes, hdr.string_pool, gpus[0].engines_encoded),
        "3D\x0033.50"
    );
}

#[test]
fn ffi_multiple_independent_collectors_concurrent_stress_and_whitespace_guards() {
    struct OwnedHandle(*mut CseCollector);
    unsafe impl Send for OwnedHandle {}
    unsafe impl Sync for OwnedHandle {}

    let handles: Vec<Arc<OwnedHandle>> = (0..3)
        .map(|_| {
            let mut raw: *mut CseCollector = ptr::null_mut();
            assert_eq!(unsafe { cse_collector_create(&raw mut raw) }, CseStatus::Ok);
            Arc::new(OwnedHandle(raw))
        })
        .collect();

    // Whitespace-only service / startup names are rejected cleanly with InvalidArg.
    let spaces = b"   \t ";
    assert_eq!(
        unsafe {
            cse_service_action(
                handles[0].0,
                spaces.as_ptr(),
                spaces.len() as u32,
                ptr::null(),
                0,
                CseServiceAction::Restart,
            )
        },
        CseStatus::InvalidArg
    );
    assert_eq!(
        unsafe {
            cse_startup_action(
                handles[0].0,
                spaces.as_ptr(),
                spaces.len() as u32,
                CseStartupAction::Disable,
            )
        },
        CseStatus::InvalidArg
    );

    let mut threads = Vec::new();
    for tid in 0..6_usize {
        let h = Arc::clone(&handles[tid % handles.len()]);
        threads.push(thread::spawn(move || {
            for iter in 0..8_usize {
                let mask = match (tid + iter) % 3 {
                    0 => SamplingMask::SYSTEM_SUMMARY.bits(),
                    1 => (SamplingMask::SYSTEM_SUMMARY
                        | SamplingMask::CPU_CORES
                        | SamplingMask::MEMORY)
                        .bits(),
                    _ => (SamplingMask::SYSTEM_SUMMARY | SamplingMask::PROCESSES).bits(),
                };
                let mut buf = CseSnapshotBuffer {
                    ptr: ptr::null(),
                    len: 0,
                    cap: 0,
                    reserved: 0,
                    _pad: 0,
                };
                assert_eq!(
                    unsafe { cse_collector_sample(h.0, mask, &raw mut buf) },
                    CseStatus::Ok
                );
                assert!(!buf.ptr.is_null());
                assert!(buf.len as usize >= size_of::<CseSnapshotHeader>());
                unsafe { cse_snapshot_free(buf) };
            }
        }));
    }

    for t in threads {
        t.join()
            .expect("multi-collector worker thread must not panic");
    }

    for h in handles {
        let raw = Arc::try_unwrap(h)
            .unwrap_or_else(|_| panic!("all worker refs must be dropped"))
            .0;
        unsafe { cse_collector_destroy(raw) };
    }
}
