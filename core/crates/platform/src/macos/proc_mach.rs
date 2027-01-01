use std::collections::HashMap;
use std::ffi::CString;
use std::mem::{MaybeUninit, size_of};
use std::path::Path;

use ctrlshiftesc_core::{CoreError, PriorityLevel, ProcessStatus, ProcessTier};
use mach2::host_info::{HOST_VM_INFO64_COUNT, host_flavor_t};
use mach2::kern_return::{KERN_SUCCESS, kern_return_t};
use mach2::mach_host::host_statistics64;
use mach2::mach_init::mach_host_self;
use mach2::mach_port::mach_port_deallocate;
use mach2::mach_types::{host_t, processor_set_name_t};
use mach2::message::mach_msg_type_number_t;
use mach2::port::MACH_PORT_NULL;
use mach2::traps::mach_task_self;
use mach2::vm_page_size::vm_page_size;
use mach2::vm_statistics::vm_statistics64_data_t;
use mach2::vm_types::{integer_t, natural_t};
use sysctl::Sysctl as _;

/// macOS `RUSAGE_INFO_V6` flavor constant from `<sys/resource.h>`.
const RUSAGE_INFO_V6: libc::c_int = 6;
/// macOS `HOST_VM_INFO64` flavor constant from `<mach/host_info.h>`.
const HOST_VM_INFO64: host_flavor_t = 4;
/// macOS `PROCESSOR_SET_LOAD_INFO` flavor constant from `<mach/processor_info.h>`.
const PROCESSOR_SET_LOAD_INFO: libc::c_int = 4;

/// SDK-verified ABI layout of `struct processor_set_load_info` from `<mach/processor_info.h>`.
#[repr(C)]
#[derive(Clone, Copy, Default)]
struct ProcessorSetLoadInfo {
    task_count: libc::c_int,
    thread_count: libc::c_int,
    load_average: integer_t,
    mach_factor: integer_t,
}

unsafe extern "C" {
    fn processor_set_default(host: host_t, default_set: *mut processor_set_name_t)
    -> kern_return_t;

    fn processor_set_statistics(
        pset: processor_set_name_t,
        flavor: libc::c_int,
        info_out: *mut integer_t,
        info_out_cnt: *mut mach_msg_type_number_t,
    ) -> kern_return_t;
}

/// SDK-verified ABI layout of `struct rusage_info_v6` from macOS `<sys/resource.h>`.
#[repr(C)]
#[derive(Clone, Copy)]
struct RusageInfoV6 {
    ri_uuid: [u8; 16],
    ri_user_time: u64,
    ri_system_time: u64,
    ri_pkg_idle_wkups: u64,
    ri_interrupt_wkups: u64,
    ri_pageins: u64,
    ri_wired_size: u64,
    ri_resident_size: u64,
    ri_phys_footprint: u64,
    ri_proc_start_abstime: u64,
    ri_proc_exit_abstime: u64,
    ri_child_user_time: u64,
    ri_child_system_time: u64,
    ri_child_pkg_idle_wkups: u64,
    ri_child_interrupt_wkups: u64,
    ri_child_pageins: u64,
    ri_child_elapsed_abstime: u64,
    ri_diskio_bytesread: u64,
    ri_diskio_byteswritten: u64,
    ri_cpu_time_qos_default: u64,
    ri_cpu_time_qos_maintenance: u64,
    ri_cpu_time_qos_background: u64,
    ri_cpu_time_qos_utility: u64,
    ri_cpu_time_qos_legacy: u64,
    ri_cpu_time_qos_user_initiated: u64,
    ri_cpu_time_qos_user_interactive: u64,
    ri_billed_system_time: u64,
    ri_serviced_system_time: u64,
    ri_logical_writes: u64,
    ri_lifetime_max_phys_footprint: u64,
    ri_instructions: u64,
    ri_cycles: u64,
    ri_billed_energy: u64,
    ri_serviced_energy: u64,
    ri_interval_max_phys_footprint: u64,
    ri_runnable_time: u64,
    ri_flags: u64,
    ri_user_ptime: u64,
    ri_system_ptime: u64,
    ri_pinstructions: u64,
    ri_pcycles: u64,
    ri_energy_nj: u64,
    ri_penergy_nj: u64,
    ri_secure_time_in_system: u64,
    ri_secure_ptime_in_system: u64,
    ri_neural_footprint: u64,
    ri_lifetime_max_neural_footprint: u64,
    ri_interval_max_neural_footprint: u64,
    ri_conclave_footprint: u64,
    ri_page_wait_time_mach: u64,
    ri_page_cache_hits: u64,
    ri_reserved: [u64; 6],
}

#[derive(Debug, Clone, Copy, Default)]
pub(super) struct ProcRusageSample {
    pub(super) phys_footprint: u64,
    pub(super) disk_read_bytes: u64,
    pub(super) disk_write_bytes: u64,
    pub(super) energy_nj: u64,
    pub(super) start_abstime: u64,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub(super) enum RusageError {
    PermissionDenied,
    NotFound,
    Other,
}

#[derive(Debug, Clone, Copy, Default)]
pub(super) struct CacheSizes {
    pub(super) l1_bytes: Option<u64>,
    pub(super) l2_bytes: Option<u64>,
    pub(super) l3_bytes: Option<u64>,
}

pub(super) struct MachVmStats {
    pub(super) page_size: u64,
    pub(super) stats: vm_statistics64_data_t,
}

pub(super) fn send_signal(pid: i32, sig: libc::c_int) -> Result<(), CoreError> {
    // SAFETY: libc::kill sends a POSIX signal to the specified PID.
    let rc = unsafe { libc::kill(pid, sig) };
    if rc != 0 {
        return Err(map_errno(
            std::io::Error::last_os_error(),
            u32::try_from(pid).unwrap_or(0),
        ));
    }
    Ok(())
}

pub(super) fn map_errno(err: std::io::Error, pid: u32) -> CoreError {
    match err.raw_os_error() {
        Some(libc::ESRCH) => CoreError::NotFound(format!("PID {pid}")),
        Some(libc::EPERM | libc::EACCES) => {
            CoreError::PermissionDenied(format!("permission denied for PID {pid}: {err}"))
        }
        _ => CoreError::Io(err),
    }
}

/// Maps XNU `proc_bsdinfo.pbi_status` (`SIDL=1`, `SRUN=2`, `SSLEEP=3`, `SSTOP=4`, `SZOMB=5`)
/// to [`ProcessStatus`], preserving live `SIGSTOP` (`SSTOP`) detection that `sysinfo` misses on macOS.
pub(super) fn map_macos_bsd_status(
    pbi_status: u32,
    fallback: sysinfo::ProcessStatus,
) -> ProcessStatus {
    match pbi_status {
        1 => ProcessStatus::Idle,      // SIDL
        2 => ProcessStatus::Running,   // SRUN
        3 => ProcessStatus::Sleeping,  // SSLEEP
        4 => ProcessStatus::Suspended, // SSTOP (SIGSTOP / SIGTSTP)
        5 => ProcessStatus::Zombie,    // SZOMB
        _ => crate::common::map_process_status(fallback),
    }
}

pub(super) const fn priority_to_nice(level: PriorityLevel) -> libc::c_int {
    match level {
        PriorityLevel::Idle => 19,
        PriorityLevel::BelowNormal => 10,
        PriorityLevel::Normal => 0,
        PriorityLevel::AboveNormal => -5,
        PriorityLevel::High => -10,
        PriorityLevel::Realtime => -20,
    }
}

pub(super) fn query_proc_rusage_v6(pid: i32) -> Result<ProcRusageSample, RusageError> {
    let mut buf = MaybeUninit::<RusageInfoV6>::zeroed();
    // SAFETY: proc_pid_rusage writes an RusageInfoV6 struct into the buffer when flavor == RUSAGE_INFO_V6.
    let rc = unsafe {
        libc::proc_pid_rusage(
            pid,
            RUSAGE_INFO_V6,
            buf.as_mut_ptr().cast::<libc::rusage_info_t>(),
        )
    };
    if rc == 0 {
        // SAFETY: kernel returned 0 and populated the struct.
        let info = unsafe { buf.assume_init() };
        return Ok(ProcRusageSample {
            phys_footprint: info.ri_phys_footprint,
            disk_read_bytes: info.ri_diskio_bytesread,
            disk_write_bytes: info.ri_diskio_byteswritten,
            energy_nj: info.ri_energy_nj,
            start_abstime: info.ri_proc_start_abstime,
        });
    }

    // Short-circuit on EPERM/ESRCH so we never pay a second failing V4 syscall for SIP/other-user PIDs.
    match std::io::Error::last_os_error().raw_os_error() {
        Some(libc::EPERM | libc::EACCES) => return Err(RusageError::PermissionDenied),
        Some(libc::ESRCH) => return Err(RusageError::NotFound),
        _ => {}
    }

    // Fallback to RUSAGE_INFO_V4 on older macOS kernels lacking V6.
    let mut v4 = MaybeUninit::<libc::rusage_info_v4>::zeroed();
    // SAFETY: proc_pid_rusage with RUSAGE_INFO_V4 writes into rusage_info_v4.
    let rc4 = unsafe {
        libc::proc_pid_rusage(
            pid,
            libc::RUSAGE_INFO_V4,
            v4.as_mut_ptr().cast::<libc::rusage_info_t>(),
        )
    };
    if rc4 == 0 {
        // SAFETY: kernel returned 0 and populated v4.
        let info = unsafe { v4.assume_init() };
        Ok(ProcRusageSample {
            phys_footprint: info.ri_phys_footprint,
            disk_read_bytes: info.ri_diskio_bytesread,
            disk_write_bytes: info.ri_diskio_byteswritten,
            energy_nj: 0,
            start_abstime: info.ri_proc_start_abstime,
        })
    } else {
        match std::io::Error::last_os_error().raw_os_error() {
            Some(libc::EPERM | libc::EACCES) => Err(RusageError::PermissionDenied),
            Some(libc::ESRCH) => Err(RusageError::NotFound),
            _ => Err(RusageError::Other),
        }
    }
}

pub(super) fn query_proc_taskinfo(pid: i32) -> Option<libc::proc_taskinfo> {
    let mut info = MaybeUninit::<libc::proc_taskinfo>::zeroed();
    let expected = i32::try_from(size_of::<libc::proc_taskinfo>()).ok()?;
    // SAFETY: proc_pidinfo writes at most `expected` bytes of proc_taskinfo.
    let n = unsafe {
        libc::proc_pidinfo(
            pid,
            libc::PROC_PIDTASKINFO,
            0,
            info.as_mut_ptr().cast(),
            expected,
        )
    };
    if n == expected {
        // SAFETY: kernel filled the full proc_taskinfo struct.
        Some(unsafe { info.assume_init() })
    } else {
        None
    }
}

pub(super) fn query_proc_bsdinfo(pid: i32) -> Option<libc::proc_bsdinfo> {
    let mut info = MaybeUninit::<libc::proc_bsdinfo>::zeroed();
    let expected = i32::try_from(size_of::<libc::proc_bsdinfo>()).ok()?;
    // SAFETY: proc_pidinfo writes at most `expected` bytes of proc_bsdinfo.
    let n = unsafe {
        libc::proc_pidinfo(
            pid,
            libc::PROC_PIDTBSDINFO,
            0,
            info.as_mut_ptr().cast(),
            expected,
        )
    };
    if n == expected {
        // SAFETY: kernel filled the full proc_bsdinfo struct.
        Some(unsafe { info.assume_init() })
    } else {
        None
    }
}

pub(super) fn read_mach_vm_stats() -> Option<MachVmStats> {
    let mut stats = vm_statistics64_data_t::default();
    let mut count = HOST_VM_INFO64_COUNT;
    // SAFETY: host_statistics64 fills `stats` up to `HOST_VM_INFO64_COUNT` integers, and the
    // send right returned by mach_host_self() is deallocated immediately to prevent uref overflow.
    let kr = unsafe {
        let host = mach_host_self();
        let res = host_statistics64(
            host,
            HOST_VM_INFO64,
            (&raw mut stats).cast(),
            &raw mut count,
        );
        if host != MACH_PORT_NULL {
            let _ = mach_port_deallocate(mach_task_self(), host);
        }
        res
    };
    if kr != KERN_SUCCESS {
        return None;
    }
    // SAFETY: reading immutable kernel-initialized vm_page_size global.
    let ps = unsafe { vm_page_size } as u64;
    if ps == 0 {
        return None;
    }
    Some(MachVmStats {
        page_size: ps,
        stats,
    })
}

/// Queries the default Mach processor set in O(1) (unprivileged, same call as `hostinfo`) to
/// obtain exact kernel-wide `(task_count, thread_count)` across all tasks including root/SIP.
pub(super) fn read_mach_processor_set_load_info() -> Option<(u32, u32)> {
    let mut pset: processor_set_name_t = MACH_PORT_NULL;
    let mut info = ProcessorSetLoadInfo::default();
    let mut count = mach_msg_type_number_t::try_from(
        size_of::<ProcessorSetLoadInfo>() / size_of::<natural_t>(),
    )
    .ok()?;

    // SAFETY: mach_host_self, processor_set_default, processor_set_statistics, and
    // mach_port_deallocate follow XNU Mach port ownership rules; every returned send right is
    // deallocated before return.
    let kr = unsafe {
        let host = mach_host_self();
        let kr_pset = processor_set_default(host, &raw mut pset);
        let kr_stats = if kr_pset == KERN_SUCCESS && pset != MACH_PORT_NULL {
            processor_set_statistics(
                pset,
                PROCESSOR_SET_LOAD_INFO,
                (&raw mut info).cast::<integer_t>(),
                &raw mut count,
            )
        } else {
            kr_pset
        };

        let self_task = mach_task_self();
        if pset != MACH_PORT_NULL {
            let _ = mach_port_deallocate(self_task, pset);
        }
        if host != MACH_PORT_NULL {
            let _ = mach_port_deallocate(self_task, host);
        }

        kr_stats
    };

    if kr != KERN_SUCCESS {
        return None;
    }

    let tasks = u32::try_from(info.task_count).ok()?;
    let threads = u32::try_from(info.thread_count).ok()?;
    (threads > 0).then_some((tasks, threads))
}

/// Counts live BSD processes via `proc_listallpids` without querying per-PID metadata.
///
/// Unlike `proc_listpids`, macOS `proc_listallpids` returns a PID *count* (not byte size),
/// and passing `(NULL, 0)` returns a padded sizing hint. Providing a scratch PID buffer
/// yields the exact live BSD process count matching `ps -Ax` and `SamplingMask::PROCESSES`.
pub(super) fn count_macos_processes() -> Option<u32> {
    // SAFETY: passing a null buffer and length 0 queries the estimated PID count (not bytes).
    let est = unsafe { libc::proc_listallpids(std::ptr::null_mut(), 0) };
    if est <= 0 {
        return None;
    }
    let cap = usize::try_from(est).ok()?.saturating_add(64);
    let mut pids = vec![0 as libc::c_int; cap];
    let buf_bytes =
        libc::c_int::try_from(pids.len().saturating_mul(size_of::<libc::c_int>())).ok()?;
    // SAFETY: `pids` is valid writable memory of `buf_bytes` bytes; `proc_listallpids` writes
    // up to `cap` PIDs and returns the exact PID count (not bytes).
    let actual = unsafe { libc::proc_listallpids(pids.as_mut_ptr().cast(), buf_bytes) };
    u32::try_from(actual)
        .ok()
        .filter(|&n| n > 0)
        .or_else(|| u32::try_from(est).ok())
}

pub(super) fn sysctl_u64(name: &str) -> Option<u64> {
    let ctl = sysctl::Ctl::new(name).ok()?;
    match ctl.value().ok()? {
        sysctl::CtlValue::U64(v) => Some(v),
        sysctl::CtlValue::S64(v) => u64::try_from(v).ok(),
        sysctl::CtlValue::Uint(v) => Some(u64::from(v)),
        sysctl::CtlValue::Int(v) => u64::try_from(v).ok(),
        sysctl::CtlValue::Ulong(v) => Some(v),
        sysctl::CtlValue::Long(v) => u64::try_from(v).ok(),
        _ => None,
    }
}

pub(super) fn sysctl_i32(name: &str) -> Option<i32> {
    let ctl = sysctl::Ctl::new(name).ok()?;
    match ctl.value().ok()? {
        sysctl::CtlValue::Int(v) => Some(v),
        sysctl::CtlValue::Uint(v) => i32::try_from(v).ok(),
        sysctl::CtlValue::S64(v) => i32::try_from(v).ok(),
        sysctl::CtlValue::U64(v) => i32::try_from(v).ok(),
        _ => None,
    }
}

pub(super) fn sysctl_string(name: &str) -> Option<String> {
    let ctl = sysctl::Ctl::new(name).ok()?;
    ctl.value_string()
        .ok()
        .map(|s| s.trim().to_string())
        .filter(|s| !s.is_empty())
}

pub(super) fn read_boot_time_secs() -> Option<u64> {
    let mut tv = MaybeUninit::<libc::timeval>::zeroed();
    let mut len = size_of::<libc::timeval>();
    let cname = CString::new("kern.boottime").ok()?;
    // SAFETY: sysctlbyname writes a `libc::timeval` into `tv`.
    let rc = unsafe {
        libc::sysctlbyname(
            cname.as_ptr(),
            tv.as_mut_ptr().cast(),
            &raw mut len,
            std::ptr::null_mut(),
            0,
        )
    };
    if rc == 0 && len >= size_of::<libc::timeval>() {
        // SAFETY: kernel initialized `tv`.
        let tv = unsafe { tv.assume_init() };
        u64::try_from(tv.tv_sec).ok()
    } else {
        None
    }
}

pub(super) fn read_swap_usage() -> Option<(u64, u64)> {
    let mut xsw = MaybeUninit::<libc::xsw_usage>::zeroed();
    let mut len = size_of::<libc::xsw_usage>();
    let cname = CString::new("vm.swapusage").ok()?;
    // SAFETY: sysctlbyname writes a `libc::xsw_usage` into `xsw`.
    let rc = unsafe {
        libc::sysctlbyname(
            cname.as_ptr(),
            xsw.as_mut_ptr().cast(),
            &raw mut len,
            std::ptr::null_mut(),
            0,
        )
    };
    if rc == 0 && len >= size_of::<libc::xsw_usage>() {
        // SAFETY: kernel initialized `xsw`.
        let xsw = unsafe { xsw.assume_init() };
        Some((xsw.xsu_total, xsw.xsu_used))
    } else {
        None
    }
}

pub(super) fn read_cache_sizes() -> CacheSizes {
    // Prefer heterogeneous Apple Silicon perflevel sysctls (hw.perflevel0, hw.perflevel1, ...)
    // and aggregate total L1 (per-core L1i+L1d * cores) and total L2 (clusters * cluster L2).
    let mut total_l1: u64 = 0;
    let mut total_l2: u64 = 0;
    let mut found_perflevel = false;

    for lvl in 0..4 {
        let Some(cores) = sysctl_u64(&format!("hw.perflevel{lvl}.physicalcpu")) else {
            break;
        };
        if cores == 0 {
            continue;
        }
        found_perflevel = true;
        let l1i = sysctl_u64(&format!("hw.perflevel{lvl}.l1icachesize")).unwrap_or(0);
        let l1d = sysctl_u64(&format!("hw.perflevel{lvl}.l1dcachesize")).unwrap_or(0);
        let l2 = sysctl_u64(&format!("hw.perflevel{lvl}.l2cachesize")).unwrap_or(0);
        let cpus_per_l2 = sysctl_u64(&format!("hw.perflevel{lvl}.cpusperl2"))
            .filter(|&v| v > 0)
            .unwrap_or(cores);

        total_l1 = total_l1.saturating_add(l1i.saturating_add(l1d).saturating_mul(cores));
        let l2_clusters = cores.div_ceil(cpus_per_l2);
        total_l2 = total_l2.saturating_add(l2.saturating_mul(l2_clusters));
    }

    if !found_perflevel {
        let cores = sysctl_u64("hw.physicalcpu").unwrap_or(1).max(1);
        let l1i = sysctl_u64("hw.l1icachesize").unwrap_or(0);
        let l1d = sysctl_u64("hw.l1dcachesize").unwrap_or(0);
        total_l1 = l1i.saturating_add(l1d).saturating_mul(cores);
        total_l2 = sysctl_u64("hw.l2cachesize").unwrap_or(0);
    }

    let l3 = sysctl_u64("hw.l3cachesize").filter(|&v| v > 0);

    CacheSizes {
        l1_bytes: (total_l1 > 0).then_some(total_l1),
        l2_bytes: (total_l2 > 0).then_some(total_l2),
        l3_bytes: l3,
    }
}

/// Classifies a macOS process into `App`, `Background`, or `System` and derives its bundle `group_key`.
///
/// Uses cached `<outer>.app/Contents/Info.plist` inspection (`LSUIElement` / `LSBackgroundOnly`) so
/// menu-bar agents and background helpers land in `Background` rather than inflating `Apps`, while
/// nested helper processes preserve their own distinct `display_name` under their parent `group_key`.
pub(super) fn classify_macos_process_with_cache(
    pid: u32,
    name: &str,
    exe_path: Option<&str>,
    uid: Option<u32>,
    user: Option<&str>,
    bundle_bg_cache: &mut HashMap<String, bool>,
) -> (ProcessTier, String, String) {
    let is_extension_or_login_item = exe_path.is_some_and(|p| {
        p.contains(".appex/")
            || p.contains("/Contents/Library/LoginItems/")
            || p.contains("/Contents/XPCServices/")
    });

    let outer = if is_extension_or_login_item {
        None
    } else {
        exe_path.and_then(extract_outermost_app_bundle)
    };
    let inner_name = exe_path.and_then(extract_innermost_app_bundle);

    let outer_name = outer.as_ref().map(|(_, n)| n.as_str());
    let group_key = if is_extension_or_login_item {
        // Standalone app extensions / LoginItems / XPC services must not hijack their
        // (potentially closed) host .app into Apps; group by their own inner bundle or binary name.
        inner_name
            .as_deref()
            .filter(|in_n| exe_path.is_some_and(|p| p.contains(&format!("LoginItems/{in_n}"))))
            .map(str::to_string)
            .unwrap_or_else(|| name.to_string())
    } else {
        outer_name
            .map(str::to_string)
            .unwrap_or_else(|| name.to_string())
    };

    let display_name = if is_extension_or_login_item {
        inner_name
            .as_deref()
            .filter(|in_n| exe_path.is_some_and(|p| p.contains(&format!("LoginItems/{in_n}"))))
            .map(|in_n| in_n.strip_suffix(".app").unwrap_or(in_n).to_string())
            .unwrap_or_else(|| name.to_string())
    } else {
        match (outer_name, inner_name.as_deref()) {
            // Nested helper bundle inside an app (e.g. "Antigravity Helper (Renderer).app")
            (Some(out_n), Some(in_n)) if !out_n.eq_ignore_ascii_case(in_n) => {
                in_n.strip_suffix(".app").unwrap_or(in_n).to_string()
            }
            // Main executable directly under <Outer>.app/Contents/MacOS/
            (Some(out_n), _)
                if exe_path.is_some_and(|p| p.contains(&format!("{out_n}/Contents/MacOS/"))) =>
            {
                out_n.strip_suffix(".app").unwrap_or(out_n).to_string()
            }
            // Helper binary inside Contents/Helpers, Contents/Resources, etc.
            _ => name.to_string(),
        }
    };

    let is_underscore_user = user.is_some_and(|u| u.starts_with('_'));
    let is_root = uid == Some(0);
    let is_system_binary = exe_path.is_some_and(|p| {
        p.starts_with("/System/Library/")
            || p.starts_with("/usr/libexec/")
            || p.starts_with("/sbin/")
            || p.starts_with("/usr/sbin/")
            || p.starts_with("/Library/Apple/")
    });

    if pid <= 1 || is_root || is_underscore_user || is_system_binary {
        return (ProcessTier::System, display_name, group_key);
    }

    let is_user_gui_app = outer.as_ref().is_some_and(|(bundle_path, _)| {
        let in_app_dir = bundle_path.starts_with("/Applications/")
            || bundle_path.starts_with("/System/Applications/")
            || (bundle_path.starts_with("/Users/") && bundle_path.contains("/Applications/"));
        if !in_app_dir {
            return false;
        }
        let is_bg_agent = *bundle_bg_cache
            .entry(bundle_path.clone())
            .or_insert_with(|| is_bundle_background_agent(bundle_path));
        !is_bg_agent
    });

    if is_user_gui_app {
        (ProcessTier::App, display_name, group_key)
    } else {
        (ProcessTier::Background, display_name, group_key)
    }
}

#[cfg(test)]
pub(super) fn classify_macos_process(
    pid: u32,
    name: &str,
    exe_path: Option<&str>,
    uid: Option<u32>,
    user: Option<&str>,
) -> (ProcessTier, String, String) {
    let mut cache = HashMap::new();
    classify_macos_process_with_cache(pid, name, exe_path, uid, user, &mut cache)
}

pub(super) fn is_plist_flag_truthy(val: &plist::Value) -> bool {
    match val {
        plist::Value::Boolean(b) => *b,
        plist::Value::Integer(i) => i.as_signed().is_some_and(|v| v != 0),
        plist::Value::String(s) => {
            let trimmed = s.trim();
            trimmed == "1"
                || trimmed.eq_ignore_ascii_case("true")
                || trimmed.eq_ignore_ascii_case("yes")
        }
        _ => false,
    }
}

fn is_bundle_background_agent(bundle_path: &str) -> bool {
    let info_plist = Path::new(bundle_path).join("Contents").join("Info.plist");
    let Ok(plist::Value::Dictionary(dict)) = plist::Value::from_file(info_plist) else {
        return false;
    };
    dict.get("LSUIElement").is_some_and(is_plist_flag_truthy)
        || dict
            .get("LSBackgroundOnly")
            .is_some_and(is_plist_flag_truthy)
}

fn extract_outermost_app_bundle(exe_path: &str) -> Option<(String, String)> {
    let mut prefix = String::new();
    for segment in exe_path.split('/') {
        if segment.is_empty() {
            continue;
        }
        prefix.push('/');
        prefix.push_str(segment);
        if segment.ends_with(".app") && segment.len() > 4 {
            return Some((prefix, segment.to_string()));
        }
    }
    None
}

fn extract_innermost_app_bundle(exe_path: &str) -> Option<String> {
    let mut found = None;
    for segment in exe_path.split('/') {
        if segment.ends_with(".app") && segment.len() > 4 {
            found = Some(segment.to_string());
        }
    }
    found
}

#[cfg(test)]
mod tests {
    use super::*;
    use ctrlshiftesc_core::PriorityLevel;

    #[test]
    fn plist_flag_truthy_covers_bool_int_string_and_other_types() {
        assert!(is_plist_flag_truthy(&plist::Value::Boolean(true)));
        assert!(!is_plist_flag_truthy(&plist::Value::Boolean(false)));
        assert!(is_plist_flag_truthy(&plist::Value::Integer(1.into())));
        assert!(is_plist_flag_truthy(&plist::Value::Integer((-1).into())));
        assert!(!is_plist_flag_truthy(&plist::Value::Integer(0.into())));
        assert!(is_plist_flag_truthy(&plist::Value::String(
            " TRUE ".to_string()
        )));
        assert!(is_plist_flag_truthy(&plist::Value::String(
            "yes".to_string()
        )));
        assert!(!is_plist_flag_truthy(&plist::Value::String(
            "false".to_string()
        )));
        assert!(!is_plist_flag_truthy(&plist::Value::Real(1.0)));
    }

    #[test]
    fn extracts_outermost_and_innermost_app_bundles() {
        let nested = "/Applications/Outer.app/Contents/Frameworks/Helper.app/Contents/MacOS/Helper";
        assert_eq!(
            extract_outermost_app_bundle(nested),
            Some((
                "/Applications/Outer.app".to_string(),
                "Outer.app".to_string()
            ))
        );
        assert_eq!(
            extract_innermost_app_bundle(nested),
            Some("Helper.app".to_string())
        );

        // Bare ".app" segment (len == 4) must be ignored.
        assert_eq!(extract_outermost_app_bundle("/tmp/.app/bin"), None);
        assert_eq!(extract_innermost_app_bundle("/tmp/.app/bin"), None);
    }

    #[test]
    fn maps_priority_and_errno_cleanly() {
        assert_eq!(priority_to_nice(PriorityLevel::Idle), 19);
        assert_eq!(priority_to_nice(PriorityLevel::Normal), 0);
        assert_eq!(priority_to_nice(PriorityLevel::Realtime), -20);
        assert!(matches!(
            map_errno(std::io::Error::from_raw_os_error(libc::ESRCH), 42),
            CoreError::NotFound(_)
        ));
        assert!(matches!(
            map_errno(std::io::Error::from_raw_os_error(libc::EPERM), 42),
            CoreError::PermissionDenied(_)
        ));
        assert!(matches!(
            map_errno(std::io::Error::from_raw_os_error(libc::EACCES), 42),
            CoreError::PermissionDenied(_)
        ));
        assert!(matches!(
            map_errno(std::io::Error::from_raw_os_error(libc::EINVAL), 42),
            CoreError::Io(_)
        ));
    }

    #[test]
    fn maps_macos_bsd_pbi_status_including_sigstop() {
        assert_eq!(
            map_macos_bsd_status(1, sysinfo::ProcessStatus::Run),
            ProcessStatus::Idle
        );
        assert_eq!(
            map_macos_bsd_status(2, sysinfo::ProcessStatus::Sleep),
            ProcessStatus::Running
        );
        assert_eq!(
            map_macos_bsd_status(3, sysinfo::ProcessStatus::Run),
            ProcessStatus::Sleeping
        );
        assert_eq!(
            map_macos_bsd_status(4, sysinfo::ProcessStatus::Run),
            ProcessStatus::Suspended
        );
        assert_eq!(
            map_macos_bsd_status(5, sysinfo::ProcessStatus::Run),
            ProcessStatus::Zombie
        );
        assert_eq!(
            map_macos_bsd_status(99, sysinfo::ProcessStatus::Stop),
            ProcessStatus::Suspended
        );
    }
}
