# Cross-Platform Verification Matrix

Last updated: `2026-12-26`

This matrix records **honest, evidence-backed verification status** per platform and architecture. Compilation is never equated with runtime verification, Docker container tests are never equated with full Linux desktop hardware verification, and x64 emulation on ARM64 is never counted as native x64 verification.

## Verification Status Legend

- **Passed** — Executed and verified in the stated environment with zero skipped assertions.
- **Partial** — Executed under documented environment constraints (e.g., non-privileged Docker without physical GPU/systemd).
- **CI Only** — Verified on GitHub Actions native runners; not yet verified interactively on local physical hardware.
- **Not Yet Verified** — Not yet executed in that target environment (tracked in GitHub Issue `#8`).

## Platform & Architecture Matrix

| Target | Build Passed | Unit & FFI Tested | Integration / Controlled Workload | GUI Headless Visual Tests | Native Runtime Verified | Hardware Metrics Verified | Packaging Verified | Notes & Constraints |
|---|---|---|---|---|---|---|---|---|
| **macOS ARM64** (`aarch64-apple-darwin` / `osx-arm64`) | **Passed** (`cargo clippy -D warnings`, `dotnet build -c Release`) | **Passed** (16/16 Rust + 11/11 FFI + 11/11 VM/Service) | **Passed** (16/16 Apple M5 workload checks vs `sysctl`/`vm_stat`) | **Passed** (4/4 Avalonia Headless Skia suites + 26-frame Dark/Light `zh-CN` pixel-diff matrix vs live Win11 `Taskmgr.exe`) | **Passed** (Live GUI on Apple M5 / macOS 27.3 + full headless Skia v0.4.0 pixel audit, `48.4 MiB` RSS) | **Passed** (Apple M5 E/S cores, live MHz, CPU/GPU/DRAM/Sys power via `macmon` CLPC, SMC temps, Unified GPU mem, NVMe IOPS/latency, `launchd`) | **Passed** (`.app` with `CtrlShiftEsc.icns` + `.dmg` built, `codesign --verify --deep --strict`, mounted & launched natively; ad-hoc signed, not notarized) | Primary native development host. |
| **macOS x86-64** (`x86_64-apple-darwin` / `osx-x64`) | **Passed** (cross-compiled locally & GitHub Actions `macos-15`) | **Not Yet Verified** (requires Intel Mac hardware) | **Not Yet Verified** | **Not Yet Verified** | **Not Yet Verified** | **Not Yet Verified** | **CI Only** (`macos-15` cross-pack) | Tracked in Issue `#8`. |
| **Linux ARM64** (`aarch64-unknown-linux-gnu` / `linux-arm64`) | **Passed** (Ubuntu 24.04 Docker + GitHub Actions `ubuntu-24.04-arm`) | **Passed** (19/19 Rust + 11/11 FFI + 15/15 GUI Headless in Docker & CI) | **Partial** (64 MiB + 1-core + `--memory 1g` cgroups v2 verified in Docker; no physical GPU/systemd in container) | **Passed** (Avalonia Headless Skia + `xvfb-run` smoke launch in Docker) | **Partial** (Non-privileged Docker + Xvfb + GitHub runner; physical Wayland/X11 desktop tracked in `#8`) | **Partial** (`/proc`, `/sys`, cgroups v2, diskstats verified; physical NVML/AMDGPU/hwmon tracked in `#8`) | **Passed** (`.tar.gz` + `.deb` verified in Docker / CI) | Non-privileged Docker never uses `--privileged`. |
| **Linux x86-64** (`x86_64-unknown-linux-gnu` / `linux-x64`) | **CI Only** (`ubuntu-latest` GitHub Actions) | **CI Only** (Rust + FFI + GUI Headless) | **CI Only** (`cse-cli` live smoke) | **CI Only** (Avalonia Headless Skia) | **CI Only** (physical X11/Wayland desktop tracked in `#8`) | **Not Yet Verified** (physical x86-64 hardware GPU/RAPL tracked in `#8`) | **CI Only** (`.tar.gz` + `.deb`) | Verified natively on GitHub `ubuntu-24.04` x64 runner. |
| **Windows x86-64** (`x86_64-pc-windows-msvc` / `win-x64`) | **Passed** (local `cargo clippy --target x86_64-pc-windows-msvc` + GitHub Actions `windows-latest`) | **CI Only** (Rust + FFI + GUI Headless on `windows-2025`) | **CI Only** (`cse-cli` live smoke on `windows-2025`) | **CI Only** (Avalonia Headless Skia on `windows-2025`) | **CI Only** (interactive Win11 desktop/UAC tracked in `#8`) | **Partial** (Win32/PDH/K32/SCM on Windows Server runner; physical WDDM GPU tracked in `#8`) | **CI Only** (Portable `.zip`) | Never conflated with Windows ARM64 x64 emulation. |
| **Windows ARM64** (`aarch64-pc-windows-msvc` / `win-arm64`) | **Passed** (GitHub Actions `windows-11-arm` + local `dotnet publish -r win-arm64`) | **Passed** (Rust + FFI + 15/15 GUI Headless on `windows-11-arm`) | **Passed** (`cse-cli` live smoke + full-stack live desktop capture) | **Passed** (Avalonia Headless Skia + 22-frame live 200% DPI `2360×1480` component-level forensic comparison vs native `Taskmgr.exe`) | **Passed** (Live native Windows 11 Pro 25H2 Build `26200.10253` ARM64 VM at 192 DPI / 200% scale: v0.5.0 verified 200% native component-by-component parity across TitleBar/SearchBox/Captions, all 8 outlined NavRail icons, CommandBars, fixed-width `SysListView32` columns & row densities on all 6 tables, Performance `10×20` charts & `zh-CN` units, and Settings `32px` ComboBoxes / `18×18` CheckBoxes) | **Partial** (VM virtual NVMe/vmxnet3/SVGA 3D verified live; physical Qualcomm Snapdragon X hardware sensors tracked in `#8`) | **Passed** (Portable `.zip`, `*.pdb` stripped) | Verified live on Windows 11 Pro 25H2 ARM64 (Build `26200.10253`) at 200% DPI. |

## Automated Quality Gates

- Rust formatting (`cargo fmt --all -- --check`)
- Strict Clippy (`cargo clippy --workspace --all-targets -- -D warnings`)
- License & advisory policy (`cargo deny check licenses advisories bans sources` — zero GPL/LGPL/AGPL)
- Vulnerability audit (`cargo audit` — 0 vulnerabilities; `dotnet list package --vulnerable`)
- .NET build with `TreatWarningsAsErrors=true` across `CtrlShiftEsc.Managed`, `CtrlShiftEsc.UI`, `CtrlShiftEsc.App`, `CtrlShiftEsc.Managed.Tests`, `CtrlShiftEsc.UI.Tests`
- Cross-language FFI struct size/alignment/offset parity & PID-reuse rejection tests
- Deterministic Avalonia Headless Skia visual regression tests (`Light`, `Dark`, `zh-CN`, compact breakpoint, multi-page luminance & contrast assertions)
