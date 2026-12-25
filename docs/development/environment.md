# Development Environment & Prerequisites

## Reference Host Preflight (Recorded 2026-12-25)

| Component | Detected Environment |
|---|---|
| **Host OS** | macOS 27.3 (Build `26C62`, Darwin `27.3.0`) |
| **CPU / RAM** | Apple M5 (`arm64`), 10 cores (4 Super + 6 Efficiency), 32 GiB Unified Memory |
| **Rust Toolchain** | `rustc 1.99.1` / `cargo 1.99.1` (`aarch64-apple-darwin`, `x86_64-apple-darwin`, `x86_64-pc-windows-msvc`, `wasm32-unknown-unknown`) |
| **Rust Security Tools** | `cargo-audit 0.23.0`, `cargo-deny 0.22.3` |
| **.NET SDK (Target LTS)** | `.NET SDK 10.0.405` / Runtime `10.0.16` (installed in `~/.dotnet`), host also has `.NET 11.0.101` |
| **Git & GitHub CLI** | `git 2.98.0`, `gh 2.108.0` (authenticated with `repo`, `workflow`, `read:org`) |
| **Docker** | Docker `29.10.2` (`linux/arm64` native, `linux/amd64` buildx emulation available) |
| **VMware Fusion** | VMware Fusion `26.5.0` with running `Windows 11 64-bit Arm` VM (`4 vCPU`, `8192 MB`, NAT `192.168.94.139`). *Constraint:* VM has vTPM encryption enabled and no OpenSSH/WinRM/HGFS shared folder configured; local `vmrun` guest automation requires guest access configuration or encryption password, so Windows native validation uses GitHub Actions (`windows-2025` x64 + `windows-11-arm`) unless guest transport is enabled. |
| **macOS Packaging / QA Tools** | `xcodebuild`, `lipo`, `hdiutil`, `codesign`, `iconutil`, `plutil`, `screencapture`, `xctrace`, `cmake`, `pkg-config`, `python3`, `jq` |

## Required Development Toolchains

1. **Rust >= 1.95** (Edition 2024; required by `sysinfo 0.40.5`).
   - Components: `rustfmt`, `clippy`.
   - Recommended security tools: `cargo-audit`, `cargo-deny`.
2. **.NET 10.0 LTS SDK** (`net10.0`, supported through November 2028).
   - If multiple SDKs are installed, ensure `~/.dotnet` (or `DOTNET_ROOT`) resolves `.NET 10.0`.
3. **Git >= 2.40** and **GitHub CLI (`gh`)** for issue/PR/release workflows.
4. **Docker** (optional locally) for reproducible Linux ARM64/x86-64 builds and `/proc` + `/sys` + cgroups + headless Avalonia test runs.

## Platform-Specific Build Dependencies

### macOS
- Xcode Command Line Tools (`xcode-select --install`).
- No `sudo` required to build or run; Apple Silicon telemetry (`macmon` + `IOAccelerator` + `libproc`) operates completely unprivileged.

### Linux (Debian / Ubuntu)
- Build packages: `build-essential pkg-config libssl-dev libdbus-1-dev`
- Avalonia runtime / X11 / headless Skia deps: `libx11-6 libice6 libsm6 libfontconfig1 libfreetype6`
- Optional Xvfb desktop smoke testing: `xvfb`

### Windows
- Visual Studio Build Tools (MSVC C++ toolchain + Windows 11 SDK).
- Native ARM64 (`aarch64-pc-windows-msvc` / `win-arm64`) and x64 (`x86_64-pc-windows-msvc` / `win-x64`) are distinct architectures; never treat x64 emulation on Windows ARM64 as native x64 verification.
