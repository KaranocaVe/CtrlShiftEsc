# Development Environment & Prerequisites

## Reference Host Preflight (Updated 2026-12-26)

| Component | Detected Environment |
|---|---|
| **Host OS** | macOS 27.3 (Build `26C62`, Darwin `27.3.0`) |
| **CPU / RAM** | Apple M5 (`arm64`), 10 cores (4 Super + 6 Efficiency), 32 GiB Unified Memory |
| **Command Runner** | `just 1.59.0` (single entry point for local dev, CI, Docker tests, and release packaging) |
| **Rust Toolchain** | `rustc 1.99.1` / `cargo 1.99.1` (`aarch64-apple-darwin`, `x86_64-apple-darwin`, `x86_64-pc-windows-msvc`) |
| **Rust Security Tools** | `cargo-audit 0.23.0`, `cargo-deny 0.22.3` |
| **.NET SDK (Target LTS)** | `.NET SDK 10.0.405` / Runtime `10.0.16` (installed in `~/.dotnet`), host also has `.NET 11.0.101` |
| **Git & GitHub CLI** | `git 2.98.0`, `gh 2.108.0` |
| **Docker** | Docker `29.10.2` (`linux/arm64` native, `linux/amd64` buildx emulation available) |
| **Windows ARM64 VM** | VMware Fusion `26.5.0` running Windows 11 Pro 25H2 ARM64 (Build `26200.10253`, `4 vCPU`, `8192 MB`, 192 DPI / 200% scale) used for live side-by-side verification against native `Taskmgr.exe` alongside GitHub Actions `windows-2025` (x64) and `windows-11-arm` (ARM64) |
| **macOS Packaging / QA Tools** | `xcodebuild`, `lipo`, `hdiutil`, `codesign`, `iconutil`, `plutil` |

## Required Development Toolchains

1. **Rust >= 1.95** (Edition 2024; required by `sysinfo 0.40.5`).
   - Components: `rustfmt`, `clippy`.
   - Security policy tool: `cargo-deny` (enforced via `just deny`).
2. **.NET 10.0 LTS SDK** (`net10.0`, supported through November 2028).
   - If multiple SDKs are installed, pass `DOTNET="$HOME/.dotnet/dotnet"` (or ensure `DOTNET_ROOT` resolves `.NET 10.0`).
3. **[`just`](https://github.com/casey/just)** command runner (`just --list` shows every available workflow recipe).
4. **Git >= 2.40** and **GitHub CLI (`gh`)** for issue/PR/release workflows.
5. **Docker** (optional locally) for reproducible Linux ARM64/x86-64 builds and `/proc` + `/sys` + cgroups + headless Avalonia/Xvfb test runs via `just docker-test`.

## Platform-Specific Build Dependencies

### macOS
- Xcode Command Line Tools (`xcode-select --install`).
- No `sudo` required to build or run; Apple Silicon telemetry (`macmon` + `IOAccelerator` + `libproc`) operates completely unprivileged.

### Linux (Debian / Ubuntu)
- Run `just install-linux-deps`, which installs:
  - Build packages: `pkg-config libssl-dev libdbus-1-dev` (plus `build-essential` if not already installed)
  - Avalonia runtime / X11 / headless Skia deps: `libx11-6 libice6 libsm6 libfontconfig1 libfreetype6`
- Optional Xvfb desktop smoke testing: `xvfb` (preinstalled in `docker/Dockerfile.linux-test`).

### Windows
- Visual Studio Build Tools (MSVC C++ toolchain + Windows 11 SDK) and PowerShell 7 (`pwsh`).
- Native ARM64 (`aarch64-pc-windows-msvc` / `win-arm64`) and x64 (`x86_64-pc-windows-msvc` / `win-x64`) are distinct architectures; never treat x64 emulation on Windows ARM64 as native x64 verification.
