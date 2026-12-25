# SPDX License Compatibility Audit & Compliance Policy

**Project:** CtrlShiftEsc  
**Target Project License:** `MIT` ([LICENSE](../../LICENSE))  
**Audit Date:** 2026-12-25  
**Scope:** End-to-end license verification across the Rust telemetry core (`ctrlshiftesc-core`), C ABI FFI tooling, .NET 10 / Avalonia 12.2 desktop UI, UI icons and typography, headless testing dependencies, installer/packaging toolchains, and all 12 surveyed reference projects.  
**Related Documents:** [Backend Survey](./backend-survey.md) · [Backend Capability Matrix](./backend-capability-matrix.md) · [ADR-0001](../architecture/decisions/ADR-0001-backend-core-stack.md) · [THIRD_PARTY_NOTICES.md](../../THIRD_PARTY_NOTICES.md)

---

## 1. Executive Determination

**Result: PASS — Distributing CtrlShiftEsc under the `MIT` License is legally clean and commercially unrestricted.**

Every direct runtime dependency, build-time code generator, bundled icon/font asset, and release packaging tool selected for CtrlShiftEsc carries a permissive OSI-approved license (`MIT`, `Apache-2.0`, `BSD-2-Clause`, `BSD-3-Clause`, `ISC`, `Zlib`, or `OFL-1.1` for the bundled Inter typeface) with **zero copyleft (`GPL`, `LGPL`, `AGPL`, `MPL`)** and **zero proprietary, commercial, or revenue-gated (`OSMF`, `AvaloniaUI.Licensing`, Inno Setup commercial)** dependencies anywhere in the build or distribution chain.

All source-level audits uncovered multiple non-obvious licensing traps—including GitHub API `NOASSERTION` masks, statically linked GPL/LGPL subtrees inside MIT-labeled repos, embedded LGPL binary resources, a proprietary mid-minor NuGet transition (`Avalonia.Controls.TreeDataGrid >= 11.2.0`), and commercial installer EULAs. Every identified trap is documented and rejected below with a verified permissive replacement.

---

## 2. Rejected Copyleft, Commercial & Restricted Dependencies

The following libraries, subcomponents, and tools are **explicitly prohibited** from entering CtrlShiftEsc's dependency graph, source tree, or CI release pipeline:

| Candidate / Component | Version / Scope | Verified License (SPDX / Terms) | Contamination / Legal Risk Mechanism | Approved Replacement in CtrlShiftEsc |
|---|---|---|---|---|
| **`Syllo/nvtop`** | `4.0.0` (entire codebase) | **`GPL-3.0-or-later`** *(GitHub API reports `NOASSERTION` due to `LICENSE -> COPYING` symlink; verified in `COPYING` & headers)* | Strong copyleft; copying or translating C/Obj-C code into CtrlShiftEsc would require relicensing the combined work under GPL-3.0. | **Strict NO-COPY.** Studied solely as an OS/kernel ABI reference; all Linux DRM/NVML and macOS GPU code written clean-room in Rust. |
| **`amdgpu_sysfs`** *(crates.io)* | `0.22.0` | **`LGPL-3.0-or-later`** | Rust compiles crates via static linkage into `ctrlshiftesc_core`; static linking LGPL-3.0 triggers relinking/object-distribution obligations incompatible with a clean MIT distribution. | Direct clean-room `/sys/class/drm` sysfs parsing (~80 LoC, MIT) or optional `libdrm_amdgpu_sys 0.9.0` (`MIT`). |
| **`systemd`** *(crates.io)* | `0.11.1` | **`LGPL-2.1-or-later WITH GCC-exception-2.0`** | C FFI bindings to `libsystemd`; introduces LGPL linkage plus runtime native `libsystemd.so` dependency. | Pure-Rust **`zbus 6.8.0`** (`MIT`) + **`zbus_systemd 0.26201.0`** (`MIT OR Apache-2.0`) communicating directly over D-Bus. |
| **`fastfetch-cli/fastfetch`** *(PawnIO blob & C linking)* | `2.73.1` (`src/3rdparty/pawnio/IntelMSR.bin`) | **`LGPL-2.1-or-later`** *(embedded inside an otherwise `MIT` repo as Win32 `RCDATA`)* | Linking `fastfetch` Windows CPU modules embeds an LGPL-2.1 kernel/MSR binary blob (also fails MSVC builds due to GNU C23). | Do not FFI-link `fastfetch`. Re-implement unprivileged SMBIOS/cache/storage OS API calls clean-room in Rust using `windows` & `smbios-lib`. |
| **`winsiderss/systeminformer`** *(`phlib` + `tools/thirdparty/`)* | `v4.0.26241.138` (`phlib/include/exprodid.h`, `tools/thirdparty/*`) | **`GPL-3.0`-derived** (`exprodid.h`); **`GPL-2.0-only`** (`md5`, `ssdeep`); **`GPL-2.0-or-later`** (`sha256`); **`LGPL-2.1-or-later`** (`sha`, `7zip` + unRAR) | Although Winsider's first-party code is `MIT`, `phlib` statically links `thirdparty.lib` containing GPLv2/LGPL modules and includes GPLv3-derived `exprodid.h`. | **Never link `phlib` or `thirdparty.lib` and never copy `exprodid.h`.** Reference only verified first-party MIT headers/modules (`phnt/`, `SystemInformer/`, `ExtendedTools/`, `AgentTools/`) for clean-room Rust `windows` calls. |
| **`exelban/stats`** *(`Modules/Sensors/bridge.h`)* | `v3.1.5` (`bridge.h:11`) | **Cites MenuMeters `GPL-2.0-only` provenance** *(inside an otherwise `MIT` repo)* | Private Apple C prototypes in `bridge.h` carry a GPL-2.0 attribution comment. | Exclude `bridge.h` completely. Use **`macmon 0.13.0`** (`MIT`) on Apple Silicon and write minimal fresh Rust `extern "C"` declarations where needed. |
| **`aristocratos/btop4win`** *(external `LHM-CppExport`)* | `v1.0.5` (`Release-LHM`) | **`MPL-2.0`** (`LibreHardwareMonitor`) + `WinRing0x64.sys` *(plus `Apache-2.0` host)* | File-level weak copyleft (`MPL-2.0`), mandatory UAC admin, HVCI incompatibility, CVE-2020-14979 privilege-escalation driver, and Windows 11 Defender blocks. | Reject completely. Use unprivileged user-mode Windows APIs (`windows 0.101`, PDH/Perflib V2, DXGI/D3DKMT, `nvml-wrapper`). |
| **`Avalonia.Controls.TreeDataGrid`** *(NuGet `>= 11.2.0`)* | `11.2.0` – `12.3.4` | **Proprietary / Commercial** *(depends on `AvaloniaUI.Licensing >= 3.2.1`)* | Transitioned from MIT (`<= 11.1.1`, archived 2025-10-13) to paid **Avalonia Pro / Accelerate** requiring `<AvaloniaUILicenseKey />`. Incompatible with MIT open-source distribution. | **`ProDataGrid 12.2.0.1`** + **`ProDataGrid.SourceGenerators 12.2.0.1`** (`MIT`, `wieslawsoltes/ProDataGrid`), or fallback **`TreeDataGrid.Controls.Avalonia 12.2.0`** (`MIT`). |
| **WiX Toolset** *(official binaries)* | `v6` / `v7` | **`MS-RL`** source; **Open Source Maintenance Fee (OSMF) EULA** on official binaries | Official binaries impose a recurring commercial maintenance fee above USD 10,000/yr gross revenue; breaks frictionless commercial/enterprise forkability. | **`Velopack 1.2.161`** (`vpk`, `MIT`) — generates Windows `Setup.exe`, portable ZIP, and `.msi` via Velopack's own compiled WiX fork without OSMF restrictions. |
| **Inno Setup** | `v6` / `v7` | **Proprietary / Commercial License** *(for business/commercial use)* | Free only for personal/non-commercial OSS; requires paid licensing for commercial distribution. | **`Velopack 1.2.161`** (`MIT`) + self-contained Portable `.zip`. |

### Reference-Only Permissive/Notice Boundaries
- **`aristocratos/btop` (`Apache-2.0`):** Not linked or copied; studied only for high-level concurrency/watchdog concepts. Avoids Apache-2.0 §4 modification notice propagation.
- **`giampaolo/psutil` & `shirou/gopsutil` (`BSD-3-Clause`):** Clean-room blueprints for cross-platform OS semantics (Rosetta 2 `hw.tbfrequency`, Windows handle-pinned PID check, multi-group CPU, Linux `/proc` edge cases). Standard attribution is recorded in [THIRD_PARTY_NOTICES.md](../../THIRD_PARTY_NOTICES.md).

---

## 3. Approved Dependency Register (Verified SPDX Licenses)

### 3.1 Rust Core Crates (`ctrlshiftesc-core`)

| Crate | Pinned / Target Version | Scope | Verified SPDX Expression | MIT Compatible? |
|---|---|---|---|---|
| `sysinfo` | `0.40.5` | All OSes (core baseline) | `MIT` | Yes |
| `macmon` | `0.13.0` (`default-features = false`) | `macos` + `aarch64` | `MIT` | Yes |
| `nvml-wrapper` | `0.13.0` | `linux`, `windows` | `MIT OR Apache-2.0` | Yes |
| `starship-battery` | `0.12.0` | All OSes | `ISC` | Yes |
| `listeners` | `0.6.1` | All OSes | `MIT` | Yes |
| `netstat2` *(optional)* | `0.11.2` | All OSes | `MIT OR Apache-2.0` | Yes |
| `smbios-lib` | `0.9.4` | All OSes | `MIT` | Yes |
| `sys-locale` | `0.3.2` | All OSes | `MIT OR Apache-2.0` | Yes |
| `serde` | `1.0.x` | All OSes | `MIT OR Apache-2.0` | Yes |
| `thiserror` | `2.0.x` | All OSes | `MIT OR Apache-2.0` | Yes |
| `raw-cpuid` | `11.6.0` | `x86` / `x86_64` | `MIT` | Yes |
| `file_icon_provider` | `1.0.3` | `macos`, `windows` | `MIT` | Yes |
| `png` | `0.17.x` | `macos`, `windows` | `MIT OR Apache-2.0` | Yes |
| `freedesktop-icons` | `0.4.0` | `linux` | `MIT` | Yes |
| `procfs` | `0.18.0` | `linux` | `MIT OR Apache-2.0` | Yes |
| `rustix` | `1.1.7` | `linux` | `Apache-2.0 WITH LLVM-exception OR Apache-2.0 OR MIT` | Yes |
| `nix` | `0.31.4` | `linux` | `MIT` | Yes |
| `zbus` | `6.8.0` | `linux` | `MIT` | Yes |
| `zbus_systemd` | `0.26201.0` | `linux` | `MIT OR Apache-2.0` | Yes |
| `libc` | `0.2.x` | `macos`, `linux` | `MIT OR Apache-2.0` | Yes |
| `mach2` | `0.8.1` | `macos` | `BSD-2-Clause OR MIT OR Apache-2.0` | Yes |
| `objc2` | `0.6.5` | `macos` | `MIT` | Yes |
| `objc2-core-foundation` | `0.3.2` | `macos` | `Zlib OR Apache-2.0 OR MIT` | Yes |
| `objc2-io-kit` | `0.3.2` | `macos` | `Zlib OR Apache-2.0 OR MIT` | Yes |
| `sysctl` | `0.7.1` | `macos` | `MIT` | Yes |
| `plist` | `1.11.0` | `macos` | `MIT` | Yes |
| `windows` | `0.101.0` | `windows` | `MIT OR Apache-2.0` | Yes |
| `csbindgen` *(build-dep)* | `1.9.8` | Build-time only | `MIT` | Yes |

*Note on `macmon 0.13.0` (`default-features = false`):* Transitive closure is strictly 4 permissive crates (`core-foundation` `MIT OR Apache-2.0`, `libc` `MIT OR Apache-2.0`, `serde` `MIT OR Apache-2.0`, `serde_json` `MIT OR Apache-2.0`).

### 3.2 .NET 10 / Avalonia UI & Testing Packages

| NuGet Package | Version | Scope | Verified SPDX Expression | MIT Compatible? |
|---|---|---|---|---|
| `.NET 10.0 LTS` Runtime / SDK | `10.0.16` / `10.0.405` | Runtime / Build | `MIT` | Yes |
| `Avalonia` | `12.2.2` | Runtime UI | `MIT` | Yes |
| `Avalonia.Desktop` | `12.2.2` | Runtime UI | `MIT` | Yes |
| `Avalonia.Skia` *(transitively `SkiaSharp 3.119.4`)* | `12.2.2` | Runtime UI | `MIT` *(Skia: `BSD-3-Clause`)* | Yes |
| `Avalonia.Themes.Fluent2` | `12.2.2` | Runtime UI | `MIT` | Yes |
| `Avalonia.Fonts.Inter` | `12.2.2` | Runtime UI + Tests | `MIT` *(bundles Inter typeface under `OFL-1.1`)* | Yes |
| `ProDataGrid` | `12.2.0.1` | Runtime UI | `MIT` | Yes |
| `ProDataGrid.SourceGenerators` | `12.2.0.1` | Build-time analyzer | `MIT` | Yes |
| `TreeDataGrid.Controls.Avalonia` *(approved fallback)* | `12.2.0` | Optional fallback | `MIT` | Yes |
| `CommunityToolkit.Mvvm` | `8.4.2` | Runtime UI | `MIT` | Yes |
| `Velopack` | `1.2.161` | Runtime updater / CLI | `MIT` | Yes |
| `Avalonia.Headless.XUnit` | `12.2.2` | Test-only | `MIT` | Yes |
| `xunit.v3` *(pinned `< 4.0.0`)* | `3.2.2` | Test-only | `Apache-2.0` | Yes |
| `Verify.Avalonia` | `1.4.1` | Test-only | `MIT` | Yes |

### 3.3 Bundled Icons, Typography & Packaging Tooling

| Asset / Tool | Version / Source | Verified SPDX License | Compliance Obligation |
|---|---|---|---|
| `microsoft/fluentui-system-icons` | Pinned commit via [scripts/sync-fluent-icons.py](../../scripts/sync-fluent-icons.py) | `MIT` | Include Microsoft MIT copyright notice in [THIRD_PARTY_NOTICES.md](../../THIRD_PARTY_NOTICES.md). Build-time SVG `<path>` extraction emits `StreamGeometry` XAML. |
| Inter Typeface (via `Avalonia.Fonts.Inter`) | Bundled with `Avalonia.Fonts.Inter 12.2.2` | `OFL-1.1` (package wrapper: `MIT`) | Permitted for bundling/redistribution with commercial and MIT apps; font files may not be sold by themselves; preserve SIL OFL 1.1 copyright & license text in [THIRD_PARTY_NOTICES.md](../../THIRD_PARTY_NOTICES.md). |
| `vpk` (`Velopack` CLI) | `1.2.161` | `MIT` | Windows `Setup.exe`/`.msi` & AppImage packaging; no OSMF fee. |
| `create-dmg` | `v1.3.0` | `MIT` | macOS `.dmg` assembly. |
| `nfpm` | `v2.49.2` | `MIT` | Linux `.deb` / `.rpm` packaging. |
| `appimagetool` | `AppImage/appimagetool` | `MIT` | Linux `.AppImage` packaging. |

---

## 4. Clean-Room Engineering Protocol & CI Enforcement

To prevent accidental license drift during development:

1. **Automated Rust Gate (`cargo-deny`):** Maintain a repository-root `deny.toml` executed on every pull request in CI (`cargo deny check licenses bans advisories`):
   - **Allowlist only:** `MIT`, `Apache-2.0`, `Apache-2.0 WITH LLVM-exception`, `BSD-2-Clause`, `BSD-3-Clause`, `ISC`, `Zlib`, `Unicode-3.0`, `CC0-1.0`.
   - **Hard bans:** Explicitly deny `amdgpu_sysfs`, `systemd`, `heim`, `battery`, `darwin-libproc`, `users`, and reject any crate resolving to `GPL-*`, `LGPL-*`, `AGPL-*`, `MPL-*`, or `CDDL-*`.
2. **Automated .NET / NuGet Gate:** Enforce a CI package audit verifying that no direct or transitive NuGet package resolves to `AvaloniaUI.Licensing`, `Avalonia.Controls.TreeDataGrid >= 11.2.0`, or any non-permissive/proprietary license expression.
3. **Clean-Room Rule for Reference Projects:**
   - **Zero code copying or direct line-by-line translation** from `Syllo/nvtop` (`GPL-3.0-or-later`), `aristocratos/btop` / `btop4win` (`Apache-2.0`), `fastfetch/src/3rdparty/pawnio/`, `systeminformer/phlib/include/exprodid.h`, `systeminformer/tools/thirdparty/`, or `stats/Modules/Sensors/bridge.h`.
   - All OS API invocations must be written cleanly against official OS documentation/headers (`windows` WDK/Win32 bindings, Linux kernel UAPI & `drm-usage-stats.rst`, Apple public frameworks + minimal clean-room `extern "C"` declarations for dynamically loaded libraries).
4. **Notice Maintenance:** Every addition to `Cargo.toml`, `Directory.Packages.props`, or bundled design assets must update [THIRD_PARTY_NOTICES.md](../../THIRD_PARTY_NOTICES.md) in the same pull request.
