# Changelog

All notable changes to **CtrlShiftEsc** are documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [0.3.0] - 2026-12-26

### Added
- **Authentic WinUI 3 Control Theme (`src/CtrlShiftEsc.UI/Design/WinUI3Controls.axaml`):**
  - Pixel-accurate WinUI 3 `ControlElevationBorderBrush` / `AccentControlElevationBorderBrush` vertical bevel strokes (bottom bevel in Light, top specular highlight in Dark).
  - Custom WinUI 3 control templates and styles across `Button` / `Button.accent`, `ComboBox` & `ComboBoxItem` (with the signature `3×16` vertical Accent selection pill and `CornerRadius="8"` shadow popup), `20×20` `CornerRadius="4"` `CheckBox`, `MenuFlyoutPresenter` / `ContextMenu` / `MenuItem`, `ToolTip`, auto-expanding thin overlay `ScrollBar` (`2px` resting → `6px` hover pill), and two-tone WinUI 3 `ContentDialog`s (`RunNewTaskDialog`, `ConfirmActionDialog`, `AffinityDialog`, `ProcessPropertiesDialog`).
- **Windows 11 Desktop Experience on macOS & Linux (Default `Windows11` Chrome + Optional `Native` Toggle):**
  - Bundled **Microsoft Selawik `1.01`** (`OFL-1.1`, Microsoft's official open-source metric-identical Segoe UI twin) in `src/CtrlShiftEsc.UI/Assets/Fonts/` for macOS & Linux while automatically promoting native optical `Segoe UI Variable Display/Text/Small` on Windows.
  - Default `WindowChromeStyle = Windows11` on macOS & Linux using `WindowDecorations.BorderOnly`, crisp `1px` DWM-style outer window border, subtle Bloom-tinted Mica ambient backdrop gradient (`CseMicaBackdropBrush`), top-left `18×18` multi-layered vector Task Manager monitor-with-waveform app icon at `x=16` DIP directly over the navigation rail, and pixel-exact `46×46` top-right Windows 11 `— □/❐ ×` caption buttons (with `#C42B1C` red Close hover). Users on macOS/Linux can switch live to `Native platform` traffic lights in **Settings → Appearance → Window title bar style** (automatically hidden on Windows, where native DWM `— □ ×` & Snap Layouts remain untouched).
- **Interactive Resizable Table Columns & Expanded MIT Fluent Icon Set:**
  - Added interactive draggable `Thumb.col-resizer` column splitters across **Processes**, **Details**, and **Services**, plus a sortable **Description** column on **Details** surfacing PE `FileDescription` / bundle names.
  - Expanded `scripts/sync-fluent-icons.py` to 52 icon pairs (`104` MIT `microsoft/fluentui-system-icons` `StreamGeometry` paths) including `RunNewTask` (`Add Square`), `Palette` (`Color`), `WindowMultiple`, `Options`, `OpenExternal`, `Disconnect`, `Heatmap` (`Data Bar Vertical`), `Laptop`, and `CheckmarkTick`.

### Changed
- **Dynamic Full-Height Performance Charts:** Converted all 5 Performance detail panes (`CPU`, `Memory`, `Disk`, `Network`, `GPU`, including `MultiCoreGrid` and 2×2 GPU engines) from fixed-height `StackPanel`s into viewport-filling star-sized `Grid`s, eliminating empty bottom space while preserving smooth scrolling on compact windows.
- **Native `SysListView32` & Processes Table Cleanliness:**
  - Moved `7×7`/`8×8` sort chevrons to top-center across all 6 data tables (**Processes**, **Users**, **Details**, **Services**, **Startup apps**, **App history**).
  - Removed vertical gridlines from unshaded data rows across all tables (keeping crisp `1px` vertical dividers strictly in column headers, plus crisp `1px` right/bottom tile outlines exclusively on shaded heatmap cells so active rows read as distinct Win11 tiles).
  - Upgraded **Processes** tier group headers (`Apps`, `Background processes`, `Windows processes`) to clean full-span rows with clickable expand/collapse chevrons and zero slicing dividers.
  - Refined **Settings** `SettingsExpander` child rows to secondary surface tint (`CseCardSecondaryBrush`) and fixed disabled CommandBar button icon opacity inheritance.

## [0.2.0] - 2026-12-26

### Added
- **Cross-Platform Native Application Icons (`NativeIconProvider`):**
  - Windows: Dedicated STA worker extracting crisp 32×32 HiDPI icons via `ExtractIconExW` + `SHGetFileInfoW` + `GetDIBits` across Processes, Details, Startup Apps, and Users.
  - macOS: Pure-managed `.app` `Info.plist` + `.icns` PNG chunk decoder.
  - Linux: XDG `hicolor` / `pixmaps` icon lookup.
  - Embedded multi-resolution (16–256px) original Fluent 2 `CtrlShiftEsc.ico` application icon for Windows Taskbar, Alt-Tab, and process listings.
- **Unprivileged Complete Windows Telemetry (`core/crates/platform/src/windows.rs`):**
  - Switched process enumeration to `NtQuerySystemInformation(SystemProcessInformation)` with compile-time layout assertions (`size_of` / `offset_of!`), exposing real Working Set, Private Working Set, Handles, Threads, kernel `BasePriority`, CPU %, and Disk I/O for `SYSTEM`/PPL processes without requiring elevation.
  - Added cached PE `FileDescription` & `CompanyName` extraction (`GetFileVersionInfoW` / `VerQueryValueW`) for friendly process display names and Startup App publishers.
  - Added unprivileged PDH `\Memory\*` page-list counters (`Free & Zero`, `Modified`, `Standby Core/Normal/Reserve`) + `Memory Compression` tracking powering the real 4-segment Windows Memory Composition Bar and `In use (Compressed)`.
  - Added unprivileged `IOCTL_STORAGE_QUERY_PROPERTY` physical disk model & `SSD (NVMe)` detection, `100 - % Idle Time` active-time smoothing, `GetAdaptersAddresses` hardware adapter descriptions & `Ethernet`/`Wi-Fi` classification, DXGI UMD GPU driver version, SCM service `Description` & `svchost -k <group>` extraction, Startup Folder scanning, and full 10-state WTS session status mapping.

### Changed
- **Pixel-Exact Windows 11 25H2 (Build `26200.10253`) Fluent 2 UI Overhaul:**
  - **Window Chrome & NavigationView:** Fixed Avalonia 12 Windows titlebar chrome collision via `WindowDrawnDecorations.TitleBarDecorations` (exact 3-button `— □ ×` on Windows/Linux, `46` DIP titlebar, `12px Regular` title, `MaxWidth="600"` `CornerRadius="4"` search box with `2px` bottom focus bar), moved hamburger toggle into the top of the `240` / `48` DIP navigation rail (`540` / `800` DIP breakpoints, `36` DIP items / `40` DIP pitch, `3×16` `CornerRadius="2"` pill), and separated `#FFFFFF` / `#191919` opaque data page layers from the transparent Mica Settings backdrop.
  - **Performance Charts & Typography:** Adopted the authentic Windows 11 25H2 `ChartView` / `DarkMode::ChartView` accessible color palette (Cyan CPU, Blue Memory `#095BDE`/`#5C9EFA`, Green Disk, Crimson/Rose Network `#BF174F`/`#F5628E`, Violet GPU `#7E13F0`/`#DE68F2`), flat 30%/40% translucent fills, neutral gray `#EBEBEB`/`#2C2C2C` gridlines, opaque `1px` colored borders, resizable `8px` sidebar splitter with `60×45` sparklines, `29px`/`16px`/`21px`/`11px` typography, `52` DIP Memory Composition Bar, `67` DIP secondary charts, `2×32` vertical legend bars, and right-click graph context menus.
  - **Tables & Settings:** Matched `52` DIP `14px SemiBold` command bars and per-page overflow menus, `49` DIP page-matched summary headers (`16px Regular` totals, `12px Regular` `#4C607A`/`#FFFFFF` labels), borderless `28`/`22` DIP rows with `1px` vertical dividers and neutral `#09000000`/`#0FFFFFFF` selection, 6-tier System Accent default heatmap (`1/40/60/80/100%`), and Win11 `SettingsPage` (`MaxWidth="1250"`, Appearance-first, `MinHeight="69"` `24px`-icon cards, collapsible `SettingsExpander`s with `48px` `CheckBox` rows, CLI `--theme`/`--lang` dropdown reflection).
- **Packaging Size Reduction:** Stripped `*.pdb` / `*.dbg` symbol files in `packaging/windows/package.ps1` and `packaging/linux/package.sh` and removed unused `ProDataGrid` NuGet references, trimming ~106 MB of archive bloat.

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
