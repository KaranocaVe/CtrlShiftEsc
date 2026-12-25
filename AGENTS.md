# AGENTS.md — CtrlShiftEsc Engineering Guide

## Project Mission

**CtrlShiftEsc** is an open-source, MIT-licensed, high-performance cross-platform desktop task manager for **macOS, Windows, and Linux**, inspired by Windows 11 Task Manager while strictly honoring native OS telemetry semantics.

## Architecture (5 Decoupled Layers)

1. **Platform Providers (`core/crates/platform`)** — OS-specific collectors (`macos.rs`, `linux.rs`, `windows.rs`) over `sysinfo 0.40.5`, `macmon 0.13` (macOS ARM64), `nvml-wrapper 0.13`, `procfs`/`nix`, `windows 0.101`, `mach2`/`objc2-*`/`plist`.
2. **Rust Core (`core/crates/core`)** — Platform-neutral telemetry models, 6-state `MetricAvailability`, capability detection, monotonic delta calculations, PID-reuse `(pid, start_time_ns)` verification, and bounded ring history.
3. **C ABI FFI (`core/crates/ffi`)** — Single-call 8-byte-aligned flat binary arena snapshot (`CseSnapshotHeader` + fixed-stride `#[repr(C)]` rows + deduplicated UTF-8 string pool), `csbindgen` bindings, `catch_unwind` panic firewall, explicit `cse_snapshot_free`.
4. **.NET 10 Managed SDK (`src/CtrlShiftEsc.Managed`)** — `NativeLibrary.SetDllImportResolver`, `SafeHandle` lifetime management, zero-copy `ReadOnlySpan<T>` arena reader, `.csesnap` fixture playback, and async `ICoreClient`.
5. **Avalonia 12.2 Fluent 2 GUI (`src/CtrlShiftEsc.UI` + `src/CtrlShiftEsc.App`)** — `Avalonia.Themes.Fluent2`, MIT `ProDataGrid 12.2.0.1`, `CommunityToolkit.Mvvm`, custom zero-alloc Skia `TelemetryChartControl` & `MultiCoreGridControl`, build-time MIT Fluent System Icons (`StreamGeometry`), EN & 简体中文 i18n.

Plus **`core/crates/cli` (`cse-cli`)** for headless telemetry verification, capability auditing, `.csesnap` capture, and benchmarking.

## Non-Negotiable Engineering Constraints

- **100% MIT-compatible dependencies only.** Never introduce GPL, LGPL, AGPL, or proprietary packages (specifically banned: commercial `Avalonia.Controls.TreeDataGrid >= 11.2.0`, LGPL `amdgpu_sysfs`, LGPL `systemd` crate, `fastfetch` FFI, `System Informer` `phlib`).
- **Never zero-fill unavailable metrics.** Every optional metric uses explicit `MetricAvailability` (`Available`, `Unsupported`, `PermissionDenied`, `TemporarilyUnavailable`, `NotApplicable`, `CollectionFailed`) and renders `—` with an explanatory tooltip in the UI.
- **Never fabricate OS concepts.** Show native `launchd` on macOS, `systemd` on Linux, and SCM on Windows; show Unified Memory honestly on Apple Silicon; disable `Set affinity` on macOS XNU with a clear explanation.
- **PID-reuse safety:** Every process mutation/termination verifies `(pid, start_time_ns)` before acting.
- **No warning suppressions:** Fix Rust Clippy (`-D warnings`) and .NET (`TreatWarningsAsErrors=true`) warnings at their source.
- **Performance discipline:** Always pass `.without_tasks()` to `sysinfo::ProcessRefreshKind` on normal ticks; check ACPI D3 `runtime_status` before probing Linux GPUs; keep all OS calls off the Avalonia UI thread; render charts with zero per-frame allocations.

## Build & Test Commands

```bash
# Rust Core, FFI & CLI
cd core
cargo fmt --all -- --check
cargo clippy --workspace --all-targets -- -D warnings
cargo test --workspace
cargo build --release -p ctrlshiftesc-ffi -p ctrlshiftesc-cli
./target/release/cse-cli capabilities
./target/release/cse-cli info
./target/release/cse-cli snapshot --top 10

# Stage native library & run .NET 10 solution (use ~/.dotnet/dotnet if host default is .NET 11)
mkdir -p src/CtrlShiftEsc.Managed/runtimes/osx-arm64/native
cp core/target/release/libctrlshiftesc_core.dylib src/CtrlShiftEsc.Managed/runtimes/osx-arm64/native/
dotnet build CtrlShiftEsc.sln -c Release
dotnet test CtrlShiftEsc.sln -c Release --no-build

# Run desktop app natively
dotnet run --project src/CtrlShiftEsc.App/CtrlShiftEsc.App.csproj -c Release

# Linux Docker verification (non-privileged, arm64 or amd64)
bash docker/run-linux-tests.sh
```

## Benchmarks

```bash
./core/target/release/cse-cli bench --iterations 50
```

## Git & Release Workflow

- Lightweight GitHub Flow: branch from `main`, Conventional Commits (`feat:`, `fix:`, `docs:`, `perf:`, `test:`, `ci:`, `chore:`), link PRs to Issues.
- Never commit build artifacts, `.dylib`/`.so`/`.dll` outputs, VM files, keys, or personal data.
- Tag releases as `vX.Y.Z` to trigger `.github/workflows/release.yml` (cross-platform artifacts + SHA-256 checksums + provenance).

## Known Limitations & Honest Status

- **macOS signing/notarization:** Local & unsigned CI builds use ad-hoc signing (`CODESIGN_IDENTITY=-`) and are not notarized for Gatekeeper unless Developer ID secrets are configured.
- **macOS CPU affinity:** Unsupported by XNU; intentionally disabled.
- **Linux Docker validation:** Verifies `/proc`, `/sys`, cgroups, FFI, and headless Avalonia/Xvfb, but cannot validate physical GPUs, host systemd services, or full desktop window managers; native Linux runners/machines supplement this.
- **Windows local VM:** See `docs/testing/verification-matrix.md` for live native vs CI verification coverage.
