use std::collections::HashMap;
use std::mem::MaybeUninit;

use ctrlshiftesc_core::SamplingMask;
use windows::Win32::System::Performance::{
    PDH_FMT_COUNTERVALUE, PDH_FMT_COUNTERVALUE_ITEM_W, PDH_FMT_DOUBLE, PDH_HCOUNTER, PDH_HQUERY,
    PDH_MORE_DATA, PdhAddEnglishCounterW, PdhCloseQuery, PdhCollectQueryData,
    PdhGetFormattedCounterArrayW, PdhGetFormattedCounterValue, PdhOpenQueryW,
};
use windows::core::PCWSTR;

use super::win_util::{pwstr_to_string, to_wide_null};

#[derive(Debug, Default)]
pub(super) struct PdhDiskValues {
    pub(super) read_bps: f64,
    pub(super) write_bps: f64,
    pub(super) idle_pct: Option<f64>,
    pub(super) disk_time_pct: Option<f64>,
    pub(super) read_iops: f64,
    pub(super) write_iops: f64,
    pub(super) avg_latency_ms: f64,
    pub(super) queue_depth: f64,
}

#[derive(Debug, Default)]
pub(super) struct PdhSample {
    pub(super) cpu_perf_pct: Option<f64>,
    pub(super) pagefile_pct: Option<f64>,
    pub(super) mem_free_zero_bytes: Option<u64>,
    pub(super) mem_modified_bytes: Option<u64>,
    pub(super) mem_standby_core_bytes: Option<u64>,
    pub(super) mem_standby_normal_bytes: Option<u64>,
    pub(super) mem_standby_reserve_bytes: Option<u64>,
    pub(super) disks: HashMap<String, PdhDiskValues>,
    /// True when the GPU PDH query ran and produced a post-warmup sample this tick.
    pub(super) gpu_collected: bool,
    /// Keyed by lowercase LUID string `0x........_0x........` -> engine name -> utilization %.
    pub(super) gpu_engines_by_luid: HashMap<String, HashMap<String, f64>>,
    /// Keyed by lowercase LUID string -> system-wide `(dedicated_used_bytes, shared_used_bytes)`.
    pub(super) gpu_adapter_mem_by_luid: HashMap<String, (u64, u64)>,
    /// Per-PID GPU utilization % and dominant engine name.
    pub(super) proc_gpu_util: HashMap<u32, (f64, String)>,
    /// Per-PID GPU local + shared memory bytes.
    pub(super) proc_gpu_mem: HashMap<u32, u64>,
}

struct PdhQueryHandle {
    query: PDH_HQUERY,
    primed: bool,
}

// SAFETY: PDH query handles are process-global Win32 handles accessed exclusively via `&mut self`.
unsafe impl Send for PdhQueryHandle {}

impl PdhQueryHandle {
    fn open() -> Option<Self> {
        let mut query = PDH_HQUERY::default();
        // SAFETY: PdhOpenQueryW initializes `query`.
        if unsafe { PdhOpenQueryW(PCWSTR::null(), 0, &raw mut query) } != 0 {
            return None;
        }
        Some(Self {
            query,
            primed: false,
        })
    }

    fn add_counter(&self, path: &str) -> Option<PDH_HCOUNTER> {
        let wide = to_wide_null(path);
        let mut h = PDH_HCOUNTER::default();
        // SAFETY: query is valid and `wide` is NUL-terminated UTF-16.
        let status =
            unsafe { PdhAddEnglishCounterW(self.query, PCWSTR(wide.as_ptr()), 0, &raw mut h) };
        (status == 0).then_some(h)
    }

    fn prime(&mut self) {
        // SAFETY: query is valid.
        if unsafe { PdhCollectQueryData(self.query) } == 0 {
            self.primed = true;
        }
    }

    fn collect_ready(&mut self) -> bool {
        // SAFETY: query is valid.
        if unsafe { PdhCollectQueryData(self.query) } != 0 {
            return false;
        }
        if !self.primed {
            self.primed = true;
            return false;
        }
        true
    }
}

impl Drop for PdhQueryHandle {
    fn drop(&mut self) {
        // SAFETY: query was opened by PdhOpenQueryW and is closed once on Drop.
        unsafe {
            let _ = PdhCloseQuery(self.query);
        }
    }
}

struct SysPdhGroup {
    handle: PdhQueryHandle,
    c_cpu_perf: Option<PDH_HCOUNTER>,
    c_pagefile: Option<PDH_HCOUNTER>,
    c_mem_free_zero: Option<PDH_HCOUNTER>,
    c_mem_modified: Option<PDH_HCOUNTER>,
    c_mem_standby_core: Option<PDH_HCOUNTER>,
    c_mem_standby_normal: Option<PDH_HCOUNTER>,
    c_mem_standby_reserve: Option<PDH_HCOUNTER>,
}

struct DiskPdhGroup {
    handle: PdhQueryHandle,
    c_disk_read: Option<PDH_HCOUNTER>,
    c_disk_write: Option<PDH_HCOUNTER>,
    c_disk_idle: Option<PDH_HCOUNTER>,
    c_disk_active: Option<PDH_HCOUNTER>,
    c_disk_reads: Option<PDH_HCOUNTER>,
    c_disk_writes: Option<PDH_HCOUNTER>,
    c_disk_latency: Option<PDH_HCOUNTER>,
    c_disk_queue: Option<PDH_HCOUNTER>,
}

struct GpuPdhGroup {
    handle: PdhQueryHandle,
    c_gpu_engine: Option<PDH_HCOUNTER>,
    c_gpu_adapter_dedicated: Option<PDH_HCOUNTER>,
    c_gpu_adapter_shared: Option<PDH_HCOUNTER>,
    c_gpu_mem_local: Option<PDH_HCOUNTER>,
    c_gpu_mem_shared: Option<PDH_HCOUNTER>,
}

/// Partitioned Windows PDH collector using separate query handles for System/CPU/Memory,
/// PhysicalDisk, and wildcard GPU counters so partial `SamplingMask` ticks never trigger
/// expensive unrequested kernel PDH collections or disturb rate counter deltas.
pub(super) struct PdhCollector {
    sys: Option<SysPdhGroup>,
    disk: Option<DiskPdhGroup>,
    gpu: Option<GpuPdhGroup>,
}

// SAFETY: PDH query and counter handles are process-global Win32 handles accessed exclusively via `&mut self`.
unsafe impl Send for PdhCollector {}

impl PdhCollector {
    pub(super) fn new() -> Option<Self> {
        let sys = PdhQueryHandle::open().map(|handle| {
            let mut group = SysPdhGroup {
                c_cpu_perf: handle
                    .add_counter(r"\Processor Information(_Total)\% Processor Performance"),
                c_pagefile: handle.add_counter(r"\Paging File(_Total)\% Usage"),
                c_mem_free_zero: handle.add_counter(r"\Memory\Free & Zero Page List Bytes"),
                c_mem_modified: handle.add_counter(r"\Memory\Modified Page List Bytes"),
                c_mem_standby_core: handle.add_counter(r"\Memory\Standby Cache Core Bytes"),
                c_mem_standby_normal: handle
                    .add_counter(r"\Memory\Standby Cache Normal Priority Bytes"),
                c_mem_standby_reserve: handle.add_counter(r"\Memory\Standby Cache Reserve Bytes"),
                handle,
            };
            group.handle.prime();
            group
        });

        let disk = PdhQueryHandle::open().map(|handle| {
            let mut group = DiskPdhGroup {
                c_disk_read: handle.add_counter(r"\PhysicalDisk(*)\Disk Read Bytes/sec"),
                c_disk_write: handle.add_counter(r"\PhysicalDisk(*)\Disk Write Bytes/sec"),
                c_disk_idle: handle.add_counter(r"\PhysicalDisk(*)\% Idle Time"),
                c_disk_active: handle.add_counter(r"\PhysicalDisk(*)\% Disk Time"),
                c_disk_reads: handle.add_counter(r"\PhysicalDisk(*)\Disk Reads/sec"),
                c_disk_writes: handle.add_counter(r"\PhysicalDisk(*)\Disk Writes/sec"),
                c_disk_latency: handle.add_counter(r"\PhysicalDisk(*)\Avg. Disk sec/Transfer"),
                c_disk_queue: handle.add_counter(r"\PhysicalDisk(*)\Current Disk Queue Length"),
                handle,
            };
            group.handle.prime();
            group
        });

        let gpu = PdhQueryHandle::open().map(|handle| {
            let mut group = GpuPdhGroup {
                c_gpu_engine: handle.add_counter(r"\GPU Engine(*)\Utilization Percentage"),
                c_gpu_adapter_dedicated: handle
                    .add_counter(r"\GPU Adapter Memory(*)\Dedicated Usage"),
                c_gpu_adapter_shared: handle.add_counter(r"\GPU Adapter Memory(*)\Shared Usage"),
                c_gpu_mem_local: handle.add_counter(r"\GPU Process Memory(*)\Local Usage"),
                c_gpu_mem_shared: handle.add_counter(r"\GPU Process Memory(*)\Shared Usage"),
                handle,
            };
            group.handle.prime();
            group
        });

        if sys.is_none() && disk.is_none() && gpu.is_none() {
            return None;
        }
        Some(Self { sys, disk, gpu })
    }

    pub(super) const fn has_sys(&self) -> bool {
        self.sys.is_some()
    }

    pub(super) const fn has_disk(&self) -> bool {
        self.disk.is_some()
    }

    pub(super) const fn has_gpu(&self) -> bool {
        self.gpu.is_some()
    }

    pub(super) fn collect(&mut self, mask: SamplingMask) -> PdhSample {
        let mut sample = PdhSample::default();

        let want_sys = mask.intersects(
            SamplingMask::SYSTEM_SUMMARY | SamplingMask::CPU_CORES | SamplingMask::MEMORY,
        );
        if want_sys
            && let Some(sys) = &mut self.sys
            && sys.handle.collect_ready()
        {
            sample.cpu_perf_pct = sys.c_cpu_perf.and_then(pdh_read_scalar);
            sample.pagefile_pct = sys.c_pagefile.and_then(pdh_read_scalar);
            sample.mem_free_zero_bytes = sys.c_mem_free_zero.and_then(pdh_read_scalar_u64);
            sample.mem_modified_bytes = sys.c_mem_modified.and_then(pdh_read_scalar_u64);
            sample.mem_standby_core_bytes = sys.c_mem_standby_core.and_then(pdh_read_scalar_u64);
            sample.mem_standby_normal_bytes =
                sys.c_mem_standby_normal.and_then(pdh_read_scalar_u64);
            sample.mem_standby_reserve_bytes =
                sys.c_mem_standby_reserve.and_then(pdh_read_scalar_u64);
        }

        if mask.contains(SamplingMask::DISKS)
            && let Some(disk) = &mut self.disk
            && disk.handle.collect_ready()
        {
            let mut merge_disk = |counter: Option<PDH_HCOUNTER>, f: fn(&mut PdhDiskValues, f64)| {
                if let Some(c) = counter {
                    for (inst, val) in pdh_read_array(c) {
                        if inst == "_Total" {
                            continue;
                        }
                        let entry = sample.disks.entry(inst).or_default();
                        f(entry, val);
                    }
                }
            };
            merge_disk(disk.c_disk_read, |d, v| d.read_bps = v.max(0.0));
            merge_disk(disk.c_disk_write, |d, v| d.write_bps = v.max(0.0));
            merge_disk(disk.c_disk_idle, |d, v| {
                d.idle_pct = Some(v.clamp(0.0, 100.0));
            });
            merge_disk(disk.c_disk_active, |d, v| {
                d.disk_time_pct = Some(v.clamp(0.0, 100.0));
            });
            merge_disk(disk.c_disk_reads, |d, v| d.read_iops = v.max(0.0));
            merge_disk(disk.c_disk_writes, |d, v| d.write_iops = v.max(0.0));
            merge_disk(disk.c_disk_latency, |d, v| {
                d.avg_latency_ms = (v * 1000.0).max(0.0);
            });
            merge_disk(disk.c_disk_queue, |d, v| d.queue_depth = v.max(0.0));
        }

        if mask.intersects(SamplingMask::GPUS | SamplingMask::PROCESSES)
            && let Some(gpu) = &mut self.gpu
            && gpu.handle.collect_ready()
        {
            sample.gpu_collected = true;
            // Single wildcard pass for GPU Engine -> per-hardware-node rollup + per-PID GPU %.
            // Group strictly by (luid, phys, eng_idx) so distinct hardware queues sharing an
            // engtype (e.g. Copy 0 + Copy 1, or unlabeled engines) are never summed together.
            if let Some(c) = gpu.c_gpu_engine {
                let mut adapter_nodes: HashMap<String, HashMap<(u32, u32, String), f64>> =
                    HashMap::new();
                let mut proc_engines: HashMap<u32, HashMap<(u32, u32, String), f64>> =
                    HashMap::new();
                for (inst, val) in pdh_read_array(c) {
                    if !val.is_finite() || val < 0.0 {
                        continue;
                    }
                    let (pid_opt, luid_opt, phys, eng_idx, eng_opt) =
                        parse_gpu_engine_instance(&inst);
                    let eng = match eng_opt.as_deref() {
                        Some(s) if !s.is_empty() => normalize_pdh_engine_name(s),
                        _ => format!("Engine {eng_idx}"),
                    };
                    if let Some(luid) = luid_opt {
                        *adapter_nodes
                            .entry(luid)
                            .or_default()
                            .entry((phys, eng_idx, eng.clone()))
                            .or_insert(0.0) += val;
                    }
                    if let Some(pid) = pid_opt {
                        *proc_engines
                            .entry(pid)
                            .or_default()
                            .entry((phys, eng_idx, eng))
                            .or_insert(0.0) += val;
                    }
                }
                for (luid, nodes) in adapter_nodes {
                    let mut ordered: Vec<((u32, u32, String), f64)> = nodes.into_iter().collect();
                    ordered.sort_by_key(|((p, e, _), _)| (*p, *e));
                    let mut name_counts: HashMap<String, u32> = HashMap::new();
                    let luid_map = sample.gpu_engines_by_luid.entry(luid).or_default();
                    for ((_, _, base_name), util) in ordered {
                        let cnt = name_counts.entry(base_name.clone()).or_insert(0);
                        let label = if *cnt == 0 {
                            base_name
                        } else {
                            format!("{base_name} {}", *cnt)
                        };
                        *cnt += 1;
                        luid_map.insert(label, util.clamp(0.0, 100.0));
                    }
                }
                for (pid, eng_map) in proc_engines {
                    let mut best_eng = String::new();
                    let mut best_val = 0.0_f64;
                    for ((_, _, eng), val) in eng_map {
                        let clamped = val.clamp(0.0, 100.0);
                        if clamped > best_val {
                            best_val = clamped;
                            best_eng = eng;
                        }
                    }
                    if best_val > 0.0 {
                        sample.proc_gpu_util.insert(pid, (best_val, best_eng));
                    }
                }
            }

            // System-wide GPU Adapter Memory (Dedicated + Shared bytes per adapter LUID).
            if let Some(c) = gpu.c_gpu_adapter_dedicated {
                for (inst, val) in pdh_read_array(c) {
                    if val.is_finite()
                        && val >= 0.0
                        && let Some(luid) = parse_luid_from_gpu_instance(&inst)
                    {
                        sample.gpu_adapter_mem_by_luid.entry(luid).or_default().0 += val as u64;
                    }
                }
            }
            if let Some(c) = gpu.c_gpu_adapter_shared {
                for (inst, val) in pdh_read_array(c) {
                    if val.is_finite()
                        && val >= 0.0
                        && let Some(luid) = parse_luid_from_gpu_instance(&inst)
                    {
                        sample.gpu_adapter_mem_by_luid.entry(luid).or_default().1 += val as u64;
                    }
                }
            }

            // Single wildcard pass for GPU Process Memory (Local + Shared).
            for counter in [gpu.c_gpu_mem_local, gpu.c_gpu_mem_shared]
                .into_iter()
                .flatten()
            {
                for (inst, val) in pdh_read_array(counter) {
                    if val.is_finite()
                        && val > 0.0
                        && let Some(pid) = parse_pid_from_gpu_instance(&inst)
                    {
                        *sample.proc_gpu_mem.entry(pid).or_insert(0) += val as u64;
                    }
                }
            }
        }

        sample
    }
}

fn pdh_read_scalar(counter: PDH_HCOUNTER) -> Option<f64> {
    let mut val = MaybeUninit::<PDH_FMT_COUNTERVALUE>::zeroed();
    // SAFETY: PdhGetFormattedCounterValue writes a formatted double value.
    let status =
        unsafe { PdhGetFormattedCounterValue(counter, PDH_FMT_DOUBLE, None, val.as_mut_ptr()) };
    if status != 0 {
        return None;
    }
    // SAFETY: union doubleValue is active when PDH_FMT_DOUBLE succeeds.
    let v = unsafe { val.assume_init().Anonymous.doubleValue };
    v.is_finite().then_some(v)
}

fn pdh_read_scalar_u64(counter: PDH_HCOUNTER) -> Option<u64> {
    pdh_read_scalar(counter)
        .filter(|&v| v >= 0.0)
        .map(|v| v as u64)
}

fn pdh_read_array(counter: PDH_HCOUNTER) -> Vec<(String, f64)> {
    let mut buf_size = 0_u32;
    let mut item_count = 0_u32;
    // SAFETY: first call queries required byte size.
    let st = unsafe {
        PdhGetFormattedCounterArrayW(
            counter,
            PDH_FMT_DOUBLE,
            &raw mut buf_size,
            &raw mut item_count,
            None,
        )
    };
    if st != PDH_MORE_DATA || buf_size == 0 {
        return Vec::new();
    }

    let word_count = (buf_size as usize).div_ceil(size_of::<u64>());
    let mut buf = vec![0_u64; word_count];
    let st2 = unsafe {
        PdhGetFormattedCounterArrayW(
            counter,
            PDH_FMT_DOUBLE,
            &raw mut buf_size,
            &raw mut item_count,
            Some(buf.as_mut_ptr().cast::<PDH_FMT_COUNTERVALUE_ITEM_W>()),
        )
    };
    if st2 != 0 {
        return Vec::new();
    }

    let items = unsafe {
        std::slice::from_raw_parts(
            buf.as_ptr().cast::<PDH_FMT_COUNTERVALUE_ITEM_W>(),
            item_count as usize,
        )
    };
    let mut out = Vec::with_capacity(items.len());
    for item in items {
        // PDH_CSTATUS_VALID_DATA (0) and PDH_CSTATUS_NEW_DATA (1) are the only valid counter states;
        // skipping invalid/stale instances prevents uninitialized or saturated 100% spikes.
        if item.FmtValue.CStatus > 1 {
            continue;
        }
        let name = unsafe { pwstr_to_string(item.szName) };
        let val = unsafe { item.FmtValue.Anonymous.doubleValue };
        if !name.is_empty() && val.is_finite() {
            out.push((name, val));
        }
    }
    out
}

fn parse_gpu_engine_instance(
    inst: &str,
) -> (Option<u32>, Option<String>, u32, u32, Option<String>) {
    let pid = parse_pid_from_gpu_instance(inst);
    let luid = parse_luid_from_gpu_instance(inst);
    let phys = inst
        .find("_phys_")
        .and_then(|s| {
            let rest = &inst[s + 6..];
            let end = rest.find('_').unwrap_or(rest.len());
            rest[..end].parse::<u32>().ok()
        })
        .unwrap_or(0);
    let eng_idx = inst
        .find("_eng_")
        .and_then(|s| {
            let rest = &inst[s + 5..];
            let end = rest.find('_').unwrap_or(rest.len());
            rest[..end].parse::<u32>().ok()
        })
        .unwrap_or(0);
    let eng = inst
        .find("engtype_")
        .map(|start| inst[start + 8..].trim().to_string());
    (pid, luid, phys, eng_idx, eng)
}

fn parse_luid_from_gpu_instance(inst: &str) -> Option<String> {
    inst.find("luid_").and_then(|start| {
        let rest = &inst[start + 5..];
        let parts: Vec<&str> = rest.split('_').take(2).collect();
        (parts.len() == 2).then(|| format!("{}_{}", parts[0], parts[1]).to_ascii_lowercase())
    })
}

fn normalize_pdh_engine_name(raw: &str) -> String {
    match raw {
        "VideoDecode" => "Video Decode".to_string(),
        "VideoEncode" => "Video Encode".to_string(),
        "VideoProcessing" => "Video Processing".to_string(),
        "SceneAssembly" => "Scene Assembly".to_string(),
        "LegacyOverlay" => "Legacy Overlay".to_string(),
        "HighPriority3D" => "High Priority 3D".to_string(),
        "HighPriorityCompute" => "High Priority Compute".to_string(),
        "GDIRender" => "GDI Render".to_string(),
        other => other.to_string(),
    }
}

fn parse_pid_from_gpu_instance(inst: &str) -> Option<u32> {
    let rest = inst.strip_prefix("pid_")?;
    let end = rest.find('_').unwrap_or(rest.len());
    rest[..end].parse::<u32>().ok()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_pdh_gpu_engine_instance_strings_and_normalizes_names() {
        let inst = "pid_4321_luid_0x00000000_0x00012ABC_phys_1_eng_3_engtype_VideoDecode";
        let (pid, luid, phys, eng_idx, eng) = parse_gpu_engine_instance(inst);
        assert_eq!(pid, Some(4321));
        assert_eq!(luid.as_deref(), Some("0x00000000_0x00012abc"));
        assert_eq!(phys, 1);
        assert_eq!(eng_idx, 3);
        assert_eq!(eng.as_deref(), Some("VideoDecode"));

        assert_eq!(normalize_pdh_engine_name("VideoDecode"), "Video Decode");
        assert_eq!(normalize_pdh_engine_name("VideoEncode"), "Video Encode");
        assert_eq!(
            normalize_pdh_engine_name("HighPriority3D"),
            "High Priority 3D"
        );
        assert_eq!(normalize_pdh_engine_name("GDIRender"), "GDI Render");
        assert_eq!(normalize_pdh_engine_name("3D"), "3D");
        assert_eq!(parse_pid_from_gpu_instance("not_a_pid"), None);
    }
}
