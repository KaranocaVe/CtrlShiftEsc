use std::collections::{BTreeMap, HashMap, HashSet};
use std::ffi::OsString;
use std::mem::size_of;
use std::os::windows::ffi::OsStringExt as _;
use std::time::{Duration, Instant};

use ctrlshiftesc_core::{
    MetricValue, ProcessSnapshot, ProcessTier, ServiceInfo, StartupAppInfo, UserSessionInfo,
};
use windows::Win32::Foundation::{ERROR_MORE_DATA, ERROR_SUCCESS, GetLastError, HWND, LPARAM};
use windows::Win32::Graphics::Dwm::{DWMWA_CLOAKED, DwmGetWindowAttribute};
use windows::Win32::Security::GetLengthSid;
use windows::Win32::System::Registry::{
    HKEY, HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_READ, RegCloseKey, RegEnumValueW,
    RegOpenKeyExW,
};
use windows::Win32::System::RemoteDesktop::{
    WTS_CONNECTSTATE_CLASS, WTS_CURRENT_SERVER_HANDLE, WTS_INFO_CLASS, WTS_PROCESS_INFOW,
    WTS_SESSION_INFOW, WTSActive, WTSConnectQuery, WTSConnected, WTSDisconnected, WTSDomainName,
    WTSDown, WTSEnumerateProcessesW, WTSEnumerateSessionsW, WTSFreeMemory, WTSIdle, WTSInit,
    WTSListen, WTSQuerySessionInformationW, WTSReset, WTSShadow, WTSUserName,
};
use windows::Win32::System::Services::{
    CloseServiceHandle, ENUM_SERVICE_STATUS_PROCESSW, ENUM_SERVICE_TYPE, EnumServicesStatusExW,
    OpenSCManagerW, OpenServiceW, QUERY_SERVICE_CONFIGW, QueryServiceConfig2W, QueryServiceConfigW,
    SC_ENUM_PROCESS_INFO, SC_HANDLE, SC_MANAGER_CONNECT, SC_MANAGER_ENUMERATE_SERVICE,
    SERVICE_CONFIG_DESCRIPTION, SERVICE_DESCRIPTIONW, SERVICE_PAUSED, SERVICE_QUERY_CONFIG,
    SERVICE_RUNNING, SERVICE_START_PENDING, SERVICE_STATE_ALL, SERVICE_STOP_PENDING, SERVICE_WIN32,
};
use windows::Win32::UI::WindowsAndMessaging::{
    EnumChildWindows, EnumWindows, GW_OWNER, GWL_EXSTYLE, GetClassNameW, GetWindow,
    GetWindowLongPtrW, GetWindowTextLengthW, GetWindowThreadProcessId, IsWindowVisible,
    WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW,
};
use windows::core::{BOOL, PCWSTR, PWSTR};

use super::nt_process::{
    PeVersionInfo, SID_CACHE_MAX_ENTRIES, lookup_account_sid_name, lookup_pe_version_info,
    trim_cache_quarter,
};
use super::win_util::{
    expand_windows_env_vars, extract_executable_path, pwstr_to_string, to_wide_null,
};

const SERVICE_CONFIG_TTL: Duration = Duration::from_secs(30);

#[derive(Debug, Clone)]
pub(super) struct CachedServiceConfig {
    startup_type: String,
    group: Option<String>,
    desc_fallback: Option<String>,
    cached_at: Instant,
}

#[derive(Default)]
pub(super) struct VisibleWindowPids {
    pub(super) titled: HashSet<u32>,
    pub(super) explorer_folders: HashSet<u32>,
    pub(super) uwp_hosted: HashSet<u32>,
}

pub(super) fn enumerate_visible_window_pids() -> VisibleWindowPids {
    unsafe extern "system" fn enum_child_uwp(hwnd: HWND, lparam: LPARAM) -> BOOL {
        let state = unsafe { &mut *(lparam.0 as *mut VisibleWindowPids) };
        let mut class_buf = [0_u16; 64];
        let clen = unsafe { GetClassNameW(hwnd, &mut class_buf) };
        if clen > 0 {
            let cls = OsString::from_wide(&class_buf[..clen as usize])
                .to_string_lossy()
                .into_owned();
            if cls == "Windows.UI.Core.CoreWindow" {
                let mut child_pid = 0_u32;
                unsafe {
                    let _ = GetWindowThreadProcessId(hwnd, Some(&raw mut child_pid));
                }
                if child_pid != 0 {
                    state.uwp_hosted.insert(child_pid);
                }
            }
        }
        BOOL(1)
    }

    unsafe extern "system" fn enum_proc(hwnd: HWND, lparam: LPARAM) -> BOOL {
        let state = unsafe { &mut *(lparam.0 as *mut VisibleWindowPids) };
        if !unsafe { IsWindowVisible(hwnd).as_bool() } {
            return BOOL(1);
        }

        // Ignore owned popup/helper windows.
        if unsafe { GetWindow(hwnd, GW_OWNER) }.is_ok_and(|owner| !owner.0.is_null()) {
            return BOOL(1);
        }

        let ex_style = unsafe { GetWindowLongPtrW(hwnd, GWL_EXSTYLE) } as u32;
        if (ex_style & (WS_EX_TOOLWINDOW.0 | WS_EX_NOACTIVATE.0)) != 0 {
            return BOOL(1);
        }

        let mut cloaked = 0_u32;
        let cloak_ok = unsafe {
            DwmGetWindowAttribute(
                hwnd,
                DWMWA_CLOAKED,
                (&raw mut cloaked).cast(),
                u32::try_from(size_of::<u32>()).unwrap_or(4),
            )
        }
        .is_ok();
        if cloak_ok && cloaked != 0 {
            return BOOL(1);
        }

        let mut class_buf = [0_u16; 64];
        let clen = unsafe { GetClassNameW(hwnd, &mut class_buf) };
        let class_name = if clen > 0 {
            OsString::from_wide(&class_buf[..clen as usize])
                .to_string_lossy()
                .into_owned()
        } else {
            String::new()
        };

        let mut pid = 0_u32;
        unsafe {
            let _ = GetWindowThreadProcessId(hwnd, Some(&raw mut pid));
        }
        if pid == 0 {
            return BOOL(1);
        }

        if class_name == "CabinetWClass" || class_name == "ExploreWClass" {
            state.explorer_folders.insert(pid);
            return BOOL(1);
        }
        if class_name == "Progman" || class_name == "WorkerW" || class_name == "Shell_TrayWnd" {
            return BOOL(1);
        }
        if class_name == "ApplicationFrameWindow" {
            unsafe {
                let _ = EnumChildWindows(Some(hwnd), Some(enum_child_uwp), lparam);
            }
        }

        let title_len = unsafe { GetWindowTextLengthW(hwnd) };
        if title_len > 0 {
            state.titled.insert(pid);
        }
        BOOL(1)
    }

    let mut pids = VisibleWindowPids::default();
    // SAFETY: `pids` pointer lives for the entire synchronous EnumWindows call.
    unsafe {
        let _ = EnumWindows(Some(enum_proc), LPARAM((&raw mut pids) as isize));
    }
    pids
}

fn is_windows_system_binary(name: &str) -> bool {
    const SYSTEM_BINARIES: &[&str] = &[
        "csrss.exe",
        "dwm.exe",
        "winlogon.exe",
        "sihost.exe",
        "ctfmon.exe",
        "conhost.exe",
        "taskhostw.exe",
        "svchost.exe",
        "RuntimeBroker.exe",
        "dllhost.exe",
        "fontdrvhost.exe",
        "smss.exe",
        "wininit.exe",
        "services.exe",
        "lsass.exe",
        "spoolsv.exe",
        "WUDFHost.exe",
        "audiodg.exe",
        "dasHost.exe",
        "WmiPrvSE.exe",
        "SearchIndexer.exe",
        "Registry",
        "Memory Compression",
        "Secure System",
        "System",
        "System Idle Process",
    ];
    SYSTEM_BINARIES
        .iter()
        .any(|bin| name.eq_ignore_ascii_case(bin))
}

pub(super) fn classify_windows_process_tier(
    pid: u32,
    name: &str,
    _exe_path: Option<&str>,
    visible_windows: &VisibleWindowPids,
) -> ProcessTier {
    if pid <= 4 || is_windows_system_binary(name) {
        return ProcessTier::System;
    }

    if name.eq_ignore_ascii_case("explorer.exe") {
        // Put explorer.exe under Apps when any File Explorer folder window is open (matching Win11),
        // otherwise under Windows processes.
        return if !visible_windows.explorer_folders.is_empty() {
            ProcessTier::App
        } else {
            ProcessTier::System
        };
    }

    if name.eq_ignore_ascii_case("ApplicationFrameHost.exe") {
        // UWP frame host belongs under Background processes in Win11 Task Manager;
        // actual hosted UWP apps are already promoted via `visible_windows.uwp_hosted`.
        return ProcessTier::Background;
    }

    let is_app_window =
        visible_windows.titled.contains(&pid) || visible_windows.uwp_hosted.contains(&pid);
    if is_app_window {
        ProcessTier::App
    } else {
        ProcessTier::Background
    }
}

pub(super) fn collect_windows_startup_apps(
    is_elevated: bool,
    pe_version_cache: &mut HashMap<String, PeVersionInfo>,
) -> Vec<StartupAppInfo> {
    let mut apps = Vec::new();
    let reg_targets = [
        (HKEY_CURRENT_USER, "HKCU", "User Registry Run", true),
        (
            HKEY_LOCAL_MACHINE,
            "HKLM",
            "Machine Registry Run",
            is_elevated,
        ),
    ];

    for (root, prefix, source, can_toggle) in reg_targets {
        let approved = read_startup_approved_map(
            root,
            r"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run",
        );
        let run_path = to_wide_null(r"Software\Microsoft\Windows\CurrentVersion\Run");
        let mut hkey = HKEY::default();
        // SAFETY: read-only registry enumeration.
        if unsafe {
            RegOpenKeyExW(
                root,
                PCWSTR(run_path.as_ptr()),
                None,
                KEY_READ,
                &raw mut hkey,
            )
        } != ERROR_SUCCESS
        {
            continue;
        }

        let mut idx = 0_u32;
        loop {
            let mut name_buf = vec![0_u16; 512];
            let mut name_len = u32::try_from(name_buf.len()).unwrap_or(512);
            let mut data_buf = vec![0_u8; 2048];
            let mut data_len = u32::try_from(data_buf.len()).unwrap_or(2048);
            let mut val_type = 0_u32;
            let rc = unsafe {
                RegEnumValueW(
                    hkey,
                    idx,
                    Some(PWSTR(name_buf.as_mut_ptr())),
                    &raw mut name_len,
                    None,
                    Some(&raw mut val_type),
                    Some(data_buf.as_mut_ptr()),
                    Some(&raw mut data_len),
                )
            };
            if rc != ERROR_SUCCESS {
                break;
            }
            idx += 1;

            let name = OsString::from_wide(&name_buf[..name_len as usize])
                .to_string_lossy()
                .into_owned();
            let u16_words: Vec<u16> = data_buf[..data_len as usize]
                .as_chunks::<2>()
                .0
                .iter()
                .map(|c| u16::from_le_bytes(*c))
                .take_while(|&w| w != 0)
                .collect();
            let cmd = OsString::from_wide(&u16_words)
                .to_string_lossy()
                .into_owned();
            let enabled = approved
                .get(&name.to_ascii_lowercase())
                .copied()
                .unwrap_or(true);
            let publisher = extract_executable_path(&cmd)
                .and_then(|exe| lookup_pe_version_info(pe_version_cache, &exe).company_name)
                .filter(|s| !s.is_empty());

            apps.push(StartupAppInfo {
                id: format!("{prefix}:{name}"),
                name,
                publisher,
                command: cmd,
                source: source.to_string(),
                enabled,
                can_toggle,
                impact: MetricValue::unsupported(),
            });
        }

        unsafe {
            let _ = RegCloseKey(hkey);
        }
    }

    // Scan per-user and common Startup folders merged with StartupApproved\StartupFolder.
    let user_startup_dir =
        expand_windows_env_vars(r"%APPDATA%\Microsoft\Windows\Start Menu\Programs\Startup");
    let common_startup_dir = {
        let expanded =
            expand_windows_env_vars(r"%ProgramData%\Microsoft\Windows\Start Menu\Programs\Startup");
        if expanded.contains('%') {
            r"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Startup".to_string()
        } else {
            expanded
        }
    };

    let folder_targets = [
        (
            HKEY_CURRENT_USER,
            "HKCU_FOLDER",
            "User Startup Folder",
            user_startup_dir,
            true,
        ),
        (
            HKEY_LOCAL_MACHINE,
            "HKLM_FOLDER",
            "Common Startup Folder",
            common_startup_dir,
            is_elevated,
        ),
    ];

    for (root, prefix, source, dir_path, can_toggle) in folder_targets {
        let Ok(entries) = std::fs::read_dir(&dir_path) else {
            continue;
        };
        let approved = read_startup_approved_map(
            root,
            r"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder",
        );

        for entry in entries.flatten() {
            let path = entry.path();
            if !path.is_file() {
                continue;
            }
            let file_name = entry.file_name().to_string_lossy().into_owned();
            if file_name.eq_ignore_ascii_case("desktop.ini")
                || file_name.to_ascii_lowercase().ends_with(".ini")
            {
                continue;
            }

            let display_name = path
                .file_stem()
                .map(|s| s.to_string_lossy().into_owned())
                .filter(|s| !s.is_empty())
                .unwrap_or_else(|| file_name.clone());
            let full_path = path.to_string_lossy().into_owned();
            let enabled = approved
                .get(&file_name.to_ascii_lowercase())
                .copied()
                .unwrap_or(true);
            let publisher = if file_name.to_ascii_lowercase().ends_with(".exe") {
                lookup_pe_version_info(pe_version_cache, &full_path)
                    .company_name
                    .filter(|s| !s.is_empty())
            } else {
                None
            };

            apps.push(StartupAppInfo {
                id: format!("{prefix}:{file_name}"),
                name: display_name,
                publisher,
                command: full_path,
                source: source.to_string(),
                enabled,
                can_toggle,
                impact: MetricValue::unsupported(),
            });
        }
    }

    apps.sort_by_key(|a| a.name.to_ascii_lowercase());
    apps
}

fn read_startup_approved_map(root: HKEY, subkey_str: &str) -> HashMap<String, bool> {
    let mut map = HashMap::new();
    let subkey = to_wide_null(subkey_str);
    let mut hkey = HKEY::default();
    if unsafe { RegOpenKeyExW(root, PCWSTR(subkey.as_ptr()), None, KEY_READ, &raw mut hkey) }
        != ERROR_SUCCESS
    {
        return map;
    }
    let mut idx = 0_u32;
    loop {
        let mut name_buf = vec![0_u16; 512];
        let mut name_len = u32::try_from(name_buf.len()).unwrap_or(512);
        let mut data_buf = [0_u8; 32];
        let mut data_len = u32::try_from(data_buf.len()).unwrap_or(32);
        let rc = unsafe {
            RegEnumValueW(
                hkey,
                idx,
                Some(PWSTR(name_buf.as_mut_ptr())),
                &raw mut name_len,
                None,
                None,
                Some(data_buf.as_mut_ptr()),
                Some(&raw mut data_len),
            )
        };
        if rc != ERROR_SUCCESS {
            break;
        }
        idx += 1;
        if data_len >= 1 {
            let name = OsString::from_wide(&name_buf[..name_len as usize])
                .to_string_lossy()
                .into_owned();
            // Even low nibble (0x02, 0x06) = enabled; odd (0x03, 0x07) = disabled.
            let enabled = (data_buf[0] & 0x01) == 0;
            map.insert(name.to_ascii_lowercase(), enabled);
        }
    }
    unsafe {
        let _ = RegCloseKey(hkey);
    }
    map
}

pub(super) fn query_wts_process_users(
    sid_cache: &mut HashMap<Vec<u8>, String>,
) -> HashMap<u32, String> {
    let mut out = HashMap::new();
    let mut ptr: *mut WTS_PROCESS_INFOW = std::ptr::null_mut();
    let mut count = 0_u32;
    if unsafe {
        WTSEnumerateProcessesW(
            Some(WTS_CURRENT_SERVER_HANDLE),
            0,
            1,
            &raw mut ptr,
            &raw mut count,
        )
    }
    .is_err()
        || ptr.is_null()
    {
        return out;
    }

    let entries = unsafe { std::slice::from_raw_parts(ptr, count as usize) };
    for entry in entries {
        let sid = entry.pUserSid;
        if sid.0.is_null() {
            continue;
        }
        let sid_len = unsafe { GetLengthSid(sid) } as usize;
        if sid_len == 0 || sid_len > 128 {
            continue;
        }
        let key = unsafe { std::slice::from_raw_parts(sid.0.cast::<u8>(), sid_len) }.to_vec();
        if let Some(cached) = sid_cache.get(&key) {
            out.insert(entry.ProcessId, cached.clone());
        } else if let Some(resolved) = lookup_account_sid_name(sid) {
            trim_cache_quarter(sid_cache, SID_CACHE_MAX_ENTRIES);
            sid_cache.insert(key, resolved.clone());
            out.insert(entry.ProcessId, resolved);
        }
    }

    unsafe {
        WTSFreeMemory(ptr.cast());
    }
    out
}

pub(super) fn collect_wts_sessions(processes: &[ProcessSnapshot]) -> Vec<UserSessionInfo> {
    struct Agg {
        count: u32,
        cpu: f64,
        mem: u64,
        disk: f64,
        has_disk: bool,
    }
    let mut per_sid: HashMap<String, Agg> = HashMap::new();
    for p in processes {
        let Some(sid) = p.session_id.as_ref() else {
            continue;
        };
        // Exclude system/DWM/UMFD accounts from interactive user session rollups (matching Win11 Users tab).
        if let Some(ref usr) = p.user {
            let bare = usr.rsplit('\\').next().unwrap_or(usr);
            let upper = bare.to_ascii_uppercase();
            if upper == "SYSTEM"
                || upper == "LOCAL SERVICE"
                || upper == "NETWORK SERVICE"
                || upper.starts_with("DWM-")
                || upper.starts_with("UMFD-")
            {
                continue;
            }
        }
        let e = per_sid.entry(sid.clone()).or_insert(Agg {
            count: 0,
            cpu: 0.0,
            mem: 0,
            disk: 0.0,
            has_disk: false,
        });
        e.count = e.count.saturating_add(1);
        if let Some(c) = p.cpu_pct.copied_value() {
            e.cpu += c;
        }
        if let Some(m) = p.memory_working_bytes.copied_value() {
            e.mem = e.mem.saturating_add(m);
        }
        if let Some(r) = p.disk_read_bytes_per_sec.copied_value() {
            e.disk += r;
            e.has_disk = true;
        }
        if let Some(w) = p.disk_write_bytes_per_sec.copied_value() {
            e.disk += w;
            e.has_disk = true;
        }
    }

    let mut sessions = Vec::new();
    let mut p_info: *mut WTS_SESSION_INFOW = std::ptr::null_mut();
    let mut count = 0_u32;
    // SAFETY: WTSEnumerateSessionsW allocates session array freed via WTSFreeMemory.
    if unsafe {
        WTSEnumerateSessionsW(
            Some(WTS_CURRENT_SERVER_HANDLE),
            0,
            1,
            &raw mut p_info,
            &raw mut count,
        )
    }
    .is_err()
        || p_info.is_null()
    {
        return sessions;
    }

    let slice = unsafe { std::slice::from_raw_parts(p_info, count as usize) };
    for s in slice {
        let username = wts_query_string(s.SessionId, WTSUserName).unwrap_or_default();
        if username.is_empty() {
            continue;
        }
        let domain = wts_query_string(s.SessionId, WTSDomainName).filter(|d| !d.is_empty());
        let station = unsafe { pwstr_to_string(s.pWinStationName) };
        let sid_str = s.SessionId.to_string();
        let agg = per_sid.get(&sid_str);

        sessions.push(UserSessionInfo {
            session_id: sid_str,
            username,
            domain_or_host: domain,
            uid: None,
            tty_or_station: (!station.is_empty()).then_some(station),
            status: format_wts_state(s.State),
            process_count: agg.map_or(0, |a| a.count),
            cpu_pct: MetricValue::available(agg.map_or(0.0, |a| a.cpu.clamp(0.0, 100.0))),
            memory_bytes: MetricValue::available(agg.map_or(0, |a| a.mem)),
            disk_bytes_per_sec: match agg {
                Some(a) if a.has_disk => MetricValue::available(a.disk),
                _ => MetricValue::temporarily_unavailable(),
            },
            network_bytes_per_sec: MetricValue::unsupported(),
        });
    }

    unsafe {
        WTSFreeMemory(p_info.cast());
    }
    sessions
}

fn wts_query_string(session_id: u32, class: WTS_INFO_CLASS) -> Option<String> {
    let mut buf = PWSTR::null();
    let mut bytes = 0_u32;
    unsafe {
        WTSQuerySessionInformationW(
            Some(WTS_CURRENT_SERVER_HANDLE),
            session_id,
            class,
            &raw mut buf,
            &raw mut bytes,
        )
        .ok()?;
        let s = pwstr_to_string(buf);
        WTSFreeMemory(buf.0.cast());
        Some(s)
    }
}

fn format_wts_state(state: WTS_CONNECTSTATE_CLASS) -> String {
    match state {
        s if s == WTSActive => "Active".to_string(),
        s if s == WTSConnected => "Connected".to_string(),
        s if s == WTSConnectQuery => "Connecting".to_string(),
        s if s == WTSShadow => "Shadow".to_string(),
        s if s == WTSDisconnected => "Disconnected".to_string(),
        s if s == WTSIdle => "Idle".to_string(),
        s if s == WTSListen => "Listening".to_string(),
        s if s == WTSReset => "Reset".to_string(),
        s if s == WTSDown => "Down".to_string(),
        s if s == WTSInit => "Initializing".to_string(),
        other => format!("State({})", other.0),
    }
}

/// Enumerates SCM services and caches static per-service config (`QueryServiceConfigW` /
/// `QueryServiceConfig2W`) for 30s to eliminate ~1,500 SCM RPCs on every polling tick.
pub(super) fn collect_scm_services(
    config_cache: &mut HashMap<String, CachedServiceConfig>,
) -> Vec<ServiceInfo> {
    let mut out = Vec::new();
    let mut seen_keys = HashSet::new();

    // SAFETY: OpenSCManagerW + EnumServicesStatusExW read-only enumeration.
    unsafe {
        let Ok(scm) = OpenSCManagerW(
            PCWSTR::null(),
            PCWSTR::null(),
            SC_MANAGER_CONNECT | SC_MANAGER_ENUMERATE_SERVICE,
        ) else {
            return out;
        };

        // Include SERVICE_USER_SERVICE (0x40) alongside SERVICE_WIN32 (0x30) for Win10/11 per-user services.
        let svc_types = ENUM_SERVICE_TYPE(SERVICE_WIN32.0 | 0x40);
        let mut bytes_needed = 0_u32;
        let mut services_returned = 0_u32;
        let mut resume_handle = 0_u32;
        let _ = EnumServicesStatusExW(
            scm,
            SC_ENUM_PROCESS_INFO,
            svc_types,
            SERVICE_STATE_ALL,
            None,
            &raw mut bytes_needed,
            &raw mut services_returned,
            Some(&raw mut resume_handle),
            PCWSTR::null(),
        );

        let mut by_name: BTreeMap<String, ServiceInfo> = BTreeMap::new();
        let mut buf_size = (bytes_needed as usize).max(64 * 1024);
        resume_handle = 0;
        let now = Instant::now();

        for _ in 0..8 {
            let word_count = buf_size.div_ceil(size_of::<u64>());
            let mut aligned_buf = vec![0_u64; word_count];
            let byte_len = aligned_buf.len() * size_of::<u64>();
            let byte_slice =
                std::slice::from_raw_parts_mut(aligned_buf.as_mut_ptr().cast::<u8>(), byte_len);
            bytes_needed = 0;
            services_returned = 0;
            let enum_res = EnumServicesStatusExW(
                scm,
                SC_ENUM_PROCESS_INFO,
                svc_types,
                SERVICE_STATE_ALL,
                Some(byte_slice),
                &raw mut bytes_needed,
                &raw mut services_returned,
                Some(&raw mut resume_handle),
                PCWSTR::null(),
            );
            let more_data = enum_res.is_err() && GetLastError() == ERROR_MORE_DATA;
            if enum_res.is_ok() || more_data {
                let entries = std::slice::from_raw_parts(
                    aligned_buf.as_ptr().cast::<ENUM_SERVICE_STATUS_PROCESSW>(),
                    services_returned as usize,
                );
                for e in entries {
                    // Skip non-instanced per-user service templates (SERVICE_USER_SERVICE 0x40 without
                    // SERVICE_USERSERVICE_INSTANCE 0x80) to match native Win11 Task Manager's Services tab.
                    let st_bits = e.ServiceStatusProcess.dwServiceType.0;
                    if (st_bits & 0x40) != 0 && (st_bits & 0x80) == 0 {
                        continue;
                    }
                    let name = pwstr_to_string(e.lpServiceName);
                    let display = pwstr_to_string(e.lpDisplayName);
                    let state = e.ServiceStatusProcess.dwCurrentState;
                    let running = state == SERVICE_RUNNING;
                    let status_label = if state == SERVICE_RUNNING {
                        "Running"
                    } else if state == SERVICE_PAUSED {
                        "Paused"
                    } else if state == SERVICE_START_PENDING || state == SERVICE_STOP_PENDING {
                        "Pending"
                    } else {
                        "Stopped"
                    };
                    let pid = (e.ServiceStatusProcess.dwProcessId > 0)
                        .then_some(e.ServiceStatusProcess.dwProcessId);

                    let cache_key = name.to_ascii_lowercase();
                    seen_keys.insert(cache_key.clone());
                    let cached_cfg = config_cache
                        .get(&cache_key)
                        .filter(|c| now.duration_since(c.cached_at) < SERVICE_CONFIG_TTL);
                    let (startup_type, group, desc_fallback) = if let Some(c) = cached_cfg {
                        (
                            c.startup_type.clone(),
                            c.group.clone(),
                            c.desc_fallback.clone(),
                        )
                    } else {
                        let (st, grp, desc_fb) = query_service_config(scm, &name)
                            .unwrap_or_else(|| ("Unknown".to_string(), None, None));
                        config_cache.insert(
                            cache_key,
                            CachedServiceConfig {
                                startup_type: st.clone(),
                                group: grp.clone(),
                                desc_fallback: desc_fb.clone(),
                                cached_at: now,
                            },
                        );
                        (st, grp, desc_fb)
                    };

                    let disabled = startup_type.eq_ignore_ascii_case("Disabled");
                    let desc = if !display.is_empty() {
                        Some(display.clone())
                    } else {
                        desc_fallback
                    };

                    by_name.insert(
                        name.clone(),
                        ServiceInfo {
                            name,
                            display_name: display,
                            description: desc,
                            pid,
                            status: status_label.to_string(),
                            startup_type,
                            domain: "SCM".to_string(),
                            is_read_only: false,
                            can_start: !running && !disabled,
                            can_stop: running,
                            can_restart: running,
                            group,
                        },
                    );
                }
                if !more_data {
                    break;
                }
                if bytes_needed > 0 {
                    buf_size = (bytes_needed as usize).max(buf_size);
                }
            } else {
                break;
            }
        }
        out.extend(by_name.into_values());

        let _ = CloseServiceHandle(scm);
    }

    config_cache.retain(|k, _| seen_keys.contains(k));
    out
}

unsafe fn query_service_config(
    scm: SC_HANDLE,
    name: &str,
) -> Option<(String, Option<String>, Option<String>)> {
    let wide = to_wide_null(name);
    let svc = unsafe { OpenServiceW(scm, PCWSTR(wide.as_ptr()), SERVICE_QUERY_CONFIG) }.ok()?;
    let mut needed = 0_u32;
    let _ = unsafe { QueryServiceConfigW(svc, None, 0, &raw mut needed) };
    let res = if needed > 0 {
        let mut buf = vec![0_u8; needed as usize];
        if unsafe {
            QueryServiceConfigW(
                svc,
                Some(buf.as_mut_ptr().cast::<QUERY_SERVICE_CONFIGW>()),
                needed,
                &raw mut needed,
            )
        }
        .is_ok()
        {
            let cfg = unsafe { &*buf.as_ptr().cast::<QUERY_SERVICE_CONFIGW>() };
            let start_type = match cfg.dwStartType.0 {
                0 => "Boot".to_string(),
                1 => "System".to_string(),
                2 => "Automatic".to_string(),
                3 => "Manual".to_string(),
                4 => "Disabled".to_string(),
                other => format!("Type({other})"),
            };
            let bin_path = unsafe { pwstr_to_string(cfg.lpBinaryPathName) };
            let group = parse_svchost_group(&bin_path);
            let mut desc_fallback: Option<String> = None;
            let mut desc_needed = 0_u32;
            let _ = unsafe {
                QueryServiceConfig2W(svc, SERVICE_CONFIG_DESCRIPTION, None, &raw mut desc_needed)
            };
            if desc_needed >= size_of::<SERVICE_DESCRIPTIONW>() as u32 && desc_needed <= 16384 {
                let mut dbuf = vec![0_u8; desc_needed as usize];
                if unsafe {
                    QueryServiceConfig2W(
                        svc,
                        SERVICE_CONFIG_DESCRIPTION,
                        Some(&mut dbuf),
                        &raw mut desc_needed,
                    )
                }
                .is_ok()
                {
                    let sd = unsafe { &*dbuf.as_ptr().cast::<SERVICE_DESCRIPTIONW>() };
                    let s = unsafe { pwstr_to_string(sd.lpDescription) };
                    if !s.is_empty() {
                        desc_fallback = Some(s);
                    }
                }
            }
            Some((start_type, group, desc_fallback))
        } else {
            None
        }
    } else {
        None
    };
    unsafe {
        let _ = CloseServiceHandle(svc);
    }
    res
}

fn parse_svchost_group(binary_path: &str) -> Option<String> {
    let lower = binary_path.to_ascii_lowercase();
    let idx = lower.find("svchost.exe")?;
    let after_exe = &binary_path[idx + "svchost.exe".len()..];

    let mut tokens = after_exe.split_whitespace();
    while let Some(tok) = tokens.next() {
        let cleaned = tok.trim_matches('"');
        if cleaned.eq_ignore_ascii_case("-k") || cleaned.eq_ignore_ascii_case("/k") {
            let group = tokens.next()?.trim_matches('"').trim();
            if !group.is_empty() {
                return Some(group.to_string());
            }
        }
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn classifies_windows_process_tiers_and_svchost_groups() {
        assert!(is_windows_system_binary("svchost.exe"));
        assert!(is_windows_system_binary("DWm.EXE"));
        assert!(!is_windows_system_binary("notepad.exe"));

        let empty = VisibleWindowPids::default();
        let mut with_titled = VisibleWindowPids::default();
        with_titled.titled.insert(1200);
        with_titled.titled.insert(1300);

        let mut with_explorer_folder = VisibleWindowPids::default();
        with_explorer_folder.titled.insert(1200);
        with_explorer_folder.explorer_folders.insert(1200);

        let mut with_uwp = VisibleWindowPids::default();
        with_uwp.uwp_hosted.insert(1400);

        assert_eq!(
            classify_windows_process_tier(4, "System", None, &empty),
            ProcessTier::System
        );
        assert_eq!(
            classify_windows_process_tier(1200, "explorer.exe", None, &with_titled),
            ProcessTier::System
        );
        assert_eq!(
            classify_windows_process_tier(1200, "explorer.exe", None, &with_explorer_folder),
            ProcessTier::App
        );
        assert_eq!(
            classify_windows_process_tier(1300, "ApplicationFrameHost.exe", None, &with_titled),
            ProcessTier::Background
        );
        assert_eq!(
            classify_windows_process_tier(1400, "CalculatorApp.exe", None, &with_uwp),
            ProcessTier::App
        );

        assert_eq!(
            parse_svchost_group(r"C:\WINDOWS\system32\svchost.exe -k netsvcs -p").as_deref(),
            Some("netsvcs")
        );
        assert_eq!(
            parse_svchost_group(r#""C:\Windows\System32\svchost.exe" /k "LocalService""#)
                .as_deref(),
            Some("LocalService")
        );
        assert_eq!(parse_svchost_group(r"C:\Windows\notepad.exe"), None);
    }
}
