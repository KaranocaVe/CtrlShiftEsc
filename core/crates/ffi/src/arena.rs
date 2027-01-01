//! Single-allocation 8-byte-aligned flat binary arena encoder for [`SystemSnapshot`].

use std::collections::HashMap;
use std::mem::{ManuallyDrop, size_of};
use std::ptr;
use std::slice;

use ctrlshiftesc_domain::{
    CpuCoreSnapshot, DiskSnapshot, GpuSnapshot, NetworkSnapshot, PlatformCapabilities,
    ProcessSnapshot, SamplingMask, ServiceInfo, StartupAppInfo, SystemSnapshot, UserSessionInfo,
};

use crate::abi::{
    CSE_ABI_VERSION, CSE_DISK_FLAG_HAS_PAGE_FILE, CSE_DISK_FLAG_HAS_PAGE_FILE_AVAIL,
    CSE_DISK_FLAG_IS_REMOVABLE, CSE_DISK_FLAG_IS_SYSTEM, CSE_GPU_FLAG_IS_SLEEPING_D3,
    CSE_GPU_FLAG_IS_UNIFIED_MEMORY, CSE_PROC_FLAG_EFFICIENCY_MODE, CSE_PROC_FLAG_HAS_PARENT_PID,
    CSE_PROC_FLAG_HAS_UID, CSE_PROC_FLAG_IS_ELEVATED, CSE_PROC_FLAG_UAC_VIRT_AVAIL,
    CSE_PROC_FLAG_UAC_VIRT_MASK, CSE_PROC_FLAG_UAC_VIRT_SHIFT, CSE_SNAPSHOT_MAGIC,
    CSE_STARTUP_FLAG_CAN_TOGGLE, CSE_STARTUP_FLAG_ENABLED, CSE_STR_NONE_OFFSET,
    CSE_SVC_FLAG_CAN_RESTART, CSE_SVC_FLAG_CAN_START, CSE_SVC_FLAG_CAN_STOP, CSE_SVC_FLAG_HAS_PID,
    CSE_SVC_FLAG_IS_READ_ONLY, CSE_USER_FLAG_HAS_UID, CseCpuCoreRow, CseDiskRow, CseGpuRow,
    CseNetworkRow, CsePlatformCapabilities, CseProcessRow, CseServiceRow, CseSliceDesc,
    CseSnapshotBuffer, CseSnapshotHeader, CseStartupAppRow, CseStrRef, CseSystemSummary,
    CseUserSessionRow,
};

/// Encodes a [`PlatformCapabilities`] struct into its C ABI wire representation.
#[must_use]
pub const fn capabilities_to_abi(caps: PlatformCapabilities) -> CsePlatformCapabilities {
    CsePlatformCapabilities {
        platform: caps.platform as u8,
        arch: caps.arch as u8,
        privilege_level: caps.privilege_level as u8,
        services_backend: caps.services_backend as u8,
        cpu_per_core: caps.cpu_per_core as u8,
        cpu_live_frequency: caps.cpu_live_frequency as u8,
        cpu_cache_info: caps.cpu_cache_info as u8,
        cpu_temperature: caps.cpu_temperature as u8,
        cpu_power: caps.cpu_power as u8,
        memory_compressed: caps.memory_compressed as u8,
        memory_pressure: caps.memory_pressure as u8,
        memory_hardware_info: caps.memory_hardware_info as u8,
        disk_iops_latency: caps.disk_iops_latency as u8,
        gpu_utilization: caps.gpu_utilization as u8,
        gpu_engines: caps.gpu_engines as u8,
        gpu_unified_memory: caps.gpu_unified_memory as u8,
        gpu_temperature: caps.gpu_temperature as u8,
        gpu_power: caps.gpu_power as u8,
        process_gpu: caps.process_gpu as u8,
        process_network: caps.process_network as u8,
        process_threads: caps.process_threads as u8,
        process_handles: caps.process_handles as u8,
        process_priority: caps.process_priority as u8,
        process_affinity: caps.process_affinity as u8,
        process_suspend_resume: caps.process_suspend_resume as u8,
        process_efficiency_mode: caps.process_efficiency_mode as u8,
        startup_apps: caps.startup_apps as u8,
        user_sessions: caps.user_sessions as u8,
        _reserved: 0,
    }
}

/// Deduplicated UTF-8 string pool builder borrowing directly from `&SystemSnapshot`.
struct StringPool<'a> {
    bytes: Vec<u8>,
    borrowed: HashMap<&'a str, CseStrRef>,
    owned: HashMap<String, CseStrRef>,
}

impl<'a> StringPool<'a> {
    fn with_capacity(bytes_cap: usize, entries_cap: usize) -> Self {
        Self {
            bytes: Vec::with_capacity(bytes_cap),
            borrowed: HashMap::with_capacity(entries_cap),
            owned: HashMap::new(),
        }
    }

    fn intern(&mut self, value: &'a str) -> Result<CseStrRef, String> {
        if value.is_empty() {
            return Ok(CseStrRef { offset: 0, len: 0 });
        }
        if let Some(&existing) = self.borrowed.get(value) {
            return Ok(existing);
        }
        let offset = u32::try_from(self.bytes.len())
            .map_err(|_| "string pool offset overflowed u32".to_string())?;
        let len =
            u32::try_from(value.len()).map_err(|_| "string length overflowed u32".to_string())?;
        if offset == CSE_STR_NONE_OFFSET {
            return Err("string pool offset collided with CSE_STR_NONE_OFFSET".to_string());
        }
        self.bytes.extend_from_slice(value.as_bytes());
        let str_ref = CseStrRef { offset, len };
        self.borrowed.insert(value, str_ref);
        Ok(str_ref)
    }

    fn intern_opt(&mut self, value: Option<&'a str>) -> Result<CseStrRef, String> {
        match value {
            Some(s) => self.intern(s),
            None => Ok(CseStrRef {
                offset: CSE_STR_NONE_OFFSET,
                len: 0,
            }),
        }
    }

    fn intern_owned(&mut self, value: String) -> Result<CseStrRef, String> {
        if value.is_empty() {
            return Ok(CseStrRef { offset: 0, len: 0 });
        }
        if let Some(&existing) = self.owned.get(&value) {
            return Ok(existing);
        }
        let offset = u32::try_from(self.bytes.len())
            .map_err(|_| "string pool offset overflowed u32".to_string())?;
        let len = u32::try_from(value.len())
            .map_err(|_| "owned string length overflowed u32".to_string())?;
        if offset == CSE_STR_NONE_OFFSET {
            return Err("string pool offset collided with CSE_STR_NONE_OFFSET".to_string());
        }
        self.bytes.extend_from_slice(value.as_bytes());
        let str_ref = CseStrRef { offset, len };
        self.owned.insert(value, str_ref);
        Ok(str_ref)
    }

    fn intern_joined(&mut self, values: &'a [String]) -> Result<CseStrRef, String> {
        match values {
            [] => Ok(CseStrRef { offset: 0, len: 0 }),
            [single] => self.intern(single.as_str()),
            many => {
                let joined = many.join("\0");
                if joined.is_empty() {
                    return Ok(CseStrRef { offset: 0, len: 0 });
                }
                if let Some(&existing) = self.owned.get(&joined) {
                    return Ok(existing);
                }
                let offset = u32::try_from(self.bytes.len())
                    .map_err(|_| "string pool offset overflowed u32".to_string())?;
                let len = u32::try_from(joined.len())
                    .map_err(|_| "joined string length overflowed u32".to_string())?;
                if offset == CSE_STR_NONE_OFFSET {
                    return Err("string pool offset collided with CSE_STR_NONE_OFFSET".to_string());
                }
                self.bytes.extend_from_slice(joined.as_bytes());
                let str_ref = CseStrRef { offset, len };
                self.owned.insert(joined, str_ref);
                Ok(str_ref)
            }
        }
    }
}

/// 8-byte-aligned contiguous arena buffer backed by `Vec<u64>`.
///
/// Backing the allocation with `Vec<u64>` formally guarantees `>= 8`-byte alignment from Rust's
/// global allocator and ensures allocator-matched deallocation in `cse_snapshot_free`.
pub(crate) struct AlignedArena {
    words: Vec<u64>,
}

impl AlignedArena {
    fn with_byte_capacity(byte_cap: usize) -> Self {
        Self {
            words: Vec::with_capacity(byte_cap.div_ceil(8)),
        }
    }

    fn byte_len(&self) -> usize {
        self.words.len() * 8
    }

    fn reserve_header(&mut self) {
        debug_assert!(self.words.is_empty());
        self.words.resize(size_of::<CseSnapshotHeader>() / 8, 0);
    }

    fn write_header(&mut self, header: &CseSnapshotHeader) {
        debug_assert!(self.byte_len() >= size_of::<CseSnapshotHeader>());
        // SAFETY: `self.words` is 8-byte aligned and has at least `size_of::<CseSnapshotHeader>()`
        // bytes allocated; `CseSnapshotHeader` is `#[repr(C)]` and `Copy`.
        unsafe {
            ptr::copy_nonoverlapping(
                (header as *const CseSnapshotHeader).cast::<u8>(),
                self.words.as_mut_ptr().cast::<u8>(),
                size_of::<CseSnapshotHeader>(),
            );
        }
    }

    fn push_struct<T: Copy>(&mut self, value: &T) -> Result<usize, String> {
        let size = size_of::<T>();
        debug_assert!(size.is_multiple_of(8));
        let offset = self.byte_len();
        let word_count = size / 8;
        let start_word = self.words.len();
        self.words.resize(start_word + word_count, 0);
        // SAFETY: `start_word * 8` is 8-byte aligned and we just extended `self.words` by `size` bytes.
        unsafe {
            ptr::copy_nonoverlapping(
                (value as *const T).cast::<u8>(),
                self.words.as_mut_ptr().add(start_word).cast::<u8>(),
                size,
            );
        }
        Ok(offset)
    }

    fn push_raw_bytes_padded(&mut self, bytes: &[u8]) -> Result<usize, String> {
        let offset = self.byte_len();
        if bytes.is_empty() {
            return Ok(offset);
        }
        let start_word = self.words.len();
        let extra_words = bytes.len().div_ceil(8);
        self.words.resize(start_word + extra_words, 0);
        // SAFETY: `start_word * 8` has `extra_words * 8 >= bytes.len()` zeroed bytes available.
        unsafe {
            ptr::copy_nonoverlapping(
                bytes.as_ptr(),
                self.words.as_mut_ptr().add(start_word).cast::<u8>(),
                bytes.len(),
            );
        }
        Ok(offset)
    }

    pub(crate) fn into_snapshot_buffer(self) -> Result<CseSnapshotBuffer, String> {
        let mut words = ManuallyDrop::new(self.words);
        let byte_len = words
            .len()
            .checked_mul(8)
            .and_then(|n| u32::try_from(n).ok())
            .ok_or_else(|| "arena byte length overflowed u32".to_string())?;
        let byte_cap = words
            .capacity()
            .checked_mul(8)
            .and_then(|n| u32::try_from(n).ok())
            .ok_or_else(|| "arena byte capacity overflowed u32".to_string())?;
        let ptr = words.as_mut_ptr().cast::<u8>().cast_const();
        Ok(CseSnapshotBuffer {
            ptr,
            len: byte_len,
            cap: byte_cap,
            reserved: 0,
            _pad: 0,
        })
    }

    pub(crate) fn into_bytes(self) -> Vec<u8> {
        let byte_len = self.byte_len();
        // SAFETY: `self.words` holds `byte_len` initialized bytes (every word was zero-initialized
        // or written from initialized structs/UTF-8 bytes).
        let bytes = unsafe { slice::from_raw_parts(self.words.as_ptr().cast::<u8>(), byte_len) };
        bytes.to_vec()
    }
}

/// Frees a [`CseSnapshotBuffer`] originally allocated by [`AlignedArena::into_snapshot_buffer`].
///
/// # Safety
/// `buf` must either have `ptr == null` (no-op) or be a live descriptor returned by
/// `cse_collector_sample` that has not already been freed.
pub(crate) unsafe fn free_snapshot_buffer(buf: CseSnapshotBuffer) {
    if buf.ptr.is_null() {
        return;
    }
    let addr = buf.ptr as usize;
    if !addr.is_multiple_of(8)
        || !buf.len.is_multiple_of(8)
        || !buf.cap.is_multiple_of(8)
        || buf.len > buf.cap
    {
        // Refuse to corrupt the heap if a caller passes a malformed buffer descriptor.
        return;
    }
    let word_len = (buf.len / 8) as usize;
    let word_cap = (buf.cap / 8) as usize;
    // SAFETY: Guaranteed to match the `Vec<u64>` allocation decomposed in `into_snapshot_buffer`.
    let _ =
        unsafe { Vec::<u64>::from_raw_parts(buf.ptr.cast_mut().cast::<u64>(), word_len, word_cap) };
}

fn estimate_arena_bytes(snapshot: &SystemSnapshot, capacity_hint: usize) -> usize {
    let fixed_bytes = size_of::<CseSnapshotHeader>()
        + size_of::<CseSystemSummary>()
        + snapshot.cpu.cores.len() * size_of::<CseCpuCoreRow>()
        + snapshot.disks.len() * size_of::<CseDiskRow>()
        + snapshot.networks.len() * size_of::<CseNetworkRow>()
        + snapshot.gpus.len() * size_of::<CseGpuRow>()
        + snapshot.processes.len() * size_of::<CseProcessRow>()
        + snapshot.startup_apps.len() * size_of::<CseStartupAppRow>()
        + snapshot.users.len() * size_of::<CseUserSessionRow>()
        + snapshot.services.len() * size_of::<CseServiceRow>();

    let est_string_bytes = 2048
        + snapshot.processes.len() * 96
        + snapshot.services.len() * 64
        + snapshot.disks.len() * 64
        + snapshot.networks.len() * 64;

    (fixed_bytes + est_string_bytes).max(capacity_hint)
}

fn to_u32_checked(val: usize, label: &str) -> Result<u32, String> {
    u32::try_from(val).map_err(|_| format!("{label} ({val}) overflowed u32"))
}

fn build_system_summary<'a>(
    snapshot: &'a SystemSnapshot,
    pool: &mut StringPool<'a>,
) -> Result<CseSystemSummary, String> {
    let host = &snapshot.host;
    let cpu = &snapshot.cpu;
    let mem = &snapshot.memory;

    Ok(CseSystemSummary {
        host_boot_time_unix_secs: host.boot_time_unix_secs,
        host_uptime_secs: host.uptime_secs,
        host_total_memory_bytes: host.total_memory_bytes,
        cpu_total_usage_pct: cpu.total_usage_pct.value,
        cpu_user_usage_pct: cpu.user_usage_pct.value,
        cpu_kernel_usage_pct: cpu.kernel_usage_pct.value,
        cpu_current_frequency_mhz: cpu.current_frequency_mhz.value,
        cpu_base_frequency_mhz: cpu.base_frequency_mhz.value,
        cpu_max_frequency_mhz: cpu.max_frequency_mhz.value,
        cpu_l1_cache_bytes: cpu.l1_cache_bytes.value,
        cpu_l2_cache_bytes: cpu.l2_cache_bytes.value,
        cpu_l3_cache_bytes: cpu.l3_cache_bytes.value,
        cpu_temperature_celsius: cpu.temperature_celsius.value,
        cpu_power_watts: cpu.power_watts.value,
        cpu_package_power_watts: cpu.package_power_watts.value,
        cpu_system_power_watts: cpu.system_power_watts.value,
        cpu_ane_power_watts: cpu.ane_power_watts.value,
        cpu_dram_power_watts: cpu.dram_power_watts.value,
        cpu_handle_or_fd_count: cpu.handle_or_fd_count.value,
        cpu_uptime_secs: cpu.uptime_secs,
        cpu_load_avg_1m: cpu.load_avg_1m.value,
        cpu_load_avg_5m: cpu.load_avg_5m.value,
        cpu_load_avg_15m: cpu.load_avg_15m.value,
        mem_total_bytes: mem.total_bytes,
        mem_used_bytes: mem.used_bytes,
        mem_available_bytes: mem.available_bytes,
        mem_free_bytes: mem.free_bytes,
        mem_active_bytes: mem.active_bytes.value,
        mem_wired_bytes: mem.wired_bytes.value,
        mem_cached_bytes: mem.cached_bytes.value,
        mem_buffers_bytes: mem.buffers_bytes.value,
        mem_compressed_bytes: mem.compressed_bytes.value,
        mem_purgeable_bytes: mem.purgeable_bytes.value,
        mem_reclaimable_bytes: mem.reclaimable_bytes.value,
        mem_committed_bytes: mem.committed_bytes.value,
        mem_commit_limit_bytes: mem.commit_limit_bytes.value,
        mem_paged_pool_bytes: mem.paged_pool_bytes.value,
        mem_non_paged_pool_bytes: mem.non_paged_pool_bytes.value,
        mem_swap_total_bytes: mem.swap_total_bytes,
        mem_swap_used_bytes: mem.swap_used_bytes,
        mem_swap_used_pct: mem.swap_used_pct.value,
        mem_pressure_pct: mem.pressure_pct.value,
        mem_cgroup_limit_bytes: mem.cgroup_limit_bytes.value,

        host_hostname: pool.intern(&host.hostname)?,
        host_os_name: pool.intern(&host.os_name)?,
        host_os_version: pool.intern(&host.os_version)?,
        host_kernel_version: pool.intern(&host.kernel_version)?,
        host_cpu_model: pool.intern(&host.cpu_model)?,
        host_container_runtime: pool.intern_opt(host.container_runtime.as_deref())?,
        cpu_model_name: pool.intern(&cpu.model_name)?,
        cpu_vendor_id: pool.intern(&cpu.vendor_id)?,
        mem_form_factor: pool.intern(&mem.form_factor.value)?,
        mem_type: pool.intern(&mem.memory_type.value)?,

        host_physical_core_count: host.physical_core_count,
        host_logical_core_count: host.logical_core_count,
        cpu_physical_cores: cpu.physical_cores,
        cpu_logical_cores: cpu.logical_cores,
        cpu_sockets: cpu.sockets,
        cpu_process_count: cpu.process_count,
        cpu_thread_count: cpu.thread_count.value,
        mem_speed_mts: mem.speed_mts.value,
        mem_slots_used: mem.slots_used.value,
        mem_slots_total: mem.slots_total.value,

        host_platform: host.platform as u8,
        host_arch: host.arch as u8,
        host_privilege_level: host.privilege_level as u8,
        host_is_virtual_machine: u8::from(host.is_virtual_machine),
        host_virtualization_enabled: u8::from(host.virtualization_enabled.value),
        cpu_virtualization_enabled: u8::from(cpu.virtualization_enabled.value),
        mem_pressure_level: mem.pressure_level as u8,
        host_virtualization_enabled_avail: host.virtualization_enabled.availability as u8,
        cpu_total_usage_pct_avail: cpu.total_usage_pct.availability as u8,
        cpu_user_usage_pct_avail: cpu.user_usage_pct.availability as u8,
        cpu_kernel_usage_pct_avail: cpu.kernel_usage_pct.availability as u8,
        cpu_current_frequency_mhz_avail: cpu.current_frequency_mhz.availability as u8,
        cpu_base_frequency_mhz_avail: cpu.base_frequency_mhz.availability as u8,
        cpu_max_frequency_mhz_avail: cpu.max_frequency_mhz.availability as u8,
        cpu_l1_cache_bytes_avail: cpu.l1_cache_bytes.availability as u8,
        cpu_l2_cache_bytes_avail: cpu.l2_cache_bytes.availability as u8,
        cpu_l3_cache_bytes_avail: cpu.l3_cache_bytes.availability as u8,
        cpu_temperature_celsius_avail: cpu.temperature_celsius.availability as u8,
        cpu_power_watts_avail: cpu.power_watts.availability as u8,
        cpu_package_power_watts_avail: cpu.package_power_watts.availability as u8,
        cpu_system_power_watts_avail: cpu.system_power_watts.availability as u8,
        cpu_ane_power_watts_avail: cpu.ane_power_watts.availability as u8,
        cpu_dram_power_watts_avail: cpu.dram_power_watts.availability as u8,
        cpu_virtualization_enabled_avail: cpu.virtualization_enabled.availability as u8,
        cpu_thread_count_avail: cpu.thread_count.availability as u8,
        cpu_handle_or_fd_count_avail: cpu.handle_or_fd_count.availability as u8,
        cpu_load_avg_1m_avail: cpu.load_avg_1m.availability as u8,
        cpu_load_avg_5m_avail: cpu.load_avg_5m.availability as u8,
        cpu_load_avg_15m_avail: cpu.load_avg_15m.availability as u8,
        mem_active_bytes_avail: mem.active_bytes.availability as u8,
        mem_wired_bytes_avail: mem.wired_bytes.availability as u8,
        mem_cached_bytes_avail: mem.cached_bytes.availability as u8,
        mem_buffers_bytes_avail: mem.buffers_bytes.availability as u8,
        mem_compressed_bytes_avail: mem.compressed_bytes.availability as u8,
        mem_purgeable_bytes_avail: mem.purgeable_bytes.availability as u8,
        mem_reclaimable_bytes_avail: mem.reclaimable_bytes.availability as u8,
        mem_committed_bytes_avail: mem.committed_bytes.availability as u8,
        mem_commit_limit_bytes_avail: mem.commit_limit_bytes.availability as u8,
        mem_paged_pool_bytes_avail: mem.paged_pool_bytes.availability as u8,
        mem_non_paged_pool_bytes_avail: mem.non_paged_pool_bytes.availability as u8,
        mem_swap_used_pct_avail: mem.swap_used_pct.availability as u8,
        mem_pressure_pct_avail: mem.pressure_pct.availability as u8,
        mem_speed_mts_avail: mem.speed_mts.availability as u8,
        mem_slots_used_avail: mem.slots_used.availability as u8,
        mem_slots_total_avail: mem.slots_total.availability as u8,
        mem_form_factor_avail: mem.form_factor.availability as u8,
        mem_type_avail: mem.memory_type.availability as u8,
        mem_cgroup_limit_bytes_avail: mem.cgroup_limit_bytes.availability as u8,
    })
}

fn build_cpu_core_row<'a>(
    core: &'a CpuCoreSnapshot,
    pool: &mut StringPool<'a>,
) -> Result<CseCpuCoreRow, String> {
    Ok(CseCpuCoreRow {
        usage_pct: core.usage_pct.value,
        scaled_usage_pct: core.scaled_usage_pct.value,
        frequency_mhz: core.frequency_mhz.value,
        max_frequency_mhz: core.max_frequency_mhz.value,
        name: pool.intern(&core.name)?,
        index: core.index,
        core_tier: core.tier as u8,
        usage_pct_avail: core.usage_pct.availability as u8,
        scaled_usage_pct_avail: core.scaled_usage_pct.availability as u8,
        frequency_mhz_avail: core.frequency_mhz.availability as u8,
        max_frequency_mhz_avail: core.max_frequency_mhz.availability as u8,
        _pad0: 0,
        _pad1: 0,
        _pad2: 0,
        _reserved: 0,
    })
}

fn build_disk_row<'a>(
    disk: &'a DiskSnapshot,
    pool: &mut StringPool<'a>,
) -> Result<CseDiskRow, String> {
    let mut flags = 0_u32;
    if disk.is_system_disk {
        flags |= CSE_DISK_FLAG_IS_SYSTEM;
    }
    if disk.is_removable {
        flags |= CSE_DISK_FLAG_IS_REMOVABLE;
    }
    if disk.has_page_file.is_available() {
        flags |= CSE_DISK_FLAG_HAS_PAGE_FILE_AVAIL;
        if disk.has_page_file.value {
            flags |= CSE_DISK_FLAG_HAS_PAGE_FILE;
        }
    }
    let formatted_mib = if disk.formatted_bytes.is_available() && disk.formatted_bytes.value > 0 {
        ((disk.formatted_bytes.value / (1024 * 1024)).max(1)).min(u64::from(u32::MAX)) as u32
    } else {
        0
    };

    Ok(CseDiskRow {
        total_bytes: disk.total_bytes,
        available_bytes: disk.available_bytes,
        read_bytes_per_sec: disk.read_bytes_per_sec.value,
        write_bytes_per_sec: disk.write_bytes_per_sec.value,
        active_time_pct: disk.active_time_pct.value,
        read_iops: disk.read_iops.value,
        write_iops: disk.write_iops.value,
        avg_latency_ms: disk.avg_latency_ms.value,
        queue_depth: disk.queue_depth.value,
        id: pool.intern(&disk.id)?,
        name: pool.intern(&disk.name)?,
        model: pool.intern(&disk.model)?,
        mount_points: pool.intern_joined(&disk.mount_points)?,
        file_system: pool.intern(&disk.file_system)?,
        flags,
        disk_type: disk.disk_type as u8,
        read_bytes_per_sec_avail: disk.read_bytes_per_sec.availability as u8,
        write_bytes_per_sec_avail: disk.write_bytes_per_sec.availability as u8,
        active_time_pct_avail: disk.active_time_pct.availability as u8,
        read_iops_avail: disk.read_iops.availability as u8,
        write_iops_avail: disk.write_iops.availability as u8,
        avg_latency_ms_avail: disk.avg_latency_ms.availability as u8,
        queue_depth_avail: disk.queue_depth.availability as u8,
        formatted_mib,
    })
}

fn build_network_row<'a>(
    net: &'a NetworkSnapshot,
    pool: &mut StringPool<'a>,
) -> Result<CseNetworkRow, String> {
    Ok(CseNetworkRow {
        mtu: net.mtu,
        link_speed_rx_bps: net.link_speed_rx_bps.value,
        link_speed_tx_bps: net.link_speed_tx_bps.value,
        rx_bytes_per_sec: net.rx_bytes_per_sec.value,
        tx_bytes_per_sec: net.tx_bytes_per_sec.value,
        rx_total_bytes: net.rx_total_bytes,
        tx_total_bytes: net.tx_total_bytes,
        rx_packets_per_sec: net.rx_packets_per_sec.value,
        tx_packets_per_sec: net.tx_packets_per_sec.value,
        rx_errors: net.rx_errors,
        tx_errors: net.tx_errors,
        name: pool.intern(&net.name)?,
        description: pool.intern(&net.description)?,
        mac_address: pool.intern(&net.mac_address)?,
        ipv4_addresses: pool.intern_joined(&net.ipv4_addresses)?,
        ipv6_addresses: pool.intern_joined(&net.ipv6_addresses)?,
        interface_type: net.interface_type as u8,
        oper_state: net.oper_state as u8,
        link_speed_rx_bps_avail: net.link_speed_rx_bps.availability as u8,
        link_speed_tx_bps_avail: net.link_speed_tx_bps.availability as u8,
        rx_bytes_per_sec_avail: net.rx_bytes_per_sec.availability as u8,
        tx_bytes_per_sec_avail: net.tx_bytes_per_sec.availability as u8,
        rx_packets_per_sec_avail: net.rx_packets_per_sec.availability as u8,
        tx_packets_per_sec_avail: net.tx_packets_per_sec.availability as u8,
    })
}

fn build_gpu_row<'a>(
    gpu: &'a GpuSnapshot,
    index: u32,
    pool: &mut StringPool<'a>,
) -> Result<CseGpuRow, String> {
    let mut flags = 0_u32;
    if gpu.is_unified_memory {
        flags |= CSE_GPU_FLAG_IS_UNIFIED_MEMORY;
    }
    if gpu.is_sleeping_d3 {
        flags |= CSE_GPU_FLAG_IS_SLEEPING_D3;
    }

    let mut encoded_engines = String::new();
    let mut engines_count = 0_u32;
    for eng in &gpu.engines {
        let clean_name = eng.name.replace('\0', " ");
        if clean_name.trim().is_empty()
            || !eng.usage_pct.is_available()
            || !eng.usage_pct.value.is_finite()
        {
            continue;
        }
        if !encoded_engines.is_empty() {
            encoded_engines.push('\0');
        }
        let pct = eng.usage_pct.value.clamp(0.0, 100.0);
        encoded_engines.push_str(&clean_name);
        encoded_engines.push('\0');
        encoded_engines.push_str(&format!("{pct:.2}"));
        engines_count = engines_count.saturating_add(1);
    }

    Ok(CseGpuRow {
        utilization_pct: gpu.utilization_pct.value,
        scaled_utilization_pct: gpu.scaled_utilization_pct.value,
        engine_3d_pct: gpu.engine_3d_pct.value,
        engine_copy_pct: gpu.engine_copy_pct.value,
        engine_video_decode_pct: gpu.engine_video_decode_pct.value,
        engine_video_encode_pct: gpu.engine_video_encode_pct.value,
        engine_compute_pct: gpu.engine_compute_pct.value,
        dedicated_memory_total_bytes: gpu.dedicated_memory_total_bytes.value,
        dedicated_memory_used_bytes: gpu.dedicated_memory_used_bytes.value,
        shared_memory_total_bytes: gpu.shared_memory_total_bytes.value,
        shared_memory_used_bytes: gpu.shared_memory_used_bytes.value,
        hardware_reserved_memory_bytes: gpu.hardware_reserved_memory_bytes.value,
        temperature_celsius: gpu.temperature_celsius.value,
        power_watts: gpu.power_watts.value,
        core_clock_mhz: gpu.core_clock_mhz.value,
        memory_clock_mhz: gpu.memory_clock_mhz.value,
        id: pool.intern(&gpu.id)?,
        name: pool.intern(&gpu.name)?,
        vendor: pool.intern(&gpu.vendor)?,
        driver_version: pool.intern(&gpu.driver_version.value)?,
        driver_date: pool.intern(&gpu.driver_date.value)?,
        graphics_api: pool.intern(&gpu.graphics_api.value)?,
        pci_bus_id: pool.intern(&gpu.pci_bus_id.value)?,
        engines_encoded: pool.intern_owned(encoded_engines)?,
        index,
        core_count: gpu.core_count.value,
        flags,
        engines_count,
        driver_version_avail: gpu.driver_version.availability as u8,
        driver_date_avail: gpu.driver_date.availability as u8,
        graphics_api_avail: gpu.graphics_api.availability as u8,
        pci_bus_id_avail: gpu.pci_bus_id.availability as u8,
        core_count_avail: gpu.core_count.availability as u8,
        utilization_pct_avail: gpu.utilization_pct.availability as u8,
        scaled_utilization_pct_avail: gpu.scaled_utilization_pct.availability as u8,
        engine_3d_pct_avail: gpu.engine_3d_pct.availability as u8,
        engine_copy_pct_avail: gpu.engine_copy_pct.availability as u8,
        engine_video_decode_pct_avail: gpu.engine_video_decode_pct.availability as u8,
        engine_video_encode_pct_avail: gpu.engine_video_encode_pct.availability as u8,
        engine_compute_pct_avail: gpu.engine_compute_pct.availability as u8,
        dedicated_memory_total_bytes_avail: gpu.dedicated_memory_total_bytes.availability as u8,
        dedicated_memory_used_bytes_avail: gpu.dedicated_memory_used_bytes.availability as u8,
        shared_memory_total_bytes_avail: gpu.shared_memory_total_bytes.availability as u8,
        shared_memory_used_bytes_avail: gpu.shared_memory_used_bytes.availability as u8,
        hardware_reserved_memory_bytes_avail: gpu.hardware_reserved_memory_bytes.availability as u8,
        temperature_celsius_avail: gpu.temperature_celsius.availability as u8,
        power_watts_avail: gpu.power_watts.availability as u8,
        core_clock_mhz_avail: gpu.core_clock_mhz.availability as u8,
        memory_clock_mhz_avail: gpu.memory_clock_mhz.availability as u8,
        _pad0: 0,
        _pad1: 0,
        _pad2: 0,
    })
}

fn build_process_row<'a>(
    proc_snap: &'a ProcessSnapshot,
    pool: &mut StringPool<'a>,
) -> Result<CseProcessRow, String> {
    let mut flags = 0_u32;
    let parent_pid = match proc_snap.parent_pid {
        Some(ppid) => {
            flags |= CSE_PROC_FLAG_HAS_PARENT_PID;
            ppid
        }
        None => 0,
    };
    let uid = match proc_snap.uid {
        Some(u) => {
            flags |= CSE_PROC_FLAG_HAS_UID;
            u
        }
        None => 0,
    };
    if proc_snap.efficiency_mode.is_available() && proc_snap.efficiency_mode.value {
        flags |= CSE_PROC_FLAG_EFFICIENCY_MODE;
    }
    if proc_snap.is_elevated.is_available() && proc_snap.is_elevated.value {
        flags |= CSE_PROC_FLAG_IS_ELEVATED;
    }
    if proc_snap.uac_virtualization.is_available() {
        flags |= CSE_PROC_FLAG_UAC_VIRT_AVAIL;
        flags |= (u32::from(proc_snap.uac_virtualization.value) << CSE_PROC_FLAG_UAC_VIRT_SHIFT)
            & CSE_PROC_FLAG_UAC_VIRT_MASK;
    }

    Ok(CseProcessRow {
        start_time_ns: proc_snap.identity.start_time_ns,
        cpu_pct: proc_snap.cpu_pct.value,
        cpu_raw_pct: proc_snap.cpu_raw_pct.value,
        cpu_time_ms: proc_snap.cpu_time_ms.value,
        memory_working_bytes: proc_snap.memory_working_bytes.value,
        memory_rss_bytes: proc_snap.memory_rss_bytes.value,
        memory_virtual_bytes: proc_snap.memory_virtual_bytes.value,
        disk_read_bytes_per_sec: proc_snap.disk_read_bytes_per_sec.value,
        disk_write_bytes_per_sec: proc_snap.disk_write_bytes_per_sec.value,
        net_rx_bytes_per_sec: proc_snap.net_rx_bytes_per_sec.value,
        net_tx_bytes_per_sec: proc_snap.net_tx_bytes_per_sec.value,
        gpu_pct: proc_snap.gpu_pct.value,
        gpu_memory_bytes: proc_snap.gpu_memory_bytes.value,
        energy_watts: proc_snap.energy_watts.value,
        name: pool.intern(&proc_snap.name)?,
        display_name: pool.intern(&proc_snap.display_name)?,
        group_key: pool.intern(&proc_snap.group_key)?,
        exe_path: pool.intern_opt(proc_snap.exe_path.as_deref())?,
        command_line: pool.intern_opt(proc_snap.command_line.as_deref())?,
        user: pool.intern_opt(proc_snap.user.as_deref())?,
        session_id: pool.intern_opt(proc_snap.session_id.as_deref())?,
        publisher: pool.intern_opt(proc_snap.publisher.as_deref())?,
        gpu_engine: pool.intern(&proc_snap.gpu_engine.value)?,
        pid: proc_snap.identity.pid,
        parent_pid,
        uid,
        thread_count: proc_snap.thread_count.value,
        handle_or_fd_count: proc_snap.handle_or_fd_count.value,
        priority_raw: proc_snap.priority_raw.value,
        flags,
        tier: proc_snap.tier as u8,
        status: proc_snap.status as u8,
        arch: proc_snap.arch as u8,
        cpu_pct_avail: proc_snap.cpu_pct.availability as u8,
        cpu_raw_pct_avail: proc_snap.cpu_raw_pct.availability as u8,
        cpu_time_ms_avail: proc_snap.cpu_time_ms.availability as u8,
        memory_working_bytes_avail: proc_snap.memory_working_bytes.availability as u8,
        memory_rss_bytes_avail: proc_snap.memory_rss_bytes.availability as u8,
        memory_virtual_bytes_avail: proc_snap.memory_virtual_bytes.availability as u8,
        disk_read_bytes_per_sec_avail: proc_snap.disk_read_bytes_per_sec.availability as u8,
        disk_write_bytes_per_sec_avail: proc_snap.disk_write_bytes_per_sec.availability as u8,
        net_rx_bytes_per_sec_avail: proc_snap.net_rx_bytes_per_sec.availability as u8,
        net_tx_bytes_per_sec_avail: proc_snap.net_tx_bytes_per_sec.availability as u8,
        gpu_pct_avail: proc_snap.gpu_pct.availability as u8,
        gpu_memory_bytes_avail: proc_snap.gpu_memory_bytes.availability as u8,
        gpu_engine_avail: proc_snap.gpu_engine.availability as u8,
        thread_count_avail: proc_snap.thread_count.availability as u8,
        handle_or_fd_count_avail: proc_snap.handle_or_fd_count.availability as u8,
        priority_raw_avail: proc_snap.priority_raw.availability as u8,
        efficiency_mode_avail: proc_snap.efficiency_mode.availability as u8,
        is_elevated_avail: proc_snap.is_elevated.availability as u8,
        energy_watts_avail: proc_snap.energy_watts.availability as u8,
        _pad0: 0,
        _pad1: 0,
        _reserved: 0,
    })
}

fn build_startup_app_row<'a>(
    app: &'a StartupAppInfo,
    pool: &mut StringPool<'a>,
) -> Result<CseStartupAppRow, String> {
    let mut flags = 0_u32;
    if app.enabled {
        flags |= CSE_STARTUP_FLAG_ENABLED;
    }
    if app.can_toggle {
        flags |= CSE_STARTUP_FLAG_CAN_TOGGLE;
    }

    Ok(CseStartupAppRow {
        id: pool.intern(&app.id)?,
        name: pool.intern(&app.name)?,
        publisher: pool.intern_opt(app.publisher.as_deref())?,
        command: pool.intern(&app.command)?,
        source: pool.intern(&app.source)?,
        impact: pool.intern(&app.impact.value)?,
        flags,
        impact_avail: app.impact.availability as u8,
        _pad0: 0,
        _pad1: 0,
        _pad2: 0,
    })
}

fn build_user_session_row<'a>(
    user: &'a UserSessionInfo,
    pool: &mut StringPool<'a>,
) -> Result<CseUserSessionRow, String> {
    let mut flags = 0_u32;
    let uid = match user.uid {
        Some(u) => {
            flags |= CSE_USER_FLAG_HAS_UID;
            u
        }
        None => 0,
    };

    Ok(CseUserSessionRow {
        cpu_pct: user.cpu_pct.value,
        memory_bytes: user.memory_bytes.value,
        disk_bytes_per_sec: user.disk_bytes_per_sec.value,
        network_bytes_per_sec: user.network_bytes_per_sec.value,
        session_id: pool.intern(&user.session_id)?,
        username: pool.intern(&user.username)?,
        domain_or_host: pool.intern_opt(user.domain_or_host.as_deref())?,
        tty_or_station: pool.intern_opt(user.tty_or_station.as_deref())?,
        status: pool.intern(&user.status)?,
        uid,
        process_count: user.process_count,
        flags,
        cpu_pct_avail: user.cpu_pct.availability as u8,
        memory_bytes_avail: user.memory_bytes.availability as u8,
        disk_bytes_per_sec_avail: user.disk_bytes_per_sec.availability as u8,
        network_bytes_per_sec_avail: user.network_bytes_per_sec.availability as u8,
    })
}

fn build_service_row<'a>(
    svc: &'a ServiceInfo,
    pool: &mut StringPool<'a>,
) -> Result<CseServiceRow, String> {
    let mut flags = 0_u32;
    let pid = match svc.pid {
        Some(p) => {
            flags |= CSE_SVC_FLAG_HAS_PID;
            p
        }
        None => 0,
    };
    if svc.is_read_only {
        flags |= CSE_SVC_FLAG_IS_READ_ONLY;
    }
    if svc.can_start {
        flags |= CSE_SVC_FLAG_CAN_START;
    }
    if svc.can_stop {
        flags |= CSE_SVC_FLAG_CAN_STOP;
    }
    if svc.can_restart {
        flags |= CSE_SVC_FLAG_CAN_RESTART;
    }

    Ok(CseServiceRow {
        name: pool.intern(&svc.name)?,
        display_name: pool.intern(&svc.display_name)?,
        description: pool.intern_opt(svc.description.as_deref())?,
        status: pool.intern(&svc.status)?,
        startup_type: pool.intern(&svc.startup_type)?,
        domain: pool.intern(&svc.domain)?,
        group: pool.intern_opt(svc.group.as_deref())?,
        pid,
        flags,
    })
}

pub(crate) fn encode_snapshot_aligned(
    snapshot: &SystemSnapshot,
    include_mask: SamplingMask,
    capacity_hint: usize,
) -> Result<AlignedArena, String> {
    let est_bytes = estimate_arena_bytes(snapshot, capacity_hint);
    let mut arena = AlignedArena::with_byte_capacity(est_bytes);
    arena.reserve_header();

    let mut pool = StringPool::with_capacity(
        4096 + snapshot.processes.len() * 64,
        128 + snapshot.processes.len() * 3,
    );

    // Section 1: system_summary (1 row)
    let summary_row = build_system_summary(snapshot, &mut pool)?;
    let summary_offset = arena.push_struct(&summary_row)?;
    let system_summary = CseSliceDesc {
        offset: to_u32_checked(summary_offset, "system_summary.offset")?,
        count: 1,
        stride: to_u32_checked(size_of::<CseSystemSummary>(), "system_summary.stride")?,
        flags: 0,
    };

    // Section 2: cpu_cores
    let cpu_cores = encode_slice(&mut arena, &snapshot.cpu.cores, |core| {
        build_cpu_core_row(core, &mut pool)
    })?;

    // Section 3: disks
    let disks = encode_slice(&mut arena, &snapshot.disks, |disk| {
        build_disk_row(disk, &mut pool)
    })?;

    // Section 4: networks
    let networks = encode_slice(&mut arena, &snapshot.networks, |net| {
        build_network_row(net, &mut pool)
    })?;

    // Section 5: gpus
    let gpus = encode_slice_indexed(&mut arena, &snapshot.gpus, |idx, gpu| {
        let gpu_idx = u32::try_from(idx).map_err(|_| "gpu index overflowed u32".to_string())?;
        build_gpu_row(gpu, gpu_idx, &mut pool)
    })?;

    // Section 6: processes
    let processes = encode_slice(&mut arena, &snapshot.processes, |p| {
        build_process_row(p, &mut pool)
    })?;

    // Section 7: startup_apps
    let startup_apps = encode_slice(&mut arena, &snapshot.startup_apps, |app| {
        build_startup_app_row(app, &mut pool)
    })?;

    // Section 8: users
    let users = encode_slice(&mut arena, &snapshot.users, |user| {
        build_user_session_row(user, &mut pool)
    })?;

    // Section 9: services
    let services = encode_slice(&mut arena, &snapshot.services, |svc| {
        build_service_row(svc, &mut pool)
    })?;

    // Section 10: deduplicated UTF-8 string pool
    let pool_offset = arena.push_raw_bytes_padded(&pool.bytes)?;
    let string_pool = CseSliceDesc {
        offset: if pool.bytes.is_empty() {
            0
        } else {
            to_u32_checked(pool_offset, "string_pool.offset")?
        },
        count: to_u32_checked(pool.bytes.len(), "string_pool.count")?,
        stride: 1,
        flags: 0,
    };

    let total_bytes = to_u32_checked(arena.byte_len(), "header.total_bytes")?;
    let header = CseSnapshotHeader {
        magic: CSE_SNAPSHOT_MAGIC,
        abi_version: CSE_ABI_VERSION,
        total_bytes,
        schema_version: snapshot.schema_version,
        sequence: snapshot.sequence,
        timestamp_unix_ns: snapshot.timestamp_unix_ms.saturating_mul(1_000_000),
        monotonic_ns: snapshot.monotonic_ns,
        elapsed_ms: snapshot.elapsed_ms,
        platform_id: snapshot.capabilities.platform as u8,
        arch_id: snapshot.capabilities.arch as u8,
        privilege_level: snapshot.capabilities.privilege_level as u8,
        services_backend_kind: snapshot.capabilities.services_backend as u8,
        gap_detected: u8::from(snapshot.gap_detected),
        _pad0: 0,
        _pad1: 0,
        _pad2: 0,
        include_mask: include_mask.bits(),
        header_flags: 0,
        capabilities: capabilities_to_abi(snapshot.capabilities),
        system_summary,
        cpu_cores,
        disks,
        networks,
        gpus,
        processes,
        startup_apps,
        users,
        services,
        string_pool,
    };
    arena.write_header(&header);

    Ok(arena)
}

fn encode_slice<'a, S, R: Copy, F>(
    arena: &mut AlignedArena,
    items: &'a [S],
    mut build: F,
) -> Result<CseSliceDesc, String>
where
    F: FnMut(&'a S) -> Result<R, String>,
{
    encode_slice_indexed(arena, items, |_, item| build(item))
}

fn encode_slice_indexed<'a, S, R: Copy, F>(
    arena: &mut AlignedArena,
    items: &'a [S],
    mut build: F,
) -> Result<CseSliceDesc, String>
where
    F: FnMut(usize, &'a S) -> Result<R, String>,
{
    let stride = to_u32_checked(size_of::<R>(), "slice.stride")?;
    if items.is_empty() {
        return Ok(CseSliceDesc {
            offset: 0,
            count: 0,
            stride,
            flags: 0,
        });
    }

    let mut section_offset = 0_usize;
    for (idx, item) in items.iter().enumerate() {
        let row = build(idx, item)?;
        let off = arena.push_struct(&row)?;
        if idx == 0 {
            section_offset = off;
        }
    }

    Ok(CseSliceDesc {
        offset: to_u32_checked(section_offset, "slice.offset")?,
        count: to_u32_checked(items.len(), "slice.count")?,
        stride,
        flags: 0,
    })
}

/// Encodes a [`SystemSnapshot`] into a self-contained, 8-byte-aligned `.csesnap` flat binary byte buffer.
pub fn encode_snapshot(snapshot: &SystemSnapshot) -> Result<Vec<u8>, String> {
    let arena = encode_snapshot_aligned(snapshot, SamplingMask::ALL, 0)?;
    Ok(arena.into_bytes())
}
