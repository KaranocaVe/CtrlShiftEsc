# ADR-0001: Backend Core Telemetry Stack

- **Status:** Accepted
- **Date:** 2026-12-25
- **Decision Makers:** CtrlShiftEsc Maintainers
- **Related Documents:** [Backend Survey](../../research/backend-survey.md) · [Backend Capability Matrix](../../research/backend-capability-matrix.md) · [License Review](../../research/license-review.md) · [Development Environment](../../development/environment.md)

---

## 1. Context

CtrlShiftEsc is an MIT-licensed, cross-platform desktop task manager (macOS, Windows, and Linux) modeled after Windows 11 Task Manager, with an Avalonia 12.2 / .NET 10 LTS frontend and a native telemetry backend. The backend must deliver Windows 11 Task Manager-class depth across ten subsystems—CPU, Memory, Disk & Storage, Network, GPU, Processes, Process Control, Startup Apps, User Sessions, and Services—while satisfying strict operational constraints:

- **Low runtime overhead:** Stay well below 1% CPU at 1 Hz polling across 300–2,000 running processes, avoid GC churn across the FFI boundary, and never wake sleeping hybrid/Optimus laptop dGPUs or stall on hung network mounts or named pipes.
- **Unprivileged-first design:** Provide ≥85% of telemetry and process inspection as a standard user with zero kernel drivers (`WinRing0`/LHM explicitly out of scope), degrading gracefully via explicit per-metric availability states (`CseMetricAvailability`) rather than showing misleading zeros.
- **Clean MIT licensing:** Zero copyleft (`GPL`/`LGPL`/`AGPL`/`MPL`) or proprietary dependencies in the binary or build chain.
- **OS-accurate semantics:** Match native platform expectations (Activity Monitor `ri_phys_footprint` & memory pressure on macOS; Windows 11 Task Manager `WorkingSetPrivateSize`, live Turbo frequency, real pagefile usage, and per-engine GPU breakdowns on Windows; `/proc/diskstats` latency/active%, PSI memory pressure, DRM/NVML GPU metrics, and systemd D-Bus services on Linux).

Our source-level survey of 12 existing system monitoring codebases ([backend-survey.md](../../research/backend-survey.md)) and 30+ Rust crates proved that no single upstream crate fulfills all ten subsystems without accuracy or performance defects.

---

## 2. Options Considered

### Option A: Pure `sysinfo 0.40.5` Only
Rely exclusively on `sysinfo 0.40.5` across all three operating systems.
- **Pros:** Minimal custom OS code; single MIT dependency.
- **Cons (Disqualifying):** Verified source defects and hard gaps: Windows `Process::kill_with` spawns `taskkill.exe`; Windows per-PID GPU polling dynamically adds/removes 2 wildcard PDH counters per PID and truncates multi-segment VRAM via scalar `.get()`; Windows `swap_used` computes commit-minus-RAM rather than actual pagefile usage; macOS per-process GPU walks the entire IORegistry from root and omits GPU memory; macOS `Process::memory()` reports inflated RSS instead of `ri_phys_footprint`; macOS CPU frequency is a static cached P-core ceiling; Linux NVML wakes sleeping Optimus dGPUs; no CPU caches/power, no disk IOPS/latency/active%, no per-engine GPU, no thread counts on macOS/Windows, and zero Startup Apps, User Sessions, or Services.

### Option B: Pure From-Scratch OS Collectors (No `sysinfo` / `macmon`)
Write every subsystem directly against Win32/NT, Linux `/proc`/`/sys`, and macOS Mach/IOKit/IOReport from scratch.
- **Pros:** Total control over every syscall and struct.
- **Cons (Disqualifying):** High upfront engineering cost and severe ongoing maintenance risk—most acutely on Apple Silicon, where Apple regularly shifts `pmgr`/`pmgr-child` DVFS properties and `AppleCLPC` / `IOReport` energy channels across macOS 26/27+ and M1–M6 SoC generations. Re-implementing baseline cross-platform NIC/volume/user discovery adds hundreds of lines of commodity code with no competitive differentiation.

### Option C: Wrap Non-Rust Projects via FFI (`fastfetch`, `btop`, `System Informer phlib`, `gopsutil`, `Stats`)
Embed or FFI-link existing C, C++, Go, or Swift monitoring codebases.
- **Pros:** Reuse mature platform collectors.
- **Cons (Disqualifying):** Every candidate fails technical or licensing gates: `nvtop` is `GPL-3.0-or-later`; `fastfetch` requires GNU C23 (incompatible with MSVC Rust builds), mutates global `FFinstance` singleton state, has unsafe static caches, and embeds LGPL-2.1 `IntelMSR.bin`; `System Informer`'s `phlib` statically links GPLv2/LGPL third-party archives and includes GPLv3-derived `exprodid.h`; `btop`/`btop4win` are `Apache-2.0` (and `btop4win` is stagnant and dependent on WinRing0/LHM); Go/Python/Swift runtimes cannot be embedded cleanly alongside .NET 10 in a lightweight desktop tool.

### Option D: Pure C#/.NET 10 P/Invoke Collectors Inside the UI Process
Implement OS telemetry directly in C# using `[LibraryImport]` / CsWin32 without a Rust core.
- **Pros:** Single language and build toolchain; no FFI boundary.
- **Cons:** Sacrifices direct Cargo reuse of `sysinfo 0.40.5`, `macmon 0.13.0`, `nvml-wrapper 0.13`, `procfs`, `rustix`, `nix`, `zbus`, `plist`, and `smbios-lib`; introduces tedious unsafe pointer/ioctl/Mach/CoreFoundation marshalling on Linux and macOS; increases managed GC allocation pressure when parsing thousands of `/proc` files every second.

### Option E (Selected): Layered Rust Core (`sysinfo 0.40.5` + `macmon 0.13.0` + `nvml-wrapper 0.13` + Thin OS Providers)
Build a dedicated Rust `cdylib` (`ctrlshiftesc-core`) using `sysinfo 0.40.5` as the selective cross-platform baseline, `macmon 0.13.0` (`default-features = false`) on macOS Apple Silicon, `nvml-wrapper 0.13` for NVIDIA GPUs on Linux/Windows, and thin, clean-room OS providers (`windows`, `procfs`/`rustix`/`nix`/`zbus`, `libc`/`mach2`/`objc2-*`/`sysctl`/`plist`) for gaps and defective upstream paths, exposed over a single-call flat arena C ABI (`csbindgen 1.9.8`).

---

## 3. Decision

**We adopt Option E: a layered Rust Core (`ctrlshiftesc-core`) compiled as a `cdylib` and consumed by the Avalonia 12.2 / .NET 10 UI via a flat binary arena C ABI.**

### 3.1 Core Dependency Architecture

| Layer | Selected Crates (All MIT-Compatible) | Ownership Scope |
|---|---|---|
| **Cross-Platform Baseline** | `sysinfo 0.40.5` (`default-features = false`, selective features), `starship-battery 0.12`, `listeners 0.6`, `smbios-lib 0.9`, `raw-cpuid 11.6` (x86/x64), `file_icon_provider 1.0.3`, `freedesktop-icons 0.4` | Base NICs (64-bit counters, IP/MAC/MTU/link speed/operstate), mounted volumes, OS/host info, user resolution, battery, on-demand listening ports, SMBIOS hardware tables, native app icons. |
| **Apple Silicon Hardware (`macos` + `aarch64`)** | **`macmon 0.13.0`** (`default-features = false` — pulls only `core-foundation`, `libc`, `serde`, `serde_json`) | Live per-core/tier CPU & GPU frequencies (DVFS + `IOReport`), CPU/GPU/ANE/DRAM/Package power (macOS 27 `AppleCLPC` + `PMP` + SMC resilient), SMC/IOHID temps & fans, unified GPU memory (`Alloc`/`In use`), wired/compressed RAM, Activity Monitor memory pressure %. |
| **NVIDIA GPU (`linux` + `windows`)** | **`nvml-wrapper 0.13`** (runtime `dlopen`, no CUDA SDK link dep) | Dedicated VRAM, utilization, encoder/decoder utilization, temp, power, clocks, and deduplicated per-process GPU memory/utilization (`max(usedGpuMemory)` across Graphics/Compute/MPS). |
| **Linux Thin Provider** | `procfs 0.18`, `rustix 1.1`, `nix 0.31`, `zbus 6.8`, `zbus_systemd 0.26201` | `/proc/meminfo` (cached/buffers/committed/slab) & `/proc/pressure/memory` (PSI), `/proc/diskstats` (active%/IOPS/await ms), `/proc/<pid>` fast `openat` (`num_threads`, optional `smaps_rollup` PSS/Private, cgroups), PCI D3-guarded `hwmon` & NVML, AMD sysfs + Intel `i915`/`xe` DRM ioctls & `fdinfo`, unprivileged `/run/udev/data/+dmi:id` & `UDisks2` SMART, `pidfd_open`/`pidfd_send_signal`, `sched_setaffinity`/`setpriority`, `systemd1` services, `login1` sessions, XDG `.desktop` startup apps. |
| **Windows Thin Provider** | `windows 0.101` (pinned within `sysinfo`'s `<0.102` range for zero crate duplication) | Unified persistent PDH / Perflib V2 batch (live CPU Turbo %, real pagefile %, `\PhysicalDisk(*)`, single wildcard `\GPU Engine(*)` & `\GPU Process Memory(*)`), DXGI Local+NonLocal VRAM & D3DKMT adapter perf, `K32GetPerformanceInfo` (Commit/Pools/Cache), multi-group `NtQuerySystemInformationEx` (>64 CPUs), `SystemProcessInformation` (`WorkingSetPrivateSize`, RS3+ `DiskCounters`, `ProcessSequenceNumber`, inline thread count), Win11 24H2+ `ProcessNetworkIoCounters`, handle-pinned `TerminateProcess`/`NtSuspendProcess`/`SetPriorityClass`/EcoQoS/`SetProcessAffinityMask`, timeout-isolated handle queries, SCM services, Registry `Run`+`StartupApproved`, WTS sessions. |
| **macOS Thin Provider** | `libc 0.2`, `mach2 0.8`, `objc2 0.6`, `objc2-core-foundation 0.3`, `objc2-io-kit 0.3`, `sysctl 0.7`, `plist 1.11` | `proc_pid_rusage(RUSAGE_INFO_V6)` (`ri_phys_footprint`, `ri_energy_nj`, `ri_diskio_*`, `ri_uuid`), `sysctl("hw.tbfrequency")` Rosetta-safe CPU scaling, `PROC_PIDTASKINFO` thread count, `responsibility_get_pid_responsible_for_pid` app grouping, targeted `IOAccelerator` child GPU walk, lazy PTY `nettop`, `proc_pidfdinfo` FD inspector, `IOBlockStorageDriver` IOPS/latency, `sysctl` cache sizes, `plist`+`launchctl` Services/Startup, `utmpx` sessions. |
| **FFI Boundary** | `csbindgen 1.9.8` (build-dep) | Single contiguous 8-byte-aligned `CseSnapshotBuffer` flat binary arena per tick (interned UTF-8 string pool, `CseSliceDesc` stride verification, `CseMetricAvailability` enum, panic firewall via `catch_unwind`, explicit `cse_snapshot_free`). |

### 3.2 Demand-Driven Sampling (`SamplingMask`)
Following `bottom`'s `UsedWidgets` architecture, `cse_collector_sample(handle, include_flags, out_buf)` accepts a bitmask corresponding to visible UI tabs and columns. Expensive probes (Linux DRM `fdinfo` scans, `smaps_rollup` PSS, macOS PTY `nettop`, listening port enumeration, handle lists, Services/Startup refreshes) execute **only** when requested by the active view, while static hardware discovery (SMBIOS, CPU caches, physical disk models, PCI topology) is cached at startup or refreshed on a 60-second slow cadence.

---

## 4. Consequences

### Positive
- **100% MIT compliance:** Zero copyleft or commercial licensing risk across all targets ([license-review.md](../../research/license-review.md)).
- **Future-proof Apple Silicon telemetry:** Depending on `macmon 0.13` via Cargo inherits upstream fixes for macOS 27+/28 and M5/M6+ `AppleCLPC` report IDs and `pmgr-child` layouts automatically without maintaining ~2,500 LoC of private Apple reverse engineering in-house.
- **Native OS fidelity:** Users see numbers matching Windows 11 Task Manager, macOS Activity Monitor, and Linux kernel metrics rather than lowest-common-denominator approximations.
- **Sub-millisecond zero-JSON FFI:** One flat arena allocation per tick eliminates serialization overhead and yields deterministic `.csesnap` binary fixtures for Avalonia Headless visual regression tests.
- **Crate deduplication:** Aligning on `objc2-core-foundation 0.3` / `objc2-io-kit 0.3` and `windows 0.101` shares exact dependency versions with `sysinfo 0.40.5`, keeping compile times and binary size tight.

### Negative & Trade-offs
- **MSRV 1.95 (Rust Edition 2024):** Required by `sysinfo 0.40.5`. Acceptable because CI and developer workstations target modern Rust (`1.99.1` verified on reference host).
- **macOS distribution outside Mac App Store:** Linking `libIOReport.dylib` (via `macmon`) and inspecting cross-process telemetry via `libproc` are incompatible with Apple's App Sandbox. CtrlShiftEsc will distribute on macOS via signed, notarized `.dmg` and Homebrew Cask—standard for macOS task monitors.
- **Platform-specific maintenance surface (~2,000–2,700 LoC total):** Thin OS providers for Linux, Windows, and macOS require cross-platform CI validation (`ubuntu-24.04`, `ubuntu-24.04-arm`, `windows-2025`, `windows-11-arm`, `macos-15`).

---

## 5. Known Mitigations & Mandatory Engineering Guardrails

Every known upstream hazard verified during source audits has a concrete architectural mitigation enforced from Milestone 1:

1. **ACPI D3 / D3cold Runtime Power-State Guard (Linux Hybrid/Optimus Laptops)**
   - *Hazard:* `sysinfo`'s Linux NVML and `hwmon` collectors—and naive DRM `fdinfo` sweeps—wake runtime-suspended discrete GPUs from D3cold every second, draining laptop batteries. Intel `xe` PMU `gt-actual-frequency` holds forcewake and prevents RC6 sleep.
   - *Mitigation:* Before calling `nvml-wrapper`, reading GPU `hwmon` files, or opening DRM `fdinfo`, inspect `/sys/bus/pci/devices/<bdf>/power/runtime_status == "active"` (or `power_state == "D0"`). Honor `autosuspend_delay_ms` cooldown windows on idle dGPUs, disable `sysinfo`'s Linux `gpu` path in favor of our guarded GPU router, and read Intel `xe` clocks from sysfs `act_freq` (never PMU).

2. **`.without_tasks()` & Selective `RefreshKind` on `sysinfo`**
   - *Hazard:* `ProcessRefreshKind::everything()` and `default()` default to `tasks: true`, forcing `sysinfo` on Linux to open `/proc/<pid>/task/<tid>` for every thread of every process (300 processes → 3,000+ entries) and re-read `environ`/`cwd`/`root` every tick.
   - *Mitigation:* Always configure `ProcessRefreshKind::nothing().with_cpu().with_memory().with_disk_usage().with_exe(UpdateKind::OnlyIfNotSet).with_cmd(UpdateKind::OnlyIfNotSet).with_user(UpdateKind::OnlyIfNotSet).without_tasks()`. Never enable `sysinfo` per-process GPU on Windows or macOS. Obtain thread counts at zero extra syscall cost from `/proc/<pid>/stat` field 20 (Linux), `PROC_PIDTASKINFO.pti_threadnum` (macOS), and `SystemProcessInformation.NumberOfThreads` (Windows); fetch full thread lists only on demand in a Process Details view.

3. **`ri_phys_footprint` on macOS (and Native Task Manager Memory Semantics Elsewhere)**
   - *Hazard:* `sysinfo::Process::memory()` reports POSIX RSS on macOS, which substantially over-reports memory compared to Activity Monitor, and omits `wired`/`compressed`/`purgeable`/`memory_pressure` at the system level.
   - *Mitigation:* Call `proc_pid_rusage(pid, RUSAGE_INFO_V6)` for `ri_phys_footprint` (default macOS Memory column), `ri_energy_nj` (per-process CPU power), and `ri_diskio_bytesread/written`; combine `macmon` / `host_statistics64` for Activity Monitor-exact `App + Wired + Compressed` RAM and `kern.memorystatus_level` pressure %. On Windows, default to `WorkingSetPrivateSize` (matching Win11 Task Manager); on Linux, expose RSS with opt-in `smaps_rollup` PSS/Private.

4. **Single Wildcard PDH / Perflib V2 GPU Query (and Unified PDH Batch) on Windows**
   - *Hazard:* `sysinfo 0.40.5` creates two dynamic PDH wildcard counters *per PID* on Windows (high PDH add/remove latency) and reads `gpu_memory` via scalar `.get()` (dropping multi-segment/multi-GPU allocations). Separately, `sysinfo` misreports Windows swap as `(CommitTotal - PhysicalTotal)`.
   - *Mitigation:* Maintain **one** persistent Windows PDH / Perflib V2 query batching:
     - `\GPU Engine(*)\Utilization Percentage` → parsed in a single pass by `luid_*`, `engtype_*`, and `pid_(\d+)` to populate overall adapter %, per-engine % (3D/Copy/VideoDecode/VideoEncode/Compute), and per-process GPU % (including elevated & PPL processes, completely unprivileged).
     - `\GPU Process Memory(*)\Local Usage` & `\Shared Usage` → aggregated per PID across all segments/LUIDs using full counter arrays (fixing scalar truncation).
     - `\Processor Information(_Total)\% Processor Performance` (live Turbo MHz), `\Paging File(_Total)\% Usage` (real pagefile usage), and `\PhysicalDisk(*)` (active%, IOPS, latency, throughput).
     - Subtract 64-bit Perflib V2 integers prior to `f64` conversion and re-initialize adapter LUIDs cleanly on DXGI/D3DKMT TDR driver resets.

5. **`(pid, start_time)` PID-Reuse Safety & TOCTOU-Free Process Control**
   - *Hazard:* Bare-PID caches (as in `neohtop`, `btop`, `nvtop`) attach stale names/icons to recycled PIDs and risk killing the wrong process from a 1-second-stale UI row; `sysinfo::Process::kill_with` on Windows spawns `taskkill.exe`.
   - *Mitigation:* Key all process state, icon requests, and FFI mutations (`cse_process_action`) by `(pid, monotonic_start_time_ns)` (augmented by Mach `ri_uuid` on macOS and RS3+ `ProcessSequenceNumber` on Windows). Enforce TOCTOU-free process control:
     - **Linux (5.1+):** `pidfd_open(pid, 0)` → verify `/proc/<pid>/stat` raw `starttime` (anchored via `rfind(b')'`) → `pidfd_send_signal(pidfd, sig)`.
     - **Windows:** `OpenProcess(access | PROCESS_QUERY_LIMITED_INFORMATION)` → verify `GetProcessTimes().CreationTime` *while holding the open handle* → `TerminateProcess` / `NtSuspendProcess` / `NtResumeProcess` (zero `taskkill.exe` spawning). Close query handles immediately on snapshot processes (`NumberOfThreads == 0 && PebBaseAddress != NULL`).
     - **macOS:** Re-verify `p_starttime` immediately before `libc::kill`.

6. **Complementary Correctness & Stability Guardrails**
   - **macOS Targeted `IOAccelerator` Walk & Queue-Count Guard:** Walk only direct children of `IOAccelerator` services (never `IORegistryGetRootEntry`), and re-baseline per-process `AppUsage` deltas whenever `queue_count` changes or `cur < prev`.
   - **Rosetta 2 Timebase Accuracy:** Scale macOS `PROC_PIDTASKINFO` times using `sysctl("hw.tbfrequency")` rather than `mach_timebase_info` (avoids the 41.67× Rosetta 2 error and integer `125/3` truncation).
   - **Monotonic Clocks & Sleep/Wake Resets:** Compute all rate deltas with `CLOCK_UPTIME_RAW` (macOS), `CLOCK_MONOTONIC` (Linux), and `QueryUnbiasedInterruptTime` (Windows); re-baseline accumulators whenever `elapsed > 3 * interval` or upon OS wake notifications; clamp all counter deltas per field (`max(0, t2 - t1)`) to eliminate Linux `iowait` regression spikes and counter-reset underflows.
   - **Blocking-Syscall Isolation:** Pipeline volume `statvfs` asynchronously so stalled NFS/SMB/FUSE mounts never block sampling; isolate Windows `NtQueryObject(ObjectNameInformation)` on `File` handles behind a reused syscall-only timeout worker pool (100 ms–1 s) to prevent synchronous named-pipe kernel deadlocks.

---

## 6. Verification & Exit Criteria

1. `cargo deny check licenses bans advisories` passes in CI with zero copyleft/banned crates.
2. Compile-time Rust `size_of` / `align_of` assertions and mirrored C# xUnit ABI tests pass on all 6 target platforms (`win-x64`, `win-arm64`, `osx-arm64`, `osx-x64`, `linux-x64`, `linux-arm64`).
3. Overhead benchmark on an idle desktop verifies `< 1.0%` total CPU (core + UI) at 1 Hz polling and zero steady-state Gen2 GC spikes or native buffer leaks over a 10-minute soak test.
4. Platform correctness tests verify PID-reuse rejection, macOS `ri_phys_footprint` parity with Activity Monitor, Windows PDH single-pass GPU & pagefile accuracy, and Linux ACPI D3 non-wake behavior.
