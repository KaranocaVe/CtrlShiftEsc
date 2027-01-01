use std::mem::size_of;

use ctrlshiftesc_core::{
    CoreError, PriorityLevel, PrivilegeLevel, ProcessAction, ProcessIdentity, ServiceAction,
    StartupAction,
};
use windows::Win32::Foundation::{CloseHandle, ERROR_SUCCESS, HANDLE, HWND, LPARAM, LUID, WPARAM};
use windows::Win32::Security::{
    AdjustTokenPrivileges, GetTokenInformation, LUID_AND_ATTRIBUTES, LookupPrivilegeValueW,
    SE_DEBUG_NAME, SE_PRIVILEGE_ENABLED, TOKEN_ADJUST_PRIVILEGES, TOKEN_ELEVATION,
    TOKEN_PRIVILEGES, TOKEN_QUERY, TokenElevation,
};
use windows::Win32::System::Registry::{
    HKEY, HKEY_CURRENT_USER, HKEY_LOCAL_MACHINE, KEY_SET_VALUE, REG_BINARY,
    REG_OPTION_NON_VOLATILE, RegCloseKey, RegCreateKeyExW, RegSetValueExW,
};
use windows::Win32::System::Services::{
    CloseServiceHandle, ControlService, OpenSCManagerW, OpenServiceW, QueryServiceStatus,
    SC_MANAGER_ENUMERATE_SERVICE, SERVICE_CONTROL_STOP, SERVICE_PAUSE_CONTINUE,
    SERVICE_QUERY_STATUS, SERVICE_START, SERVICE_STATUS, SERVICE_STOP, SERVICE_STOPPED,
    StartServiceW,
};
use windows::Win32::System::Threading::{
    ABOVE_NORMAL_PRIORITY_CLASS, BELOW_NORMAL_PRIORITY_CLASS, GetCurrentProcess,
    HIGH_PRIORITY_CLASS, IDLE_PRIORITY_CLASS, NORMAL_PRIORITY_CLASS, OpenProcess, OpenProcessToken,
    PROCESS_ACCESS_RIGHTS, PROCESS_POWER_THROTTLING_CURRENT_VERSION,
    PROCESS_POWER_THROTTLING_EXECUTION_SPEED, PROCESS_POWER_THROTTLING_STATE,
    PROCESS_SET_INFORMATION, PROCESS_SUSPEND_RESUME, PROCESS_TERMINATE, ProcessPowerThrottling,
    REALTIME_PRIORITY_CLASS, SetPriorityClass, SetProcessAffinityMask, SetProcessInformation,
    TerminateProcess,
};
use windows::Win32::UI::WindowsAndMessaging::{
    EnumWindows, GetWindowThreadProcessId, IsWindowVisible, PostMessageW, WM_CLOSE,
};
use windows::core::{BOOL, PCWSTR};

use crate::common::{SysinfoBase, collect_descendants_bottom_up};

use super::win_util::to_wide_null;

#[link(name = "ntdll")]
unsafe extern "system" {
    fn NtSuspendProcess(process_handle: HANDLE) -> i32;
    fn NtResumeProcess(process_handle: HANDLE) -> i32;
}

pub(super) fn enable_debug_privilege() {
    let mut token = HANDLE::default();
    if unsafe {
        OpenProcessToken(
            GetCurrentProcess(),
            TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY,
            &raw mut token,
        )
    }
    .is_err()
    {
        return;
    }
    let mut luid = LUID::default();
    if unsafe { LookupPrivilegeValueW(PCWSTR::null(), SE_DEBUG_NAME, &raw mut luid) }.is_ok() {
        let tp = TOKEN_PRIVILEGES {
            PrivilegeCount: 1,
            Privileges: [LUID_AND_ATTRIBUTES {
                Luid: luid,
                Attributes: SE_PRIVILEGE_ENABLED,
            }],
        };
        let _ = unsafe { AdjustTokenPrivileges(token, false, Some(&raw const tp), 0, None, None) };
    }
    unsafe {
        let _ = CloseHandle(token);
    }
}

pub(super) fn detect_windows_privilege() -> PrivilegeLevel {
    let mut token = HANDLE::default();
    // SAFETY: OpenProcessToken on current process pseudo-handle.
    if unsafe { OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &raw mut token) }.is_err() {
        return PrivilegeLevel::Standard;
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
    if ok && elev.TokenIsElevated != 0 {
        PrivilegeLevel::Elevated
    } else {
        PrivilegeLevel::Standard
    }
}

pub(super) fn map_win32_priority_class_to_base(priority_class: u32) -> Option<i32> {
    match priority_class {
        x if x == IDLE_PRIORITY_CLASS.0 => Some(4),
        x if x == BELOW_NORMAL_PRIORITY_CLASS.0 => Some(6),
        x if x == NORMAL_PRIORITY_CLASS.0 => Some(8),
        x if x == ABOVE_NORMAL_PRIORITY_CLASS.0 => Some(10),
        x if x == HIGH_PRIORITY_CLASS.0 => Some(13),
        x if x == REALTIME_PRIORITY_CLASS.0 => Some(24),
        _ => None,
    }
}

pub(super) fn control_process_action(
    base: &mut SysinfoBase,
    target: ProcessIdentity,
    action: ProcessAction,
) -> Result<(), CoreError> {
    match action {
        ProcessAction::Terminate => {
            // Attempt graceful WM_CLOSE to top-level windows belonging to PID, then TerminateProcess.
            let closed = post_wm_close_to_pid(target.pid);
            if !closed {
                terminate_pid_direct(target.pid)?;
            }
            Ok(())
        }
        ProcessAction::Kill => terminate_pid_direct(target.pid),
        ProcessAction::TerminateTree => {
            base.refresh_processes();
            let descendants = collect_descendants_bottom_up(&base.system, target.pid);
            for pid in descendants {
                let _ = terminate_pid_direct(pid);
            }
            terminate_pid_direct(target.pid)
        }
        ProcessAction::Suspend => {
            let handle = open_process_checked(PROCESS_SUSPEND_RESUME, target.pid)?;
            // SAFETY: NtSuspendProcess suspends all threads of the process handle.
            let status = unsafe { NtSuspendProcess(handle) };
            unsafe {
                let _ = CloseHandle(handle);
            }
            if status < 0 {
                return Err(CoreError::PlatformError(format!(
                    "NtSuspendProcess failed with NTSTATUS 0x{:08x}",
                    status as u32
                )));
            }
            Ok(())
        }
        ProcessAction::Resume => {
            let handle = open_process_checked(PROCESS_SUSPEND_RESUME, target.pid)?;
            // SAFETY: NtResumeProcess resumes all threads of the process handle.
            let status = unsafe { NtResumeProcess(handle) };
            unsafe {
                let _ = CloseHandle(handle);
            }
            if status < 0 {
                return Err(CoreError::PlatformError(format!(
                    "NtResumeProcess failed with NTSTATUS 0x{:08x}",
                    status as u32
                )));
            }
            Ok(())
        }
        ProcessAction::SetPriority(level) => {
            let class = match level {
                PriorityLevel::Idle => IDLE_PRIORITY_CLASS,
                PriorityLevel::BelowNormal => BELOW_NORMAL_PRIORITY_CLASS,
                PriorityLevel::Normal => NORMAL_PRIORITY_CLASS,
                PriorityLevel::AboveNormal => ABOVE_NORMAL_PRIORITY_CLASS,
                PriorityLevel::High => HIGH_PRIORITY_CLASS,
                PriorityLevel::Realtime => REALTIME_PRIORITY_CLASS,
            };
            let handle = open_process_checked(PROCESS_SET_INFORMATION, target.pid)?;
            // SAFETY: SetPriorityClass operates on a valid handle with PROCESS_SET_INFORMATION.
            let res = unsafe { SetPriorityClass(handle, class) };
            unsafe {
                let _ = CloseHandle(handle);
            }
            res.map_err(|e| CoreError::PlatformError(format!("SetPriorityClass failed: {e}")))
        }
        ProcessAction::SetEfficiencyMode(enable) => {
            let handle = open_process_checked(PROCESS_SET_INFORMATION, target.pid)?;
            let state = PROCESS_POWER_THROTTLING_STATE {
                Version: PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask: PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                StateMask: if enable {
                    PROCESS_POWER_THROTTLING_EXECUTION_SPEED
                } else {
                    0
                },
            };
            // SAFETY: passes valid ProcessPowerThrottling struct pointer and byte size.
            let res = unsafe {
                SetProcessInformation(
                    handle,
                    ProcessPowerThrottling,
                    (&raw const state).cast(),
                    u32::try_from(size_of::<PROCESS_POWER_THROTTLING_STATE>()).unwrap_or(0),
                )
            };
            if res.is_ok() {
                let target_class = if enable {
                    IDLE_PRIORITY_CLASS
                } else {
                    NORMAL_PRIORITY_CLASS
                };
                // Pair EcoQoS with Idle/Normal priority class matching Win11 Task Manager (best-effort).
                let _ = unsafe { SetPriorityClass(handle, target_class) };
            }
            unsafe {
                let _ = CloseHandle(handle);
            }
            res.map_err(|e| {
                CoreError::PlatformError(format!("SetProcessInformation(EcoQoS) failed: {e}"))
            })
        }
        ProcessAction::SetAffinity(mask) => {
            let handle = open_process_checked(PROCESS_SET_INFORMATION, target.pid)?;
            // SAFETY: SetProcessAffinityMask accepts non-zero CPU mask.
            let res = unsafe { SetProcessAffinityMask(handle, mask as usize) };
            unsafe {
                let _ = CloseHandle(handle);
            }
            res.map_err(|e| CoreError::PlatformError(format!("SetProcessAffinityMask failed: {e}")))
        }
    }
}

pub(super) fn control_service_action(name: &str, action: ServiceAction) -> Result<(), CoreError> {
    let wide_name = to_wide_null(name);
    let desired = match action {
        ServiceAction::Start => SERVICE_START | SERVICE_QUERY_STATUS,
        ServiceAction::Stop => SERVICE_STOP | SERVICE_QUERY_STATUS,
        ServiceAction::Restart => {
            SERVICE_START | SERVICE_STOP | SERVICE_PAUSE_CONTINUE | SERVICE_QUERY_STATUS
        }
    };
    // SAFETY: Win32 SCM open/control calls with properly closed handles.
    unsafe {
        let scm = OpenSCManagerW(PCWSTR::null(), PCWSTR::null(), SC_MANAGER_ENUMERATE_SERVICE)
            .map_err(|e| CoreError::PermissionDenied(format!("OpenSCManagerW failed: {e}")))?;
        let svc = OpenServiceW(scm, PCWSTR(wide_name.as_ptr()), desired).map_err(|e| {
            let _ = CloseServiceHandle(scm);
            CoreError::PermissionDenied(format!("OpenServiceW('{name}') failed: {e}"))
        })?;

        let res: Result<(), CoreError> = match action {
            ServiceAction::Start => StartServiceW(svc, None)
                .map_err(|e| CoreError::PlatformError(format!("StartServiceW failed: {e}"))),
            ServiceAction::Stop => {
                let mut status = SERVICE_STATUS::default();
                ControlService(svc, SERVICE_CONTROL_STOP, &raw mut status).map_err(|e| {
                    CoreError::PlatformError(format!("ControlService(STOP) failed: {e}"))
                })
            }
            ServiceAction::Restart => {
                let mut status = SERVICE_STATUS::default();
                let need_stop = QueryServiceStatus(svc, &raw mut status)
                    .map_or(true, |()| status.dwCurrentState != SERVICE_STOPPED);
                let stop_res = if need_stop {
                    ControlService(svc, SERVICE_CONTROL_STOP, &raw mut status).map_err(|e| {
                        CoreError::PlatformError(format!("ControlService(STOP) failed: {e}"))
                    })
                } else {
                    Ok(())
                };
                if let Err(err) = stop_res {
                    Err(err)
                } else {
                    let deadline = std::time::Instant::now() + std::time::Duration::from_secs(5);
                    let mut stopped = !need_stop || status.dwCurrentState == SERVICE_STOPPED;
                    while !stopped && std::time::Instant::now() < deadline {
                        std::thread::sleep(std::time::Duration::from_millis(150));
                        let mut cur = SERVICE_STATUS::default();
                        if QueryServiceStatus(svc, &raw mut cur).is_ok()
                            && cur.dwCurrentState == SERVICE_STOPPED
                        {
                            stopped = true;
                            break;
                        }
                    }
                    if !stopped {
                        Err(CoreError::PlatformError(format!(
                            "service '{name}' did not stop within 5s before restart"
                        )))
                    } else {
                        StartServiceW(svc, None).map_err(|e| {
                            CoreError::PlatformError(format!("StartServiceW failed: {e}"))
                        })
                    }
                }
            }
        };

        let _ = CloseServiceHandle(svc);
        let _ = CloseServiceHandle(scm);
        res
    }
}

pub(super) fn control_startup_app_action(id: &str, action: StartupAction) -> Result<(), CoreError> {
    const RUN_KEY: &str = r"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    const FOLDER_KEY: &str =
        r"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    let (root, subkey_str, value_name) = if let Some(v) = id.strip_prefix("HKCU:") {
        (HKEY_CURRENT_USER, RUN_KEY, v)
    } else if let Some(v) = id.strip_prefix("HKLM:") {
        (HKEY_LOCAL_MACHINE, RUN_KEY, v)
    } else if let Some(v) = id.strip_prefix("HKCU_FOLDER:") {
        (HKEY_CURRENT_USER, FOLDER_KEY, v)
    } else if let Some(v) = id.strip_prefix("HKLM_FOLDER:") {
        (HKEY_LOCAL_MACHINE, FOLDER_KEY, v)
    } else {
        return Err(CoreError::InvalidArgument(format!(
            "invalid Windows startup id '{id}'"
        )));
    };
    if value_name.trim().is_empty() {
        return Err(CoreError::InvalidArgument(format!(
            "Windows startup id '{id}' is missing a value name"
        )));
    }

    let subkey = to_wide_null(subkey_str);
    let val_wide = to_wide_null(value_name);
    let mut hkey = HKEY::default();
    // SAFETY: RegCreateKeyExW opens or creates the StartupApproved key (fresh profiles may lack it).
    let rc = unsafe {
        RegCreateKeyExW(
            root,
            PCWSTR(subkey.as_ptr()),
            None,
            PCWSTR::null(),
            REG_OPTION_NON_VOLATILE,
            KEY_SET_VALUE,
            None,
            &raw mut hkey,
            None,
        )
    };
    if rc != ERROR_SUCCESS {
        return Err(CoreError::PermissionDenied(format!(
            "cannot open {subkey_str}: error {}",
            rc.0
        )));
    }

    // Exact 12-byte StartupApproved binary format used by Windows 11 Task Manager:
    // byte 0 = 0x02 (enabled) or 0x03 (disabled), remaining bytes 0.
    let mut data = [0_u8; 12];
    data[0] = match action {
        StartupAction::Enable => 0x02,
        StartupAction::Disable => 0x03,
    };
    // SAFETY: RegSetValueExW writes the 12-byte REG_BINARY flag.
    let wrc = unsafe {
        RegSetValueExW(
            hkey,
            PCWSTR(val_wide.as_ptr()),
            None,
            REG_BINARY,
            Some(&data),
        )
    };
    unsafe {
        let _ = RegCloseKey(hkey);
    }
    if wrc != ERROR_SUCCESS {
        return Err(CoreError::PermissionDenied(format!(
            "RegSetValueExW failed: error {}",
            wrc.0
        )));
    }
    Ok(())
}

fn open_process_checked(access: PROCESS_ACCESS_RIGHTS, pid: u32) -> Result<HANDLE, CoreError> {
    // SAFETY: OpenProcess returns a Win32 process handle or error.
    unsafe { OpenProcess(access, false, pid) }
        .map_err(|e| CoreError::PermissionDenied(format!("OpenProcess(PID {pid}) failed: {e}")))
}

fn terminate_pid_direct(pid: u32) -> Result<(), CoreError> {
    let handle = open_process_checked(PROCESS_TERMINATE, pid)?;
    // SAFETY: TerminateProcess directly terminates the process without spawning taskkill.exe.
    let res = unsafe { TerminateProcess(handle, 1) };
    unsafe {
        let _ = CloseHandle(handle);
    }
    res.map_err(|e| CoreError::PlatformError(format!("TerminateProcess(PID {pid}) failed: {e}")))
}

fn post_wm_close_to_pid(target_pid: u32) -> bool {
    struct CloseCtx {
        target_pid: u32,
        posted: bool,
    }
    unsafe extern "system" fn enum_proc(hwnd: HWND, lparam: LPARAM) -> BOOL {
        let ctx = unsafe { &mut *(lparam.0 as *mut CloseCtx) };
        let mut pid = 0_u32;
        unsafe {
            let _ = GetWindowThreadProcessId(hwnd, Some(&raw mut pid));
            if pid == ctx.target_pid
                && IsWindowVisible(hwnd).as_bool()
                && PostMessageW(Some(hwnd), WM_CLOSE, WPARAM(0), LPARAM(0)).is_ok()
            {
                ctx.posted = true;
            }
        }
        BOOL(1)
    }

    let mut ctx = CloseCtx {
        target_pid,
        posted: false,
    };
    // SAFETY: callback pointer remains valid for the duration of EnumWindows.
    unsafe {
        let _ = EnumWindows(Some(enum_proc), LPARAM((&raw mut ctx) as isize));
    }
    ctx.posted
}
