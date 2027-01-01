use std::collections::{BTreeMap, HashMap, HashSet};
use std::time::{Instant, SystemTime, UNIX_EPOCH};

use serde::{Deserialize, Serialize};

use crate::actions::{CoreError, ProcessAction, ProcessIdentity, ServiceAction, StartupAction};
use crate::history::HistoryRing;
use crate::model::{
    HostInfo, PlatformCapabilities, ProcessSnapshot, ProcessTier, SNAPSHOT_SCHEMA_VERSION,
    SamplingMask, SystemSnapshot,
};

/// Default sleep/wake discontinuity threshold (15 seconds).
/// If monotonic elapsed time exceeds this bound, delta rates are invalidated and a chart gap is recorded.
pub const DEFAULT_SLEEP_JUMP_THRESHOLD_NS: u64 = 15_000_000_000;

/// Output of advancing [`DeltaGuard`] on a new sample timestamp.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct DeltaStep {
    /// Elapsed seconds suitable for computing rate deltas, or `None` on the first sample,
    /// clock regression, zero elapsed interval, or a detected sleep/wake jump.
    pub elapsed_secs: Option<f64>,
    /// Whole elapsed milliseconds since the previous tick (0 when invalid or first sample).
    pub elapsed_ms: u64,
    /// `true` when the monotonic interval exceeded the sleep jump threshold or regressed.
    pub gap_detected: bool,
}

/// Guards monotonic counter deltas against sleep/wake jumps, suspend pauses, and clock regressions.
#[derive(Debug, Clone)]
pub struct DeltaGuard {
    last_monotonic_ns: Option<u64>,
    sleep_jump_threshold_ns: u64,
}

impl DeltaGuard {
    #[must_use]
    pub const fn new(sleep_jump_threshold_ns: u64) -> Self {
        Self {
            last_monotonic_ns: None,
            sleep_jump_threshold_ns,
        }
    }

    /// Advances the guard to `now_monotonic_ns` and classifies the interval.
    pub fn advance(&mut self, now_monotonic_ns: u64) -> DeltaStep {
        let Some(prev) = self.last_monotonic_ns else {
            self.last_monotonic_ns = Some(now_monotonic_ns);
            return DeltaStep {
                elapsed_secs: None,
                elapsed_ms: 0,
                gap_detected: false,
            };
        };

        self.last_monotonic_ns = Some(now_monotonic_ns);

        if now_monotonic_ns <= prev {
            return DeltaStep {
                elapsed_secs: None,
                elapsed_ms: 0,
                gap_detected: true,
            };
        }

        let delta_ns = now_monotonic_ns - prev;
        if delta_ns > self.sleep_jump_threshold_ns {
            return DeltaStep {
                elapsed_secs: None,
                elapsed_ms: delta_ns / 1_000_000,
                gap_detected: true,
            };
        }

        DeltaStep {
            elapsed_secs: Some(delta_ns as f64 / 1_000_000_000.0),
            elapsed_ms: delta_ns / 1_000_000,
            gap_detected: false,
        }
    }

    pub fn reset(&mut self) {
        self.last_monotonic_ns = None;
    }
}

impl Default for DeltaGuard {
    fn default() -> Self {
        Self::new(DEFAULT_SLEEP_JUMP_THRESHOLD_NS)
    }
}

/// Computes a safe monotonic counter delta, returning `None` if the counter reset or wrapped backward.
#[must_use]
pub const fn safe_counter_delta(prev: u64, curr: u64) -> Option<u64> {
    curr.checked_sub(prev)
}

/// Computes a safe per-second rate from two monotonic counters and an elapsed interval in seconds.
///
/// Returns `None` on counter reset/wraparound (`curr < prev`), non-finite/non-positive `elapsed_secs`,
/// or non-finite rate overflow.
#[must_use]
pub fn safe_counter_rate(prev: u64, curr: u64, elapsed_secs: f64) -> Option<f64> {
    if !elapsed_secs.is_finite() || elapsed_secs <= 0.0 {
        return None;
    }
    let delta = safe_counter_delta(prev, curr)?;
    let rate = (delta as f64) / elapsed_secs;
    if rate.is_finite() && rate >= 0.0 {
        Some(rate)
    } else {
        None
    }
}

/// Timing context passed from [`CoreEngine`] into [`PlatformProvider::sample`].
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct SampleContext {
    pub elapsed_secs: Option<f64>,
    pub elapsed_ms: u64,
    pub gap_detected: bool,
    pub timestamp_unix_ms: u64,
    pub monotonic_ns: u64,
}

/// OS-specific backend contract implemented by `ctrlshiftesc-platform`.
pub trait PlatformProvider: Send {
    fn capabilities(&self) -> PlatformCapabilities;

    fn host_info(&mut self) -> Result<HostInfo, CoreError>;

    fn sample(
        &mut self,
        mask: SamplingMask,
        ctx: &SampleContext,
    ) -> Result<SystemSnapshot, CoreError>;

    fn control_process(
        &mut self,
        target: ProcessIdentity,
        action: ProcessAction,
    ) -> Result<(), CoreError>;

    fn control_service(
        &mut self,
        name: &str,
        scope: Option<&str>,
        action: ServiceAction,
    ) -> Result<(), CoreError>;

    fn control_startup_app(&mut self, id: &str, action: StartupAction) -> Result<(), CoreError>;
}

/// Hierarchical process tree node built from a flat [`ProcessSnapshot`] list.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct ProcessTreeNode {
    pub pid: u32,
    pub parent_pid: Option<u32>,
    pub children: Vec<ProcessTreeNode>,
}

/// Builds a deterministic, cycle-safe process tree from a flat snapshot slice.
///
/// Any process whose parent PID is absent from the snapshot (or participates in a parent cycle)
/// is promoted to a root node so no process is ever dropped.
#[must_use]
pub fn build_process_tree(processes: &[ProcessSnapshot]) -> Vec<ProcessTreeNode> {
    let mut parent_map: HashMap<u32, Option<u32>> = HashMap::with_capacity(processes.len());
    let mut children_map: HashMap<u32, Vec<u32>> = HashMap::new();

    for proc_snap in processes {
        let pid = proc_snap.identity.pid;
        let ppid = proc_snap.parent_pid.filter(|&p| p != pid);
        parent_map.insert(pid, ppid);
    }

    let mut roots: Vec<u32> = Vec::new();
    let mut sorted_pids: Vec<u32> = parent_map.keys().copied().collect();
    sorted_pids.sort_unstable();

    for &pid in &sorted_pids {
        let ppid = parent_map.get(&pid).copied().flatten();
        if let Some(parent) = ppid
            && parent_map.contains_key(&parent)
            && !creates_cycle(pid, parent, &parent_map)
        {
            children_map.entry(parent).or_default().push(pid);
        } else {
            roots.push(pid);
        }
    }

    let mut visited = HashSet::with_capacity(processes.len());
    let mut result = Vec::with_capacity(roots.len());
    for root_pid in roots {
        if let Some(node) = build_node_iterative(root_pid, &parent_map, &children_map, &mut visited)
        {
            result.push(node);
        }
    }

    // Guarantee every PID appears even under pathological multi-cycle graphs.
    for pid in sorted_pids {
        if !visited.contains(&pid)
            && let Some(node) = build_node_iterative(pid, &parent_map, &children_map, &mut visited)
        {
            result.push(node);
        }
    }

    result
}

fn creates_cycle(start_pid: u32, mut cursor: u32, parent_map: &HashMap<u32, Option<u32>>) -> bool {
    let mut seen = HashSet::new();
    seen.insert(start_pid);
    loop {
        if !seen.insert(cursor) {
            break;
        }
        let Some(next_parent) = parent_map.get(&cursor).copied().flatten() else {
            break;
        };
        if next_parent == start_pid {
            // Only break the cycle at the smallest PID in the cycle so a single deterministic
            // edge is severed and the rest of the cycle stays structured.
            let min_in_cycle = seen.iter().copied().min().unwrap_or(start_pid);
            return start_pid == min_in_cycle;
        }
        cursor = next_parent;
    }
    false
}

/// Iterative post-order construction so arbitrarily deep parent chains (5,000+ levels)
/// can never overflow the call stack.
fn build_node_iterative(
    root_pid: u32,
    parent_map: &HashMap<u32, Option<u32>>,
    children_map: &HashMap<u32, Vec<u32>>,
    visited: &mut HashSet<u32>,
) -> Option<ProcessTreeNode> {
    if !visited.insert(root_pid) {
        return None;
    }

    struct Frame {
        pid: u32,
        next_child: usize,
        child_pids: Vec<u32>,
        built_children: Vec<ProcessTreeNode>,
    }

    let make_frame = |pid: u32| Frame {
        pid,
        next_child: 0,
        child_pids: children_map.get(&pid).cloned().unwrap_or_default(),
        built_children: Vec::new(),
    };

    let mut stack = vec![make_frame(root_pid)];
    while let Some(top) = stack.last_mut() {
        if top.next_child < top.child_pids.len() {
            let child_pid = top.child_pids[top.next_child];
            top.next_child += 1;
            if visited.insert(child_pid) {
                stack.push(make_frame(child_pid));
            }
            continue;
        }

        let Some(done) = stack.pop() else {
            break;
        };
        let node = ProcessTreeNode {
            pid: done.pid,
            parent_pid: parent_map.get(&done.pid).copied().flatten(),
            children: done.built_children,
        };
        if let Some(parent_frame) = stack.last_mut() {
            parent_frame.built_children.push(node);
        } else {
            return Some(node);
        }
    }

    None
}

/// Aggregated 3-tier process group matching Windows 11 Task Manager's Apps / Background / System grouping.
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct ProcessGroup {
    pub group_key: String,
    pub display_name: String,
    pub tier: ProcessTier,
    pub process_count: usize,
    pub total_cpu_pct: f64,
    pub total_memory_working_bytes: u64,
    pub total_disk_bytes_per_sec: f64,
    pub total_network_bytes_per_sec: f64,
    pub total_gpu_pct: f64,
    pub pids: Vec<u32>,
}

/// Groups processes into the 3-tier model (`App`, `Background`, `System`) by `(tier, group_key)`.
///
/// Aggregates CPU, working memory, disk throughput, network throughput, and GPU usage across
/// members of each group and returns groups ordered by tier (`App` → `Background` → `System`),
/// then descending CPU%, descending memory, and ascending display name.
#[must_use]
pub fn group_processes_by_tier(processes: &[ProcessSnapshot]) -> Vec<ProcessGroup> {
    let mut grouped: BTreeMap<(ProcessTier, String), ProcessGroup> = BTreeMap::new();

    for proc_snap in processes {
        let key = if proc_snap.group_key.is_empty() {
            proc_snap.name.clone()
        } else {
            proc_snap.group_key.clone()
        };
        let display = if proc_snap.display_name.is_empty() {
            proc_snap.name.clone()
        } else {
            proc_snap.display_name.clone()
        };

        let entry = grouped
            .entry((proc_snap.tier, key.clone()))
            .or_insert_with(|| ProcessGroup {
                group_key: key,
                display_name: display,
                tier: proc_snap.tier,
                process_count: 0,
                total_cpu_pct: 0.0,
                total_memory_working_bytes: 0,
                total_disk_bytes_per_sec: 0.0,
                total_network_bytes_per_sec: 0.0,
                total_gpu_pct: 0.0,
                pids: Vec::new(),
            });

        entry.process_count += 1;
        entry.pids.push(proc_snap.identity.pid);

        if let Some(cpu) = proc_snap.cpu_pct.copied_value()
            && cpu.is_finite()
            && cpu > 0.0
        {
            entry.total_cpu_pct += cpu;
        }
        if let Some(mem) = proc_snap.memory_working_bytes.copied_value() {
            entry.total_memory_working_bytes = entry.total_memory_working_bytes.saturating_add(mem);
        }
        if let Some(r) = proc_snap.disk_read_bytes_per_sec.copied_value()
            && r.is_finite()
            && r > 0.0
        {
            entry.total_disk_bytes_per_sec += r;
        }
        if let Some(w) = proc_snap.disk_write_bytes_per_sec.copied_value()
            && w.is_finite()
            && w > 0.0
        {
            entry.total_disk_bytes_per_sec += w;
        }
        if let Some(rx) = proc_snap.net_rx_bytes_per_sec.copied_value()
            && rx.is_finite()
            && rx > 0.0
        {
            entry.total_network_bytes_per_sec += rx;
        }
        if let Some(tx) = proc_snap.net_tx_bytes_per_sec.copied_value()
            && tx.is_finite()
            && tx > 0.0
        {
            entry.total_network_bytes_per_sec += tx;
        }
        if let Some(gpu) = proc_snap.gpu_pct.copied_value()
            && gpu.is_finite()
            && gpu > 0.0
        {
            entry.total_gpu_pct += gpu;
        }
    }

    let mut groups: Vec<ProcessGroup> = grouped.into_values().collect();
    for g in &mut groups {
        g.pids.sort_unstable();
        g.total_cpu_pct = if g.total_cpu_pct.is_finite() {
            g.total_cpu_pct.clamp(0.0, 100.0)
        } else {
            0.0
        };
        g.total_gpu_pct = if g.total_gpu_pct.is_finite() {
            g.total_gpu_pct.clamp(0.0, 100.0)
        } else {
            0.0
        };
    }

    groups.sort_by(|a, b| {
        a.tier
            .cmp(&b.tier)
            .then_with(|| b.total_cpu_pct.total_cmp(&a.total_cpu_pct))
            .then_with(|| {
                b.total_memory_working_bytes
                    .cmp(&a.total_memory_working_bytes)
            })
            .then_with(|| a.display_name.cmp(&b.display_name))
    });

    groups
}

/// Core stateful telemetry engine wrapping a [`PlatformProvider`].
///
/// Manages monotonic delta protection, sleep/wake gap injection into bounded history rings,
/// sequence numbering, and validated control delegation.
pub struct CoreEngine<P: PlatformProvider> {
    provider: P,
    origin: Instant,
    delta_guard: DeltaGuard,
    sequence: u64,
    cpu_history: HistoryRing<f64>,
    memory_history: HistoryRing<f64>,
}

impl<P: PlatformProvider> CoreEngine<P> {
    #[must_use]
    pub fn new(provider: P) -> Self {
        Self::with_history_capacity(provider, crate::history::DEFAULT_HISTORY_CAPACITY)
    }

    #[must_use]
    pub fn with_history_capacity(provider: P, history_capacity: usize) -> Self {
        Self {
            provider,
            origin: Instant::now(),
            delta_guard: DeltaGuard::default(),
            sequence: 0,
            cpu_history: HistoryRing::new(history_capacity),
            memory_history: HistoryRing::new(history_capacity),
        }
    }

    #[must_use]
    pub fn capabilities(&self) -> PlatformCapabilities {
        self.provider.capabilities()
    }

    pub fn host_info(&mut self) -> Result<HostInfo, CoreError> {
        self.provider.host_info()
    }

    /// Collects a new snapshot using wall-clock and monotonic timestamps.
    pub fn sample(&mut self, mask: SamplingMask) -> Result<SystemSnapshot, CoreError> {
        let now_unix_ms = SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .map(|d| u64::try_from(d.as_millis()).unwrap_or(u64::MAX))
            .unwrap_or(0);
        let monotonic_ns = u64::try_from(self.origin.elapsed().as_nanos()).unwrap_or(u64::MAX);
        self.sample_at(mask, now_unix_ms, monotonic_ns)
    }

    /// Collects a snapshot at caller-provided timestamps (useful for deterministic tests and replays).
    pub fn sample_at(
        &mut self,
        mask: SamplingMask,
        timestamp_unix_ms: u64,
        monotonic_ns: u64,
    ) -> Result<SystemSnapshot, CoreError> {
        // Advance a tentative copy of DeltaGuard so a failing provider.sample() never corrupts
        // the baseline timestamp used by the next successful tick.
        let mut next_guard = self.delta_guard.clone();
        let step = next_guard.advance(monotonic_ns);
        let ctx = SampleContext {
            elapsed_secs: step.elapsed_secs,
            elapsed_ms: step.elapsed_ms,
            gap_detected: step.gap_detected,
            timestamp_unix_ms,
            monotonic_ns,
        };

        let mut snapshot = self.provider.sample(mask, &ctx)?;
        self.delta_guard = next_guard;
        self.sequence = self.sequence.saturating_add(1);
        snapshot.schema_version = SNAPSHOT_SCHEMA_VERSION;
        snapshot.sequence = self.sequence;
        snapshot.timestamp_unix_ms = timestamp_unix_ms;
        snapshot.monotonic_ns = monotonic_ns;
        snapshot.elapsed_ms = step.elapsed_ms;
        snapshot.gap_detected = step.gap_detected;

        if step.gap_detected {
            self.cpu_history.push_gap();
            self.memory_history.push_gap();
        }

        if let Some(cpu_pct) = snapshot.cpu.total_usage_pct.copied_value()
            && cpu_pct.is_finite()
        {
            self.cpu_history.push(cpu_pct.clamp(0.0, 100.0));
        }

        if snapshot.memory.total_bytes > 0 {
            let mem_pct =
                (snapshot.memory.used_bytes as f64 / snapshot.memory.total_bytes as f64) * 100.0;
            if mem_pct.is_finite() {
                self.memory_history.push(mem_pct.clamp(0.0, 100.0));
            }
        }

        Ok(snapshot)
    }

    #[must_use]
    pub const fn cpu_history(&self) -> &HistoryRing<f64> {
        &self.cpu_history
    }

    #[must_use]
    pub const fn memory_history(&self) -> &HistoryRing<f64> {
        &self.memory_history
    }

    /// Validates basic process identity invariants before delegating control to the platform provider.
    pub fn control_process(
        &mut self,
        target: ProcessIdentity,
        action: ProcessAction,
    ) -> Result<(), CoreError> {
        if target.pid == 0 {
            return Err(CoreError::InvalidArgument(
                "cannot issue control action against PID 0".to_string(),
            ));
        }
        if matches!(action, ProcessAction::SetAffinity(0)) {
            return Err(CoreError::InvalidArgument(
                "CPU affinity mask must select at least one logical processor".to_string(),
            ));
        }
        self.provider.control_process(target, action)
    }

    pub fn control_service(
        &mut self,
        name: &str,
        scope: Option<&str>,
        action: ServiceAction,
    ) -> Result<(), CoreError> {
        if name.trim().is_empty() {
            return Err(CoreError::InvalidArgument(
                "service name must not be empty".to_string(),
            ));
        }
        let normalized_scope = scope.map(str::trim).filter(|s| !s.is_empty());
        self.provider
            .control_service(name, normalized_scope, action)
    }

    pub fn control_startup_app(
        &mut self,
        id: &str,
        action: StartupAction,
    ) -> Result<(), CoreError> {
        if id.trim().is_empty() {
            return Err(CoreError::InvalidArgument(
                "startup app id must not be empty".to_string(),
            ));
        }
        self.provider.control_startup_app(id, action)
    }

    #[must_use]
    pub const fn provider(&self) -> &P {
        &self.provider
    }

    pub const fn provider_mut(&mut self) -> &mut P {
        &mut self.provider
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::model::{
        CpuSnapshot, MemorySnapshot, MetricAvailability, MetricValue, normalize_cpu_pct,
    };

    struct MockProvider {
        active_processes: HashMap<u32, u64>,
        cpu_value: f64,
    }

    impl MockProvider {
        fn new() -> Self {
            let mut active_processes = HashMap::new();
            active_processes.insert(4242, 1_000_000_000);
            Self {
                active_processes,
                cpu_value: 25.0,
            }
        }
    }

    impl PlatformProvider for MockProvider {
        fn capabilities(&self) -> PlatformCapabilities {
            PlatformCapabilities::default()
        }

        fn host_info(&mut self) -> Result<HostInfo, CoreError> {
            Ok(HostInfo::default())
        }

        fn sample(
            &mut self,
            _mask: SamplingMask,
            _ctx: &SampleContext,
        ) -> Result<SystemSnapshot, CoreError> {
            let mut snap = SystemSnapshot::default();
            snap.cpu.total_usage_pct = MetricValue::available(self.cpu_value);
            snap.memory.total_bytes = 1000;
            snap.memory.used_bytes = 500;
            Ok(snap)
        }

        fn control_process(
            &mut self,
            target: ProcessIdentity,
            _action: ProcessAction,
        ) -> Result<(), CoreError> {
            let Some(&actual_start) = self.active_processes.get(&target.pid) else {
                return Err(CoreError::NotFound(format!("PID {}", target.pid)));
            };
            if target.start_time_ns != 0 && actual_start != target.start_time_ns {
                return Err(CoreError::ProcessIdentityMismatch {
                    pid: target.pid,
                    expected_start_ns: target.start_time_ns,
                    actual_start_ns: actual_start,
                });
            }
            Ok(())
        }

        fn control_service(
            &mut self,
            _name: &str,
            _scope: Option<&str>,
            _action: ServiceAction,
        ) -> Result<(), CoreError> {
            Ok(())
        }

        fn control_startup_app(
            &mut self,
            _id: &str,
            _action: StartupAction,
        ) -> Result<(), CoreError> {
            Ok(())
        }
    }

    #[test]
    fn delta_guard_handles_first_normal_sleep_and_regression() {
        let mut guard = DeltaGuard::default();

        // First sample has no elapsed delta and no gap.
        let s1 = guard.advance(1_000_000_000);
        assert_eq!(s1.elapsed_secs, None);
        assert!(!s1.gap_detected);

        // Normal 1-second tick.
        let s2 = guard.advance(2_000_000_000);
        assert_eq!(s2.elapsed_secs, Some(1.0));
        assert_eq!(s2.elapsed_ms, 1000);
        assert!(!s2.gap_detected);

        // Sleep/wake jump > 15s (20s jump).
        let s3 = guard.advance(22_000_000_000);
        assert_eq!(s3.elapsed_secs, None);
        assert_eq!(s3.elapsed_ms, 20_000);
        assert!(s3.gap_detected);

        // Recovery on next normal 1-second tick.
        let s4 = guard.advance(23_000_000_000);
        assert_eq!(s4.elapsed_secs, Some(1.0));
        assert!(!s4.gap_detected);

        // Clock regression / wraparound.
        let s5 = guard.advance(20_000_000_000);
        assert_eq!(s5.elapsed_secs, None);
        assert!(s5.gap_detected);
    }

    #[test]
    fn counter_rate_rejects_wraparound_and_invalid_intervals() {
        assert_eq!(safe_counter_delta(100, 250), Some(150));
        assert_eq!(safe_counter_delta(250, 100), None);
        assert_eq!(safe_counter_rate(100, 300, 2.0), Some(100.0));
        assert_eq!(safe_counter_rate(300, 100, 2.0), None);
        assert_eq!(safe_counter_rate(100, 300, 0.0), None);
        assert_eq!(safe_counter_rate(100, 300, -1.0), None);
        assert_eq!(safe_counter_rate(100, 300, f64::NAN), None);
        assert_eq!(safe_counter_rate(0, u64::MAX, 1e-320), None);
    }

    #[test]
    fn engine_records_history_gap_on_sleep_jump() {
        let mut engine = CoreEngine::new(MockProvider::new());
        let first = engine.sample_at(SamplingMask::SYSTEM_SUMMARY, 1000, 1_000_000_000);
        assert!(first.is_ok());

        let second = engine.sample_at(SamplingMask::SYSTEM_SUMMARY, 2000, 2_000_000_000);
        assert!(second.is_ok());
        assert_eq!(engine.cpu_history().as_vec(), vec![Some(25.0), Some(25.0)]);

        // 30-second sleep jump injects explicit None gap before the post-wake sample.
        let third = engine.sample_at(SamplingMask::SYSTEM_SUMMARY, 32_000, 32_000_000_000);
        let third = match third {
            Ok(s) => s,
            Err(e) => panic!("unexpected error: {e}"),
        };
        assert!(third.gap_detected);
        assert_eq!(
            engine.cpu_history().as_vec(),
            vec![Some(25.0), Some(25.0), None, Some(25.0)]
        );
    }

    #[test]
    fn control_process_rejects_pid_reuse_and_invalid_inputs() {
        let mut engine = CoreEngine::new(MockProvider::new());

        // PID 0 is always rejected.
        let zero_err = engine.control_process(ProcessIdentity::new(0, 0), ProcessAction::Kill);
        assert!(matches!(zero_err, Err(CoreError::InvalidArgument(_))));

        // Affinity 0 is rejected.
        let aff_err = engine.control_process(
            ProcessIdentity::new(4242, 1_000_000_000),
            ProcessAction::SetAffinity(0),
        );
        assert!(matches!(aff_err, Err(CoreError::InvalidArgument(_))));

        // Matching identity succeeds.
        assert!(
            engine
                .control_process(
                    ProcessIdentity::new(4242, 1_000_000_000),
                    ProcessAction::Terminate,
                )
                .is_ok()
        );

        // Simulated PID reuse: PID 4242 now has a newer start_time_ns.
        engine
            .provider_mut()
            .active_processes
            .insert(4242, 9_999_999_999);
        let reuse_err = engine.control_process(
            ProcessIdentity::new(4242, 1_000_000_000),
            ProcessAction::Kill,
        );
        assert!(matches!(
            reuse_err,
            Err(CoreError::ProcessIdentityMismatch {
                pid: 4242,
                expected_start_ns: 1_000_000_000,
                actual_start_ns: 9_999_999_999,
            })
        ));
    }

    #[test]
    fn process_tree_handles_hierarchy_orphans_and_cycles() {
        let make_proc = |pid: u32, ppid: Option<u32>| ProcessSnapshot {
            identity: ProcessIdentity::new(pid, 1),
            parent_pid: ppid,
            name: format!("p{pid}"),
            ..ProcessSnapshot::default()
        };

        let procs = vec![
            make_proc(1, None),
            make_proc(10, Some(1)),
            make_proc(11, Some(10)),
            make_proc(50, Some(999)),  // orphan -> promoted to root
            make_proc(100, Some(101)), // 2-node cycle 100 <-> 101
            make_proc(101, Some(100)),
        ];

        let tree = build_process_tree(&procs);
        let root_pids: Vec<u32> = tree.iter().map(|n| n.pid).collect();
        assert_eq!(root_pids, vec![1, 50, 100]);
        assert_eq!(tree[0].children.len(), 1);
        assert_eq!(tree[0].children[0].pid, 10);
        assert_eq!(tree[0].children[0].children[0].pid, 11);
        assert_eq!(tree[2].children.len(), 1);
        assert_eq!(tree[2].children[0].pid, 101);
    }

    #[test]
    fn process_grouping_aggregates_three_tiers() {
        let mut app1 = ProcessSnapshot {
            identity: ProcessIdentity::new(100, 1),
            name: "Safari".to_string(),
            display_name: "Safari".to_string(),
            group_key: "Safari.app".to_string(),
            tier: ProcessTier::App,
            cpu_pct: MetricValue::available(normalize_cpu_pct(40.0, 10)),
            memory_working_bytes: MetricValue::available(200),
            disk_read_bytes_per_sec: MetricValue::available(50.0),
            ..ProcessSnapshot::default()
        };
        let app2 = ProcessSnapshot {
            identity: ProcessIdentity::new(101, 1),
            name: "com.apple.WebKit".to_string(),
            display_name: "Safari".to_string(),
            group_key: "Safari.app".to_string(),
            tier: ProcessTier::App,
            cpu_pct: MetricValue::available(normalize_cpu_pct(60.0, 10)),
            memory_working_bytes: MetricValue::available(300),
            disk_write_bytes_per_sec: MetricValue::available(25.0),
            ..ProcessSnapshot::default()
        };
        let bg = ProcessSnapshot {
            identity: ProcessIdentity::new(200, 1),
            name: "zsh".to_string(),
            display_name: "zsh".to_string(),
            group_key: "zsh".to_string(),
            tier: ProcessTier::Background,
            cpu_pct: MetricValue::available(1.5),
            memory_working_bytes: MetricValue::available(50),
            ..ProcessSnapshot::default()
        };
        let sys = ProcessSnapshot {
            identity: ProcessIdentity::new(1, 1),
            name: "launchd".to_string(),
            display_name: "launchd".to_string(),
            group_key: "launchd".to_string(),
            tier: ProcessTier::System,
            cpu_pct: MetricValue::available(0.5),
            memory_working_bytes: MetricValue::available(100),
            ..ProcessSnapshot::default()
        };

        app1.gpu_pct = MetricValue::available(12.5);
        let groups = group_processes_by_tier(&[sys, bg, app1, app2]);
        assert_eq!(groups.len(), 3);
        assert_eq!(groups[0].tier, ProcessTier::App);
        assert_eq!(groups[0].group_key, "Safari.app");
        assert_eq!(groups[0].process_count, 2);
        assert!((groups[0].total_cpu_pct - 10.0).abs() < 1e-6);
        assert_eq!(groups[0].total_memory_working_bytes, 500);
        assert!((groups[0].total_disk_bytes_per_sec - 75.0).abs() < 1e-6);
        assert!((groups[0].total_gpu_pct - 12.5).abs() < 1e-6);
        assert_eq!(groups[1].tier, ProcessTier::Background);
        assert_eq!(groups[2].tier, ProcessTier::System);
    }

    #[test]
    fn delta_guard_exact_boundaries_and_reset() {
        let mut guard = DeltaGuard::new(5_000_000_000);
        let first = guard.advance(1_000_000_000);
        assert!(first.elapsed_secs.is_none());
        assert!(!first.gap_detected);

        // Zero elapsed time (same timestamp) is treated as a clock discontinuity.
        let zero = guard.advance(1_000_000_000);
        assert!(zero.elapsed_secs.is_none());
        assert!(zero.gap_detected);

        // Exact threshold is NOT a gap; threshold + 1ns IS a gap.
        let exact = guard.advance(6_000_000_000);
        assert_eq!(exact.elapsed_ms, 5_000);
        assert!(!exact.gap_detected);
        assert!(exact.elapsed_secs.is_some());

        let over = guard.advance(11_000_000_001);
        assert!(over.elapsed_secs.is_none());
        assert!(over.gap_detected);

        guard.reset();
        let after_reset = guard.advance(20_000_000_000);
        assert!(after_reset.elapsed_secs.is_none());
        assert!(!after_reset.gap_detected);
    }

    #[test]
    fn counter_rate_and_normalize_cpu_edge_cases() {
        assert_eq!(safe_counter_rate(100, 100, 1.0), Some(0.0));
        assert_eq!(safe_counter_rate(100, 200, f64::INFINITY), None);
        assert_eq!(safe_counter_rate(100, 200, f64::NEG_INFINITY), None);
        assert!(safe_counter_rate(0, u64::MAX, 1.0).is_some());

        assert!((normalize_cpu_pct(f64::NAN, 8) - 0.0).abs() < 1e-9);
        assert!((normalize_cpu_pct(f64::INFINITY, 8) - 0.0).abs() < 1e-9);
        assert!((normalize_cpu_pct(-15.0, 8) - 0.0).abs() < 1e-9);
        assert!((normalize_cpu_pct(250.0, 0) - 100.0).abs() < 1e-9);
        assert!((normalize_cpu_pct(400.0, 8) - 50.0).abs() < 1e-9);
        assert!((normalize_cpu_pct(900.0, 8) - 100.0).abs() < 1e-9);
    }

    #[test]
    fn metric_value_all_availability_variants() {
        let avail = MetricValue::available(42_u64);
        assert!(avail.is_available());
        assert_eq!(avail.copied_value(), Some(42));
        assert_eq!(avail.as_option(), Some(&42));

        for variant in [
            MetricAvailability::NotApplicable,
            MetricAvailability::Unsupported,
            MetricAvailability::PermissionDenied,
            MetricAvailability::TemporarilyUnavailable,
            MetricAvailability::CollectionFailed,
        ] {
            let m = MetricValue::<u64>::unavailable(variant);
            assert!(!m.is_available());
            assert_eq!(m.copied_value(), None);
            assert_eq!(m.as_option(), None);
            assert_eq!(m.availability, variant);
        }
    }

    #[test]
    fn engine_sample_at_handles_memory_clamp_zero_total_unavailable_cpu_and_masks() {
        struct MaskCaptureProvider {
            last_mask: SamplingMask,
            cpu_available: bool,
            mem_used: u64,
            mem_total: u64,
        }
        impl PlatformProvider for MaskCaptureProvider {
            fn capabilities(&self) -> PlatformCapabilities {
                PlatformCapabilities::default()
            }
            fn host_info(&mut self) -> Result<HostInfo, CoreError> {
                Ok(HostInfo::default())
            }
            fn sample(
                &mut self,
                mask: SamplingMask,
                _ctx: &SampleContext,
            ) -> Result<SystemSnapshot, CoreError> {
                self.last_mask = mask;
                Ok(SystemSnapshot {
                    cpu: CpuSnapshot {
                        total_usage_pct: if self.cpu_available {
                            MetricValue::available(33.5)
                        } else {
                            MetricValue::temporarily_unavailable()
                        },
                        ..CpuSnapshot::default()
                    },
                    memory: MemorySnapshot {
                        total_bytes: self.mem_total,
                        used_bytes: self.mem_used,
                        ..MemorySnapshot::default()
                    },
                    ..SystemSnapshot::default()
                })
            }
            fn control_process(
                &mut self,
                _target: ProcessIdentity,
                _action: ProcessAction,
            ) -> Result<(), CoreError> {
                Ok(())
            }
            fn control_service(
                &mut self,
                _name: &str,
                _scope: Option<&str>,
                _action: ServiceAction,
            ) -> Result<(), CoreError> {
                Ok(())
            }
            fn control_startup_app(
                &mut self,
                _id: &str,
                _action: StartupAction,
            ) -> Result<(), CoreError> {
                Ok(())
            }
        }

        let mut engine = CoreEngine::new(MaskCaptureProvider {
            last_mask: SamplingMask::empty(),
            cpu_available: false,
            mem_used: 0,
            mem_total: 0,
        });

        let partial = SamplingMask::SYSTEM_SUMMARY | SamplingMask::MEMORY;
        let s1 = engine
            .sample_at(partial, 1_700_000_000_000, 1_000_000_000)
            .expect("tick 1 should succeed");
        assert_eq!(s1.sequence, 1);
        assert_eq!(s1.schema_version, SNAPSHOT_SCHEMA_VERSION);
        assert_eq!(engine.provider().last_mask, partial);
        assert_eq!(engine.cpu_history().len(), 0);
        assert_eq!(engine.memory_history().len(), 0);

        // Next tick with available CPU and used > total memory clamps memory % to 100.0.
        engine.provider_mut().cpu_available = true;
        engine.provider_mut().mem_total = 100;
        engine.provider_mut().mem_used = 150;
        let s2 = engine
            .sample_at(SamplingMask::ALL, 1_700_000_001_000, 2_000_000_000)
            .expect("tick 2 should succeed");
        assert_eq!(s2.sequence, 2);
        assert_eq!(engine.cpu_history().latest_value().copied(), Some(33.5));
        assert_eq!(engine.memory_history().latest_value().copied(), Some(100.0));

        // 30s sleep jump injects gaps into BOTH cpu_history and memory_history.
        let s3 = engine
            .sample_at(SamplingMask::ALL, 1_700_000_031_000, 32_000_000_000)
            .expect("tick 3 should succeed");
        assert!(s3.gap_detected);
        assert!(engine.cpu_history().iter().any(Option::is_none));
        assert!(engine.memory_history().iter().any(Option::is_none));
    }

    #[test]
    fn engine_control_service_and_startup_validation() {
        struct RecordingControlProvider {
            last_service: Option<(String, Option<String>, ServiceAction)>,
            last_startup: Option<(String, StartupAction)>,
        }
        impl PlatformProvider for RecordingControlProvider {
            fn capabilities(&self) -> PlatformCapabilities {
                PlatformCapabilities::default()
            }
            fn host_info(&mut self) -> Result<HostInfo, CoreError> {
                Ok(HostInfo::default())
            }
            fn sample(
                &mut self,
                _mask: SamplingMask,
                _ctx: &SampleContext,
            ) -> Result<SystemSnapshot, CoreError> {
                Ok(SystemSnapshot::default())
            }
            fn control_process(
                &mut self,
                _target: ProcessIdentity,
                _action: ProcessAction,
            ) -> Result<(), CoreError> {
                Ok(())
            }
            fn control_service(
                &mut self,
                name: &str,
                scope: Option<&str>,
                action: ServiceAction,
            ) -> Result<(), CoreError> {
                self.last_service =
                    Some((name.to_string(), scope.map(ToString::to_string), action));
                Ok(())
            }
            fn control_startup_app(
                &mut self,
                id: &str,
                action: StartupAction,
            ) -> Result<(), CoreError> {
                self.last_startup = Some((id.to_string(), action));
                Ok(())
            }
        }

        let mut engine = CoreEngine::new(RecordingControlProvider {
            last_service: None,
            last_startup: None,
        });

        assert!(matches!(
            engine.control_service("   ", None, ServiceAction::Start),
            Err(CoreError::InvalidArgument(_))
        ));
        assert!(matches!(
            engine.control_startup_app("  ", StartupAction::Disable),
            Err(CoreError::InvalidArgument(_))
        ));

        // Normalizes blank scope to None and trims surrounding whitespace from non-empty scope.
        engine
            .control_service("nginx.service", Some("   "), ServiceAction::Restart)
            .expect("valid service action must succeed");
        assert_eq!(
            engine.provider().last_service,
            Some(("nginx.service".to_string(), None, ServiceAction::Restart))
        );

        engine
            .control_service("foo", Some(" user "), ServiceAction::Stop)
            .expect("scoped service action must succeed");
        assert_eq!(
            engine.provider().last_service,
            Some((
                "foo".to_string(),
                Some("user".to_string()),
                ServiceAction::Stop
            ))
        );

        engine
            .control_startup_app("HKCU:Demo", StartupAction::Enable)
            .expect("valid startup action must succeed");
        assert_eq!(
            engine.provider().last_startup,
            Some(("HKCU:Demo".to_string(), StartupAction::Enable))
        );
    }

    #[test]
    fn process_tree_handles_self_parent_lollipop_cycles_and_empty_input() {
        assert!(build_process_tree(&[]).is_empty());

        let make = |pid: u32, ppid: Option<u32>| ProcessSnapshot {
            identity: ProcessIdentity::new(pid, 1),
            parent_pid: ppid,
            name: format!("p{pid}"),
            ..ProcessSnapshot::default()
        };

        // Self-parent (50 -> 50) + 3-node lollipop cycle (100 -> 101 -> 102 -> 101)
        let procs = vec![
            make(50, Some(50)),
            make(100, Some(101)),
            make(101, Some(102)),
            make(102, Some(101)),
        ];
        let tree = build_process_tree(&procs);
        // Every node must appear exactly once and never loop infinitely.
        fn count_nodes(nodes: &[ProcessTreeNode]) -> usize {
            nodes.iter().map(|n| 1 + count_nodes(&n.children)).sum()
        }
        assert_eq!(count_nodes(&tree), 4);
    }

    #[test]
    fn group_processes_handles_nan_fallbacks_unavailable_and_tiebreakers() {
        let p_nan = ProcessSnapshot {
            identity: ProcessIdentity::new(10, 1),
            name: "alpha".to_string(),
            display_name: String::new(),
            group_key: String::new(),
            tier: ProcessTier::Background,
            cpu_pct: MetricValue::available(f64::NAN),
            gpu_pct: MetricValue::available(f64::INFINITY),
            memory_working_bytes: MetricValue::unavailable(MetricAvailability::PermissionDenied),
            ..ProcessSnapshot::default()
        };
        let p_beta = ProcessSnapshot {
            identity: ProcessIdentity::new(11, 1),
            name: "beta".to_string(),
            display_name: "Beta".to_string(),
            group_key: "beta".to_string(),
            tier: ProcessTier::Background,
            cpu_pct: MetricValue::available(0.0),
            memory_working_bytes: MetricValue::available(100),
            ..ProcessSnapshot::default()
        };
        let p_gamma = ProcessSnapshot {
            identity: ProcessIdentity::new(12, 1),
            name: "gamma".to_string(),
            display_name: "Alpha".to_string(),
            group_key: "gamma".to_string(),
            tier: ProcessTier::Background,
            cpu_pct: MetricValue::available(0.0),
            memory_working_bytes: MetricValue::available(100),
            ..ProcessSnapshot::default()
        };

        let groups = group_processes_by_tier(&[p_nan, p_beta, p_gamma]);
        assert_eq!(groups.len(), 3);
        // Same tier + same CPU + same mem (100) -> sorted ascending by display_name ("Alpha" before "Beta")
        assert_eq!(groups[0].display_name, "Alpha");
        assert_eq!(groups[1].display_name, "Beta");
        // p_nan falls back to name "alpha", ignores NaN/Inf and PermissionDenied mem
        assert_eq!(groups[2].group_key, "alpha");
        assert_eq!(groups[2].display_name, "alpha");
        assert!(groups[2].total_cpu_pct.is_finite());
        assert!((groups[2].total_cpu_pct - 0.0).abs() < 1e-9);
        assert!(groups[2].total_gpu_pct.is_finite());
        assert!((groups[2].total_gpu_pct - 0.0).abs() < 1e-9);
        assert_eq!(groups[2].total_memory_working_bytes, 0);
    }

    #[test]
    fn sample_at_failed_provider_does_not_corrupt_delta_guard_baseline() {
        struct FlakyProvider {
            fail_next: bool,
            observed_elapsed: Vec<Option<f64>>,
        }

        impl PlatformProvider for FlakyProvider {
            fn capabilities(&self) -> PlatformCapabilities {
                PlatformCapabilities::default()
            }

            fn host_info(&mut self) -> Result<HostInfo, CoreError> {
                Ok(HostInfo::default())
            }

            fn sample(
                &mut self,
                _mask: SamplingMask,
                ctx: &SampleContext,
            ) -> Result<SystemSnapshot, CoreError> {
                self.observed_elapsed.push(ctx.elapsed_secs);
                if self.fail_next {
                    self.fail_next = false;
                    return Err(CoreError::PlatformError(
                        "transient read failure".to_string(),
                    ));
                }
                Ok(SystemSnapshot::default())
            }

            fn control_process(
                &mut self,
                _target: ProcessIdentity,
                _action: ProcessAction,
            ) -> Result<(), CoreError> {
                Ok(())
            }

            fn control_service(
                &mut self,
                _name: &str,
                _scope: Option<&str>,
                _action: ServiceAction,
            ) -> Result<(), CoreError> {
                Ok(())
            }

            fn control_startup_app(
                &mut self,
                _id: &str,
                _action: StartupAction,
            ) -> Result<(), CoreError> {
                Ok(())
            }
        }

        let mut engine = CoreEngine::new(FlakyProvider {
            fail_next: false,
            observed_elapsed: Vec::new(),
        });

        assert!(
            engine
                .sample_at(SamplingMask::SYSTEM_SUMMARY, 1000, 1_000_000_000)
                .is_ok()
        );
        engine.provider_mut().fail_next = true;
        assert!(
            engine
                .sample_at(SamplingMask::SYSTEM_SUMMARY, 2000, 2_000_000_000)
                .is_err()
        );
        // Next successful sample at t=3s must measure 2.0s elapsed from the last *successful* tick (t=1s).
        let snap3 = engine
            .sample_at(SamplingMask::SYSTEM_SUMMARY, 3000, 3_000_000_000)
            .expect("tick 3 must succeed");
        assert_eq!(snap3.elapsed_ms, 2000);
        assert_eq!(
            engine.provider().observed_elapsed,
            vec![None, Some(1.0), Some(2.0)]
        );
    }

    #[test]
    fn sample_at_sanitizes_nan_inf_and_out_of_range_cpu_history() {
        let mut engine = CoreEngine::new(MockProvider::new());
        for (idx, val) in [
            f64::NAN,
            f64::INFINITY,
            f64::NEG_INFINITY,
            -15.0,
            250.0,
            42.5,
        ]
        .into_iter()
        .enumerate()
        {
            engine.provider_mut().cpu_value = val;
            let ts = ((idx + 1) as u64) * 1_000;
            let mono = ts * 1_000_000;
            assert!(
                engine
                    .sample_at(SamplingMask::SYSTEM_SUMMARY, ts, mono)
                    .is_ok()
            );
        }

        // Only finite values were recorded, clamped strictly to [0.0, 100.0].
        assert_eq!(
            engine.cpu_history().as_vec(),
            vec![Some(0.0), Some(100.0), Some(42.5)]
        );
    }

    #[test]
    fn build_process_tree_handles_5000_deep_chain_and_disjoint_cycles() {
        let mut procs = Vec::with_capacity(5010);
        procs.push(ProcessSnapshot {
            identity: ProcessIdentity::new(1, 1),
            parent_pid: None,
            name: "p1".to_string(),
            ..ProcessSnapshot::default()
        });
        for pid in 2..=5000_u32 {
            procs.push(ProcessSnapshot {
                identity: ProcessIdentity::new(pid, u64::from(pid)),
                parent_pid: Some(pid - 1),
                name: format!("p{pid}"),
                ..ProcessSnapshot::default()
            });
        }
        // Two disjoint 3-node cycles: 6001->6002->6003->6001 and 7001->7002->7003->7001
        for base in [6000_u32, 7000_u32] {
            procs.push(ProcessSnapshot {
                identity: ProcessIdentity::new(base + 1, 1),
                parent_pid: Some(base + 3),
                ..ProcessSnapshot::default()
            });
            procs.push(ProcessSnapshot {
                identity: ProcessIdentity::new(base + 2, 1),
                parent_pid: Some(base + 1),
                ..ProcessSnapshot::default()
            });
            procs.push(ProcessSnapshot {
                identity: ProcessIdentity::new(base + 3, 1),
                parent_pid: Some(base + 2),
                ..ProcessSnapshot::default()
            });
        }

        let tree = build_process_tree(&procs);
        // Count all nodes iteratively so even the test never recurses 5000 frames deep.
        let mut count = 0_usize;
        let mut stack: Vec<&ProcessTreeNode> = tree.iter().collect();
        while let Some(node) = stack.pop() {
            count += 1;
            for c in &node.children {
                stack.push(c);
            }
        }
        assert_eq!(count, 5006);
        assert_eq!(tree.len(), 3);
    }

    #[test]
    fn group_processes_saturates_u64_memory_and_ignores_negative_rates() {
        let p1 = ProcessSnapshot {
            identity: ProcessIdentity::new(1, 1),
            name: "big".to_string(),
            display_name: "Big".to_string(),
            group_key: "big".to_string(),
            tier: ProcessTier::App,
            cpu_pct: MetricValue::available(80.0),
            memory_working_bytes: MetricValue::available(u64::MAX - 10),
            disk_read_bytes_per_sec: MetricValue::available(-500.0),
            net_rx_bytes_per_sec: MetricValue::available(f64::NEG_INFINITY),
            ..ProcessSnapshot::default()
        };
        let p2 = ProcessSnapshot {
            identity: ProcessIdentity::new(2, 1),
            name: "big".to_string(),
            display_name: "Big".to_string(),
            group_key: "big".to_string(),
            tier: ProcessTier::App,
            cpu_pct: MetricValue::available(60.0),
            memory_working_bytes: MetricValue::available(100),
            disk_write_bytes_per_sec: MetricValue::available(250.0),
            ..ProcessSnapshot::default()
        };

        let groups = group_processes_by_tier(&[p1, p2]);
        assert_eq!(groups.len(), 1);
        assert_eq!(groups[0].total_memory_working_bytes, u64::MAX);
        assert!((groups[0].total_cpu_pct - 100.0).abs() < 1e-9);
        assert!((groups[0].total_disk_bytes_per_sec - 250.0).abs() < 1e-9);
        assert!((groups[0].total_network_bytes_per_sec - 0.0).abs() < 1e-9);
    }
}
