//! C ABI FFI boundary for `ctrlshiftesc_core`.
//!
//! All exported `extern "C"` entrypoints wrap execution in [`std::panic::catch_unwind`],
//! publish diagnostic error strings into thread-local `LAST_ERROR` (queried via `cse_last_error`),
//! and use allocator-matched ownership for flat binary arena snapshot buffers.

pub mod abi;
pub mod arena;
pub mod synthetic;

use std::any::Any;
use std::cell::RefCell;
use std::panic::{self, AssertUnwindSafe};
use std::slice;
use std::sync::Mutex;
use std::sync::atomic::{AtomicUsize, Ordering};

use ctrlshiftesc_domain::{
    CoreEngine, CoreError, PriorityLevel, ProcessAction, ProcessIdentity, SamplingMask,
    ServiceAction, StartupAction,
};
use ctrlshiftesc_platform::{DefaultPlatformProvider, create_default_engine};

pub use abi::{
    CSE_ABI_VERSION, CSE_ABI_VERSION_MAJOR, CSE_ABI_VERSION_MINOR, CSE_SNAPSHOT_MAGIC,
    CSE_STR_NONE_OFFSET, CseCollector, CseCpuCoreRow, CseDiskRow, CseGpuRow, CseNetworkRow,
    CsePlatformCapabilities, CseProcessAction, CseProcessRow, CseServiceAction, CseServiceRow,
    CseSliceDesc, CseSnapshotBuffer, CseSnapshotHeader, CseStartupAction, CseStartupAppRow,
    CseStatus, CseStrRef, CseSystemSummary, CseUserSessionRow,
};
pub use arena::{capabilities_to_abi, encode_snapshot};
pub use synthetic::build_synthetic_desktop_snapshot;

struct CollectorInner {
    engine: Mutex<CoreEngine<DefaultPlatformProvider>>,
    last_arena_bytes: AtomicUsize,
}

thread_local! {
    static LAST_ERROR: RefCell<String> = const { RefCell::new(String::new()) };
}

fn clear_last_error() {
    LAST_ERROR.with(|slot| slot.borrow_mut().clear());
}

fn set_last_error(message: impl Into<String>) {
    let msg = message.into();
    LAST_ERROR.with(|slot| {
        let mut guard = slot.borrow_mut();
        guard.clear();
        guard.push_str(&msg);
    });
}

fn panic_payload_to_string(payload: Box<dyn Any + Send>) -> String {
    if let Some(s) = payload.downcast_ref::<&str>() {
        (*s).to_string()
    } else if let Some(s) = payload.downcast_ref::<String>() {
        s.clone()
    } else {
        "unknown Rust panic across FFI boundary".to_string()
    }
}

fn ffi_guard<F>(f: F) -> CseStatus
where
    F: FnOnce() -> Result<(), (CseStatus, String)>,
{
    clear_last_error();
    match panic::catch_unwind(AssertUnwindSafe(f)) {
        Ok(Ok(())) => CseStatus::Ok,
        Ok(Err((status, msg))) => {
            set_last_error(msg);
            status
        }
        Err(payload) => {
            set_last_error(format!(
                "internal panic in ctrlshiftesc_core: {}",
                panic_payload_to_string(payload)
            ));
            CseStatus::InternalPanic
        }
    }
}

fn map_core_error(err: CoreError) -> (CseStatus, String) {
    let message = err.to_string();
    let status = match err {
        CoreError::NotFound(_) | CoreError::ProcessIdentityMismatch { .. } => CseStatus::NotFound,
        CoreError::PermissionDenied(_) => CseStatus::PermissionDenied,
        CoreError::NotSupported(_) => CseStatus::NotSupported,
        CoreError::InvalidArgument(_) => CseStatus::InvalidArg,
        CoreError::PlatformError(_) | CoreError::Io(_) => CseStatus::OsError,
    };
    (status, message)
}

/// # Safety
/// `handle` must be a live pointer returned by `cse_collector_create` and not yet destroyed.
unsafe fn collector_ref<'a>(
    handle: *mut CseCollector,
) -> Result<&'a CollectorInner, (CseStatus, String)> {
    if handle.is_null() {
        return Err((
            CseStatus::InvalidArg,
            "collector handle must not be null".to_string(),
        ));
    }
    // SAFETY: Caller guarantees `handle` originated from `Box::into_raw(Box::new(CollectorInner))`.
    Ok(unsafe { &*handle.cast::<CollectorInner>() })
}

/// # Safety
/// `ptr` must be valid for reads of `len` bytes when `len > 0`.
unsafe fn utf8_arg<'a>(
    ptr: *const u8,
    len: u32,
    field: &str,
    allow_empty: bool,
) -> Result<&'a str, (CseStatus, String)> {
    if len == 0 {
        if allow_empty {
            return Ok("");
        }
        return Err((CseStatus::InvalidArg, format!("{field} must not be empty")));
    }
    if ptr.is_null() {
        return Err((
            CseStatus::InvalidArg,
            format!("{field} pointer must not be null when length > 0"),
        ));
    }
    // SAFETY: Caller guarantees `ptr` points to `len` readable bytes for the duration of the FFI call.
    let bytes = unsafe { slice::from_raw_parts(ptr, len as usize) };
    std::str::from_utf8(bytes).map_err(|e| {
        (
            CseStatus::InvalidArg,
            format!("{field} is not valid UTF-8: {e}"),
        )
    })
}

fn decode_priority_level(arg: i64) -> Result<PriorityLevel, (CseStatus, String)> {
    match arg {
        0 => Ok(PriorityLevel::Idle),
        1 => Ok(PriorityLevel::BelowNormal),
        2 => Ok(PriorityLevel::Normal),
        3 => Ok(PriorityLevel::AboveNormal),
        4 => Ok(PriorityLevel::High),
        5 => Ok(PriorityLevel::Realtime),
        _ => Err((
            CseStatus::InvalidArg,
            format!("invalid priority level {arg}; expected 0..=5"),
        )),
    }
}

/// Returns the packed C ABI version `(MAJOR << 16) | MINOR`.
#[unsafe(no_mangle)]
pub extern "C" fn cse_abi_version() -> u32 {
    CSE_ABI_VERSION
}

/// Creates a new stateful native telemetry collector and writes its handle to `out_handle`.
///
/// # Safety
/// `out_handle` must be a valid, writable, non-null pointer.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cse_collector_create(out_handle: *mut *mut CseCollector) -> CseStatus {
    ffi_guard(|| {
        if out_handle.is_null() {
            return Err((
                CseStatus::InvalidArg,
                "out_handle must not be null".to_string(),
            ));
        }

        let engine = create_default_engine().map_err(map_core_error)?;
        let inner = Box::new(CollectorInner {
            engine: Mutex::new(engine),
            last_arena_bytes: AtomicUsize::new(0),
        });
        let raw = Box::into_raw(inner).cast::<CseCollector>();

        // SAFETY: Validated non-null writable `out_handle` by caller contract.
        unsafe {
            *out_handle = raw;
        }
        Ok(())
    })
}

/// Destroys a native collector created by `cse_collector_create`. Passing null is a no-op.
///
/// # Safety
/// `handle` must be null or a live pointer returned by `cse_collector_create`, called at most once.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cse_collector_destroy(handle: *mut CseCollector) {
    let _ = panic::catch_unwind(AssertUnwindSafe(|| {
        if handle.is_null() {
            return;
        }
        // SAFETY: Caller transfers ownership of the `Box<CollectorInner>` pointer back to Rust.
        let _ = unsafe { Box::from_raw(handle.cast::<CollectorInner>()) };
    }));
}

/// Queries the runtime OS capability matrix for `handle` and writes it to `out_caps`.
///
/// # Safety
/// `handle` must be a live collector pointer and `out_caps` must be a valid writable pointer.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cse_collector_capabilities(
    handle: *mut CseCollector,
    out_caps: *mut CsePlatformCapabilities,
) -> CseStatus {
    ffi_guard(|| {
        if out_caps.is_null() {
            return Err((
                CseStatus::InvalidArg,
                "out_caps must not be null".to_string(),
            ));
        }
        // SAFETY: Caller guarantees `handle` is live.
        let collector = unsafe { collector_ref(handle)? };
        let engine = collector.engine.lock().map_err(|_| {
            (
                CseStatus::InternalPanic,
                "collector mutex poisoned after previous panic".to_string(),
            )
        })?;
        let caps = capabilities_to_abi(engine.capabilities());
        // SAFETY: Validated non-null writable `out_caps`.
        unsafe {
            *out_caps = caps;
        }
        Ok(())
    })
}

/// Captures a single flat binary arena snapshot into a Rust-owned `CseSnapshotBuffer`.
///
/// The caller MUST release the returned buffer via `cse_snapshot_free`.
///
/// # Safety
/// `handle` must be a live collector pointer and `out_buf` must be a valid writable pointer.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cse_collector_sample(
    handle: *mut CseCollector,
    include_flags: u32,
    out_buf: *mut CseSnapshotBuffer,
) -> CseStatus {
    ffi_guard(|| {
        if out_buf.is_null() {
            return Err((
                CseStatus::InvalidArg,
                "out_buf must not be null".to_string(),
            ));
        }
        // Zero output descriptor defensively so callers never hold stale pointers on error.
        // SAFETY: Validated non-null writable `out_buf`.
        unsafe {
            *out_buf = CseSnapshotBuffer {
                ptr: std::ptr::null(),
                len: 0,
                cap: 0,
                reserved: 0,
                _pad: 0,
            };
        }

        // SAFETY: Caller guarantees `handle` is live.
        let collector = unsafe { collector_ref(handle)? };
        let mask = SamplingMask::from_bits_truncate(include_flags);

        let snapshot = {
            let mut engine = collector.engine.lock().map_err(|_| {
                (
                    CseStatus::InternalPanic,
                    "collector mutex poisoned after previous panic".to_string(),
                )
            })?;
            engine.sample(mask).map_err(map_core_error)?
        };

        let prev_bytes = collector.last_arena_bytes.load(Ordering::Relaxed);
        let capacity_hint = prev_bytes.saturating_add(prev_bytes / 10);
        let arena = arena::encode_snapshot_aligned(&snapshot, mask, capacity_hint)
            .map_err(|msg| (CseStatus::OsError, msg))?;
        let buf = arena
            .into_snapshot_buffer()
            .map_err(|msg| (CseStatus::OsError, msg))?;
        collector
            .last_arena_bytes
            .store(buf.len as usize, Ordering::Relaxed);

        // SAFETY: Validated non-null writable `out_buf`.
        unsafe {
            *out_buf = buf;
        }
        Ok(())
    })
}

/// Frees a snapshot buffer previously returned by `cse_collector_sample`.
///
/// Passing a null pointer is a safe no-op.
///
/// # Safety
/// `buf` must either be null/empty or a live descriptor returned by `cse_collector_sample`
/// that has not already been freed.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cse_snapshot_free(buf: CseSnapshotBuffer) {
    let _ = panic::catch_unwind(AssertUnwindSafe(|| {
        // SAFETY: Caller transfers ownership of the Rust-allocated arena buffer back to Rust.
        unsafe { arena::free_snapshot_buffer(buf) };
    }));
}

/// Dispatches a PID-reuse-safe process control action verified by `(pid, start_time_ns)`.
///
/// # Safety
/// `handle` must be a live collector pointer.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cse_process_action(
    handle: *mut CseCollector,
    pid: u32,
    start_time_ns: u64,
    action: CseProcessAction,
    arg: i64,
) -> CseStatus {
    ffi_guard(|| {
        // SAFETY: Caller guarantees `handle` is live.
        let collector = unsafe { collector_ref(handle)? };
        let core_action = match action {
            CseProcessAction::Terminate => ProcessAction::Terminate,
            CseProcessAction::Kill => ProcessAction::Kill,
            CseProcessAction::TerminateTree => ProcessAction::TerminateTree,
            CseProcessAction::Suspend => ProcessAction::Suspend,
            CseProcessAction::Resume => ProcessAction::Resume,
            CseProcessAction::SetPriority => {
                ProcessAction::SetPriority(decode_priority_level(arg)?)
            }
            CseProcessAction::SetEfficiencyMode => ProcessAction::SetEfficiencyMode(arg != 0),
            CseProcessAction::SetAffinity => {
                let mask = u64::from_ne_bytes(arg.to_ne_bytes());
                ProcessAction::SetAffinity(mask)
            }
        };

        let mut engine = collector.engine.lock().map_err(|_| {
            (
                CseStatus::InternalPanic,
                "collector mutex poisoned after previous panic".to_string(),
            )
        })?;
        engine
            .control_process(ProcessIdentity::new(pid, start_time_ns), core_action)
            .map_err(map_core_error)
    })
}

/// Dispatches a service lifecycle action (`Start`, `Stop`, `Restart`).
///
/// # Safety
/// `handle` must be a live collector pointer; `name_ptr` (`name_len` bytes) and optional
/// `scope_ptr` (`scope_len` bytes) must point to valid readable memory for this call.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cse_service_action(
    handle: *mut CseCollector,
    name_ptr: *const u8,
    name_len: u32,
    scope_ptr: *const u8,
    scope_len: u32,
    action: CseServiceAction,
) -> CseStatus {
    ffi_guard(|| {
        // SAFETY: Caller guarantees `handle` and UTF-8 slices are valid for this call.
        let collector = unsafe { collector_ref(handle)? };
        let name = unsafe { utf8_arg(name_ptr, name_len, "service name", false)? };
        let scope_raw = unsafe { utf8_arg(scope_ptr, scope_len, "service scope", true)? };
        let scope = (!scope_raw.trim().is_empty()).then_some(scope_raw.trim());

        let core_action = match action {
            CseServiceAction::Start => ServiceAction::Start,
            CseServiceAction::Stop => ServiceAction::Stop,
            CseServiceAction::Restart => ServiceAction::Restart,
        };

        let mut engine = collector.engine.lock().map_err(|_| {
            (
                CseStatus::InternalPanic,
                "collector mutex poisoned after previous panic".to_string(),
            )
        })?;
        engine
            .control_service(name, scope, core_action)
            .map_err(map_core_error)
    })
}

/// Dispatches a startup application control action (`Enable`, `Disable`).
///
/// # Safety
/// `handle` must be a live collector pointer; `id_ptr` must be readable for `id_len` bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cse_startup_action(
    handle: *mut CseCollector,
    id_ptr: *const u8,
    id_len: u32,
    action: CseStartupAction,
) -> CseStatus {
    ffi_guard(|| {
        // SAFETY: Caller guarantees `handle` and `id_ptr` slice are valid for this call.
        let collector = unsafe { collector_ref(handle)? };
        let id = unsafe { utf8_arg(id_ptr, id_len, "startup app id", false)? };

        let core_action = match action {
            CseStartupAction::Enable => StartupAction::Enable,
            CseStartupAction::Disable => StartupAction::Disable,
        };

        let mut engine = collector.engine.lock().map_err(|_| {
            (
                CseStatus::InternalPanic,
                "collector mutex poisoned after previous panic".to_string(),
            )
        })?;
        engine
            .control_startup_app(id, core_action)
            .map_err(map_core_error)
    })
}

/// Reads the thread-local UTF-8 error message from the most recent failed FFI call on this thread.
///
/// Returns `true` if a non-empty message is present and writes its pointer/length into `out_ptr`
/// and `out_len`. The returned pointer remains valid until the next FFI call on the same thread.
///
/// # Safety
/// `out_ptr` and `out_len` must be valid writable pointers.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn cse_last_error(out_ptr: *mut *const u8, out_len: *mut u32) -> bool {
    panic::catch_unwind(AssertUnwindSafe(|| {
        if out_ptr.is_null() || out_len.is_null() {
            return false;
        }
        LAST_ERROR.with(|slot| {
            let guard = slot.borrow();
            if guard.is_empty() {
                // SAFETY: Validated non-null writable out pointers.
                unsafe {
                    *out_ptr = std::ptr::null();
                    *out_len = 0;
                }
                false
            } else {
                let len = u32::try_from(guard.len()).unwrap_or(u32::MAX);
                // SAFETY: Validated non-null writable out pointers; pointer stays valid until
                // next FFI call on the same thread.
                unsafe {
                    *out_ptr = guard.as_ptr();
                    *out_len = len;
                }
                true
            }
        })
    }))
    .unwrap_or(false)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::mem::size_of;
    use std::ptr;

    #[test]
    fn panic_firewall_captures_message_and_returns_internal_panic() {
        let status = ffi_guard(|| {
            panic!("synthetic FFI panic test");
        });
        assert_eq!(status, CseStatus::InternalPanic);

        let mut err_ptr: *const u8 = ptr::null();
        let mut err_len: u32 = 0;
        let has_err = unsafe { cse_last_error(&raw mut err_ptr, &raw mut err_len) };
        assert!(has_err);
        assert!(!err_ptr.is_null());
        assert!(err_len > 0);
        let msg = unsafe {
            let bytes = slice::from_raw_parts(err_ptr, err_len as usize);
            std::str::from_utf8(bytes).expect("error string must be valid UTF-8")
        };
        assert!(msg.contains("synthetic FFI panic test"));
    }

    #[test]
    fn synthetic_snapshot_encodes_valid_aligned_arena() {
        let snap = build_synthetic_desktop_snapshot();
        let bytes = encode_snapshot(&snap).expect("encoding synthetic snapshot must succeed");
        assert!(bytes.len() >= size_of::<CseSnapshotHeader>());
        assert_eq!(bytes.len() % 8, 0);

        let magic = u32::from_le_bytes([bytes[0], bytes[1], bytes[2], bytes[3]]);
        assert_eq!(magic, CSE_SNAPSHOT_MAGIC);
        let abi = u32::from_le_bytes([bytes[4], bytes[5], bytes[6], bytes[7]]);
        assert_eq!(abi, CSE_ABI_VERSION);
        let total = u32::from_le_bytes([bytes[8], bytes[9], bytes[10], bytes[11]]);
        assert_eq!(total as usize, bytes.len());
    }

    #[test]
    fn live_collector_roundtrip_and_pid_reuse_rejection() {
        assert_eq!(cse_abi_version(), CSE_ABI_VERSION);

        let mut handle: *mut CseCollector = ptr::null_mut();
        assert_eq!(
            unsafe { cse_collector_create(&raw mut handle) },
            CseStatus::Ok
        );
        assert!(!handle.is_null());

        let mut caps = CsePlatformCapabilities::default();
        assert_eq!(
            unsafe { cse_collector_capabilities(handle, &raw mut caps) },
            CseStatus::Ok
        );
        assert_ne!(caps.platform, 0);

        let mut buf = CseSnapshotBuffer {
            ptr: ptr::null(),
            len: 0,
            cap: 0,
            reserved: 0,
            _pad: 0,
        };
        let mask = SamplingMask::SYSTEM_SUMMARY
            | SamplingMask::CPU_CORES
            | SamplingMask::MEMORY
            | SamplingMask::PROCESSES;
        assert_eq!(
            unsafe { cse_collector_sample(handle, mask.bits(), &raw mut buf) },
            CseStatus::Ok
        );
        assert!(!buf.ptr.is_null());
        assert_eq!((buf.ptr as usize) % 8, 0);
        assert!(buf.len as usize >= size_of::<CseSnapshotHeader>());
        assert_eq!(buf.len % 8, 0);
        unsafe { cse_snapshot_free(buf) };

        // PID-reuse rejection: passing wrong start_time_ns for our own PID returns NotFound
        // without sending any signal.
        let status = unsafe {
            cse_process_action(
                handle,
                std::process::id(),
                123_456_789,
                CseProcessAction::Terminate,
                0,
            )
        };
        assert_eq!(status, CseStatus::NotFound);

        unsafe { cse_collector_destroy(handle) };
    }
}
