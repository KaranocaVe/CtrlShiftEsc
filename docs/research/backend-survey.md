# Backend Telemetry Ecosystem Survey

**Project:** CtrlShiftEsc (MIT-licensed cross-platform desktop task manager for macOS, Windows, and Linux)  
**Survey Date:** 2026-12-25  
**Methodology:** Direct shallow-clone (`git clone --depth 1`) source audits of 12 candidate system monitoring projects across Rust, C, C++, Go, Python, and Swift/Objective-C, supplemented by live GitHub API and crates.io metadata verification across 30+ supporting Rust crates.  
**Related Documents:** [Backend Capability Matrix](./backend-capability-matrix.md) · [License Review](./license-review.md) · [ADR-0001: Backend Core Stack](../architecture/decisions/ADR-0001-backend-core-stack.md)

---

## 1. Executive Summary

Source inspection across all 12 candidates yields four concrete architectural conclusions that govern CtrlShiftEsc's Rust core (`ctrlshiftesc-core`):

1. **No single upstream library covers a Windows 11 Task Manager feature set.** Even `sysinfo 0.40.5`—which recently added `Gpus`, per-process GPU hooks, NIC link speed/operational state, disk I/O bytes, and `objc2-*` macOS bindings—exhibits verified correctness and overhead defects when pushed to full desktop task-manager duties: Windows `taskkill.exe` process spawning, O(N) per-PID dynamic PDH counters with a scalar VRAM bug, commit-minus-RAM swap reporting on Windows, full-IORegistry root traversal on macOS, inflated macOS RSS instead of `ri_phys_footprint`, Linux NVIDIA probes without an ACPI D3 sleep guard, and zero coverage of CPU caches, disk latency/IOPS, Startup Apps, User Sessions, or Services.
2. **A two-crate foundation plus thin OS providers hits the optimal engineering trade-off.** Pairing `sysinfo 0.40.5` (MIT, cross-platform baseline) with `macmon 0.13.0` (`default-features = false`, MIT, Apple Silicon ARM64 hardware telemetry) eliminates thousands of lines of brittle OS boilerplate and reverse-engineered macOS 26/27+ `AppleCLPC` / `IOReport` / `AppleSMC` maintenance while keeping the dependency graph 100% MIT-compatible.
3. **Zero non-Rust C/C++/Go/Swift projects should be linked via FFI.** Every non-Rust candidate is disqualified from direct linking by runtime mismatch (Go, Python, Swift), copyleft contamination (`nvtop` GPL-3.0, `fastfetch` embedded LGPL-2.1 `IntelMSR.bin`, `System Informer` `phlib`/`thirdparty.lib` GPL/LGPL archives), Apache-2.0 patent/notice friction (`btop`, `btop4win`), or unembeddable CLI assumptions (`fastfetch` requires GNU C23 without MSVC support and mutates global singleton state).
4. **Source-level audits prevented severe day-one bugs.** Inspecting actual implementation files exposed critical traps across upstream projects—including Linux `iowait` regression spikes, Rosetta 2 `mach_timebase_info` 41.67× CPU miscalculation, Windows named-pipe `NtQueryObject` kernel hangs, waking sleeping Optimus/Intel `xe` dGPUs from D3cold, and PID-reuse race conditions.

---

## 2. Master Candidate Classification

All 12 surveyed repositories are classified into four explicit roles:

- **Direct Upstream Dependency:** Added directly to `Cargo.toml` and linked into `ctrlshiftesc-core`.
- **Portable MIT Pattern:** First-party MIT code whose design, OS API sequence, or bounded utility pattern can be ported/adapted into clean-room Rust with attribution in [THIRD_PARTY_NOTICES.md](../../THIRD_PARTY_NOTICES.md).
- **Architecture Reference Only:** Studied strictly for OS/kernel ABI behavior, data semantics, edge cases, or concurrency patterns; **no source translation** (mandatory NO-COPY for copyleft `nvtop` and Apache-2.0 `btop`; clean-room blueprint only for BSD-3-Clause `psutil`/`gopsutil`).
- **Rejected:** Excluded as a dependency, FFI target, or collector blueprint due to licensing, security, maintenance, or architectural flaws.

| # | Repository | Stars | Verified License (SPDX) | Latest Release | Latest Commit (`HEAD`) | Language | Maintenance Health | Classification |
|---:|---|---:|---|---|---|---|---|---|
| 1 | [`GuillaumeGomez/sysinfo`](https://github.com/GuillaumeGomez/sysinfo) | 2,776 | `MIT` | `v0.40.5` *(2026-11-30)* | `a33a0fd` *(2026-12-20)* | Rust | **Excellent** (74.5M recent crates.io DLs; Miri-checked) | **Direct Upstream Dependency** *(baseline only; disable/bypass defective hooks)* |
| 2 | [`vladkens/macmon`](https://github.com/vladkens/macmon) | 2,270 | `MIT` | `v0.13.0` *(2026-12-25)* | `73d58f5` *(2026-12-25)* | Rust | **Excellent** (M1–M6 & macOS 27 CLPC support; clean lib feature split) | **Direct Upstream Dependency** *(macOS ARM64 `default-features = false`)* + **Portable MIT Pattern** (`src/app/*`) |
| 3 | [`ClementTsang/bottom`](https://github.com/ClementTsang/bottom) | 14,465 | `MIT` | `0.16.0` *(2026-12-24)* | `60b83f0` *(2026-12-25)* | Rust | **Excellent** (daily commits; `unwrap_used = "deny"`; tracks `sysinfo 0.40.5`) | **Portable MIT Pattern** *(demand-driven collection, Linux DRM/D3 guard, Win swap/kill)* |
| 4 | [`Abdenasser/neohtop`](https://github.com/Abdenasser/neohtop) | 9,651 | `MIT` | `v1.3.0` *(2026-10-29)* | `dab34f5` *(2026-10-30)* | Svelte / Rust | **Moderate** (bursty releases; lightweight backend) | **Portable MIT Pattern** *(icon pipeline, gap-marked ring history)* / **Rejected** *(as collector backend)* |
| 5 | [`winsiderss/systeminformer`](https://github.com/winsiderss/systeminformer) | 16,833 | First-party `MIT` *(CAVEAT: `phlib` pulls GPLv2/v3 & LGPL)* | `v4.0.26241.138` *(2026-08-29)* | `1283ddc8b2` *(2026-12-24)* | C (Win32/NT) | **Very Active** | **Portable MIT Pattern** *(`phnt`, `SystemInformer`, `ExtendedTools`, `AgentTools`)* / **Rejected** *(`phlib` + `thirdparty.lib` linking)* |
| 6 | [`exelban/stats`](https://github.com/exelban/stats) | 44,232 | `MIT` *(CAVEAT: `bridge.h` cites GPL-2.0 MenuMeters)* | `v3.1.5` *(2026-12-20)* | `623dbb9e71` *(2026-12-24)* | Swift / Obj-C | **Very Active** | **Portable MIT Pattern** *(macOS RAM/GPU/SMART/LaunchAtLogin designs; exclude `bridge.h`)* |
| 7 | [`fastfetch-cli/fastfetch`](https://github.com/fastfetch-cli/fastfetch) | 25,730 | `MIT` *(CAVEAT: embedded LGPL-2.1 `IntelMSR.bin`)* | `2.73.1` *(2026-12-19)* | `275c43dd25` *(2026-12-25)* | C23 (GNU ext.) | **Very Active** | **Portable MIT Pattern** *(static hardware discovery APIs)* / **Rejected** *(as C FFI library)* |
| 8 | [`giampaolo/psutil`](https://github.com/giampaolo/psutil) | 11,364 | `BSD-3-Clause` | `v7.2.2` *(2026-01-28)*; `master` `8.0.0` dev | `6cd3813ef6` *(2026-12-13)* | Python + C | **Very Active** | **Architecture Reference Only** *(primary cross-platform process/edge-case blueprint)* |
| 9 | [`shirou/gopsutil`](https://github.com/shirou/gopsutil) | 11,948 | `BSD-3-Clause` *(GH API shows `NOASSERTION`)* | `v4.26.11` *(2026-12-01)* | `c2d51bb75a` *(2026-12-19)* | Go 1.26 | **Active** | **Architecture Reference Only** *(Win >64-CPU groups, handle-pinned PID check, Linux cgroups)* |
| 10 | [`aristocratos/btop`](https://github.com/aristocratos/btop) | 35,842 | `Apache-2.0` | `v1.4.8` *(2026-10-25)* | `d6bc536030` *(2026-12-16)* | C++23 | **Active** | **Architecture Reference Only** *(2-thread sampling loop, async `statvfs`, sleep-safe watchdog)* |
| 11 | [`Syllo/nvtop`](https://github.com/Syllo/nvtop) | 11,240 | **`GPL-3.0-or-later`** *(GH API `NOASSERTION`)* | `4.0.0` *(2026-12-18)* | `d3d9383aab` *(2026-12-25)* | C + Obj-C | **Very Active** | **Architecture Reference Only (STRICT NO-COPY)** *(Linux/macOS GPU kernel ABI & D3cold study only)* |
| 12 | [`aristocratos/btop4win`](https://github.com/aristocratos/btop4win) | 2,144 | `Apache-2.0` *(external LHM `MPL-2.0` + WinRing0)* | `v1.0.5` *(2025-10-12)* | `4b4bda2739` *(2025-10-12)* | C++20/latest | **Stagnant** (1 commit since 2023) | **Rejected** *(stagnant, WinRing0 CVE-2020-14979 / Defender blocks, severe math & memory bugs)* |

---

## 3. Source-Level Project Assessments

### 3.1 Rust Ecosystem Projects

#### `GuillaumeGomez/sysinfo` (`v0.40.5`, MIT) — *Direct Upstream Dependency*
- **Architecture & Overhead:** Rust 2024 edition (`MSRV 1.95`). Offers fine-grained `RefreshKind` structs (`CpuRefreshKind`, `MemoryRefreshKind`, `ProcessRefreshKind`, `DiskRefreshKind`), `UpdateKind::{Never, Always, OnlyIfNotSet}` for expensive static fields (`exe`, `cmd`, `environ`, `cwd`, `root`, `user`), `ProcessesToUpdate::Some(&[Pid])` for targeted single-process refreshes, and parallel `rayon` collection (`multithread` feature). On Linux `v0.40`, `ProcDir` (`openat` relative to per-PID directory fd) and reused `ProcessBuffers` substantially reduce `/proc` syscall and heap-allocation overhead. On macOS, legacy `core-foundation` was replaced with `objc2-core-foundation`, `objc2-io-kit`, and `objc2-open-directory`.
- **Strengths Adopted Directly:** Cross-platform `Networks` (64-bit counters including macOS `IFMIB_IFDATA`, IPv4/IPv6 CIDR, MAC, MTU, `transmit/receive_link_speed()`, `operational_state()`), mounted `Disks`, base CPU/RAM/process/user enumeration, and macOS Intel GPU fallback.
- **Verified Gaps & Defects Requiring Mitigation:**
  1. **Linux thread-scan cliff:** `ProcessRefreshKind::everything()` and `default()` set `tasks: true`, enumerating `/proc/<pid>/task/<tid>` for every thread of every process (~10× entry inflation). Must always call `.without_tasks()`.
  2. **Windows per-process GPU overhead & bug:** Attaches two dynamic wildcard PDH counters *per PID* (`\GPU Engine(pid_{}_*)\...` and `\GPU Process Memory(pid_{}_*)\...`), hammering PDH add/remove paths, and reads `gpu_memory` with scalar `.get()` instead of `.get_array()`, truncating multi-GPU/multi-segment usage.
  3. **macOS per-process GPU cost:** Walks the entire IORegistry (`kIODeviceTreePlane` + `kIOServicePlane`) from `IORegistryGetRootEntry` on every tick and still returns `None` for `gpu_memory()`.
  4. **Linux NVIDIA D3 wake:** `Gpus` `dlopen`s `libnvidia-ml.so.1` without checking PCI runtime power state, waking sleeping hybrid/Optimus laptop dGPUs.
  5. **Windows kill & swap defects:** `Process::kill_with` spawns `taskkill.exe /PID <pid> /F` (slow subprocess); `swap_used` computes `(CommitTotal - PhysicalTotal) * PageSize` (reports 0 whenever Commit < Physical RAM).
  6. **Platform metric gaps:** macOS `Process::memory()` reports inflated RSS instead of `ri_phys_footprint`; macOS CPU frequency reads static max P-core clock from `pmgr` (plus a missing NUL byte in `sysctlbyname("hw.cpufrequency")` at `unix/apple/cpu.rs:213`); Windows `CallNtPowerInformation` reports nominal MHz rather than live Turbo and caps `GetSystemInfo` at 64 CPUs in Group 0; Windows `Components` uses Admin-only WMI `MSAcpi_ThermalZoneTemperature`; `Process::tasks()` is Linux-only (`None` on macOS/Windows); PID reuse on Windows is unchecked when `OpenProcess` fails (`handle: None`) and macOS checks 1-second `pbi_start_tvsec` without `pbi_start_tvusec`.

#### `vladkens/macmon` (`v0.13.0`, MIT) — *Direct Upstream Dependency (macOS ARM64) + Portable MIT Pattern*
- **Architecture & Overhead:** Clean library-first crate: `macmon = { version = "0.13", default-features = false }` strips all TUI/CLI crates (`ratatui`, `clap`, `chrono`, `num-traits`), leaving only 4 permissive dependencies (`core-foundation`, `libc`, `serde`, `serde_json`). Exposes a non-blocking `Sampler::get_metrics_now()` suited to caller-driven polling without root/sudo.
- **Technical Capabilities Verified in Source (`src/{sources,clpc,fallback,metrics}.rs`):**
  - **Live Apple Silicon Frequencies & Residency:** Parses IOKit `pmgr` / `pmgr-child` (M6+) DVFS tables (`voltage-states{1,5,9,23}-sram`, auto-scaling Hz on M1–M3 vs kHz on M4+, supporting 3-tier E/P/S CPUs and Ultra dual-die chips) and subscribes via `libIOReport.dylib` to `CPU Core Performance States` and `GPU Performance States (GPUPH)`, with automatic VM fallback (`kern.hv_vmm_present == 1`).
  - **macOS 27 Energy Resilience:** Solves macOS 27's frozen unentitled `IOReport` `"Energy Model"` channels by constructing synthetic `AppleCLPC` report descriptors across 17 Apple Silicon SoCs (M1 through M6, including M6 `AVE`/`ISP` media power), falling back through `PMP / Energy Counters`, `PMP / Energy` power histograms, and SMC power keys (`PSTR`/`PDTR`/`PZD*`/`PBwo`) with spike rejection.
  - **Thermal, Fans, Unified Memory & Pressure:** Reads `AppleSMC` (`AppleSMCKeysEndpoint`, selector `2`) with `IOHIDEventSystemClient` fallback for M1/older macOS; reads `AGXAccelerator` `Alloc`/`In use` unified GPU memory via targeted single-property copy; computes Activity Monitor-identical RAM (`wired`, `compressed`) and `kern.memorystatus_level` pressure %.
- **Portable Patterns in `src/app/` (Unexported in `lib.rs`):** `procs.rs` (`proc_pid_rusage(RUSAGE_INFO_V6)` for `ri_phys_footprint`, `ri_energy_nj`, `ri_diskio_*`, `(ri_proc_start_abstime, ri_uuid)` identity, `responsibility_get_pid_responsible_for_pid` app grouping, targeted `IOAccelerator` child walk), `nettop.rs` (lazy PTY-attached `/usr/bin/nettop` guaranteed to terminate via `SIGHUP`), and `fds.rs` (`proc_pidfdinfo` zero-subprocess FD/socket inspection).
- **Distribution Trade-off:** Strictly gated to `cfg(all(target_os = "macos", target_arch = "aarch64"))`. Links `libIOReport.dylib` and calls private `IOHIDEventSystemClient*`, making distribution signed/notarized DMG + Homebrew rather than Mac App Store (already required for cross-process task management).

#### `ClementTsang/bottom` (`0.16.0`, MIT) — *Portable MIT Pattern*
- **Architecture & Overhead:** Gold-standard Rust production telemetry architecture. Uses demand-driven collection (`UsedWidgets` skips subsystems whose UI views are hidden) and a two-tier cadence (`LESS_ROUTINE_TASK_TIME = 60s` for expensive device/user/PCI discovery vs fast tick polling). Completely removed abandoned `heim` by porting disk I/O counters in-tree. Enforces `#![deny(clippy::unwrap_used)]`.
- **Patterns to Adopt:**
  - **ACPI D3 Sleep Guard (`is_device_awake()`):** Checks `/sys/bus/pci/devices/<bdf>/power/runtime_status` before probing NVML or GPU `hwmon` sensors on Linux laptops.
  - **Linux Native Collectors:** Zero-alloc `rustix::fs::openat` `/proc/<pid>` traversal (`smaps_rollup` PSS/Private, `VmSwap`, `cgroup` Docker/Podman/K8s/LXC tags, `num_threads`), AMD sysfs + Intel `i915`/`xe` DRM ioctl VRAM & `fdinfo`, and `zram`/`zswap` accounting.
  - **Targeted `sysinfo` Overrides:** Windows PDH `\Paging File(_Total)\% Usage` (replacing `sysinfo`'s broken swap metric) and `OpenProcess(PROCESS_TERMINATE)` + `TerminateProcess` (replacing `taskkill.exe`).

#### `Abdenasser/neohtop` (`v1.3.0`, MIT) — *Portable MIT Pattern (UI Helpers) / Rejected (Collector)*
- **Architecture & Strengths Worth Adopting:** Clean interval-gated `Hub` sharing `Arc<Frame>` across windows, bounded `VecDeque` history with explicit `Sample::gap()` markers on pause/clock jumps, lazy on-demand port scanning (`listeners`), and a secure native icon pipeline (`src-tauri/src/native_icons/mod.rs`) that accepts `(pid, start_time)` pairs (preventing path-traversal/PID-reuse spoofing), resolves outer `.app` bundles on macOS, unpremultiplies AppKit RGBA inside `objc2::rc::autoreleasepool`, and caches icons by `(PathBuf, mtime)`.
- **Why Rejected as a Collector Backend:** Pinned to `sysinfo 0.35.2`; calls full `sys.refresh_all()` on every tick; `memory_cached` (`monitoring/system_monitor.rs:97-98`) algebraically evaluates to `0`; `process_cache` (`process_monitor.rs:107-112`) leaks unboundedly without eviction or `start_time` validation (stale reused PIDs); `threads` is hardcoded to `None`; `user` emits raw numeric UIDs/Windows SIDs; Windows non-NVIDIA GPU code is DXGI inventory-only; process control supports hard `kill()` only.

---

### 3.2 Non-Rust Reference Projects

#### `winsiderss/systeminformer` (`v4.0.26241.138`, First-Party MIT) — *Portable MIT Pattern / Rejected for Linking*
- **Architecture & Scope:** Authoritative Win32/NT internals codebase. Demonstrates that >85% of advanced Windows task-manager telemetry works **unprivileged**: `NtQuerySystemInformation(SystemProcessInformation)` with Win10 RS3+ trailing `SYSTEM_PROCESS_INFORMATION_EXTENSION` (`DiskCounters`, `ProcessSequenceNumber`), `SystemProcessIdInformation` (image path for any PID without `OpenProcess`), Win11 24H2+ `ProcessNetworkIoCounters`, `ProcessCommandLineInformation` (Win8.1+, `PROCESS_QUERY_LIMITED_INFORMATION`), multi-group `NtQuerySystemInformationEx` (>64 CPUs), **Perflib V2 GPU counters** (all PIDs including PPL, unprivileged), direct **D3DKMT** (`D3DKMTEnumAdapters3`, `ADAPTERPERFDATA`, `SEGMENT_GROUP_USAGE`, `D3DKMTEnumProcesses`), `sechost!SubscribeServiceChangeNotifications`, and `plugins/AgentTools` startup/scheduled-task scanners.
- **Critical Gotchas Documented:** Sum per-process cycle deltas rather than taking `delta(sum(CycleTime))` (exited processes underflow to `2^64`); close `QueryHandle` immediately on snapshot processes (`NumberOfThreads == 0 && PebBaseAddress != NULL`); isolate `NtQueryObject(ObjectNameInformation)` on `File` handles behind a syscall-only timeout worker pool to survive synchronous named-pipe kernel hangs; handle D3DKMT TDR resets by refreshing adapter LUIDs; resolve Win8+ ETW `DiskIo` PID via `IssuingThreadId`.
- **Why Linking `phlib` Is Rejected:** While all first-party Winsider modules (`phnt/`, `SystemInformer/`, `plugins/ExtendedTools/`, `plugins/AgentTools/`) are MIT, `phlib/include/exprodid.h` derives from a GPL-3.0 repo and `phlib` statically links `tools/thirdparty/` containing GPL-2.0 `md5`/`ssdeep`, GPL-2.0+ `sha256`, LGPL-2.1+ `sha`, and LGPL `7zip`. Also, its kernel driver (`KSystemInformer`) enforces binary verification and is out of scope for an unprivileged-first user-mode app.

#### `exelban/stats` (`v3.1.5`, MIT) — *Portable MIT Pattern*
- **Architecture & Strengths:** Premier open-source macOS telemetry catalog covering Activity Monitor-exact `host_statistics64` RAM math (`App = internal - purgeable`, `Wired`, `Compressed`, `Cached = external + purgeable`), unprivileged `kern.memorystatus_level` & `kern.memorystatus_vm_pressure_level`, `IOAccelerator` `AppUsage` per-process GPU tracking with `queue_count` stability checks and `250ms <= elapsed <= 3*interval` sleep/wake filtering, `AppleARMPE` `cluster-type` P/E core mapping, NVMe/ATA SMART via `IOCreatePlugInInterfaceForService`, `NET_RT_IFLIST2` 64-bit `if_data64`, and `SMAppService.mainApp` Login Items.
- **Defects & Caveats to Avoid:** Heavy subprocess reliance (`/bin/ps`, `/usr/bin/top`, `/usr/bin/uptime`, `/usr/bin/pmset`, `system_profiler`) with pipe-deadlock risk in `syncShell` (`waitUntilExit()` before stdout drain); hardcoded per-generation SMC key tables (inferior to lexicographic `#KEY` search); `SensorsReader` overwrites rather than sums dual-die Ultra IOReport channels and uses wall-clock `Date()`; `Modules/Sensors/bridge.h` cites GPL-2.0 MenuMeters provenance and must never be copied (write clean-room Rust `extern "C"` declarations).

#### `fastfetch-cli/fastfetch` (`2.73.1`, MIT w/ LGPL-2.1 Blob) — *Portable MIT Pattern / Rejected as C FFI*
- **Strengths for Static Hardware Discovery:** Demonstrates unprivileged hardware probing across all three OSes: Linux `/run/udev/data/+dmi:id` (`E:MEMORY_DEVICE_N_*`, zero root!) and `org.freedesktop.UDisks2` D-Bus SMART; Windows `GetSystemFirmwareTable('RSMB')` Type 17 DIMMs, `GetLogicalProcessorInformationEx(RelationCache)` L1/L2/L3 caches, and unprivileged `CreateFileW(..., FILE_READ_ATTRIBUTES)` + `IOCTL_STORAGE_QUERY_PROPERTY` (`StorageDeviceSeekPenaltyProperty`, `NVME_LOG_PAGE_HEALTH_INFO`); macOS `IODeviceTree:/chosen` DRAM specs and `hw.perflevelN.*` cache topology.
- **Why Rejected as an Embedded C FFI Library:** (1) Requires GNU C23 (`[[gnu::cleanup]]`, statement expressions)—incompatible with MSVC Rust toolchains; (2) mutates process-wide state (`setlocale`, `SetConsoleOutputCP`, `atexit`) via global singleton `FFinstance` referenced 99 times; (3) non-thread-safe static caches (`gpu_windows.c:187-197` moves out of cached strings so second calls return empty); (4) embeds LGPL-2.1-or-later `src/3rdparty/pawnio/IntelMSR.bin`.

#### `giampaolo/psutil` (`v7.2.2` / `8.0.0` dev, BSD-3-Clause) — *Architecture Reference Only*
- **Strengths as Behavioral Blueprint:** Gold-standard cross-platform process semantics. `8.0.0` HEAD eliminates `task_for_pid()` and `mach_timebase_info()` on macOS—scaling `PROC_PIDTASKINFO` via **`sysctl("hw.tbfrequency")`** to eliminate the 41.67× Rosetta 2 error—implements two-tier Windows `OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)` → `SystemProcessInformation` fallback on `ACCESS_DENIED`, atomic 32 KiB `/proc/<pid>/stat` parsing anchored on `rfind(b')'`, `/proc/<pid>/status` `Tgid:` TID rejection, `smaps_rollup` → `smaps` fallback, `(pid, monotonic_create_time)` reuse checks on every process action, `pidfd_open`/`kqueue` exit waits, and per-field `max(0, t2 - t1)` CPU delta clamping.
- **Known Bugs Avoided:** `threads()` uses forward `find(b')')` (`_pslinux.py:2167`); Windows `irq`/`dpc` double-counted in `_cpu_tot_time()` and non-Ex CPU query misses >64 cores; `cpu_times_percent()` clamps float-second denominators to `max(1, all_delta)`; macOS `memory_physical` still omits `compressor`/`purgeable`/`internal`/`external`; zero cgroups or GPU support.

#### `shirou/gopsutil` (`v4.26.11`, BSD-3-Clause) — *Architecture Reference Only*
- **Strengths as Behavioral Blueprint:** Pure-Go (zero CGO via `purego`) demonstrating clean multi-group Windows CPU enumeration (`NtQuerySystemInformationEx(SystemProcessorPerformanceInformationEx)` + `Irq` subtraction), **TOCTOU-free Windows handle-pinned PID reuse check** (`OpenProcess(access | PROCESS_QUERY_LIMITED_INFORMATION)` + verify `CreationTime` while holding the handle before `TerminateProcess`/`NtSuspendProcess`), macOS `proc_pid_rusage(RUSAGE_INFO_V4)` footprint/disk I/O, and Linux cgroups v1/v2 parsing.
- **Known Bugs Avoided:** Unchecked POSIX `kill(2)` without `createTime` verification; Linux `IsRunning()` compares `createTime` against uncached `BootTime` (breaks on NTP drift/Docker ±1s jitter); CPU% returns 100% when `iowait` ticks backwards (`t2All <= t1All` before per-field clamp); macOS shells out to `lsof`/`netstat`, uses 32-bit `HOST_VM_INFO`, and carries the Rosetta 2 `mach_timebase_info` bug; Windows drops `NUcastPkts` and leaks goroutines in `OpenFiles`.

#### `aristocratos/btop` (`v1.4.8`, Apache-2.0) — *Architecture Reference Only*
- **Architecture & Overhead Excellence:** 2-thread core (`pselect` + `std::binary_semaphore`), sleep-safe stall watchdog using `CLOCK_UPTIME_RAW` / `CLOCK_MONOTONIC`, double-buffered lock-free config swap, non-blocking pipelined `std::async` `statvfs` (prevents hung NFS/SMB/FUSE mounts from stalling the UI), and zero-dependency `dlopen` for NVML/ROCm plus pure-sysfs AMD fallback.
- **Defects Avoided:** Zero PID reuse verification; macOS `machTck = convf.numer / convf.denom` integer-truncates `125/3` to `41.0` (~1.6% error); Linux `/proc/<pid>/stat` counts cached `comm` spaces instead of `rfind(')')`; missing RAPL `max_energy_range_uj` wrap handling; ROCm SMI v5/v6 ABI struct fragility; contradictory macOS RAM formulas inside `src/osx/btop_collect.cpp`.

#### `Syllo/nvtop` (`4.0.0`, GPL-3.0-or-later) — *Architecture Reference Only (STRICT NO-COPY)*
- **Role:** Strictly studied for OS/kernel ABI documentation and hardware quirks—**zero code copied or translated**.
- **Key ABI Insights Validated:** `dlopen("libnvidia-ml.so.1")` before `.so` (WSL compatibility); NVML Graphics+Compute+MPS PID deduplication using **`max(usedGpuMemory)`** (not sum) and rejecting `ULLONG_MAX`; Intel `xe` `drm-cycles-*`/`drm-total-cycles-*` vs `i915` `drm-engine-*` ns, avoiding `xe` PMU `gt-actual-frequency` (holds forcewake and breaks RC6) in favor of sysfs `act_freq`; skipping `fdinfo` sweeps during PCI runtime autosuspend (`autosuspend_delay_ms * 1.25 + 200ms`); single-sweep `openat`+`fstatat` DRM major-226 prefilter before reading `fdinfo` with `(device_node, drm-client-id)` deduplication; AppleSMC lexicographic binary search over `#KEY` for generation-agnostic sensors; ROCm KFD `cu_occupancy`.
- **Gap Noted:** `nvtop` keys its own process cache by bare `pid_t` and uses `CLOCK_MONOTONIC_RAW` (which includes sleep on macOS) without a wake guard; CtrlShiftEsc avoids both.

#### `aristocratos/btop4win` (`v1.0.5`, Apache-2.0 + LHM/WinRing0) — *Rejected*
- **Why Rejected:** Effectively stagnant (1 release bump since 2023). Relies on out-of-tree MPL-2.0 `LibreHardwareMonitor` + `WinRing0x64.sys` kernel driver—requiring `<UACExecutionLevel>RequireAdministrator</UACExecutionLevel>`, breaking HVCI, exposing **CVE-2020-14979**, and triggering Windows 11 Defender blocks (`README.md:33` marks Defender blocks unresolved). Architecture exhibits severe overhead (100% CPU busy-spin `atomic_wait`, 10 ms input polling, WMI lock held across process loop) and severe source bugs: 32-bit `std::accumulate(..., 0)` overflow on 64-bit CPU/network counters, fixed-stack buffer overflow in `IOCTL_DISK_PERFORMANCE` retry, 10× I/O% and process CPU% scaling errors, `HandleWrapper` treating `NULL` as valid, and Group-0-only (>64 CPU) breakage.

---

## 4. Supporting Rust Crates Evaluation

Verified against crates.io on 2026-12-25:

### 4.1 Approved Supporting Crates (100% MIT-Compatible)

| Crate | Version | Recent DLs | MSRV | SPDX License | Target OS / Arch | Role in `ctrlshiftesc-core` |
|---|---:|---:|---|---|---|---|
| `nvml-wrapper` | `0.13.0` | 3.8M | 1.60 | `MIT OR Apache-2.0` | Linux, Windows | Runtime `dlopen` NVIDIA telemetry & per-process GPU (guarded by Linux D3 check) |
| `starship-battery` | `0.12.0` | 596K | 1.89 | `ISC` | All | Maintained fork of dead `battery`; laptop battery health/charge/wattage |
| `listeners` | `0.6.1` | 630K | — | `MIT` | All | On-demand listening TCP/UDP ports by PID |
| `netstat2` | `0.11.2` | 341K | — | `MIT OR Apache-2.0` | All | Optional full established TCP/UDP connection table by PID |
| `smbios-lib` | `0.9.4` | 617K | — | `MIT` | All | SMBIOS/DMI tables (RAM DIMM speed/slots/form factor, hardware inventory) |
| `raw-cpuid` | `11.6.0` | 64.2M | — | `MIT` | `x86` / `x86_64` | CPUID cache sizes, virtualization flags (VMX/SVM), topology |
| `file_icon_provider` | `1.0.3` | 25.7K | 1.92 | `MIT` | macOS, Windows | Native executable / `.app` icon extraction |
| `png` | `0.17.x` | — | — | `MIT OR Apache-2.0` | macOS, Windows | App icon PNG encoding (optional if passing raw RGBA8 over FFI) |
| `freedesktop-icons` | `0.4.0` | 620K | — | `MIT` | Linux | XDG `.desktop` / theme icon resolution |
| `procfs` | `0.18.0` | 32.2M | 1.70 | `MIT OR Apache-2.0` | Linux | Structured `/proc/meminfo`, `/proc/diskstats`, `/proc/pressure/memory` (PSI) |
| `rustix` | `1.1.7` | 486.2M | 1.65 | `Apache-2.0 WITH LLVM-exception OR Apache-2.0 OR MIT` | Linux | Fast, safe `openat`/`fstatat`/`pidfd_open`/`clock_ticks`/`page_size` |
| `nix` | `0.31.4` | 327.1M | 1.69 | `MIT` | Linux | `sched_setaffinity`, `setpriority`, `kill`, `getrlimit` |
| `zbus` | `6.8.0` | 61.6M | 1.89 | `MIT` | Linux | Pure-Rust D-Bus client (`systemd1`, `login1`, `UDisks2`, NetworkManager) |
| `zbus_systemd` | `0.26201.0` | 1.8M | 1.89 | `MIT OR Apache-2.0` | Linux | Typed proxies for `org.freedesktop.systemd1` (Services) & `login1` (Sessions) |
| `libc` | `0.2.x` | — | — | `MIT OR Apache-2.0` | macOS, Linux | `proc_pid_rusage`, `proc_pidinfo`, `proc_pidfdinfo`, `getutxent`, `openpty` |
| `mach2` | `0.8.1` | 33.2M | — | `BSD-2-Clause OR MIT OR Apache-2.0` | macOS | `host_statistics64`, `host_processor_info`, Mach task/thread structs |
| `objc2` | `0.6.5` | 23M+ | 1.71 | `MIT` | macOS | `autoreleasepool`, `NSWorkspace.runningApplications` |
| `objc2-core-foundation` | `0.3.2` | 91M+ | 1.71 | `Zlib OR Apache-2.0 OR MIT` | macOS | Shared zero-duplication with `sysinfo 0.40.5` |
| `objc2-io-kit` | `0.3.2` | 23M+ | 1.71 | `Zlib OR Apache-2.0 OR MIT` | macOS | Shared zero-duplication with `sysinfo 0.40.5` (`IOAccelerator`, `IOBlockStorageDriver`) |
| `sysctl` | `0.7.1` | 9.9M | — | `MIT` | macOS | `hw.perflevel*` caches, `hw.tbfrequency`, `kern.memorystatus_*`, `kern.hv_support` |
| `plist` | `1.11.0` | 59.3M | 1.88 | `MIT` | macOS | XML & binary `.plist` parsing for LaunchAgents, LaunchDaemons, Login Items |
| `windows` | `0.101.0` | 148.3M | 1.85 | `MIT OR Apache-2.0` | Windows | Win32 + WDK bindings (PDH/Perflib V2, DXGI, D3DKMT, SCM, Registry, WTS, `NtQuery*`); pinned within `sysinfo`'s `<0.102` range to avoid duplicate crates |
| `sys-locale` | `0.3.2` | 23.3M | 1.56 | `MIT OR Apache-2.0` | All | OS locale detection |
| `serde` / `thiserror` | `1.0` / `2.0` | — | — | `MIT OR Apache-2.0` | All | Diagnostic serialization & typed errors |
| `csbindgen` *(build-dep)* | `1.9.8` | — | — | `MIT` | All | Generates C# `[DllImport]` + `#[repr(C)]` FFI bindings from Rust `build.rs` |

### 4.2 Rejected Supporting Crates

| Crate | Version | License / Status | Reason for Rejection |
|---|---|---|---|
| `amdgpu_sysfs` | `0.22.0` | **`LGPL-3.0-or-later`** | Copyleft conflict with statically linked MIT Rust `cdylib`. Replaced by ~80 LoC of direct `/sys/class/drm` sysfs parsing (or optional MIT `libdrm_amdgpu_sys 0.9.0`). |
| `systemd` | `0.11.1` | **`LGPL-2.1-or-later WITH GCC-exception-2.0`** | C FFI wrapper over `libsystemd`; copyleft + runtime C dep. Replaced by pure-Rust MIT `zbus 6.8` + `zbus_systemd`. |
| `heim`, `battery`, `darwin-libproc`, `users` | `0.1.0-rc.1` / `0.7.8` / `0.2.0` / `0.11.0` | **Abandoned (2020)** | Unmaintained for 6 years with stale OS bindings. Replaced by in-tree collectors, `starship-battery`, `libc`/`libproc`, and `sysinfo::Users`. |
| `gfxinfo` | `0.1.2` | `Apache-2.0` | Thin, incomplete vendor coverage; superseded by `sysinfo 0.40.5` + `nvml-wrapper` + `macmon` + DRM/DXGI/PDH. |
| `wgpu` | `31.0.1` | `MIT OR Apache-2.0` | Graphics/compute API with massive compile footprint; exposes static `AdapterInfo` only—zero live GPU utilization, VRAM pressure, temperature, clocks, or power. |

---

## 5. Performance & Overhead Comparison

A desktop task manager fails its core mandate if it shows up at the top of its own CPU list or prevents laptops from entering low-power idle states. Source audits highlight five high-leverage overhead drivers:

| Overhead Axis | Worst-Case Pattern Observed | CtrlShiftEsc Architecture Target |
|---|---|---|
| **Process Enumeration** | `neohtop` calling `sys.refresh_all()` (reads `environ`, `cwd`, `root`, all Linux `task/<tid>`) every tick; `btop4win` running `SELECT * FROM Win32_Process` over WMI under a global mutex. | `sysinfo` with `.without_tasks()` + `UpdateKind::OnlyIfNotSet` for static metadata; Linux `openat` + buffer reuse; Windows `NtQuerySystemInformation(SystemProcessInformation)` single-buffer sweep; demand-driven `SamplingMask` (skip hidden tabs/columns). |
| **Per-Process GPU Polling** | `sysinfo 0.40.5` dynamically creating 2 wildcard PDH counters *per PID* on Windows and walking the full IORegistry from root on macOS. | Windows: single persistent wildcard PDH / Perflib V2 sweep parsed by `pid_(\d+)` + `engtype_*`; macOS: targeted `IOAccelerator` child iterator; Linux: gated `openat`+`fstatat` DRM major-226 prefilter, enabled only when GPU view/column is active. |
| **Laptop Power / dGPU Sleep** | `sysinfo` Linux NVML/hwmon probing sleeping Optimus dGPUs; Intel `xe` PMU `gt-actual-frequency` holding forcewake and blocking RC6. | Mandatory PCI `power/runtime_status == "active"` check before NVML, GPU `hwmon`, or DRM `fdinfo`; sysfs `act_freq` on Intel `xe`; ≥ 1 s cadence on macOS `IOReport`/`AppleSMC`. |
| **Blocking OS Calls** | Synchronous `statvfs` hanging UI on stalled NFS/SMB/FUSE (`btop` solved with `std::async`); Windows `NtQueryObject(ObjectNameInformation)` deadlocking indefinitely on synchronous named pipes; AMD `pcie_bw` blocking ~1 s. | Async non-blocking volume stat pipelining; Windows handle-name queries isolated to a reused syscall-only timeout worker pool (100 ms–1 s); AMD `pcie_bw` disabled by default; zero subprocess spawning on hot paths (only lazy PTY `nettop` when macOS per-process Network column is visible). |
| **Cross-Language Transport** | JSON serialization or per-row FFI callbacks causing managed GC churn across 500–2,000 processes at 1 Hz. | Single contiguous 8-byte-aligned flat binary arena (`CseSnapshotBuffer`) allocated once per tick in Rust with interned UTF-8 string pool, read via zero-copy `ReadOnlySpan<T>` in .NET 10 and freed via explicit `cse_snapshot_free`. |
