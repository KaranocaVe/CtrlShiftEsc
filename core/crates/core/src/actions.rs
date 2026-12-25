use serde::{Deserialize, Serialize};
use thiserror::Error;

/// Stable process identity combining OS PID with monotonic/epoch start timestamp
/// to prevent PID-reuse race conditions when issuing process controls or caching metadata.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
pub struct ProcessIdentity {
    pub pid: u32,
    pub start_time_ns: u64,
}

impl ProcessIdentity {
    #[must_use]
    pub const fn new(pid: u32, start_time_ns: u64) -> Self {
        Self { pid, start_time_ns }
    }
}

/// Cross-platform process scheduling priority tier.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, Default, Serialize, Deserialize)]
#[repr(u8)]
pub enum PriorityLevel {
    Idle = 0,
    BelowNormal = 1,
    #[default]
    Normal = 2,
    AboveNormal = 3,
    High = 4,
    Realtime = 5,
}

/// Control actions that can be requested on a verified [`ProcessIdentity`].
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum ProcessAction {
    /// Graceful termination request (`SIGTERM` on Unix, `WM_CLOSE` / graceful close on Windows).
    Terminate,
    /// Immediate forced termination (`SIGKILL` on Unix, `TerminateProcess` on Windows).
    Kill,
    /// Terminate the target process and its entire descendant subtree.
    TerminateTree,
    /// Pause execution (`SIGSTOP` on Unix, `NtSuspendProcess` on Windows).
    Suspend,
    /// Resume a suspended process (`SIGCONT` on Unix, `NtResumeProcess` on Windows).
    Resume,
    /// Adjust scheduling priority class or Unix nice value.
    SetPriority(PriorityLevel),
    /// Toggle OS power-saving / efficiency mode (`PRIO_DARWIN_BG` on macOS, EcoQoS on Windows).
    SetEfficiencyMode(bool),
    /// Pin process execution to a bitmask of logical CPUs (not supported on macOS XNU).
    SetAffinity(u64),
}

/// Lifecycle control actions for OS services / daemons.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum ServiceAction {
    Start,
    Stop,
    Restart,
}

/// Enable/disable control actions for startup applications.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
pub enum StartupAction {
    Enable,
    Disable,
}

/// Unified error type returned by the CtrlShiftEsc core engine and platform providers.
#[derive(Debug, Error)]
pub enum CoreError {
    #[error("resource not found: {0}")]
    NotFound(String),

    #[error(
        "process identity mismatch for PID {pid}: expected start_time_ns={expected_start_ns}, actual={actual_start_ns} (possible PID reuse)"
    )]
    ProcessIdentityMismatch {
        pid: u32,
        expected_start_ns: u64,
        actual_start_ns: u64,
    },

    #[error("permission denied: {0}")]
    PermissionDenied(String),

    #[error("operation not supported on this platform: {0}")]
    NotSupported(String),

    #[error("invalid argument: {0}")]
    InvalidArgument(String),

    #[error("platform error: {0}")]
    PlatformError(String),

    #[error("I/O error: {0}")]
    Io(#[from] std::io::Error),
}
