# AGENTS.md — CtrlShiftEsc Engineering Guide

## Project Mission

**CtrlShiftEsc** is an open-source, MIT-licensed, high-performance cross-platform desktop task manager for **macOS, Windows, and Linux**, built to match Windows 11 Task Manager's visual design and workflow while strictly honoring native OS telemetry semantics.

## Architecture (5 Decoupled Layers)

1. **Platform Providers (`core/crates/platform`)** — Modular OS-specific collectors (`macos/`, `linux/`, `windows/`) over `sysinfo 0.40.5`, `macmon 0.13` (macOS ARM64), `nvml-wrapper 0.13`, `procfs`/`nix`, `windows 0.101`, `mach2`/`objc2-*`/`plist`/`sysctl`.
2. **Rust Core (`core/crates/core`)** — Platform-neutral telemetry models, 6-state `MetricAvailability`, capability detection, monotonic delta calculations, PID-reuse `(pid, start_time_ns)` verification, and bounded ring history.
3. **C ABI FFI (`core/crates/ffi`)** — Single-call 8-byte-aligned flat binary arena snapshot (`CseSnapshotHeader` + fixed-stride `#[repr(C)]` rows + deduplicated UTF-8 string pool), `csbindgen` bindings, `catch_unwind` panic firewall, explicit `cse_snapshot_free`.
4. **.NET 10 Managed SDK (`src/CtrlShiftEsc.Managed`)** — `NativeLibrary.SetDllImportResolver`, `SafeHandle` lifetime management, zero-copy `ReadOnlySpan<T>` arena reader, `.csesnap` fixture playback, and async `ICoreClient`.
5. **Avalonia 12.2 Fluent 2 GUI (`src/CtrlShiftEsc.UI` + `src/CtrlShiftEsc.App`)** — `Avalonia.Themes.Fluent2`, custom virtualized WinUI 3 `ListBox` tables (`Processes`, `Users`, `Details`, `Services`, `Startup`, `App history`), `CommunityToolkit.Mvvm`, custom zero-alloc Skia `TelemetryChartControl` & `MultiCoreGridControl`, curated MIT Fluent System Icons (`StreamGeometry`), bundled `Selawik`/`Inter` typography, and EN & 简体中文 i18n.

Plus **`core/crates/cli` (`cse-cli`)** for headless telemetry verification, capability auditing, `.csesnap` capture, and benchmarking.

## Non-Negotiable Engineering Constraints

- **100% MIT-compatible dependencies only.** Never introduce GPL, LGPL, AGPL, or proprietary packages (specifically banned: commercial `Avalonia.Controls.TreeDataGrid >= 11.2.0`, LGPL `amdgpu_sysfs`, LGPL `systemd` crate, `fastfetch` FFI, `System Informer` `phlib`).
- **Never zero-fill unavailable metrics.** Every optional metric uses explicit `MetricAvailability` (`Available`, `Unsupported`, `PermissionDenied`, `TemporarilyUnavailable`, `NotApplicable`, `CollectionFailed`) and renders `—` with an explanatory tooltip in the UI.
- **Never fabricate OS concepts.** Show native `launchd` on macOS, `systemd` on Linux, and SCM on Windows; show Unified Memory honestly on Apple Silicon; disable `Set affinity` on macOS XNU with a clear explanation.
- **PID-reuse safety:** Every process mutation/termination verifies `(pid, start_time_ns)` before acting.
- **No warning suppressions:** Fix Rust Clippy (`-D warnings`) and .NET (`TreatWarningsAsErrors=true`, `NuGetAuditMode=all`) warnings at their source.
- **Performance discipline:** Always pass `.without_tasks()` to `sysinfo::ProcessRefreshKind` on normal ticks; check ACPI D3 `runtime_status` before probing Linux GPUs; keep all OS calls off the Avalonia UI thread; render charts with zero per-frame allocations.

## Build, Lint & Test Commands (`just`)

All local development, CI, container verification, and release packaging run through the root [justfile](justfile) (pass `DOTNET="$HOME/.dotnet/dotnet"` if the host default SDK is not `.NET 10.0`).

```bash
# List all available recipes
just

# Static checks (justfile + Rust + .NET formatting, strict Clippy, cargo-deny, NuGet audit)
just lint

# Auto-format justfile, Rust workspace, and .NET solution
just fmt

# Full local/CI pipeline (clippy, Rust release build & tests, cse-cli smoke, FFI stage, .NET build & tests)
just ci

# Build & launch the Avalonia desktop app natively
just run

# Cross-check Windows x64 Rust code from macOS/Linux
just clippy-win

# Steady-state Rust Core telemetry benchmark via cse-cli
just bench

# Regenerate deterministic docs screenshots via Avalonia Headless Skia
just screenshots

# Non-privileged Linux Docker verification (linux/arm64 or linux/amd64)
just docker-test

# Build, stage, publish, and package native release artifacts locally
just release-package 0.10.0
```

## Git & Release Workflow

- Lightweight GitHub Flow: branch from `main`, Conventional Commits (`feat:`, `fix:`, `docs:`, `perf:`, `test:`, `ci:`, `chore:`), link PRs to Issues.
- Never commit build artifacts, `.dylib`/`.so`/`.dll` outputs, VM files, keys, or personal data.
- Before tagging `vX.Y.Z`, ensure `core/Cargo.toml`, `Directory.Build.props`, and `CHANGELOG.md` match (`just verify-version vX.Y.Z` is enforced by `.github/workflows/release.yml`).
- Tag releases as `vX.Y.Z` to trigger `.github/workflows/release.yml` (cross-platform artifacts + SHA-256 checksums + SLSA provenance).

## Known Limitations & Honest Status

- **macOS signing/notarization:** Local & unsigned CI builds use bottom-up ad-hoc signing (`CODESIGN_IDENTITY=-`) and are not notarized for Gatekeeper unless Developer ID secrets are configured.
- **macOS CPU affinity:** Unsupported by XNU; intentionally disabled.
- **Linux Docker validation:** Verifies `/proc`, `/sys`, cgroups, FFI, and headless Avalonia/Xvfb, but cannot validate physical GPUs, host systemd services, or full desktop window managers; native Linux runners/machines supplement this.
- **Cross-platform verification matrix:** See [docs/testing/verification-matrix.md](docs/testing/verification-matrix.md) for live native vs CI verification coverage (including Windows 11 Pro 25H2 ARM64 side-by-side verification).
