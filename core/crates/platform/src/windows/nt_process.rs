use std::collections::HashMap;
use std::ffi::OsString;
use std::hash::Hash;
use std::mem::{offset_of, size_of};
use std::os::windows::ffi::OsStringExt as _;
use std::path::Path;

use ctrlshiftesc_core::{ArchId, MetricValue};
use windows::Wdk::System::SystemInformation::{
    NtQuerySystemInformation, SYSTEM_INFORMATION_CLASS, SystemProcessInformation,
};
use windows::Wdk::System::Threading::{NtQueryInformationProcess, ProcessCommandLineInformation};
use windows::Win32::Foundation::{
    CloseHandle, ERROR_INSUFFICIENT_BUFFER, ERROR_INVALID_PARAMETER, ERROR_SUCCESS, FILETIME,
    GetLastError, HANDLE, UNICODE_STRING,
};
use windows::Win32::Globalization::GetUserDefaultUILanguage;
use windows::Win32::Security::{
    GetLengthSid, GetTokenInformation, LookupAccountSidW, PSID, SID_NAME_USE, TOKEN_ELEVATION,
    TOKEN_QUERY, TOKEN_USER, TokenElevation, TokenUser, TokenVirtualizationAllowed,
    TokenVirtualizationEnabled,
};
use windows::Win32::Storage::FileSystem::{
    FILE_VER_GET_LOCALISED, FILE_VER_GET_NEUTRAL, GetFileVersionInfoExW, GetFileVersionInfoSizeExW,
    VerQueryValueW,
};
use windows::Win32::Storage::Packaging::Appx::{GetPackageFullName, GetPackagePathByFullName};
use windows::Win32::System::RemoteDesktop::ProcessIdToSessionId;
use windows::Win32::System::SystemInformation::{
    IMAGE_FILE_MACHINE, IMAGE_FILE_MACHINE_AMD64, IMAGE_FILE_MACHINE_ARM64,
    IMAGE_FILE_MACHINE_I386, IMAGE_FILE_MACHINE_UNKNOWN,
};
use windows::Win32::System::Threading::{
    GetPriorityClass, GetProcessHandleCount, GetProcessInformation, GetProcessTimes,
    IsWow64Process2, OpenProcess, OpenProcessToken, PROCESS_NAME_WIN32,
    PROCESS_POWER_THROTTLING_CURRENT_VERSION, PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
    PROCESS_POWER_THROTTLING_STATE, PROCESS_QUERY_INFORMATION, PROCESS_QUERY_LIMITED_INFORMATION,
    ProcessPowerThrottling, QueryFullProcessImageNameW,
};
use windows::Win32::System::WindowsProgramming::SYSTEM_PROCESS_INFORMATION;
use windows::core::{PCWSTR, PWSTR};

use super::actions::map_win32_priority_class_to_base;
use super::win_util::{
    extract_unicode_string_in_buf, load_indirect_string, nt_device_path_to_win32, to_wide_null,
    utf16_slice_to_string,
};

const STATUS_INFO_LENGTH_MISMATCH: i32 = 0xC000_0004_u32 as i32;
const STATUS_BUFFER_TOO_SMALL: i32 = 0xC000_0023_u32 as i32;
const STATUS_BUFFER_OVERFLOW: i32 = 0x8000_0005_u32 as i32;
pub(super) const PE_VERSION_CACHE_MAX_ENTRIES: usize = 1024;
pub(super) const APPX_CACHE_MAX_ENTRIES: usize = 512;
pub(super) const SID_CACHE_MAX_ENTRIES: usize = 512;
pub(super) const NT_PROC_INITIAL_BYTES: usize = 256 * 1024;
const NT_PROC_MAX_BYTES: usize = 64 * 1024 * 1024;
const SYSTEM_PAGEFILE_INFORMATION_CLASS: SYSTEM_INFORMATION_CLASS = SYSTEM_INFORMATION_CLASS(18);
const SYSTEM_PROCESS_ID_INFORMATION_CLASS: SYSTEM_INFORMATION_CLASS = SYSTEM_INFORMATION_CLASS(88);
const THREAD_STATE_WAITING: u32 = 5;
const WAIT_REASON_SUSPENDED: u32 = 5;

/// Evicts roughly one quarter of entries when a bounded cache reaches capacity, avoiding
/// abrupt full-cache clear cliffs.
pub(super) fn trim_cache_quarter<K: Clone + Eq + Hash, V>(
    map: &mut HashMap<K, V>,
    max_entries: usize,
) {
    if map.len() < max_entries {
        return;
    }
    let drop_n = (max_entries / 4).max(1);
    let keys: Vec<K> = map.keys().take(drop_n).cloned().collect();
    for k in keys {
        map.remove(&k);
    }
}

/// Exact Windows NT `SYSTEM_THREAD_INFORMATION` layout (WDK / `ntexapi.h`) trailing each
/// `SYSTEM_PROCESS_INFORMATION` record (`number_of_threads` entries).
#[repr(C)]
struct NtSystemThreadInformation {
    kernel_time: i64,
    user_time: i64,
    create_time: i64,
    wait_time: u32,
    #[cfg(target_pointer_width = "64")]
    _pad0: u32,
    start_address: usize,
    unique_process: HANDLE,
    unique_thread: HANDLE,
    priority: i32,
    base_priority: i32,
    context_switches: u32,
    thread_state: u32,
    wait_reason: u32,
    #[cfg(target_pointer_width = "64")]
    _pad1: u32,
}

#[cfg(target_pointer_width = "64")]
const _: () = {
    assert!(size_of::<NtSystemThreadInformation>() == 80);
};

#[repr(C)]
struct NtSystemProcessIdInformation {
    process_id: usize,
    image_name: UNICODE_STRING,
}

#[repr(C)]
struct NtSystemPageFileInformation {
    next_entry_offset: u32,
    total_size: u32,
    total_in_use: u32,
    peak_usage: u32,
    page_file_name: UNICODE_STRING,
}

/// Exact Windows NT `SYSTEM_PROCESS_INFORMATION` layout (WDK / `ntexapi.h`) with every reserved
/// region unpacked into typed fields. Verified at compile time against
/// `windows::Win32::System::WindowsProgramming::SYSTEM_PROCESS_INFORMATION`.
#[repr(C)]
struct NtSystemProcessInformation {
    next_entry_offset: u32,
    number_of_threads: u32,
    working_set_private_size: i64,
    hard_fault_count: u32,
    number_of_threads_high_watermark: u32,
    cycle_time: u64,
    create_time: i64,
    user_time: i64,
    kernel_time: i64,
    image_name: UNICODE_STRING,
    base_priority: i32,
    unique_process_id: HANDLE,
    inherited_from_unique_process_id: HANDLE,
    handle_count: u32,
    session_id: u32,
    unique_process_key: usize,
    peak_virtual_size: usize,
    virtual_size: usize,
    page_fault_count: u32,
    peak_working_set_size: usize,
    working_set_size: usize,
    quota_peak_paged_pool_usage: usize,
    quota_paged_pool_usage: usize,
    quota_peak_non_paged_pool_usage: usize,
    quota_non_paged_pool_usage: usize,
    pagefile_usage: usize,
    peak_pagefile_usage: usize,
    private_page_count: usize,
    read_operation_count: i64,
    write_operation_count: i64,
    other_operation_count: i64,
    read_transfer_count: i64,
    write_transfer_count: i64,
    other_transfer_count: i64,
}

const _: () = {
    assert!(size_of::<NtSystemProcessInformation>() == size_of::<SYSTEM_PROCESS_INFORMATION>());
    assert!(
        offset_of!(NtSystemProcessInformation, image_name)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, ImageName)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, base_priority)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, BasePriority)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, unique_process_id)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, UniqueProcessId)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, inherited_from_unique_process_id)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, Reserved2)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, handle_count)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, HandleCount)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, session_id)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, SessionId)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, virtual_size)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, VirtualSize)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, working_set_size)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, WorkingSetSize)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, private_page_count)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, PrivatePageCount)
    );
    assert!(
        offset_of!(NtSystemProcessInformation, read_operation_count)
            == offset_of!(SYSTEM_PROCESS_INFORMATION, Reserved7)
    );
};

#[derive(Debug, Clone)]
pub(super) struct NtProcessRecord {
    pub(super) pid: u32,
    pub(super) parent_pid: Option<u32>,
    pub(super) image_name: String,
    pub(super) session_id: u32,
    pub(super) thread_count: u32,
    pub(super) handle_count: u32,
    pub(super) base_priority: i32,
    pub(super) is_suspended: bool,
    pub(super) start_time_ns: u64,
    pub(super) working_set_bytes: u64,
    pub(super) private_working_set_bytes: u64,
    pub(super) virtual_bytes: u64,
    pub(super) total_cpu_100ns: u64,
    pub(super) read_transfer_bytes: u64,
    pub(super) write_transfer_bytes: u64,
}

#[derive(Debug, Clone, Default)]
pub(super) struct PeVersionInfo {
    pub(super) file_description: Option<String>,
    pub(super) company_name: Option<String>,
}

pub(super) struct WinProcStaticMeta {
    pub(super) exe_path: Option<String>,
    pub(super) command_line: Option<String>,
    pub(super) user: Option<String>,
    pub(super) appx_display_name: Option<String>,
    pub(super) is_elevated: MetricValue<bool>,
    pub(super) uac_virtualization: MetricValue<u8>,
    pub(super) arch: ArchId,
}

pub(super) struct WinProcDynamic {
    pub(super) efficiency_mode: MetricValue<bool>,
    pub(super) priority_base: Option<i32>,
}

pub(super) struct WinProcDetails {
    pub(super) not_found: bool,
    pub(super) start_time_ns: Option<u64>,
    pub(super) handle_count: MetricValue<u32>,
    pub(super) priority_base: MetricValue<i32>,
    pub(super) efficiency_mode: MetricValue<bool>,
    pub(super) is_elevated: MetricValue<bool>,
}

/// Queries `NtQuerySystemInformation(SystemProcessInformation)` reusing `buf` across ticks to
/// eliminate per-tick 256 KB+ allocations and repeated `STATUS_INFO_LENGTH_MISMATCH` retries.
pub(super) fn query_system_process_information(buf: &mut Vec<u64>) -> Option<Vec<NtProcessRecord>> {
    let min_words = NT_PROC_INITIAL_BYTES.div_ceil(size_of::<u64>());
    if buf.len() < min_words {
        buf.resize(min_words, 0);
    }

    let valid_len: usize;
    let mut attempt = 0_u8;
    loop {
        let byte_len = u32::try_from(buf.len().saturating_mul(size_of::<u64>())).ok()?;
        let mut ret_len = 0_u32;

        // SAFETY: `buf` is 8-byte aligned with capacity `byte_len` bytes.
        let status = unsafe {
            NtQuerySystemInformation(
                SystemProcessInformation,
                buf.as_mut_ptr().cast(),
                byte_len,
                &raw mut ret_len,
            )
        };

        if status.is_ok() {
            let max_bytes = buf.len().saturating_mul(size_of::<u64>());
            valid_len = if ret_len > 0 {
                (ret_len as usize).min(max_bytes)
            } else {
                max_bytes
            };
            break;
        }

        if status.0 == STATUS_INFO_LENGTH_MISMATCH && attempt < 8 {
            attempt += 1;
            let curr_bytes = buf.len().saturating_mul(size_of::<u64>());
            let hinted = (ret_len as usize).saturating_add(64 * 1024);
            let next_bytes = hinted.max(curr_bytes.saturating_mul(2));
            if next_bytes > NT_PROC_MAX_BYTES {
                return None;
            }
            let next_words = next_bytes.div_ceil(size_of::<u64>());
            buf.resize(next_words, 0);
            continue;
        }

        return None;
    }

    let bytes_ptr = buf.as_ptr().cast::<u8>();
    let buf_start = bytes_ptr as usize;
    let buf_end = buf_start.saturating_add(valid_len);
    let record_size = size_of::<NtSystemProcessInformation>();

    let mut out = Vec::new();
    let mut offset = 0_usize;

    while offset.saturating_add(record_size) <= valid_len {
        // SAFETY: bounds checked above; read_unaligned guards against any NextEntryOffset padding.
        let info = unsafe {
            bytes_ptr
                .add(offset)
                .cast::<NtSystemProcessInformation>()
                .read_unaligned()
        };

        let pid = info.unique_process_id.0 as usize as u32;
        let ppid_raw = info.inherited_from_unique_process_id.0 as usize as u32;
        let parent_pid = (ppid_raw != 0 && ppid_raw != pid).then_some(ppid_raw);

        let image_name = if pid == 0 {
            "System Idle Process".to_string()
        } else if pid == 4 {
            "System".to_string()
        } else {
            let parsed = extract_unicode_string_in_buf(info.image_name, buf_start, buf_end);
            if parsed.is_empty() {
                format!("PID {pid}")
            } else {
                parsed
            }
        };

        let start_time_ns = if info.create_time > 0 {
            (info.create_time as u64).saturating_mul(100)
        } else {
            0
        };
        let kernel_100ns = info.kernel_time.max(0) as u64;
        let user_100ns = info.user_time.max(0) as u64;

        let entry_end = if info.next_entry_offset == 0 {
            valid_len
        } else {
            offset
                .saturating_add(info.next_entry_offset as usize)
                .min(valid_len)
        };
        let thread_size = size_of::<NtSystemThreadInformation>();
        let threads_offset = offset.saturating_add(record_size);
        let thread_count_usize = info.number_of_threads as usize;
        let is_suspended = if pid > 4
            && thread_count_usize > 0
            && threads_offset
                .checked_add(thread_count_usize.saturating_mul(thread_size))
                .is_some_and(|end| end <= entry_end)
        {
            let mut all_suspended = true;
            for t in 0..thread_count_usize {
                // SAFETY: bounded strictly inside `entry_end <= valid_len`.
                let ti = unsafe {
                    bytes_ptr
                        .add(threads_offset + t * thread_size)
                        .cast::<NtSystemThreadInformation>()
                        .read_unaligned()
                };
                if ti.thread_state != THREAD_STATE_WAITING
                    || ti.wait_reason != WAIT_REASON_SUSPENDED
                {
                    all_suspended = false;
                    break;
                }
            }
            all_suspended
        } else {
            false
        };

        out.push(NtProcessRecord {
            pid,
            parent_pid,
            image_name,
            session_id: info.session_id,
            thread_count: info.number_of_threads,
            handle_count: info.handle_count,
            base_priority: info.base_priority,
            is_suspended,
            start_time_ns,
            working_set_bytes: info.working_set_size as u64,
            private_working_set_bytes: info.working_set_private_size.max(0) as u64,
            virtual_bytes: info.virtual_size as u64,
            total_cpu_100ns: kernel_100ns.saturating_add(user_100ns),
            read_transfer_bytes: info.read_transfer_count.max(0) as u64,
            write_transfer_bytes: info.write_transfer_count.max(0) as u64,
        });

        if info.next_entry_offset == 0 {
            break;
        }
        let step = info.next_entry_offset as usize;
        if step < record_size {
            break;
        }
        let Some(next) = offset.checked_add(step) else {
            break;
        };
        if next >= valid_len {
            break;
        }
        offset = next;
    }

    Some(out)
}

pub(super) fn extract_memory_compression_bytes(records: &[NtProcessRecord]) -> Option<u64> {
    records
        .iter()
        .find(|r| r.image_name.eq_ignore_ascii_case("Memory Compression"))
        .map(|r| {
            if r.private_working_set_bytes > 0 {
                r.private_working_set_bytes
            } else {
                r.working_set_bytes
            }
        })
}

pub(super) fn query_pagefile_drives() -> Option<Vec<String>> {
    let mut cap = 8192_usize;
    let mut ret_len = 0_u32;
    for _ in 0..4 {
        let mut buf = vec![0_u64; cap.div_ceil(size_of::<u64>())];
        let byte_len = u32::try_from(buf.len() * size_of::<u64>()).ok()?;
        let status = unsafe {
            NtQuerySystemInformation(
                SYSTEM_PAGEFILE_INFORMATION_CLASS,
                buf.as_mut_ptr().cast(),
                byte_len,
                &raw mut ret_len,
            )
        };
        if status.is_ok() {
            let valid_len = if ret_len > 0 {
                (ret_len as usize).min(buf.len() * size_of::<u64>())
            } else {
                0
            };
            let mut drives = Vec::new();
            let base_ptr = buf.as_ptr().cast::<u8>();
            let buf_start = base_ptr as usize;
            let buf_end = buf_start.saturating_add(valid_len);
            let mut offset = 0_usize;
            while offset + size_of::<NtSystemPageFileInformation>() <= valid_len {
                let info = unsafe {
                    base_ptr
                        .add(offset)
                        .cast::<NtSystemPageFileInformation>()
                        .read_unaligned()
                };
                let name = extract_unicode_string_in_buf(info.page_file_name, buf_start, buf_end);
                // Typically "\??\C:\pagefile.sys"
                let stripped = name.strip_prefix(r"\??\").unwrap_or(&name);
                if let Some(prefix) = stripped.get(..2)
                    && prefix.as_bytes().get(1) == Some(&b':')
                {
                    drives.push(format!("{prefix}\\"));
                }
                if info.next_entry_offset == 0 {
                    break;
                }
                let next = offset.saturating_add(info.next_entry_offset as usize);
                if next <= offset || next >= valid_len {
                    break;
                }
                offset = next;
            }
            return Some(drives);
        }
        if status.0 == STATUS_INFO_LENGTH_MISMATCH {
            cap = (ret_len as usize).max(cap * 2).min(1024 * 1024);
            continue;
        }
        break;
    }
    None
}

/// Fetches immutable per-`(pid, start_time_ns)` metadata and initial dynamic state in a single
/// `OpenProcess` handle open when a process instance is first observed.
pub(super) fn query_windows_process_static_and_dynamic(
    pid: u32,
    image_name: &str,
    sid_cache: &mut HashMap<Vec<u8>, String>,
    appx_cache: &mut HashMap<String, Option<String>>,
    dos_device_map: &[(String, String)],
) -> (WinProcStaticMeta, WinProcDynamic) {
    // SAFETY: OpenProcess with PROCESS_QUERY_LIMITED_INFORMATION works unprivileged on most processes.
    let Ok(h) = (unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) }) else {
        let exe_path = query_process_image_path_via_nt(pid, dos_device_map);
        return (
            WinProcStaticMeta {
                exe_path,
                command_line: None,
                user: None,
                appx_display_name: None,
                is_elevated: MetricValue::permission_denied(),
                uac_virtualization: MetricValue::permission_denied(),
                arch: ArchId::current(),
            },
            WinProcDynamic {
                efficiency_mode: MetricValue::permission_denied(),
                priority_base: None,
            },
        );
    };

    let exe_path = query_process_image_path(h)
        .or_else(|| query_process_image_path_via_nt(pid, dos_device_map));
    let command_line = query_process_command_line_via_nt(h);
    let efficiency_mode = query_process_efficiency_mode(h);
    let (user, is_elevated, uac_virtualization) = query_process_token_info(h, sid_cache);
    let arch = query_process_arch(h);
    let priority_base = map_win32_priority_class_to_base(unsafe { GetPriorityClass(h) });
    let appx_display_name = query_process_appx_display_name(h, image_name, appx_cache);

    // SAFETY: closes handle opened above.
    unsafe {
        let _ = CloseHandle(h);
    }

    (
        WinProcStaticMeta {
            exe_path,
            command_line,
            user,
            appx_display_name,
            is_elevated,
            uac_virtualization,
            arch,
        },
        WinProcDynamic {
            efficiency_mode,
            priority_base,
        },
    )
}

/// Lightweight per-tick query for mutable process properties (`priority_base`, `efficiency_mode`)
/// when immutable metadata is already cached for `(pid, start_time_ns)`.
pub(super) fn query_windows_process_dynamic(pid: u32) -> WinProcDynamic {
    let Ok(h) = (unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) }) else {
        return WinProcDynamic {
            efficiency_mode: MetricValue::permission_denied(),
            priority_base: None,
        };
    };
    let efficiency_mode = query_process_efficiency_mode(h);
    let priority_base = map_win32_priority_class_to_base(unsafe { GetPriorityClass(h) });
    unsafe {
        let _ = CloseHandle(h);
    }
    WinProcDynamic {
        efficiency_mode,
        priority_base,
    }
}

pub(super) fn query_windows_process_details(pid: u32, include_handles: bool) -> WinProcDetails {
    // SAFETY: OpenProcess with limited query permissions works on most non-PPL processes.
    let handle = unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) }
        .or_else(|_| unsafe { OpenProcess(PROCESS_QUERY_INFORMATION, false, pid) });
    let Ok(h) = handle else {
        let not_found = unsafe { GetLastError() } == ERROR_INVALID_PARAMETER;
        return WinProcDetails {
            not_found,
            start_time_ns: None,
            handle_count: MetricValue::permission_denied(),
            priority_base: MetricValue::permission_denied(),
            efficiency_mode: MetricValue::permission_denied(),
            is_elevated: MetricValue::permission_denied(),
        };
    };

    let mut creation = FILETIME::default();
    let mut exit = FILETIME::default();
    let mut kernel = FILETIME::default();
    let mut user = FILETIME::default();
    let start_time_ns = if unsafe {
        GetProcessTimes(
            h,
            &raw mut creation,
            &raw mut exit,
            &raw mut kernel,
            &raw mut user,
        )
    }
    .is_ok()
    {
        let ticks100ns =
            (u64::from(creation.dwHighDateTime) << 32) | u64::from(creation.dwLowDateTime);
        Some(ticks100ns.saturating_mul(100))
    } else {
        None
    };

    let handle_count = if include_handles {
        let mut cnt = 0_u32;
        if unsafe { GetProcessHandleCount(h, &raw mut cnt) }.is_ok() {
            MetricValue::available(cnt)
        } else {
            MetricValue::permission_denied()
        }
    } else {
        MetricValue::temporarily_unavailable()
    };

    let prio = unsafe { GetPriorityClass(h) };
    let priority_base = map_win32_priority_class_to_base(prio)
        .map_or_else(MetricValue::permission_denied, MetricValue::available);

    let efficiency_mode = query_process_efficiency_mode(h);
    let is_elevated = query_process_is_elevated(h);

    unsafe {
        let _ = CloseHandle(h);
    }

    WinProcDetails {
        not_found: false,
        start_time_ns,
        handle_count,
        priority_base,
        efficiency_mode,
        is_elevated,
    }
}

pub(super) fn query_process_session_id(pid: u32) -> Option<u32> {
    let mut sid = 0_u32;
    // SAFETY: ProcessIdToSessionId writes the WTS session ID.
    unsafe { ProcessIdToSessionId(pid, &raw mut sid) }.ok()?;
    Some(sid)
}

fn query_process_image_path_via_nt(
    pid: u32,
    dos_device_map: &[(String, String)],
) -> Option<String> {
    let mut name_buf = vec![0_u16; 512];
    let max_bytes = u16::try_from(name_buf.len().saturating_mul(2)).ok()?;
    let mut info = NtSystemProcessIdInformation {
        process_id: pid as usize,
        image_name: UNICODE_STRING {
            Length: 0,
            MaximumLength: max_bytes,
            Buffer: PWSTR(name_buf.as_mut_ptr()),
        },
    };
    let mut ret_len = 0_u32;
    let status = unsafe {
        NtQuerySystemInformation(
            SYSTEM_PROCESS_ID_INFORMATION_CLASS,
            (&raw mut info).cast(),
            u32::try_from(size_of::<NtSystemProcessIdInformation>()).ok()?,
            &raw mut ret_len,
        )
    };
    if !status.is_ok() || info.image_name.Length < 2 {
        return None;
    }
    let chars = (usize::from(info.image_name.Length) / 2).min(name_buf.len());
    let nt_path = OsString::from_wide(&name_buf[..chars])
        .to_string_lossy()
        .trim()
        .to_string();
    if nt_path.is_empty() {
        return None;
    }
    Some(nt_device_path_to_win32(&nt_path, dos_device_map))
}

fn query_process_command_line_via_nt(handle: HANDLE) -> Option<String> {
    const MAX_CMDLINE_BYTES: usize = 64 * 1024;
    let mut cap_bytes = 2048_usize;
    for _ in 0..3 {
        let mut buf = vec![0_u64; cap_bytes.div_ceil(size_of::<u64>())];
        let byte_len = u32::try_from(buf.len().saturating_mul(size_of::<u64>())).ok()?;
        let mut ret_len = 0_u32;
        // SAFETY: `buf` is 8-byte aligned and sized for `byte_len` bytes.
        let status = unsafe {
            NtQueryInformationProcess(
                handle,
                ProcessCommandLineInformation,
                buf.as_mut_ptr().cast(),
                byte_len,
                &raw mut ret_len,
            )
        };
        if status.is_ok() {
            let valid_len = if ret_len > 0 {
                (ret_len as usize).min(buf.len().saturating_mul(size_of::<u64>()))
            } else {
                buf.len().saturating_mul(size_of::<u64>())
            };
            if valid_len < size_of::<UNICODE_STRING>() {
                return None;
            }
            let base = buf.as_ptr().cast::<u8>();
            let buf_start = base as usize;
            let buf_end = buf_start.saturating_add(valid_len);
            // SAFETY: valid_len >= size_of::<UNICODE_STRING>().
            let us = unsafe { base.cast::<UNICODE_STRING>().read_unaligned() };
            let cmd = extract_unicode_string_in_buf(us, buf_start, buf_end);
            return (!cmd.is_empty()).then_some(cmd);
        }
        if matches!(
            status.0,
            STATUS_INFO_LENGTH_MISMATCH | STATUS_BUFFER_TOO_SMALL | STATUS_BUFFER_OVERFLOW
        ) && ret_len > 0
        {
            let next = (ret_len as usize).saturating_add(64);
            if next <= MAX_CMDLINE_BYTES && next > cap_bytes {
                cap_bytes = next;
                continue;
            }
        }
        break;
    }
    None
}

fn query_process_image_path(handle: HANDLE) -> Option<String> {
    let mut buf = vec![0_u16; 1024];
    let mut len = u32::try_from(buf.len()).unwrap_or(1024);
    // SAFETY: `buf` is valid for `len` UTF-16 code units.
    unsafe {
        QueryFullProcessImageNameW(
            handle,
            PROCESS_NAME_WIN32,
            PWSTR(buf.as_mut_ptr()),
            &raw mut len,
        )
    }
    .ok()?;
    let used = (len as usize).min(buf.len());
    let path = OsString::from_wide(&buf[..used])
        .to_string_lossy()
        .into_owned();
    (!path.is_empty()).then_some(path)
}

fn query_process_efficiency_mode(handle: HANDLE) -> MetricValue<bool> {
    let mut state = PROCESS_POWER_THROTTLING_STATE {
        Version: PROCESS_POWER_THROTTLING_CURRENT_VERSION,
        ControlMask: 0,
        StateMask: 0,
    };
    // SAFETY: queries ProcessPowerThrottling into a properly sized struct.
    let res = unsafe {
        GetProcessInformation(
            handle,
            ProcessPowerThrottling,
            (&raw mut state).cast(),
            u32::try_from(size_of::<PROCESS_POWER_THROTTLING_STATE>()).unwrap_or(0),
        )
    };
    if res.is_ok() {
        MetricValue::available(
            (state.ControlMask & state.StateMask & PROCESS_POWER_THROTTLING_EXECUTION_SPEED) != 0,
        )
    } else {
        MetricValue::temporarily_unavailable()
    }
}

fn query_process_is_elevated(handle: HANDLE) -> MetricValue<bool> {
    let mut token = HANDLE::default();
    // SAFETY: opens process token for read-only elevation query.
    if unsafe { OpenProcessToken(handle, TOKEN_QUERY, &raw mut token) }.is_err() {
        return MetricValue::permission_denied();
    }
    let mut elev = TOKEN_ELEVATION::default();
    let mut ret_len = 0_u32;
    let ok = unsafe {
        GetTokenInformation(
            token,
            TokenElevation,
            Some((&raw mut elev).cast()),
            u32::try_from(size_of::<TOKEN_ELEVATION>()).unwrap_or(0),
            &raw mut ret_len,
        )
    }
    .is_ok();
    unsafe {
        let _ = CloseHandle(token);
    }
    if ok {
        MetricValue::available(elev.TokenIsElevated != 0)
    } else {
        MetricValue::permission_denied()
    }
}

fn query_process_arch(handle: HANDLE) -> ArchId {
    let mut proc_machine = IMAGE_FILE_MACHINE(0);
    let mut native_machine = IMAGE_FILE_MACHINE(0);
    if unsafe { IsWow64Process2(handle, &raw mut proc_machine, Some(&raw mut native_machine)) }
        .is_err()
    {
        return ArchId::current();
    }
    let effective = if proc_machine == IMAGE_FILE_MACHINE_UNKNOWN {
        native_machine
    } else {
        proc_machine
    };
    match effective {
        m if m == IMAGE_FILE_MACHINE_I386 => ArchId::X86,
        m if m == IMAGE_FILE_MACHINE_AMD64 => ArchId::X86_64,
        m if m == IMAGE_FILE_MACHINE_ARM64 => ArchId::Aarch64,
        _ => ArchId::current(),
    }
}

fn query_process_token_info(
    handle: HANDLE,
    sid_cache: &mut HashMap<Vec<u8>, String>,
) -> (Option<String>, MetricValue<bool>, MetricValue<u8>) {
    let mut token = HANDLE::default();
    if unsafe { OpenProcessToken(handle, TOKEN_QUERY, &raw mut token) }.is_err() {
        return (
            None,
            MetricValue::permission_denied(),
            MetricValue::permission_denied(),
        );
    }

    // 1. TokenElevation
    let mut elev = TOKEN_ELEVATION::default();
    let mut ret_len = 0_u32;
    let is_elevated = if unsafe {
        GetTokenInformation(
            token,
            TokenElevation,
            Some((&raw mut elev).cast()),
            u32::try_from(size_of::<TOKEN_ELEVATION>()).unwrap_or(0),
            &raw mut ret_len,
        )
    }
    .is_ok()
    {
        MetricValue::available(elev.TokenIsElevated != 0)
    } else {
        MetricValue::permission_denied()
    };

    // 2. TokenVirtualizationAllowed + TokenVirtualizationEnabled
    let mut virt_allowed = 0_u32;
    let mut virt_ret = 0_u32;
    let uac_virt = if unsafe {
        GetTokenInformation(
            token,
            TokenVirtualizationAllowed,
            Some((&raw mut virt_allowed).cast()),
            4,
            &raw mut virt_ret,
        )
    }
    .is_ok()
    {
        if virt_allowed == 0 {
            MetricValue::available(0) // Not allowed
        } else {
            let mut virt_enabled = 0_u32;
            let mut en_ret = 0_u32;
            if unsafe {
                GetTokenInformation(
                    token,
                    TokenVirtualizationEnabled,
                    Some((&raw mut virt_enabled).cast()),
                    4,
                    &raw mut en_ret,
                )
            }
            .is_ok()
            {
                MetricValue::available(if virt_enabled != 0 { 2 } else { 1 }) // Enabled / Disabled
            } else {
                MetricValue::available(1)
            }
        }
    } else {
        MetricValue::permission_denied()
    };

    // 3. TokenUser -> cached LookupAccountSidW
    let mut user = None;
    let mut user_len = 0_u32;
    let _ = unsafe { GetTokenInformation(token, TokenUser, None, 0, &raw mut user_len) };
    if user_len >= size_of::<TOKEN_USER>() as u32 {
        let mut buf = vec![0_u8; user_len as usize];
        if unsafe {
            GetTokenInformation(
                token,
                TokenUser,
                Some(buf.as_mut_ptr().cast()),
                user_len,
                &raw mut user_len,
            )
        }
        .is_ok()
        {
            let tu = unsafe { &*buf.as_ptr().cast::<TOKEN_USER>() };
            let sid: PSID = tu.User.Sid;
            if !sid.0.is_null() {
                let sid_len = unsafe { GetLengthSid(sid) } as usize;
                if sid_len > 0 && sid_len <= 128 {
                    let key =
                        unsafe { std::slice::from_raw_parts(sid.0.cast::<u8>(), sid_len) }.to_vec();
                    if let Some(cached) = sid_cache.get(&key) {
                        user = Some(cached.clone());
                    } else if let Some(resolved) = lookup_account_sid_name(sid) {
                        trim_cache_quarter(sid_cache, SID_CACHE_MAX_ENTRIES);
                        sid_cache.insert(key, resolved.clone());
                        user = Some(resolved);
                    }
                }
            }
        }
    }

    unsafe {
        let _ = CloseHandle(token);
    }
    (user, is_elevated, uac_virt)
}

pub(super) fn lookup_account_sid_name(sid: PSID) -> Option<String> {
    let mut name_buf = [0_u16; 256];
    let mut name_len = name_buf.len() as u32;
    let mut domain_buf = [0_u16; 256];
    let mut domain_len = domain_buf.len() as u32;
    let mut use_kind = SID_NAME_USE(0);
    unsafe {
        LookupAccountSidW(
            PCWSTR::null(),
            sid,
            Some(PWSTR(name_buf.as_mut_ptr())),
            &raw mut name_len,
            Some(PWSTR(domain_buf.as_mut_ptr())),
            &raw mut domain_len,
            &raw mut use_kind,
        )
    }
    .ok()?;
    let name = OsString::from_wide(&name_buf[..(name_len as usize).min(name_buf.len())])
        .to_string_lossy()
        .trim()
        .to_string();
    let domain = OsString::from_wide(&domain_buf[..(domain_len as usize).min(domain_buf.len())])
        .to_string_lossy()
        .trim()
        .to_string();
    if name.is_empty() {
        return None;
    }
    if domain.is_empty() {
        Some(name)
    } else {
        Some(format!("{domain}\\{name}"))
    }
}

fn query_process_appx_display_name(
    handle: HANDLE,
    image_name: &str,
    cache: &mut HashMap<String, Option<String>>,
) -> Option<String> {
    let mut len = 0_u32;
    let rc = unsafe { GetPackageFullName(handle, &raw mut len, None) };
    if rc != ERROR_INSUFFICIENT_BUFFER || !(2..=512).contains(&len) {
        return None;
    }
    let mut pfn_buf = vec![0_u16; len as usize];
    if unsafe { GetPackageFullName(handle, &raw mut len, Some(PWSTR(pfn_buf.as_mut_ptr()))) }
        != ERROR_SUCCESS
    {
        return None;
    }
    let pfn = utf16_slice_to_string(&pfn_buf);
    if pfn.is_empty() {
        return None;
    }
    let cache_key = format!("{pfn}|{}", image_name.to_ascii_lowercase());
    if let Some(cached) = cache.get(&cache_key) {
        return cached.clone();
    }

    let resolved = resolve_appx_manifest_display_name(&pfn, image_name);
    trim_cache_quarter(cache, APPX_CACHE_MAX_ENTRIES);
    cache.insert(cache_key, resolved.clone());
    resolved
}

fn resolve_appx_manifest_display_name(pfn: &str, image_name: &str) -> Option<String> {
    let pfn_w = to_wide_null(pfn);
    let mut path_len = 0_u32;
    let rc = unsafe { GetPackagePathByFullName(PCWSTR(pfn_w.as_ptr()), &raw mut path_len, None) };
    if rc != ERROR_INSUFFICIENT_BUFFER || !(2..=2048).contains(&path_len) {
        return None;
    }
    let mut path_buf = vec![0_u16; path_len as usize];
    if unsafe {
        GetPackagePathByFullName(
            PCWSTR(pfn_w.as_ptr()),
            &raw mut path_len,
            Some(PWSTR(path_buf.as_mut_ptr())),
        )
    } != ERROR_SUCCESS
    {
        return None;
    }
    let pkg_dir = utf16_slice_to_string(&path_buf);
    let manifest_path = Path::new(&pkg_dir).join("AppxManifest.xml");
    let xml = std::fs::read_to_string(manifest_path).ok()?;

    // Match ONLY the <Application Executable="...image_name"> block so framework/CBS sub-processes
    // (e.g. msedgewebview2.exe, SearchHost.exe) never inherit "DesktopPackageMetadata" or another app's title.
    let raw_name = extract_appx_app_display_name(&xml, image_name)?;
    let trimmed = raw_name.trim();
    if trimmed.is_empty()
        || trimmed.eq_ignore_ascii_case("DesktopPackageMetadata")
        || trimmed.eq_ignore_ascii_case("PackageMetadata")
    {
        return None;
    }
    let resolved = if trimmed.starts_with("ms-resource:") {
        let indirect = format!("@{{{pfn}?{trimmed}}}");
        load_indirect_string(&indirect).or_else(|| {
            let suffix = trimmed.trim_start_matches("ms-resource:");
            if !suffix.starts_with("//") {
                let alt = format!(
                    "@{{{pfn}?ms-resource:///Resources/{}}}",
                    suffix.trim_start_matches('/')
                );
                load_indirect_string(&alt)
            } else {
                None
            }
        })
    } else {
        Some(trimmed.to_string())
    };
    resolved.filter(|s| {
        let t = s.trim();
        !t.is_empty()
            && !t.eq_ignore_ascii_case("DesktopPackageMetadata")
            && !t.eq_ignore_ascii_case("PackageMetadata")
    })
}

fn extract_appx_app_display_name(xml: &str, image_name: &str) -> Option<String> {
    let target_lower = image_name.to_ascii_lowercase();
    let mut pos = 0;
    while let Some(idx) = xml[pos..].find("<Application") {
        let app_start = pos + idx;
        let after_name = xml
            .as_bytes()
            .get(app_start + "<Application".len())
            .copied();
        if !matches!(after_name, Some(b' ' | b'\t' | b'\r' | b'\n' | b'/' | b'>')) {
            pos = app_start + "<Application".len();
            continue;
        }
        let open_end = xml[app_start..].find('>')? + app_start;
        let open_tag = &xml[app_start..open_end];
        let self_closing = open_tag.trim_end().ends_with('/');
        let block_end = if self_closing {
            open_end + 1
        } else {
            xml[open_end..]
                .find("</Application>")
                .map_or(xml.len(), |i| open_end + i)
        };

        if let Some(exec_val) = extract_attr_value(open_tag, "Executable") {
            let exec_file = exec_val
                .rsplit(['\\', '/'])
                .next()
                .unwrap_or(&exec_val)
                .to_ascii_lowercase();
            if exec_file == target_lower {
                let block = &xml[open_end..block_end];
                if let Some(ve_name) = extract_xml_attr(block, "VisualElements", "DisplayName") {
                    return Some(ve_name);
                }
            }
        }
        pos = block_end;
    }
    None
}

fn extract_attr_value(tag: &str, attr_name: &str) -> Option<String> {
    let needle = format!("{attr_name}=\"");
    let mut search = 0;
    while let Some(rel) = tag[search..].find(&needle) {
        let a_idx = search + rel;
        let valid_boundary = a_idx == 0
            || matches!(
                tag.as_bytes()[a_idx - 1],
                b' ' | b'\t' | b'\r' | b'\n' | b'<'
            );
        if valid_boundary {
            let val_start = a_idx + needle.len();
            let v_end = tag[val_start..].find('"')?;
            return Some(tag[val_start..val_start + v_end].to_string());
        }
        search = a_idx + needle.len();
    }
    None
}

fn extract_xml_attr(xml: &str, element_suffix: &str, attr_name: &str) -> Option<String> {
    let mut pos = 0;
    while let Some(idx) = xml[pos..].find(element_suffix) {
        let tag_start = pos + idx;
        let tag_end = xml[tag_start..].find('>')? + tag_start;
        let tag = &xml[tag_start..tag_end];
        if let Some(val) = extract_attr_value(tag, attr_name) {
            return Some(val);
        }
        pos = tag_end + 1;
    }
    None
}

pub(super) fn lookup_pe_version_info(
    cache: &mut HashMap<String, PeVersionInfo>,
    exe_path: &str,
) -> PeVersionInfo {
    let key = exe_path.to_ascii_lowercase();
    if let Some(cached) = cache.get(&key) {
        return cached.clone();
    }
    let info = query_pe_version_info(exe_path);
    trim_cache_quarter(cache, PE_VERSION_CACHE_MAX_ENTRIES);
    cache.insert(key, info.clone());
    info
}

fn query_pe_version_info(exe_path: &str) -> PeVersionInfo {
    let wide_path = to_wide_null(exe_path);
    let flags = FILE_VER_GET_LOCALISED | FILE_VER_GET_NEUTRAL;
    let mut handle = 0_u32;
    // SAFETY: GetFileVersionInfoSizeExW loads MUI-localized version resource size when available.
    let size =
        unsafe { GetFileVersionInfoSizeExW(flags, PCWSTR(wide_path.as_ptr()), &raw mut handle) };
    if size == 0 {
        return PeVersionInfo::default();
    }

    let mut data = vec![0_u8; size as usize];
    // SAFETY: `data` has capacity `size` bytes.
    if unsafe {
        GetFileVersionInfoExW(
            flags,
            PCWSTR(wide_path.as_ptr()),
            None,
            size,
            data.as_mut_ptr().cast(),
        )
    }
    .is_err()
    {
        return PeVersionInfo::default();
    }

    let user_lang = unsafe { GetUserDefaultUILanguage() };
    let mut raw_lang_cps: Vec<(u16, u16)> = Vec::new();
    let trans_key = to_wide_null(r"\VarFileInfo\Translation");
    let mut trans_ptr: *mut core::ffi::c_void = std::ptr::null_mut();
    let mut trans_len = 0_u32;
    // SAFETY: VerQueryValueW returns a pointer into `data`.
    if unsafe {
        VerQueryValueW(
            data.as_ptr().cast(),
            PCWSTR(trans_key.as_ptr()),
            &raw mut trans_ptr,
            &raw mut trans_len,
        )
    }
    .as_bool()
        && !trans_ptr.is_null()
        && trans_len >= 4
    {
        // SAFETY: read bytes to avoid any alignment assumptions on version resource sub-blocks.
        let bytes =
            unsafe { std::slice::from_raw_parts(trans_ptr.cast::<u8>(), trans_len as usize) };
        for chunk in bytes.as_chunks::<4>().0 {
            let lang = u16::from_ne_bytes([chunk[0], chunk[1]]);
            let cp = u16::from_ne_bytes([chunk[2], chunk[3]]);
            if !raw_lang_cps.contains(&(lang, cp)) {
                raw_lang_cps.push((lang, cp));
            }
        }
    }

    // Prioritize active user UI language (e.g. 0x0804 zh-CN), then primary language, then neutral/en-US.
    let mut lang_cps: Vec<(u16, u16)> = Vec::with_capacity(raw_lang_cps.len() + 4);
    lang_cps.push((user_lang, 0x04B0));
    raw_lang_cps.sort_by_key(|&(lang, _)| {
        if lang == user_lang {
            0_u8
        } else if (lang & 0x03FF) == (user_lang & 0x03FF) {
            1_u8
        } else if lang == 0x0000 {
            2_u8
        } else if lang == 0x0409 {
            3_u8
        } else {
            4_u8
        }
    });
    for pair in raw_lang_cps {
        if !lang_cps.contains(&pair) {
            lang_cps.push(pair);
        }
    }
    for fallback in [(0x0409_u16, 0x04B0_u16), (0x0409_u16, 0x04E4_u16)] {
        if !lang_cps.contains(&fallback) {
            lang_cps.push(fallback);
        }
    }

    PeVersionInfo {
        file_description: ver_query_string(&data, &lang_cps, "FileDescription"),
        company_name: ver_query_string(&data, &lang_cps, "CompanyName"),
    }
}

fn ver_query_string(data: &[u8], lang_cps: &[(u16, u16)], field: &str) -> Option<String> {
    for &(lang, cp) in lang_cps {
        let subblock = to_wide_null(&format!(r"\StringFileInfo\{lang:04x}{cp:04x}\{field}"));
        let mut ptr: *mut core::ffi::c_void = std::ptr::null_mut();
        let mut len_chars = 0_u32;
        // SAFETY: VerQueryValueW returns pointer into `data` and length in UTF-16 code units.
        if unsafe {
            VerQueryValueW(
                data.as_ptr().cast(),
                PCWSTR(subblock.as_ptr()),
                &raw mut ptr,
                &raw mut len_chars,
            )
        }
        .as_bool()
            && !ptr.is_null()
            && len_chars > 0
        {
            let byte_len = (len_chars as usize).saturating_mul(2);
            // SAFETY: VerQueryValueW guarantees `len_chars` UTF-16 code units are readable.
            let bytes = unsafe { std::slice::from_raw_parts(ptr.cast::<u8>(), byte_len) };
            let words: Vec<u16> = bytes
                .as_chunks::<2>()
                .0
                .iter()
                .map(|c| u16::from_ne_bytes(*c))
                .take_while(|&w| w != 0)
                .collect();
            let s = OsString::from_wide(&words)
                .to_string_lossy()
                .trim()
                .to_string();
            if !s.is_empty() {
                return Some(s);
            }
        }
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn trims_cache_quarter_when_exceeding_cap() {
        let mut map: HashMap<String, u32> = (0..12).map(|i| (format!("k{i}"), i)).collect();
        trim_cache_quarter(&mut map, 13);
        assert_eq!(map.len(), 12);
        trim_cache_quarter(&mut map, 12);
        assert_eq!(map.len(), 9);
    }

    #[test]
    fn extracts_appx_display_name_with_self_closing_and_attribute_boundaries() {
        let xml = r#"
<Package>
  <Applications>
    <Application Id="First" Executable="First.exe"/>
    <Application Id="Second" Executable="Sub\Target.exe">
      <uap:VisualElements MyDisplayName="Wrong" DisplayName="Windows Terminal" />
    </Application>
  </Applications>
</Package>
"#;
        // Self-closing first Application must NOT bleed into second Application's VisualElements.
        assert_eq!(extract_appx_app_display_name(xml, "First.exe"), None);
        assert_eq!(
            extract_appx_app_display_name(xml, "target.exe").as_deref(),
            Some("Windows Terminal")
        );
    }

    #[test]
    fn extracts_memory_compression_bytes_preferring_private_over_working_set() {
        let make_rec = |name: &str, priv_ws: u64, ws: u64| NtProcessRecord {
            pid: 42,
            parent_pid: Some(4),
            image_name: name.to_string(),
            session_id: 0,
            thread_count: 1,
            handle_count: 1,
            base_priority: 8,
            is_suspended: false,
            start_time_ns: 1,
            working_set_bytes: ws,
            private_working_set_bytes: priv_ws,
            virtual_bytes: 0,
            total_cpu_100ns: 0,
            read_transfer_bytes: 0,
            write_transfer_bytes: 0,
        };

        let p_priv = make_rec("Memory Compression", 512 * 1024 * 1024, 256 * 1024 * 1024);
        assert_eq!(
            extract_memory_compression_bytes(&[p_priv]),
            Some(512 * 1024 * 1024)
        );

        let p_ws = make_rec("memory compression", 0, 128 * 1024 * 1024);
        assert_eq!(
            extract_memory_compression_bytes(&[p_ws]),
            Some(128 * 1024 * 1024)
        );
    }
}
