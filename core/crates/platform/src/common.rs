use std::collections::{HashMap, HashSet};
use std::io::{self, Read};
use std::process::{Command, Output, Stdio};
use std::thread;
use std::time::{Duration, Instant};

use ctrlshiftesc_core::{
    ArchId, CoreError, DiskSnapshot, DiskType, HostInfo, MetricAvailability, MetricValue,
    NetworkInterfaceType, NetworkOperState, NetworkSnapshot, PlatformId, PrivilegeLevel,
    ProcessStatus, SampleContext, safe_counter_rate,
};
use sysinfo::{
    Components, CpuRefreshKind, DiskKind, DiskRefreshKind, Disks, InterfaceOperationalState,
    MemoryRefreshKind, Networks, ProcessRefreshKind, ProcessesToUpdate, RefreshKind, System,
    UpdateKind, Users,
};

const METADATA_REFRESH_INTERVAL: Duration = Duration::from_secs(60);

#[derive(Debug, Clone, Copy)]
struct NetCounters {
    rx_bytes: u64,
    tx_bytes: u64,
    rx_packets: u64,
    tx_packets: u64,
}

/// Shared cross-platform `sysinfo 0.40.5` orchestration wrapper.
///
/// Enforces performance and safety invariants:
/// - NEVER enables `sysinfo` per-process `tasks` (`.without_tasks()`).
/// - NEVER enables `sysinfo` per-process GPU counters (`gpu_usage`/`gpu_memory`).
/// - Uses `UpdateKind::OnlyIfNotSet` for static process metadata (`exe`, `cmd`, `user`).
/// - Throttles expensive inventory refreshes (`Users`, `Disks` list discovery) to 60s.
pub struct SysinfoBase {
    pub system: System,
    pub networks: Networks,
    pub disks: Disks,
    pub users: Users,
    pub components: Components,
    prev_net: HashMap<String, NetCounters>,
    last_metadata_refresh: Instant,
}

impl SysinfoBase {
    pub fn new() -> Result<Self, CoreError> {
        let initial_refresh = RefreshKind::nothing()
            .with_cpu(CpuRefreshKind::everything())
            .with_memory(MemoryRefreshKind::everything());

        let system = System::new_with_specifics(initial_refresh)
            .map_err(|e| CoreError::PlatformError(format!("sysinfo::System init failed: {e}")))?;
        let networks = Networks::new_with_refreshed_list()
            .map_err(|e| CoreError::PlatformError(format!("sysinfo::Networks init failed: {e}")))?;
        let disks = Disks::new_with_refreshed_list_specifics(
            DiskRefreshKind::nothing().with_kind().with_storage(),
        )
        .map_err(|e| CoreError::PlatformError(format!("sysinfo::Disks init failed: {e}")))?;
        let users = Users::new_with_refreshed_list()
            .map_err(|e| CoreError::PlatformError(format!("sysinfo::Users init failed: {e}")))?;
        let components = Components::new().unwrap_or_else(|_| {
            // Components are best-effort; fallback cleanly if unsupported in container.
            Components::new_with_refreshed_list()
                .ok()
                .unwrap_or_else(unreachable_components_fallback)
        });

        let mut prev_net = HashMap::new();
        for (name, data) in &networks {
            prev_net.insert(
                name.to_string_lossy().into_owned(),
                NetCounters {
                    rx_bytes: data.total_received(),
                    tx_bytes: data.total_transmitted(),
                    rx_packets: data.total_packets_received(),
                    tx_packets: data.total_packets_transmitted(),
                },
            );
        }

        Ok(Self {
            system,
            networks,
            disks,
            users,
            components,
            prev_net,
            last_metadata_refresh: Instant::now(),
        })
    }

    /// Standard fast process refresh profile: CPU, memory, disk usage, and cached static metadata.
    /// Explicitly excludes Linux `tasks` scanning and slow `sysinfo` per-PID GPU counters.
    #[must_use]
    pub fn fast_process_refresh_kind() -> ProcessRefreshKind {
        ProcessRefreshKind::nothing()
            .with_cpu()
            .with_memory()
            .with_disk_usage()
            .with_user(UpdateKind::OnlyIfNotSet)
            .with_exe(UpdateKind::OnlyIfNotSet)
            .with_cmd(UpdateKind::OnlyIfNotSet)
            .without_tasks()
    }

    /// Fast process refresh profile excluding `sysinfo` disk I/O scanning (for backends that
    /// read per-PID I/O counters directly and want to avoid duplicate `/proc/{pid}/io` reads).
    #[must_use]
    pub fn fast_process_refresh_kind_no_disk_io() -> ProcessRefreshKind {
        ProcessRefreshKind::nothing()
            .with_cpu()
            .with_memory()
            .with_user(UpdateKind::OnlyIfNotSet)
            .with_exe(UpdateKind::OnlyIfNotSet)
            .with_cmd(UpdateKind::OnlyIfNotSet)
            .without_tasks()
    }

    pub fn refresh_cpu(&mut self) {
        self.system.refresh_cpu_all();
    }

    pub fn refresh_memory(&mut self) {
        self.system.refresh_memory();
    }

    pub fn refresh_processes(&mut self) {
        self.refresh_processes_with_kind(Self::fast_process_refresh_kind());
    }

    pub fn refresh_processes_with_kind(&mut self, kind: ProcessRefreshKind) {
        self.maybe_refresh_slow_metadata();
        self.system
            .refresh_processes_specifics(ProcessesToUpdate::All, true, kind);
    }

    pub fn refresh_disks(&mut self) {
        let remove_missing = self.last_metadata_refresh.elapsed() >= METADATA_REFRESH_INTERVAL;
        self.disks.refresh_specifics(
            remove_missing,
            DiskRefreshKind::nothing()
                .with_kind()
                .with_storage()
                .with_io_usage(),
        );
    }

    /// Refreshes disk mount metadata and free space without querying `sysinfo`'s own I/O counters
    /// (used on macOS where `iokit_storage` already performs the authoritative IOKit traversal).
    #[allow(dead_code)]
    pub fn refresh_disks_without_io(&mut self) {
        let remove_missing = self.last_metadata_refresh.elapsed() >= METADATA_REFRESH_INTERVAL;
        self.disks.refresh_specifics(
            remove_missing,
            DiskRefreshKind::nothing().with_kind().with_storage(),
        );
    }

    pub fn maybe_refresh_slow_metadata(&mut self) {
        if self.last_metadata_refresh.elapsed() >= METADATA_REFRESH_INTERVAL {
            self.users.refresh();
            self.last_metadata_refresh = Instant::now();
        }
    }

    #[must_use]
    pub fn logical_cores(&self) -> u32 {
        u32::try_from(self.system.cpus().len()).unwrap_or(1).max(1)
    }

    #[must_use]
    pub fn physical_cores(&self) -> u32 {
        System::physical_core_count()
            .ok()
            .and_then(|c| u32::try_from(c).ok())
            .filter(|&c| c > 0)
            .unwrap_or_else(|| self.logical_cores())
    }

    /// Builds baseline [`HostInfo`] from `sysinfo`; OS providers enrich VM/cache/container fields.
    #[must_use]
    pub fn collect_host_info(
        &self,
        platform: PlatformId,
        privilege_level: PrivilegeLevel,
    ) -> HostInfo {
        let cpu_model = self
            .system
            .cpus()
            .first()
            .map(|c| c.brand().trim().to_string())
            .filter(|s| !s.is_empty())
            .unwrap_or_else(|| "Unknown CPU".to_string());

        HostInfo {
            hostname: System::host_name().unwrap_or_else(|_| "unknown".to_string()),
            os_name: System::name().unwrap_or_else(|_| "Unknown OS".to_string()),
            os_version: System::long_os_version()
                .or_else(|_| System::os_version())
                .unwrap_or_else(|_| "Unknown".to_string()),
            kernel_version: System::kernel_version().unwrap_or_else(|_| "Unknown".to_string()),
            platform,
            arch: ArchId::current(),
            privilege_level,
            boot_time_unix_secs: System::boot_time().unwrap_or(0),
            uptime_secs: System::uptime().unwrap_or(0),
            cpu_model,
            physical_core_count: self.physical_cores(),
            logical_core_count: self.logical_cores(),
            total_memory_bytes: self.system.total_memory(),
            is_virtual_machine: false,
            virtualization_enabled: MetricValue::unsupported(),
            container_runtime: None,
        }
    }

    /// Refreshes and collects network adapter snapshots with guarded monotonic byte/packet rates.
    pub fn collect_networks(&mut self, ctx: &SampleContext) -> Vec<NetworkSnapshot> {
        self.networks.refresh(true);
        let mut out = Vec::with_capacity(self.networks.len());
        let mut next_prev = HashMap::with_capacity(self.networks.len());

        for (raw_name, data) in &self.networks {
            let name = raw_name.to_string_lossy().into_owned();
            let curr = NetCounters {
                rx_bytes: data.total_received(),
                tx_bytes: data.total_transmitted(),
                rx_packets: data.total_packets_received(),
                tx_packets: data.total_packets_transmitted(),
            };
            let prev = self.prev_net.get(&name).copied();
            next_prev.insert(name.clone(), curr);

            let (rx_bps, tx_bps, rx_pps, tx_pps) = match (prev, ctx.elapsed_secs) {
                (Some(p), Some(dt)) if !ctx.gap_detected => (
                    safe_counter_rate(p.rx_bytes, curr.rx_bytes, dt)
                        .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available),
                    safe_counter_rate(p.tx_bytes, curr.tx_bytes, dt)
                        .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available),
                    safe_counter_rate(p.rx_packets, curr.rx_packets, dt)
                        .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available),
                    safe_counter_rate(p.tx_packets, curr.tx_packets, dt)
                        .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available),
                ),
                _ => (
                    MetricValue::temporarily_unavailable(),
                    MetricValue::temporarily_unavailable(),
                    MetricValue::temporarily_unavailable(),
                    MetricValue::temporarily_unavailable(),
                ),
            };

            let mut ipv4 = Vec::new();
            let mut ipv6 = Vec::new();
            for ip in data.ip_networks() {
                match ip.addr {
                    std::net::IpAddr::V4(v4) => ipv4.push(format!("{v4}/{}", ip.prefix)),
                    std::net::IpAddr::V6(v6) => ipv6.push(format!("{v6}/{}", ip.prefix)),
                }
            }

            let link_rx = data.receive_link_speed().filter(|&s| s > 0).map_or_else(
                || MetricValue::unavailable(MetricAvailability::Unsupported),
                MetricValue::available,
            );
            let link_tx = data.transmit_link_speed().filter(|&s| s > 0).map_or_else(
                || MetricValue::unavailable(MetricAvailability::Unsupported),
                MetricValue::available,
            );

            out.push(NetworkSnapshot {
                name: name.clone(),
                description: name.clone(),
                interface_type: classify_interface_type(&name),
                oper_state: map_oper_state(data.operational_state()),
                mac_address: data.mac_address().to_string(),
                ipv4_addresses: ipv4,
                ipv6_addresses: ipv6,
                mtu: data.mtu(),
                link_speed_rx_bps: link_rx,
                link_speed_tx_bps: link_tx,
                rx_bytes_per_sec: rx_bps,
                tx_bytes_per_sec: tx_bps,
                rx_total_bytes: curr.rx_bytes,
                tx_total_bytes: curr.tx_bytes,
                rx_packets_per_sec: rx_pps,
                tx_packets_per_sec: tx_pps,
                rx_errors: data.total_errors_on_received(),
                tx_errors: data.total_errors_on_transmitted(),
            });
        }

        self.prev_net = next_prev;
        out.sort_by(|a, b| a.name.cmp(&b.name));
        out
    }

    /// Collects baseline mounted volume snapshots from `sysinfo::Disks` (used as fallback or
    /// capacity enrichment alongside physical disk I/O collectors).
    #[must_use]
    pub fn collect_volume_disks(&self) -> Vec<DiskSnapshot> {
        let mut out = Vec::with_capacity(self.disks.len());
        for disk in &self.disks {
            let mount = disk.mount_point().to_string_lossy().into_owned();
            let is_system = mount == "/" || mount.eq_ignore_ascii_case("C:\\");
            let name = disk.name().to_string_lossy().into_owned();
            let disk_type = if disk.is_removable() {
                DiskType::Removable
            } else {
                match disk.kind() {
                    DiskKind::SSD => DiskType::Ssd,
                    DiskKind::HDD => DiskType::Hdd,
                    DiskKind::Unknown(_) => DiskType::Unknown,
                }
            };
            out.push(DiskSnapshot {
                id: name.clone(),
                name,
                model: String::new(),
                mount_points: vec![mount],
                file_system: disk.file_system().to_string_lossy().into_owned(),
                disk_type,
                is_system_disk: is_system,
                is_removable: disk.is_removable(),
                total_bytes: disk.total_space(),
                available_bytes: disk.available_space(),
                formatted_bytes: MetricValue::available(disk.total_space()),
                has_page_file: MetricValue::unsupported(),
                read_bytes_per_sec: MetricValue::temporarily_unavailable(),
                write_bytes_per_sec: MetricValue::temporarily_unavailable(),
                active_time_pct: MetricValue::unsupported(),
                read_iops: MetricValue::unsupported(),
                write_iops: MetricValue::unsupported(),
                avg_latency_ms: MetricValue::unsupported(),
                queue_depth: MetricValue::unsupported(),
            });
        }
        out
    }
}

fn unreachable_components_fallback() -> Components {
    // Components::new() is infallible on all supported desktop OSes; this only guards
    // against future sysinfo error variants without using unwrap().
    match Components::new() {
        Ok(c) => c,
        Err(_) => {
            // SAFETY: unreachable on macOS/Linux/Windows, panic with clear message if ever hit.
            panic!("failed to initialize empty sysinfo::Components container")
        }
    }
}

/// Collects all descendant PIDs of `root_pid` in bottom-up postorder so tree termination
/// signals children before their parents.
#[must_use]
pub fn collect_descendants_bottom_up(system: &System, root_pid: u32) -> Vec<u32> {
    let edges: Vec<(u32, u32)> = system
        .processes()
        .iter()
        .filter_map(|(pid, proc_info)| proc_info.parent().map(|ppid| (pid.as_u32(), ppid.as_u32())))
        .collect();
    descendants_from_edges(&edges, root_pid)
}

#[must_use]
pub(crate) fn descendants_from_edges(edges: &[(u32, u32)], root_pid: u32) -> Vec<u32> {
    let mut children_map: HashMap<u32, Vec<u32>> = HashMap::new();
    for &(pid, ppid) in edges {
        children_map.entry(ppid).or_default().push(pid);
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

/// Clamps a finite percentage into `[0.0, 100.0]`, returning `None` for `NaN`/`Inf`
/// (unlike Rust's `f64::clamp`, which propagates `NaN`).
#[must_use]
pub fn clamp_finite_pct(value: f64) -> Option<f64> {
    value.is_finite().then(|| value.clamp(0.0, 100.0))
}

/// Converts a raw percentage reading into a safe `MetricValue<f64>`, returning
/// `TemporarilyUnavailable` instead of `Available(NaN)` for non-finite inputs.
#[must_use]
pub fn metric_pct_or_unavail(value: f64) -> MetricValue<f64> {
    clamp_finite_pct(value)
        .map_or_else(MetricValue::temporarily_unavailable, MetricValue::available)
}

#[must_use]
pub fn map_process_status(status: sysinfo::ProcessStatus) -> ProcessStatus {
    match status {
        sysinfo::ProcessStatus::Run => ProcessStatus::Running,
        sysinfo::ProcessStatus::Sleep
        | sysinfo::ProcessStatus::UninterruptibleDiskSleep
        | sysinfo::ProcessStatus::Parked => ProcessStatus::Sleeping,
        sysinfo::ProcessStatus::Idle => ProcessStatus::Idle,
        sysinfo::ProcessStatus::Stop | sysinfo::ProcessStatus::Tracing => ProcessStatus::Suspended,
        sysinfo::ProcessStatus::Zombie => ProcessStatus::Zombie,
        sysinfo::ProcessStatus::Dead => ProcessStatus::Dead,
        _ => ProcessStatus::Unknown,
    }
}

#[must_use]
pub fn map_oper_state(state: InterfaceOperationalState) -> NetworkOperState {
    match state {
        InterfaceOperationalState::Up => NetworkOperState::Up,
        InterfaceOperationalState::Down => NetworkOperState::Down,
        InterfaceOperationalState::Dormant => NetworkOperState::Dormant,
        InterfaceOperationalState::LowerLayerDown => NetworkOperState::LowerLayerDown,
        _ => NetworkOperState::Unknown,
    }
}

#[must_use]
pub fn classify_interface_type(name: &str) -> NetworkInterfaceType {
    let lower = name.to_ascii_lowercase();
    if lower == "lo" || lower == "lo0" || lower.contains("loopback") {
        NetworkInterfaceType::Loopback
    } else if lower.starts_with("wl")
        || lower.contains("wi-fi")
        || lower.contains("wifi")
        || lower == "en0" && cfg!(target_os = "macos")
    {
        NetworkInterfaceType::Wifi
    } else if lower.starts_with("eth")
        || lower.starts_with("enp")
        || lower.starts_with("eno")
        || lower.starts_with("ens")
        || lower.starts_with("en")
        || lower.contains("ethernet")
    {
        NetworkInterfaceType::Ethernet
    } else if lower.starts_with("utun")
        || lower.starts_with("tun")
        || lower.starts_with("tap")
        || lower.starts_with("wg")
        || lower.starts_with("docker")
        || lower.starts_with("br-")
        || lower.starts_with("veth")
        || lower.starts_with("bridge")
        || lower.starts_with("awdl")
        || lower.starts_with("llw")
        || lower.starts_with("anpi")
        || lower.starts_with("anri")
        || lower.starts_with("ap")
        || lower.starts_with("gif")
        || lower.starts_with("stf")
        || lower.contains("vethernet")
        || lower.contains("virtual")
    {
        NetworkInterfaceType::Virtual
    } else if lower.contains("bluetooth") {
        NetworkInterfaceType::Bluetooth
    } else if lower.starts_with("wwan") || lower.contains("cellular") {
        NetworkInterfaceType::Cellular
    } else {
        NetworkInterfaceType::Unknown
    }
}

/// Executes an external command with a hard wall-clock timeout while concurrently draining
/// stdout and stderr (preventing OS pipe-buffer deadlocks on large outputs). On timeout, the
/// child process is forcefully killed and reaped so no zombie processes remain.
#[allow(dead_code)]
pub fn run_command_with_timeout(cmd: &mut Command, timeout: Duration) -> io::Result<Output> {
    let mut child = cmd
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .spawn()?;

    let stdout_pipe = child.stdout.take();
    let stderr_pipe = child.stderr.take();

    let stdout_thread = thread::spawn(move || {
        let mut buf = Vec::new();
        if let Some(mut r) = stdout_pipe {
            let _ = r.read_to_end(&mut buf);
        }
        buf
    });

    let stderr_thread = thread::spawn(move || {
        let mut buf = Vec::new();
        if let Some(mut r) = stderr_pipe {
            let _ = r.read_to_end(&mut buf);
        }
        buf
    });

    let deadline = Instant::now() + timeout;
    let status = loop {
        match child.try_wait()? {
            Some(status) => break status,
            None => {
                if Instant::now() >= deadline {
                    let _ = child.kill();
                    let _ = child.wait();
                    return Err(io::Error::new(
                        io::ErrorKind::TimedOut,
                        format!("subprocess timed out after {}ms", timeout.as_millis()),
                    ));
                }
                thread::sleep(Duration::from_millis(10));
            }
        }
    };

    let stdout = stdout_thread.join().unwrap_or_default();
    let stderr = stderr_thread.join().unwrap_or_default();
    Ok(Output {
        status,
        stdout,
        stderr,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn classifies_common_network_interfaces() {
        assert_eq!(
            classify_interface_type("lo0"),
            NetworkInterfaceType::Loopback
        );
        assert_eq!(
            classify_interface_type("lo"),
            NetworkInterfaceType::Loopback
        );
        assert_eq!(classify_interface_type("wlan0"), NetworkInterfaceType::Wifi);
        assert_eq!(
            classify_interface_type("eth0"),
            NetworkInterfaceType::Ethernet
        );
        assert_eq!(
            classify_interface_type("utun3"),
            NetworkInterfaceType::Virtual
        );
        assert_eq!(
            classify_interface_type("awdl0"),
            NetworkInterfaceType::Virtual
        );
        assert_eq!(
            classify_interface_type("anri0"),
            NetworkInterfaceType::Virtual
        );
        assert_eq!(
            classify_interface_type("docker0"),
            NetworkInterfaceType::Virtual
        );
    }

    #[test]
    fn maps_stopped_and_tracing_processes_to_suspended() {
        assert_eq!(
            map_process_status(sysinfo::ProcessStatus::Stop),
            ProcessStatus::Suspended
        );
        assert_eq!(
            map_process_status(sysinfo::ProcessStatus::Tracing),
            ProcessStatus::Suspended
        );
        assert_eq!(
            map_process_status(sysinfo::ProcessStatus::Run),
            ProcessStatus::Running
        );
    }

    #[cfg(unix)]
    #[test]
    fn run_command_with_timeout_kills_hanging_child() {
        let start = Instant::now();
        let mut cmd = Command::new("/bin/sleep");
        cmd.arg("5");
        let err = run_command_with_timeout(&mut cmd, Duration::from_millis(120))
            .expect_err("expected hanging sleep command to time out");
        assert_eq!(err.kind(), io::ErrorKind::TimedOut);
        assert!(
            start.elapsed() < Duration::from_secs(2),
            "timeout helper took too long: {:?}",
            start.elapsed()
        );
    }

    #[cfg(unix)]
    #[test]
    fn run_command_with_timeout_captures_stdout_on_success() {
        let mut cmd = Command::new("/bin/echo");
        cmd.arg("cse-ok");
        let out = run_command_with_timeout(&mut cmd, Duration::from_secs(2))
            .expect("echo should succeed");
        assert!(out.status.success());
        assert_eq!(String::from_utf8_lossy(&out.stdout).trim(), "cse-ok");
    }

    #[cfg(unix)]
    #[test]
    fn run_command_with_timeout_handles_large_output_without_pipe_deadlock_and_captures_stderr() {
        // Produce >128 KiB (> OS pipe buffer) to verify concurrent stdout/stderr draining.
        let mut cmd = Command::new("/bin/sh");
        cmd.args([
            "-c",
            "dd if=/dev/zero bs=1024 count=160 2>/dev/null | tr '\\0' 'A'; echo err-msg >&2; exit 7",
        ]);
        let out = run_command_with_timeout(&mut cmd, Duration::from_secs(5))
            .expect("large output command should complete without deadlocking");
        assert_eq!(out.status.code(), Some(7));
        assert_eq!(out.stdout.len(), 160 * 1024);
        assert_eq!(String::from_utf8_lossy(&out.stderr).trim(), "err-msg");

        let mut missing = Command::new("/nonexistent/cse_missing_binary_xyz");
        let err = run_command_with_timeout(&mut missing, Duration::from_secs(1))
            .expect_err("missing binary must fail");
        assert_eq!(err.kind(), io::ErrorKind::NotFound);
    }

    #[cfg(windows)]
    #[test]
    fn run_command_with_timeout_works_on_windows() {
        let mut cmd = Command::new("cmd.exe");
        cmd.args(["/C", "echo cse-win-ok"]);
        let out = run_command_with_timeout(&mut cmd, Duration::from_secs(5))
            .expect("cmd.exe echo should succeed");
        assert!(out.status.success());
        assert_eq!(String::from_utf8_lossy(&out.stdout).trim(), "cse-win-ok");
    }

    #[test]
    fn descendants_from_edges_orders_children_before_parents_and_guards_cycles() {
        // Tree: 10 -> 20 -> 30, 10 -> 21, plus cycle 30 -> 10 and unrelated 99 -> 100
        let edges = [(20, 10), (30, 20), (21, 10), (10, 30), (100, 99)];
        let order = descendants_from_edges(&edges, 10);
        assert_eq!(order.len(), 3);
        let pos = |pid: u32| order.iter().position(|&p| p == pid).expect("pid present");
        assert!(pos(30) < pos(20), "grandchild 30 must precede parent 20");
        assert!(!order.contains(&10));
        assert!(!order.contains(&100));
        assert!(descendants_from_edges(&edges, 777).is_empty());
    }

    #[test]
    fn maps_all_process_statuses_oper_states_and_extra_interface_types() {
        assert_eq!(
            map_process_status(sysinfo::ProcessStatus::Sleep),
            ProcessStatus::Sleeping
        );
        assert_eq!(
            map_process_status(sysinfo::ProcessStatus::Idle),
            ProcessStatus::Idle
        );
        assert_eq!(
            map_process_status(sysinfo::ProcessStatus::Zombie),
            ProcessStatus::Zombie
        );
        assert_eq!(
            map_process_status(sysinfo::ProcessStatus::Dead),
            ProcessStatus::Dead
        );

        assert_eq!(
            map_oper_state(InterfaceOperationalState::Up),
            NetworkOperState::Up
        );
        assert_eq!(
            map_oper_state(InterfaceOperationalState::Down),
            NetworkOperState::Down
        );
        assert_eq!(
            map_oper_state(InterfaceOperationalState::Dormant),
            NetworkOperState::Dormant
        );
        assert_eq!(
            map_oper_state(InterfaceOperationalState::LowerLayerDown),
            NetworkOperState::LowerLayerDown
        );

        assert_eq!(classify_interface_type("Wi-Fi"), NetworkInterfaceType::Wifi);
        assert_eq!(
            classify_interface_type("enp0s3"),
            NetworkInterfaceType::Ethernet
        );
        assert_eq!(
            classify_interface_type("wg0"),
            NetworkInterfaceType::Virtual
        );
        assert_eq!(
            classify_interface_type("veth12ab"),
            NetworkInterfaceType::Virtual
        );
        assert_eq!(
            classify_interface_type("Bluetooth PAN"),
            NetworkInterfaceType::Bluetooth
        );
        assert_eq!(
            classify_interface_type("wwan0"),
            NetworkInterfaceType::Cellular
        );
        assert_eq!(
            classify_interface_type("mystery_nic"),
            NetworkInterfaceType::Unknown
        );
    }

    #[test]
    fn clamp_finite_pct_rejects_nan_and_inf_and_clamps_bounds() {
        assert_eq!(clamp_finite_pct(f64::NAN), None);
        assert_eq!(clamp_finite_pct(f64::INFINITY), None);
        assert_eq!(clamp_finite_pct(f64::NEG_INFINITY), None);
        assert_eq!(clamp_finite_pct(-5.0), Some(0.0));
        assert_eq!(clamp_finite_pct(142.5), Some(100.0));
        assert_eq!(clamp_finite_pct(37.5), Some(37.5));

        assert!(!metric_pct_or_unavail(f64::NAN).is_available());
        assert_eq!(metric_pct_or_unavail(55.0).copied_value(), Some(55.0));
    }

    #[cfg(unix)]
    #[test]
    fn run_command_with_timeout_returns_promptly_when_grandchild_inherits_pipes() {
        let start = Instant::now();
        let mut cmd = Command::new("/bin/sh");
        cmd.args(["-c", "sleep 2 & wait"]);
        let err = run_command_with_timeout(&mut cmd, Duration::from_millis(120))
            .expect_err("expected command with background grandchild to time out");
        assert_eq!(err.kind(), io::ErrorKind::TimedOut);
        assert!(
            start.elapsed() < Duration::from_millis(1200),
            "timeout returned too slowly when grandchild inherited pipes: {:?}",
            start.elapsed()
        );
    }
}
