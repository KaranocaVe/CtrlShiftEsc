# Cross-Platform Verification Matrix

Last updated: `2026-12-31`

This matrix records **honest, evidence-backed verification status** per platform and architecture. Compilation is never equated with runtime verification, Docker container tests are never equated with full Linux desktop hardware verification, and x64 emulation on ARM64 is never counted as native x64 verification.

## Verification Status Legend

- **Passed** — Executed and verified in the stated environment with zero skipped assertions.
- **Partial** — Executed under documented environment constraints (e.g., non-privileged Docker or CI runner without physical GPU).
- **CI Native** — Executed natively on real matching OS + CPU architecture GitHub Actions runners (`verify-release.yml` + `ci.yml`); not yet verified interactively on local physical hardware.
- **Not Yet Verified** — Not yet executed in that target environment (tracked in GitHub Issue `#8`).

## Platform & Architecture Matrix

| Target | Build Passed | Unit & FFI Tested | GUI Headless Visual Tests | Native Packaged Runtime (`--self-test`) | Hardware Metrics Verified | Packaging Verified | Notes & Constraints |
|---|---|---|---|---|---|---|---|
| **macOS ARM64** (`aarch64-apple-darwin` / `osx-arm64`) | **Passed** | **Passed** (Rust + FFI + 58 UI tests) | **Passed** (Avalonia Headless Skia + 26-frame pixel-diff audit) | **Passed** (Local Apple M5 + CI `macos-15` DMG `--self-test`) | **Passed** (Apple Silicon E/P cores, `macmon` power, SMC temps, Unified GPU, NVMe, `launchd`) | **Passed** (`.dmg`, `Assets.car`, `codesign --deep --strict`, Homebrew Cask; ad-hoc signed unless `CODESIGN_IDENTITY` configured) | Primary native development host. |
| **macOS x86-64** (`x86_64-apple-darwin` / `osx-x64`) | **Passed** | **CI Native** (`macos-15-intel` packaged `--self-test`) | **CI Native** (live 9-page Dark + Light/`zh-CN` screenshots on `macos-15-intel`) | **CI Native** (`macos-15-intel` DMG mount, `codesign --strict`, live telemetry) | **Partial** (CI Intel macOS runner; local physical Intel Mac tracked in `#8`) | **Passed** (`CtrlShiftEsc-osx-x64.dmg` + Homebrew Cask) | Verified natively on Intel x86-64 macOS runner in every release. |
| **Linux x86-64** (`x86_64-unknown-linux-gnu` / `linux-x64`) | **Passed** (built on `ubuntu-24.04` for portable glibc floor) | **CI Native** (`ubuntu-24.04`) | **CI Native** (Avalonia Headless Skia + Xvfb `--self-test`) | **CI Native** (verified on clean `ubuntu-latest` / Ubuntu 26.04 LTS under Xvfb) | **Partial** (`/proc`, `/sys`, cgroups v2, diskstats; physical NVML/AMDGPU/hwmon tracked in `#8`) | **Passed** (reproducible `.tar.gz` + `.deb`, clean `apt-get install`/`remove`, `desktop-file-validate`, `appstreamcli`) | Dual-Ubuntu build (`24.04`) + verify (`26.04`) prevents glibc & `libicu` regressions. |
| **Linux ARM64** (`aarch64-unknown-linux-gnu` / `linux-arm64`) | **Passed** (Ubuntu 24.04 Docker + CI `ubuntu-24.04-arm`) | **Passed** (Rust + FFI + UI tests) | **Passed** (Avalonia Headless Skia + Xvfb `--self-test`) | **CI Native** (`ubuntu-24.04-arm` + non-privileged Docker) | **Partial** (`/proc`, `/sys`, cgroups v2; physical GPU/systemd desktop tracked in `#8`) | **Passed** (reproducible `.tar.gz` + `.deb` clean install/uninstall under Xvfb) | Non-privileged Docker never uses `--privileged`. |
| **Windows x86-64** (`x86_64-pc-windows-msvc` / `win-x64`) | **Passed** | **CI Native** (`windows-latest`) | **CI Native** (Avalonia Headless Skia + live Win32 `--self-test`) | **CI Native** (`windows-latest` NativeAOT `.zip` PE arch/version/sig + 10-page live `--self-test`) | **Partial** (Win32/PDH/K32/SCM on Windows runner; physical WDDM GPU tracked in `#8`) | **Passed** (NativeAOT portable `CtrlShiftEsc-win-x64.zip`) | Verified natively on `windows-latest` in PR smoke & every release. |
| **Windows ARM64** (`aarch64-pc-windows-msvc` / `win-arm64`) | **Passed** | **Passed** (`windows-11-arm` CI + live Win11 Pro 25H2 ARM64 VM) | **Passed** (Avalonia Headless Skia + 200% DPI side-by-side vs native `Taskmgr.exe`) | **Passed** (`windows-11-arm` CI + live Win11 25H2 ARM64 VM) | **Partial** (WDDM/PDH/WTS/SCM verified live; physical Snapdragon X sensors tracked in `#8`) | **Passed** (NativeAOT portable `CtrlShiftEsc-win-arm64.zip`) | Verified natively on both Windows 11 ARM64 VM and `windows-11-arm` runner. |

## Automated Quality, Security & Release Gates (Unified via `just`)

- **Formatting & Static Analysis:** `just fmt-check`, strict `cargo clippy --locked -- -D warnings`, `just check-bindgen`, `zizmor --persona=pedantic` workflow security audit, `cargo deny --locked` (MIT license policy + `yanked = "deny"`), MSBuild `NuGetAudit` (`NuGetAuditLevel=low`) + `just audit-dotnet`, and `.NET` Trim/SingleFile/CA analyzers.
- **SAST & Supply Chain:** 3-language CodeQL (`actions`, `rust`, `csharp` with `security-extended`), OpenSSF Scorecard, 100% SHA-pinned GitHub Actions with `persist-credentials: false`, polyglot SPDX 2.3 SBOM + attestation, SLSA build provenance attestation, and keyless Sigstore Cosign signatures (`SHA256SUMS.txt.sigstore.json`).
- **PR Smoke & Release Verification Gate:** PRs run full NativeAOT publish, packaging, and 10-page `--self-test` across macOS ARM64, Windows x64/ARM64, and Linux x64/ARM64; releases stage into Draft and pass 6/6 native runner verification (all 8 pages + `ja-JP`/Light `zh-CN` CJK font packs + SQLite/JSON/dialog AOT checks, performance/memory/size budgets, contact-sheet collage, release-over-release deltas) before sealing the Immutable Release — or auto-withdraw and open a revert PR on any failure.
