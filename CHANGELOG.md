# Changelog

All notable changes to **CtrlShiftEsc** are documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.1.0] - 2026-12-25

### Added
- **M0 — Research & Architecture:** Source-level backend OSS survey (12 projects), per-metric capability matrix, SPDX license review confirming 100% MIT compatibility, Windows 11 Task Manager parity specs, `THIRD_PARTY_NOTICES.md`, and `ADR-0001`–`ADR-0005`.
- **M1 — Cross-Platform Rust Core & CLI (`core/`):**
  - `ctrlshiftesc-core`: 6-state `MetricAvailability`, `PlatformCapabilities`, `SamplingMask`, `HistoryRing<T>`, `DeltaGuard`, PID-reuse `(pid, start_time_ns)` identity guards, and 3-tier process grouping.
  - `ctrlshiftesc-platform`: Native providers for macOS (Apple Silicon `macmon 0.13` with macOS 27 `AppleCLPC`, `sysctl`, `mach2`, `proc_pid_rusage`, `IOBlockStorageDriver`, `launchd`, `utmpx`), Linux (`procfs`, `/sys`, cgroups v1/v2, ACPI D3-guarded DRM/NVML, XDG autostart, `systemd`), and Windows (`windows 0.101`, unified PDH, DXGI Local/Shared VRAM, `K32GetPerformanceInfo`, `TerminateProcess`, EcoQoS, Registry `StartupApproved`, WTS, SCM).
  - `cse-cli`: Headless CLI for capabilities, system info, JSON/`.csesnap` snapshots, and benchmarks.
- **M2 — Flat Arena C ABI & `.NET 10` Managed SDK:** Single-call 8-byte-aligned binary arena (`ctrlshiftesc-ffi` + `csbindgen 1.9.8`), `catch_unwind` panic firewall, `SafeHandle` lifecycle, zero-copy `ReadOnlySpan<T>` `ArenaReader` (`0.30 ms` median for 815 processes), and `FixtureCoreClient`.
- **M3 & M4 — Avalonia 12.2 Fluent 2 Desktop GUI (`CtrlShiftEsc.UI` + `CtrlShiftEsc.App`):**
  - All 8 pages: Processes (3-tier grouping, expandable app trees, 5-tier heatmaps, `Ctrl`-hold pause), Performance (sparkline sidebar, custom zero-alloc Skia `TelemetryChartControl`, single-canvas `MultiCoreGridControl`, 4-segment `MemoryCompositionBar`), App History (SQLite ledger), Startup Apps, Users, Details, native Services, and Settings.
  - Official `Avalonia.Themes.Fluent2`, 76 build-time MIT Fluent System Icons, Light/Dark themes, and English + Simplified Chinese (`zh-CN`) hot-swap localization.
- **M5 & M6 — Verification, Benchmarks & Packaging:**
  - 7/7 GitHub Actions CI jobs passing across macOS ARM64/x64, Windows x64/ARM64, and Linux x64/ARM64 (`cargo fmt`, `clippy -D warnings`, `cargo deny`, NuGet audit, 16–19 Rust tests, 11 FFI tests, 13 ViewModel & Avalonia Headless Skia visual regression tests).
  - Non-privileged Linux Docker verification suite (`docker/run-linux-tests.sh`), reproducible Apple M5 benchmarks + 16/16 controlled workload checks (`benchmarks/run_benchmarks.py`), and release packaging for macOS (`.app`/`.dmg`), Windows (Portable `.zip`), and Linux (`.tar.gz`/`.deb`).
