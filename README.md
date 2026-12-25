# CtrlShiftEsc

A modern, high-performance, open-source, cross-platform desktop task manager inspired by Windows 11 Task Manager — built with a **Rust Core** and an **Avalonia 12.2 Fluent 2 GUI** for **macOS, Windows, and Linux**.

[简体中文](README.zh-CN.md)

![CtrlShiftEsc Processes (Dark)](docs/assets/screenshots/processes-dark.png)

## Why CtrlShiftEsc?

- **Native-class performance, zero WebView/Electron bloat:** All telemetry collection, delta math, caching, and process controls live in a compiled Rust Core communicating with `.NET 10` over a **single-call 8-byte-aligned flat binary arena C ABI** (`0.30 ms` median C# decode for 815 processes; `~48 MiB` live GUI RSS on macOS Apple Silicon).
- **Windows 11 Fluent 2 clarity without faking OS concepts:** Reproduces Windows 11 Task Manager's workflows, 3-tier process grouping, 5-tier heatmaps, `Ctrl`-hold momentary freeze, and 60-tick scrolling Skia performance charts — while honestly preserving native OS semantics (`launchd` on macOS, `systemd` on Linux, SCM on Windows, Apple Silicon Unified Memory, explicit `—` availability states instead of fabricated zeros).
- **100% MIT-compatible stack:** Zero GPL, LGPL, AGPL, or commercial UI dependencies (uses official `Avalonia.Themes.Fluent2`, MIT `ProDataGrid`, MIT `microsoft/fluentui-system-icons`, `sysinfo 0.40`, `macmon 0.13`, `nvml-wrapper`, `procfs`, `nix`, `windows 0.101`).

## Screenshots

*(Captured deterministically via Avalonia Headless Skia rendering using the committed synthetic fixture `tests/fixtures/synthetic-desktop.csesnap`.)*

| Performance — CPU (Dark) | Performance — Memory Composition (Light) |
|---|---|
| ![Performance CPU Dark](docs/assets/screenshots/performance-cpu-dark.png) | ![Performance Memory Light](docs/assets/screenshots/performance-memory-light.png) |

| Details (Dark) | Settings — 简体中文 (Light) |
|---|---|
| ![Details Dark](docs/assets/screenshots/details-dark.png) | ![Settings zh-CN Light](docs/assets/screenshots/settings-zh-light.png) |

## Features

- **Processes:** 3-tier grouping (`Apps` / `Background processes` / `System processes`), expandable multi-process app trees with summed metrics, dual-line summary `%` headers, 5-tier Classic Amber & System Accent heatmaps, `Values` / `Percents` toggle, `Ctrl`-hold momentary table freeze (without gapping Performance charts), and `(pid, start_time_ns)` identity-verified actions (`End task`, `End process tree`, `Efficiency mode`, `Open file location`, `Properties`, `Go to details`).
- **Performance:** Master-detail sparkline sidebar and custom zero-allocation Skia `TelemetryChartControl` & single-canvas `MultiCoreGridControl` across:
  - **CPU:** Overall & per-core logical processor grid, optional kernel-time overlay, live clocks, caches, temperature, and Apple Silicon power (`macmon` + macOS 27 `AppleCLPC` support).
  - **Memory:** 60s graph, 4-segment `In use / Modified / Standby / Free` composition bar, compressed RAM, swap/commit, memory pressure, and Unified Memory awareness.
  - **Disk:** Physical device active time %, Read (solid) & Write (dashed) transfer rates, IOPS, average latency, and NVMe/SSD/HDD classification.
  - **Network:** Receive (solid) & Send (dashed) throughput, IPv4/IPv6, MAC, link speed, and operational state.
  - **GPU:** Utilization, multi-engine breakdowns where exposed, dedicated vs shared/unified GPU memory, temperature, power, and clocks (with ACPI D3 sleep guards on Linux).
- **App History:** Transparent local SQLite cumulative resource tracking (`app_history.db`) with explicit provenance banner.
- **Startup Apps:** macOS `LaunchAgents`, Linux XDG Autostart (`Hidden=true` user override), and Windows Registry `Run` / non-destructive `StartupApproved` flags.
- **Users:** Active login sessions with expandable child process resource rollups.
- **Details:** High-density flat PID table with priority, affinity (honestly disabled on macOS XNU), suspend/resume, and process tree termination.
- **Services:** Native OS service managers (`launchd` with SIP read-only protection on macOS, `systemd` on Linux, SCM on Windows).
- **Settings & i18n:** Versioned atomic JSON configuration (`schemaVersion: 1`), instant Light/Dark/System theme switching, and full **English** & **简体中文** hot-swap localization.
- **Headless CLI (`cse-cli`):** Direct Rust Core CLI for capability auditing, live JSON snapshots, `.csesnap` fixture capture, and reproducible benchmarking.

## Architecture

```text
+-------------------------------------------------------------------+
|  Avalonia 12.2 Fluent 2 GUI (CtrlShiftEsc.UI + CtrlShiftEsc.App)  |
|  MVVM • Virtualized Tables • Zero-Alloc Skia Charts • EN / zh-CN  |
+---------------------------------+---------------------------------+
                                  | Zero-Copy ReadOnlySpan<T>
+---------------------------------v---------------------------------+
|  .NET 10 Managed SDK (CtrlShiftEsc.Managed)                       |
|  SafeHandle • ArenaReader • NativeLibraryResolver • ICoreClient   |
+---------------------------------+---------------------------------+
                                  | Single-Call Flat Binary Arena (C ABI / csbindgen)
+---------------------------------v---------------------------------+
|  Rust Core & CLI (ctrlshiftesc-core / ffi / cse-cli)              |
|  6-State MetricAvailability • DeltaGuard • PID-Reuse Guard        |
+---------------------------------+---------------------------------+
                                  | PlatformProvider Trait
+---------------------------------v---------------------------------+
|  Thin OS Providers (ctrlshiftesc-platform)                        |
|  macOS (macmon/mach2/IOKit/libproc/launchd)                       |
|  Linux (procfs/sysfs/cgroups/DRM/NVML/systemd)                    |
|  Windows (PDH/DXGI/K32/Win32/WTS/SCM)                             |
+-------------------------------------------------------------------+
```

See [docs/architecture/decisions/](docs/architecture/decisions/) for formal ADRs (`ADR-0001`–`ADR-0005`), [docs/research/backend-capability-matrix.md](docs/research/backend-capability-matrix.md), and [docs/specifications/metrics-semantics.md](docs/specifications/metrics-semantics.md).

## Supported Platforms & Honest Verification Status

| Platform | Architecture | Build & Unit/FFI Tests | Native Runtime | Packaging |
|---|---|---|---|---|
| **macOS** | ARM64 (Apple Silicon) | Verified locally & CI | Verified on Apple M5 / macOS 27.3 | `.app` + `.dmg` verified (ad-hoc signed; not notarized) |
| **macOS** | x86-64 | Cross-compiled (`clippy -D warnings`) & CI | Not yet verified on Intel Mac hardware | CI `.app` + `.dmg` |
| **Linux** | ARM64 | Verified in Ubuntu 24.04 Docker & CI | Container & CI verified (non-privileged) | `.tar.gz` + `.deb` |
| **Linux** | x86-64 | Verified on GitHub Actions CI | CI runner verified | `.tar.gz` + `.deb` |
| **Windows** | x86-64 | Cross-checked + GitHub Actions CI | CI runner verified (see verification matrix) | Portable `.zip` |
| **Windows** | ARM64 | GitHub Actions `windows-11-arm` CI | CI runner verified (local VM encrypted; see matrix) | Portable `.zip` |

Full details: [docs/testing/verification-matrix.md](docs/testing/verification-matrix.md).

## Performance Baseline

Measured on **Apple M5 (10 cores, 32 GiB RAM, macOS 27.3)** with ~815 live processes:

- **Rust Core full steady-state snapshot:** `38.4–42.2 ms` median (`19,350 proc/s`, `4.2%` of 1 Hz budget)
- **C# zero-copy FFI `ArenaReader.Parse` (472 KB arena, 815 processes):** `0.30 ms` median
- **Long-running Rust collector RSS stability (141 ticks / 20s):** `20.69 MiB → 20.75 MiB` (`+0.06 MiB` net drift)
- **Self-contained macOS desktop GUI live steady-state:** `~48.4 MiB` RSS, `0.7%` raw CPU (`0.07%` normalized)
- **Controlled workload accuracy:** `16/16` invariants passed (`9.92%` observed vs `10.0%` 1-core burn, `0.00%` compressed RAM delta vs `vm_stat`)

Full reproducible harness and measurements: [docs/testing/benchmarks.md](docs/testing/benchmarks.md) & [benchmarks/run_benchmarks.py](benchmarks/run_benchmarks.py).

## Building from Source

### Prerequisites

- **Rust >= 1.95** (Edition 2024) with `rustfmt` and `clippy`
- **.NET 10.0 LTS SDK** (`net10.0`)
- Platform build tools: Xcode Command Line Tools (macOS), Visual Studio Build Tools (Windows), or `build-essential pkg-config libssl-dev libdbus-1-dev libx11-6 libfontconfig1` (Linux)

### Quick Start

```bash
# 1. Build & test Rust Core, FFI library, and CLI
cd core
cargo test --workspace
cargo build --release -p ctrlshiftesc-ffi -p cse-cli
./target/release/cse-cli capabilities
./target/release/cse-cli snapshot --top 10
cd ..

# 2. Stage native library for your RID (e.g. osx-arm64, linux-x64, linux-arm64, win-x64)
mkdir -p src/CtrlShiftEsc.Managed/runtimes/osx-arm64/native
cp core/target/release/libctrlshiftesc_core.dylib src/CtrlShiftEsc.Managed/runtimes/osx-arm64/native/

# 3. Build, test, and run the Avalonia desktop app
dotnet build CtrlShiftEsc.sln -c Release
dotnet test CtrlShiftEsc.sln -c Release --no-build
dotnet run --project src/CtrlShiftEsc.App/CtrlShiftEsc.App.csproj -c Release
```

### Linux Docker Verification

```bash
bash docker/run-linux-tests.sh
```

## Current Limitations

- **macOS signing & notarization:** Packaged `.app`/`.dmg` builds default to ad-hoc signing (`CODESIGN_IDENTITY=-`) unless Developer ID credentials are provided; Gatekeeper notarization is not enabled on unsigned builds.
- **macOS CPU affinity:** Intentionally disabled (`Unsupported`) because XNU does not expose deterministic core pinning to userspace.
- **Per-process network throughput:** Unprivileged OS APIs vary by platform; unavailable metrics display `—` with explicit capability tooltips rather than fake zeros.
- **Windows desktop visual verification:** Automated builds and headless Skia tests run natively on GitHub Actions (`windows-2025` x64 and `windows-11-arm`); interactive physical-GPU / UAC desktop testing on Windows hardware remains tracked in Issue `#8`.

## License

Licensed under the [MIT License](LICENSE). Third-party attributions and dependency licenses are recorded in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
