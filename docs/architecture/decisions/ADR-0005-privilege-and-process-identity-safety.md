# ADR-0005: Least-Privilege Execution, Process Identity Verification, Safety Guards, and Zero-Telemetry Commitment

- **Status:** Accepted
- **Date:** 2026-12-25
- **Related:** [SECURITY.md](../../../SECURITY.md), [Functional Parity Specification](../../specifications/functional-parity.md), [Metrics Semantics](../../specifications/metrics-semantics.md), [ADR-0002](./ADR-0002-ffi-flat-arena-protocol.md)

---

## Context

A task manager can terminate processes, suspend threads, adjust scheduler priorities, alter startup entries, and control system services. At the same time, it runs continuously on developers' and sysadmins' workstations, inspecting live process command lines and active sessions. Three classes of engineering defects create severe security or stability hazards in system monitors:

1. **Over-privileged execution:** Running the entire GUI process as Administrator / `root` expands the attack surface of UI, Skia, font parsing, and icon decoding to full system compromise.
2. **PID-reuse races (TOCTOU):** Because OS kernels aggressively recycle PIDs (especially under high fork/exec rates on Linux, macOS, and Windows), targeting a process by bare `pid` from a 1-second-old UI row — or caching static metadata/icons by bare `pid` — can terminate the wrong process or spoof executable icons.
3. **Unintended destructive actions & data leakage:** Accidentally killing a critical OS process (`csrss.exe`, `WindowServer`, `systemd` PID 1) destabilizes or panics the desktop session; verbose diagnostic logs or telemetry SDKs can exfiltrate secrets embedded in process command lines or environment variables.

---

## Decision

### 1. Least-Privilege Execution Model

- **Zero default elevation:** CtrlShiftEsc ALWAYS launches as a standard unprivileged user:
  - Windows executable manifest declares `requestedExecutionLevel level="asInvoker"` (never `requireAdministrator`).
  - macOS and Linux binaries run as the normal logged-in user (never `setuid` root, never prompting `sudo` on launch).
- **Full unprivileged baseline:** Core telemetry operates completely unprivileged on all three OSes — including Apple Silicon frequencies, power, temperatures, unified GPU memory, and memory pressure via `macmon` (zero `sudo`), Windows DXGI/PDH/SMBIOS/`HKCU` startup, and Linux `/proc`/`sysfs`/`systemd --user`/XDG user autostart.
- **Explicit on-demand elevation only:** Privileged mutations are clearly marked with an OS elevation cue (e.g., shield badge) and invoke native interactive authorization only at the moment of user action:
  - *Windows:* `ShellExecuteEx` `runas` / UAC elevation for `HKLM` startup toggles, SCM mutations, and `"Create this task with administrative privileges"`.
  - *Linux:* Polkit interactive D-Bus authorization (`org.freedesktop.systemd1` / `org.freedesktop.login1` via `zbus_systemd`) or `pkexec` for `Run new task`.
  - *macOS:* Authorization Services / Apple Settings handoff for BTM-protected Login Items; SIP-protected `/System/Library/Launch*` jobs are strictly read-only with mutation controls disabled.
- Unavailable privileged telemetry degrades cleanly to `MetricAvailability::PermissionDenied` ([ADR-0004](./ADR-0004-capability-detection-and-metric-availability.md)).

### 2. `(pid, start_time_ns)` Process Identity Validation Against PID Reuse

Every process identity across Rust collectors, FFI snapshots, C# selection/context menus, icon caches, and control actions is keyed by **`(pid: u32, start_time_ns: u64)`**:

- **Platform precision:**
  - *Windows:* `CreateTime` (100 ns FILETIME) from `NtQuerySystemInformation(SystemProcessInformation)`.
  - *macOS:* `ri_proc_start_abstime` paired with Mach **`ri_uuid`** from `proc_pid_rusage(RUSAGE_INFO_V6)` — closing `sysinfo`'s 1-second `pbi_start_tvsec` reuse window and detecting in-place `exec()` transitions.
  - *Linux:* `starttime` (clock ticks since boot converted to monotonic nanoseconds) from `/proc/<pid>/stat`.
- **Mandatory pre-action re-verification:** `cse_process_action(handle, pid, start_time_ns, action, arg)` re-queries the target PID's live OS creation identity immediately before executing `End task`, `End process tree`, `Suspend`, `Resume`, `Set priority`, `Set affinity`, or `Efficiency mode`. If the live identity does not match `start_time_ns` (or the process already exited), the call aborts and returns `CseStatus::NotFound`.
- **Direct OS APIs (no shell-outs):** Force termination uses direct `OpenProcess(PROCESS_TERMINATE)` + `TerminateProcess` on Windows (replacing `sysinfo`'s `taskkill.exe` subprocess) and `libc::kill` on Unix, eliminating subprocess overhead and argument-injection surfaces.
- **Safe process-tree termination:** `End process tree` snapshots `(pid, start_time_ns)` for all descendants, verifies each identity before signaling, and terminates bottom-up.
- **Verified icon extraction:** `cse_extract_app_icon` accepts `(pid, start_time_ns)` rather than arbitrary caller-supplied file paths, verifying process identity before resolving and caching icons by `(canonical_exe_path, mtime)` (adopting `neohtop`'s bounded verified-identity pattern).
- **UI target pinning:** Opening a context menu or holding `Ctrl` pins the targeted row's `(pid, start_time_ns)` so live sorting cannot redirect an action to a neighboring process.

### 3. Critical-Process & Destructive-Action Guards

- **Hard-disabled self-harm / kernel-panic targets:**
  - `End task`, `End process tree`, `Efficiency mode`, and `Suspend` are **disabled** for kernel pseudo-processes and init (`System` PID 4 on Windows; `kernel_task` PID 0 & `launchd` PID 1 on macOS; `systemd`/init PID 1 & `kthreadd`/kernel threads on Linux).
  - `Suspend` is always **disabled** for CtrlShiftEsc's own PID.
- **Protected OS critical-process confirmation list (Settings toggle default ON):**
  - *Windows:* `Registry`, `smss.exe`, `csrss.exe`, `wininit.exe`, `services.exe`, `lsass.exe`, `winlogon.exe`, `dwm.exe`, `explorer.exe`.
  - *macOS:* `WindowServer`, `loginwindow`, `opendirectoryd`.
  - *Linux:* Display servers/compositors (`Xorg`, `gnome-shell`, `kwin_wayland`, `sway`), `dbus-daemon`/`dbus-broker`, `systemd-logind`.
  - Attempting `End task` on any critical process prompts an explicit warning dialog naming the process and PID and requiring confirmation (`"Abandon unsaved data and shut down"` checkbox friction matching Windows 11 Task Manager).
- **Multi-process & session confirmation guards:** `End process tree` always prompts with the exact descendant count; `Disconnect` and `Sign off` on the *Users* page always require confirmation; `Efficiency mode` prompts on first use (`"Do not ask me again"` synced to Settings).

### 4. Zero-Telemetry & Privacy-Preserving Local Storage Commitment

- **Zero outbound telemetry:** CtrlShiftEsc includes zero analytics SDKs, zero crash-reporting phone-home, zero license/activation beacons, and initiates zero unsolicited network connections. The only network activity occurs on explicit user invocation (e.g., `Search online` opening the user's browser, or user-initiated update check if configured).
- **Local-only persistence with secret-safe logging:**
  - Settings (`settings.json`), optional local App History (`app_history.db`), and rotating diagnostic logs (`max 5 × 5 MB`, default level `Warn`) reside strictly in OS-idiomatic user directories (`%APPDATA%`/`%LOCALAPPDATA%`, `~/Library/Application Support`/`~/Library/Logs`, `$XDG_CONFIG_HOME`/`$XDG_DATA_HOME`/`$XDG_STATE_HOME`).
  - Diagnostic logs and exported diagnostic `.zip` bundles MUST NEVER record process environment variables (`environ`), authentication tokens, or unredacted full command-line arguments of third-party processes.
  - Settings updates use atomic write-to-temp + `fsync` + rename to prevent corruption on power loss.

---

## Consequences

### Positive
- Minimizes OS security blast radius by keeping the GUI, Skia renderer, and baseline collectors permanently unprivileged.
- Eliminates PID-reuse mis-termination and stale-row mis-click hazards across all three OSes.
- Matches the privacy expectations of security-conscious developers, enterprise sysadmins, and open-source users (aligned with [SECURITY.md](../../../SECURITY.md)).

### Negative / Trade-Offs
- Certain OS metrics (Linux `/proc/<pid>/io` for other users, Linux `intel-rapl` energy, Windows ETW per-process network) display `PermissionDenied` (`—`) unless the user explicitly runs elevated.
- A tiny residual TOCTOU window theoretically remains between user-space start-time verification and kernel signal delivery on POSIX systems lacking `pidfd_open` (on Linux `>= 5.3`, `pidfd_open` + `pidfd_send_signal` can tighten this window further inside the Linux provider).

---

## Verification & Invariants

1. Rust integration tests spawn a short-lived child process, record its `(pid, start_time_ns)`, wait for exit, pass a mismatched `start_time_ns`, and assert `cse_process_action` returns `CseStatus::NotFound` without signaling any process.
2. UI tests verify that critical processes (`PID 0/1/4`, self PID, and platform critical names) disable unsafe actions or trigger the confirmation dialog when `confirmEndCriticalProcess` is enabled.
3. Static/dependency checks (`cargo-deny` / audit + CI) confirm zero telemetry/analytics crates or NuGet packages are introduced, and Windows manifests always enforce `asInvoker`.
