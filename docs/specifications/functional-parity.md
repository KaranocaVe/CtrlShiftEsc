# Functional Parity Specification

**Scope:** Master cross-platform parity contract for **CtrlShiftEsc** across **Windows 11**, **macOS**, and **Linux** relative to the [Windows 11 Task Manager Reference Study](../research/windows-task-manager.md).

---

## 1. Fidelity vs. Platform Honesty Rule

CtrlShiftEsc replicates Windows 11 Task Manager's information architecture, Fluent 2 visual language, interaction grammar, keyboard shortcuts, and telemetry density across all three desktop platforms while enforcing one hard engineering boundary:

> **Never fabricate Windows kernel abstractions on macOS or Linux.** Every feature falls into one of four explicit classifications below. Where an OS lacks a native concept or blocks an action without privileges, CtrlShiftEsc either maps to the authentic native subsystem with honest terminology or hides/disables the control with an explanatory tooltip (see [ADR-0004](../architecture/decisions/ADR-0004-capability-detection-and-metric-availability.md)).

### Parity Classification Legend

| Tag | Meaning |
|---|---|
| **Exact Parity** | Identical UX, interaction model, and metric/action semantics across platforms. |
| **Native Adaptation** | Unified Fluent surface backed by authentic OS-native APIs and OS-accurate labels/tooltips. |
| **Windows-Only** | Genuine Windows-specific subsystem or kernel diagnostic; omitted cleanly (or disabled with tooltip) on macOS/Linux. |
| **Extension** | Deliberate cross-platform capability added by CtrlShiftEsc beyond native Windows 11 Task Manager. |

---

## 2. Global Shell, Chrome & Navigation

| Feature | Classification | Windows | macOS | Linux |
|---|---|---|---|---|
| **Mica / Acrylic Window Shell** | Native Adaptation | Mica (`TransparencyLevelHint="Mica, AcrylicBlur, Transparent"`) with `#F3F3F3` / `#202020` fallback | Native macOS window vibrancy (`NSVisualEffectMaterialWindowBackground`) with solid fallback | Compositor transparency where available, clean solid `#F3F3F3` / `#202020` fallback |
| **Title Bar (`48 px`) & Window Controls** | Native Adaptation | Left app icon + title, centered search, right Min/Max/Close | Left traffic lights (`76 px` inset) + app identity, centered search | Left app icon + title, centered search, right Min/Max/Close |
| **Integrated Search (`Alt+F` / `Cmd+F`)** | Exact Parity | Filters active page (disabled on Performance); carries across filterable tabs; auto-expands matched parent rows | Same (`Cmd+F` and `Alt+F`) | Same (`Alt+F` and `Ctrl+F`) |
| **Collapsible `NavigationView` (8 pages)** | Exact Parity | Auto breakpoints (`≥1008` / `641–1007` / `≤640 px`) | Same | Same |
| **Always on top** | Exact Parity | `HWND_TOPMOST` | `NSFloatingWindowLevel` | `_NET_WM_STATE_ABOVE` |
| **Minimize on use** | Exact Parity | Minimizes after `Switch to` | Same | Same |
| **Hide when minimized (Tray / Menu Bar)** | Native Adaptation | Windows System Tray with live mini CPU bar icon | macOS Menu Bar status item with live mini CPU bar icon | AppIndicator / StatusNotifierItem tray icon |
| **Momentary `Ctrl`-Hold Pause** | Exact Parity | Freezes table redraw/re-sort only; ring buffers continue | Hold `Control` (identical semantics) | Hold `Ctrl` (identical semantics) |
| **Explicit Update Speed (`High`/`Normal`/`Low`/`Paused`)** | Exact Parity | `0.5s` / `1.0s` / `4.0s` / `∞` + `F5` manual refresh | Same (`Cmd+R` / `F5`) | Same |
| **Run New Task (`Alt+N` / `Cmd+N`)** | Native Adaptation | Editable MRU dialog; elevated via `ShellExecuteEx` `runas` | Editable MRU dialog; elevated via Authorization / `osascript` prompt | Editable MRU dialog; elevated via `pkexec` (annotated if non-interactive) |

---

## 3. Page 1: Processes

| Feature | Classification | Windows | macOS | Linux |
|---|---|---|---|---|
| **3-Tier Grouping (`Group by type`)** | Native Adaptation | `Apps` (`IsWindowVisible`/UWP), `Background processes`, `Windows processes` (Session 0 / `%SystemRoot%`) | `Apps` (`NSApplicationActivationPolicyRegular`), `Background processes` (LaunchAgents/user helpers), `System processes` (`kernel_task`, `launchd`, `/System`, root/`_` daemons) | `Apps` (active X11/Wayland top-level windows / desktop apps), `Background processes` (`systemd --user`/user workers), `System processes` (PID 1/2, kernel threads, `UID < UID_MIN`) |
| **Multi-Process App Folding & Rollup** | Native Adaptation | Groups multi-window/multi-process apps; sums CPU/Mem/Disk/Net/GPU | Groups via `responsibility_get_pid_responsible_for_pid` + outermost `.app` bundle | Groups via parent/child & `systemd` `app-*.scope` cgroup / `.desktop` match |
| **Dual-Line Summary Header (`52 px`)** | Exact Parity | System `%` over `CPU`, `Memory`, `Disk`, `Network`, `GPU`, `NPU` | Same (NPU omitted unless hardware exposes per-PID telemetry) | Same (NPU omitted unless exposed) |
| **Standardized CPU % (`0–100%`)** | Exact Parity | 24H2/25H2 normalized formula across total logical CPUs | Same normalized default (documented in tooltip vs Activity Monitor's `0–N×100%`) | Same normalized default (documented in tooltip vs `top`) |
| **Memory Column (Default `Values` / `Percents`)** | Native Adaptation | Active private working set (`WorkingSetPrivateSize`) | Physical footprint (`proc_pid_rusage(RUSAGE_INFO_V6).ri_phys_footprint`) | PSS (`smaps_rollup`) when readable, else RSS |
| **Disk Column (`MB/s` / `%`)** | Native Adaptation | `GetProcessIoCounters` (or ETW disk-only if elevated) | `proc_pid_rusage` (`ri_diskio_bytesread/written`) | `/proc/<pid>/io` (self/elevated; `PermissionDenied` `—` for other users) |
| **Network Column (`Mbps` / `%`)** | Native Adaptation | ETW `EVENT_TRACE_FLAG_NETWORK_TCPIP` when elevated; `PermissionDenied` `—` when unprivileged | Lazy PTY-attached `/usr/bin/nettop` (unprivileged, spawned only when column visible) | `PermissionDenied` `—` without `CAP_NET_RAW`/eBPF privileges |
| **GPU & GPU Engine Columns** | Native Adaptation | Single wildcard PDH `\GPU Engine(*)` + `\GPU Process Memory(*)` | Targeted `IOAccelerator` direct-child walk (single `GPU 0` on UMA) | NVML + DRM `fdinfo` (`amdgpu`/`i915`/`xe`, view-gated) |
| **Power Usage & Power Usage Trend** | Native Adaptation | EMI / composite CPU+GPU+Disk categorical impact (`Very low`..`Very high`) | Composite energy impact (`ri_energy_nj` + GPU/Disk; honestly labeled in tooltip) | Composite CPU+GPU+Disk estimate (honestly labeled in tooltip) |
| **NPU & NPU Engine Columns** | Windows-Only | Win11 24H2+ WDDM MCDM NPU | Hidden unless OS exposes per-PID NPU utilization | Hidden unless OS exposes per-PID NPU utilization |
| **5-Tier Heatmap Shading** | Exact Parity | Classic Amber default + optional Win11 System Accent dynamic mode | Same | Same |
| **Efficiency Mode (`Alt+V`)** | Native Adaptation | `IDLE_PRIORITY_CLASS` + `PROCESS_POWER_THROTTLING_EXECUTION_SPEED` (EcoQoS); disabled on group parents & critical OS procs | `setpriority(PRIO_DARWIN_PROCESS, pid, PRIO_DARWIN_BG)` (E-core + background I/O); disabled on group parents & critical OS procs | `setpriority(PRIO_PROCESS, pid, 19)` + `ioprio_set(IOPRIO_CLASS_IDLE)`; disabled on group parents & critical OS procs |
| **End Task (`Del` / `Alt+E`)** | Native Adaptation | `WM_CLOSE` (Apps) / `TerminateProcess` (background/force) | AppleEvent Quit (Apps) / `SIGTERM` → `SIGKILL` | `SIGTERM` → `SIGKILL` |
| **Switch To / Window Controls** | Native Adaptation | `ShowWindow` / `SetForegroundWindow` | `NSRunningApplication.activate` / `AXUIElement` | EWMH / compositor window activation (when supported) |
| **Create Live Kernel Memory Dump** | Windows-Only | Available on `System` (PID 4) only | Hidden | Hidden |
| **Create Memory Dump File** | Native Adaptation | `MiniDumpWriteDump` to `%TEMP%\<name>.DMP` | Optional user-space sample if permitted; otherwise disabled with tooltip | Optional `gcore`/user dump if tool present & permitted; otherwise disabled |
| **Open File Location & Properties** | Native Adaptation | File Explorer + native `SHObjectProperties` | Finder (`open -R`) + in-app Process Inspector sheet | `org.freedesktop.FileManager1.ShowItems` + in-app Process Inspector sheet |
| **`Command line` & `Architecture` in Processes** | Extension | Optional columns (`x64`, `ARM64`, `x86`) | Optional columns (`ARM64`, `x64`, `ARM64 (Rosetta 2)`) | Optional columns (`x64`, `ARM64`, etc.) |

---

## 4. Page 2: Performance

| Feature | Classification | Windows | macOS | Linux |
|---|---|---|---|---|
| **Left Sidebar Sparkline Tiles (`64 px`) & `Hide graphs`** | Exact Parity | 60-tick mini sparklines for CPU, Memory, Disk `0..N`, NICs, GPU `0..N`, NPU `0` | Same (for detected subsystems) | Same (for detected subsystems) |
| **60-Tick Scrolling Graphs + Grid Phase** | Exact Parity | 61-sample ring buffer; scrolling 6-tick vertical grid; dynamic span label (`30s`/`60s`/`4m`) | Same | Same |
| **Summary View & Graph Summary View** | Exact Parity | Sidebar-only compact mode & graph-only compact mode + double-click toggle | Same | Same |
| **CPU View (`Overall`, `Logical processors`, `NUMA`, `Show kernel times`)** | Native Adaptation | Full metrics + live Turbo frequency via PDH `% Processor Performance`; `Handles` | Live per-core/tier freq & power via `macmon` (Apple Silicon); `Open file descriptors`; hybrid tier tooltip (`P`/`E`/`S` cores) | Live `scaling_cur_freq`; `Open file descriptors` (`/proc/sys/fs/file-nr`); cgroup quota awareness |
| **Memory View + 4-Segment Composition Bar** | Native Adaptation | `In use (Compressed)`, `Available`, `Committed`, `Cached`, `Paged pool`, `Non-paged pool`; `MT/s` via SMBIOS; exact Win composition segments | `In use (Compressed)`, `Available`, `Swap used`, `Cached`, **`Wired memory`**, **`App memory`**, **`Memory pressure %`** (`macmon`); honest macOS segment mapping | `In use`, `Available`, `Swap used` / `Committed_AS`, `Cached`, **`Buffers`**, **`Kernel slab`**, **PSI memory pressure**; `MT/s` via DMI if readable |
| **Disk `0..N` (Physical Disks)** | Native Adaptation | `Disk 0 (C:)` via PDH `\PhysicalDisk(*)` + `IOCTL_STORAGE_QUERY_PROPERTY`; Active % + Transfer rate (Read solid / Write dashed) | `Disk 0 (Macintosh HD)` via IOKit `IOBlockStorageDriver` + `IOBlockStorageDevice` | `Disk 0 (/)` via `/proc/diskstats` + `/sys/block/*` |
| **Network (`Ethernet` / `Wi-Fi`)** | Native Adaptation | `sysinfo::Networks` + `GetAdaptersAddresses` + `WlanQueryInterface`; Recv solid / Send dashed | `sysinfo::Networks` + `SCNetworkInterface` / `CoreWLAN` (SSID gated on Location permission) | `sysinfo::Networks` + `/sys/class/net` + `rtnetlink`/NetworkManager |
| **GPU `0..N` (Engines + Memory)** | Native Adaptation | DXGI (Local + Shared VRAM) + PDH 2×2 engines (`3D`, `Copy`, `Decode`, `Encode`) + NVML temp/power/clocks | Apple Silicon: `macmon` + `AGXAccelerator` single **`Unified GPU memory usage`** (never fake Dedicated VRAM) + temp/power/freq + `Metal` version; Intel Mac: `sysinfo::Gpus` | NVML (with ACPI D3cold sleep guard!) + AMD sysfs + Intel `i915`/`xe` DRM VRAM & per-engine `fdinfo` + `Vulkan / OpenGL` version |
| **NPU `0`** | Windows-Only | Shown when WDDM MCDM NPU present (24H2+) | Omitted (ANE power shown in Apple Silicon telemetry summary where relevant, never fake NPU % graph) | Omitted unless DRM accel NPU exposes utilization |
| **Open Resource Monitor** | Windows-Only | Launches `resmon.exe` | Hidden | Hidden |
| **`Copy` Structured Plain-Text Summary** | Exact Parity | Tab-delimited Win11 format | Same format with platform-honest field names | Same format with platform-honest field names |

---

## 5. Page 3: App History

| Feature | Classification | Windows | macOS | Linux |
|---|---|---|---|---|
| **Provenance Banner** | Native Adaptation | `Resource usage since <date>` (SRUM when accessible; local SQLite fallback labeled honestly) | `Tracked by CtrlShiftEsc since <date> (local session history)` (SQLite `app_history.db`, flushed every 60s & on exit) | `Tracked by CtrlShiftEsc since <date> (local session history)` (SQLite `app_history.db`) |
| **Default Columns** | Native Adaptation | `Name`, `CPU time`, `Network`, `Metered network`, `Tile updates` | `Name`, `CPU time`, `Network`, **`Disk I/O`** (`Tile updates` omitted; `Metered network` optional) | `Name`, `CPU time`, `Network`, **`Disk I/O`** (`Tile updates` omitted; `Metered network` optional) |
| **Delete Usage History & `Show history for all processes`** | Exact Parity | Clears ledger + resets date; toggles UWP-only vs all Win32+UWP | Clears local SQLite ledger; toggles GUI `.app` vs all executables | Clears local SQLite ledger; toggles desktop GUI apps vs all executables |

---

## 6. Page 4: Startup Apps

| Feature | Classification | Windows | macOS | Linux |
|---|---|---|---|---|
| **Boot Time Header Subtitle** | Native Adaptation | `Last BIOS time: X.X seconds` (`FwPOSTTime`) | **Omitted** (macOS does not expose BIOS POST time) | `Last boot time: X.X seconds` (`org.freedesktop.systemd1` timestamps when available; omitted otherwise) |
| **Discovery Sources** | Native Adaptation | `HKCU`/`HKLM` `Run`/`RunOnce`, Startup folders, AppX `StartupTask`, optional logon Scheduled Tasks | `~/Library/LaunchAgents`, `/Library/LaunchAgents`, Login Items / BTM (`sfltool dumpbtm` inspection) | `~/.config/autostart/*.desktop`, `/etc/xdg/autostart/*.desktop`, `~/.config/systemd/user/*.wants/*.service` |
| **Non-Destructive `Enable` / `Disable`** | Native Adaptation | Writes `Explorer\StartupApproved\*` binary flag (`0x02`/`0x03`) or AppX `StartupTask`; UAC shield for `HKLM` | `launchctl enable/disable gui/<uid>/<label>`; opens System Settings → Login Items if Apple BTM blocks third-party mutation; `/System` SIP entries read-only | Writes `Hidden=true` override in `~/.config/autostart/` (zero root); D-Bus `EnableUnitFiles`/`DisableUnitFiles` for `systemd --user` |
| **Startup Impact Column** | Native Adaptation | ETW-measured (`High`/`Medium`/`Low`/`None`/`Not measured`) | `Not measured` unless observed at launch | `Not measured` unless observed at launch |

---

## 7. Page 5: Users

| Feature | Classification | Windows | macOS | Linux |
|---|---|---|---|---|
| **Active Session Enumeration** | Native Adaptation | `WTSEnumerateSessionsW` + `ProcessIdToSessionId` | `utmpx` (`getutxent`) + `SCDynamicStoreCopyConsoleUser` + UID grouping | `org.freedesktop.login1` (`zbus_systemd::login1`) + `/proc/<pid>/cgroup` session mapping (fallback `utmp`) |
| **Per-User Resource Rollup & Expandable Processes** | Exact Parity | Summed `CPU`, `Memory`, `Disk`, `Network` (+ optional `GPU`/`NPU`) with heatmaps | Same | Same |
| **Disconnect Action** | Native Adaptation | `WTSDisconnectSession` (with confirmation) | **Disabled** (tooltip: *"Session disconnect is not supported on macOS"*; never mislabeled as Lock Screen) | Enabled for remote/seat sessions where supported; disabled on unsupported local TTYs |
| **Sign Off Action** | Native Adaptation | `WTSLogoffSession` (strong confirmation) | Current user via AppleEvent `kAELogOut` (confirmed); other users disabled without privileges | `login1.Manager.TerminateSession` (Polkit auth for other users; strong confirmation) |
| **Manage User Accounts** | Native Adaptation | Windows Settings → Accounts | System Settings → Users & Groups | Desktop environment Users settings (if present) |

---

## 8. Page 6: Details

| Feature | Classification | Windows | macOS | Linux |
|---|---|---|---|---|
| **Flat High-Density PID Grid (No Grouping / No Heatmaps)** | Exact Parity | `28 px` rows, `36 px` header, 7 default columns | Same | Same |
| **Columns (`Select columns` modal)** | Native Adaptation | Full Win11 catalog including `CPU Utility`, `Handles`, `USER/GDI objects`, `Paged/NP pool`, `UAC virtualization` | Maps `Handles` → `File descriptors`, `Memory` → `Physical footprint`, `Base priority` → `Nice`, `Package name` → `Bundle ID`; hides Win-only columns | Maps `Handles` → `File descriptors`, `Memory` → `PSS / RSS`, `Base priority` → `Nice`; adds container/cgroup tag; hides Win-only columns |
| **End Process Tree (`Shift+Del`)** | Exact Parity | Verified `(pid, start_time_ns)` bottom-up termination + confirmation | Same | Same |
| **Set Priority** | Native Adaptation | 6 Win32 priority classes (`Realtime`..`Low`) | `nice` presets (`-10` [root], `-5` [root], `0`, `+10`, `+19`) | `nice` presets (`-10` [root], `-5` [root], `0`, `+10`, `+19`) |
| **Set Affinity** | Native Adaptation | `SetProcessAffinityMask` (`<All Processors>` + `CPU 0..N-1`) | **Disabled** (tooltip: *"macOS XNU kernel does not expose deterministic per-core CPU affinity pinning to user-space processes"*) | `sched_setaffinity` (`<All Processors>` + `CPU 0..N-1`) |
| **Analyze Wait Chain** | Native Adaptation | Windows Wait Chain Traversal API (`GetThreadWaitChain`) | **Disabled** cleanly unless privileged stackshot support is enabled (never faked) | Inspects `/proc/<pid>/task/*/wchan` & `/proc/<pid>/stack` (when readable) |
| **Suspend / Resume Process** | Extension | `NtSuspendProcess` / `NtResumeProcess` (disabled on self & critical OS procs) | `SIGSTOP` / `SIGCONT` (disabled on self & critical OS procs) | `SIGSTOP` / `SIGCONT` (disabled on self & critical OS procs) |
| **Parent PID (`PPID`) Column** | Extension | Optional column | Optional column | Optional column |
| **Go to Service(s)** | Native Adaptation | Jumps to SCM services hosted by PID (`svchost.exe`) | Jumps to `launchd` jobs matching PID | Jumps to `systemd` unit matching `MainPID` |

---

## 9. Page 7: Services

| Feature | Classification | Windows | macOS | Linux |
|---|---|---|---|---|
| **Service Manager Backend** | Native Adaptation | Win32 **Service Control Manager (SCM)** | **`launchd`** (`launchctl` + `.plist`) | **`systemd`** (`org.freedesktop.systemd1` via `zbus`) |
| **Scope Filter** | Native Adaptation | Unified SCM view | Header pill: `All`, `User (gui)`, `System` | Header pill: `All`, `System`, `User` |
| **Default Columns** | Native Adaptation | `Name`, `PID`, `Description`, `Status`, `Group` | `Label`, `PID`, `Domain`, `Status`, `Type` | `Unit`, `PID`, `Description`, `Status`, `Scope` |
| **Lifecycle Actions (`Start`/`Stop`/`Restart`)** | Native Adaptation | `StartService`/`ControlService` (UAC elevation on demand) | `launchctl kickstart`/`kill SIGTERM`/`kickstart -k` (SIP `/System` jobs read-only) | `StartUnit`/`StopUnit`/`RestartUnit`/`Reload` (Polkit D-Bus auth for `system`; unprivileged for `user`) |
| **Open External Manager / Definition** | Native Adaptation | `Open Services` (`services.msc`) | `Reveal plist in Finder` | `Open unit file` |

---

## 10. Page 8: Settings

| Feature | Classification | Windows | macOS | Linux |
|---|---|---|---|---|
| **General, Window Management, Theme, Account Name, All-Process History** | Exact Parity | Matches Win11 Settings cards | Same | Same |
| **Live Kernel Memory Dump Settings Expander** | Windows-Only | Visible | Hidden | Hidden |
| **Language (`System` / `English` / `简体中文`)** | Extension | Instant hot-swap | Same | Same |
| **Row Density (`Default 32px` / `Compact 24px`)** | Extension | Applies to all tables | Same | Same |
| **Heatmap Style (`Classic Amber` / `System Accent`)** | Extension | Instant switch | Same | Same |
| **Safety Confirmation Toggles (Critical Procs & Efficiency Mode)** | Exact Parity / Extension | Default ON; syncs with dialogs | Same | Same |
| **Diagnostics & Data (Log level, Open logs, Export `.zip`, Clear DB, Restore defaults)** | Extension | `%APPDATA%` / `%LOCALAPPDATA%` | `~/Library/Application Support` / `~/Library/Logs` | `$XDG_CONFIG_HOME` / `$XDG_DATA_HOME` / `$XDG_STATE_HOME` |

---

## 11. Summary of Intentionally Omitted OS-Exclusive Features

| Feature | Target Platforms | UI Treatment | Rationale |
|---|---|---|---|
| `Live kernel memory dump` (PID 4 & Settings expander) | macOS, Linux | **Hidden** | Windows kernel-specific diagnostic format (`LiveKernelDumps`). |
| `USER objects`, `GDI objects`, `UAC virtualization`, `OS context` | macOS, Linux | **Hidden** | Win32 window-station and UAC kernel concepts with no POSIX analog. |
| `Paged pool` / `Non-paged pool` | macOS, Linux | **Replaced** by native `Wired`/`App memory` (macOS) and `Buffers`/`Kernel slab` (Linux) | Authentic kernel memory models prevent misleading labels. |
| `Tile updates` (App history) | macOS, Linux | **Replaced** by `Disk I/O` | Legacy Windows Live Tile UWP metric. |
| `Open Resource Monitor` / `Open Services (services.msc)` | macOS, Linux | **Hidden** (Services offers `Reveal plist` / `Open unit file`) | Windows-only MMC/system utilities. |
| `Last BIOS time` | macOS | **Hidden** | macOS does not expose firmware POST duration to userspace. |
| `Set processor affinity` | macOS | **Disabled with tooltip** | XNU kernel provides no deterministic user-space CPU core pinning API. |
| `Disconnect` user session | macOS | **Disabled with tooltip** | macOS lacks Windows Terminal Services detached-session disconnect semantics; Lock Screen is distinct. |
| `Dedicated GPU memory` chart | Apple Silicon UMA | **Replaced** by `Unified GPU memory usage` | Unified Memory Architecture has no separate physical VRAM pool. |
