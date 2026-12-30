<p align="center">
  <img src="docs/assets/icon-macos.png" width="112" height="112" alt="CtrlShiftEsc macOS Liquid Glass Icon" />
</p>

<h1 align="center">CtrlShiftEsc</h1>

<p align="center">
  <strong>Windows 11 Task Manager for macOS and Linux. Yes, really.</strong><br />
  <sub>Open an unmistakably real Windows 11 Task Manager on your MacBook and watch people do a double take.</sub>
</p>

<p align="center">
  <a href="https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-osx-arm64.dmg"><img src="https://img.shields.io/badge/macOS_Apple_Silicon-Download_.dmg-0078D4?style=for-the-badge&logo=apple&logoColor=white" alt="Download for macOS Apple Silicon" /></a>
  <a href="https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-osx-x64.dmg"><img src="https://img.shields.io/badge/macOS_Intel-Download_.dmg-555555?style=for-the-badge&logo=apple&logoColor=white" alt="Download for macOS Intel" /></a>
  <a href="https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-win-x64.zip"><img src="https://img.shields.io/badge/Windows_x64-Portable_.zip-0078D4?style=for-the-badge&logo=windows11&logoColor=white" alt="Download for Windows x64" /></a>
  <a href="https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/ctrlshiftesc-amd64.deb"><img src="https://img.shields.io/badge/Linux_x64-Download_.deb-E95420?style=for-the-badge&logo=ubuntu&logoColor=white" alt="Download for Linux x64" /></a>
</p>

<p align="center">
  <a href="#download">All Downloads &amp; Homebrew</a> ·
  <a href="README.zh-CN.md">简体中文</a> ·
  <a href="https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest">Release Notes</a> ·
  <a href="LICENSE">MIT License</a>
</p>

<p align="center">
  <img src="docs/assets/screenshots/scene-macos-hero.png" alt="Windows 11 Task Manager running natively on a macOS desktop monitoring an Apple M5 CPU" />
</p>

---

## Wait… what is this?

**CtrlShiftEsc** started as a prank: *what happens when someone walks past your MacBook or Linux desk and sees Windows 11's Task Manager casually graphing an Apple Silicon chip?*

We just committed to the bit a little too hard.

Instead of a fake screenshot or sluggish Electron wrapper, it's a fast, native desktop task manager that actually works. Every curve is live, every action works, and underneath the Windows 11 disguise it tells the truth about your OS — showing real Apple Silicon cores, temperatures, watts, Unified Memory, and `launchd` on macOS, real `/proc` and `systemd` on Linux, and real Win32 services on Windows (in case you want to open Task Manager *next* to Task Manager).

## Light ⟷ Dark Curtain Comparison

<p align="center">
  <img src="docs/assets/screenshots/curtain-light-dark.webp" alt="Animated curtain comparison between Light Mode and Dark Mode on live Apple M5 telemetry" />
  <br />
  <sub>Instant Light, Dark, and System theme switching — live Retina captures on Apple M5.</sub>
</p>

## More Scenes

### Dark Mode on macOS — `Graphics API: Metal` & `32.0 GB Unified memory`

<p align="center">
  <img src="docs/assets/screenshots/scene-macos-dark.png" alt="CtrlShiftEsc Dark Mode windows showing Apple M5 GPU Metal and Unified Memory on macOS" />
</p>

### 8 Languages Built In

Switches live between **English**, **简体中文**, **繁體中文**, **日本語**, **한국어**, **Deutsch**, **Français**, and **Español** — matching Microsoft's native Windows 11 Task Manager wording and regional number formatting in every locale.

<p align="center">
  <img src="docs/assets/screenshots/scene-multilang.png" alt="CtrlShiftEsc running in Japanese and German on macOS" />
</p>

## Highlights

- **All 7 classic pages:** Processes (3-tier grouping, expandable app trees, heatmaps, `Ctrl`-hold pause), Performance (CPU, per-core grid, Memory, Disk, Network, GPU), App history, Startup apps, Users, Details, and Services.
- **No fabricated numbers:** Missing OS sensors display `—` with a clear tooltip instead of fake zeros.
- **Blends into your macOS Dock:** Crafted in Apple's **Icon Composer** with Liquid Glass layers (`Assets.car` + squircle `.icns`) — innocent in your Dock until someone clicks it.
- **NativeAOT, instant startup, minimal RAM:** Compiled ahead-of-time to native machine code (`.NET 10 NativeAOT` + Rust core) across all 6 platforms with zero JIT overhead, zero telemetry, and 100% MIT open source.

---

## Download

### macOS — Homebrew Tap (Recommended)

```bash
brew install --cask karanocave/tap/ctrlshiftesc
```

### Direct One-Click Downloads (Always Latest Release)

| Platform | Architecture | One-Click Download | Format |
|---|---|---|---|
| **macOS** | Apple Silicon (`arm64`) | [**Download `CtrlShiftEsc-osx-arm64.dmg`**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-osx-arm64.dmg) | `.dmg` *(ad-hoc signed; right-click → Open or `xattr -cr` on first run)* |
| **macOS** | Intel (`x86_64`) | [**Download `CtrlShiftEsc-osx-x64.dmg`**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-osx-x64.dmg) | `.dmg` |
| **Windows** | x64 (`x86_64`) | [**Download `CtrlShiftEsc-win-x64.zip`**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-win-x64.zip) | NativeAOT portable `.zip` *(extract & run, zero install)* |
| **Windows** | ARM64 (`aarch64`) | [**Download `CtrlShiftEsc-win-arm64.zip`**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-win-arm64.zip) | NativeAOT portable `.zip` |
| **Linux** | x64 (`amd64`) | [**`.deb`**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/ctrlshiftesc-amd64.deb) · [**`.tar.gz`**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-linux-x64.tar.gz) | Debian/Ubuntu package or portable archive |
| **Linux** | ARM64 (`arm64`) | [**`.deb`**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/ctrlshiftesc-arm64.deb) · [**`.tar.gz`**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/CtrlShiftEsc-linux-arm64.tar.gz) | Debian/Ubuntu package or portable archive |

SHA-256 checksums: [`SHA256SUMS.txt`](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest/download/SHA256SUMS.txt) · All releases: [GitHub Releases](https://github.com/KaranocaVe/CtrlShiftEsc/releases)

---

## Star History

<a href="https://star-history.com/#KaranocaVe/CtrlShiftEsc&Date">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/svg?repos=KaranocaVe/CtrlShiftEsc&type=Date&theme=dark" />
    <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/svg?repos=KaranocaVe/CtrlShiftEsc&type=Date" />
    <img alt="Star History Chart" src="https://api.star-history.com/svg?repos=KaranocaVe/CtrlShiftEsc&type=Date" />
  </picture>
</a>

---

## Building from Source

Requires **Rust ≥ 1.95**, **.NET 10 SDK**, and [**`just`**](https://github.com/casey/just).

```bash
just run          # Build and launch natively
just ci           # Run full Rust + .NET build and test suite
just docker-test  # Run the Linux container test suite
```

<details>
<summary>Under the hood (for the curious)</summary>

- Powered by a **Rust** telemetry core and an **Avalonia** desktop UI communicating over a flat binary C ABI arena.
- Engineering guide: [AGENTS.md](AGENTS.md) · Contributing: [CONTRIBUTING.md](CONTRIBUTING.md)
- Architecture decisions: [docs/architecture/decisions/](docs/architecture/decisions/)
- Platform verification & benchmarks: [docs/testing/verification-matrix.md](docs/testing/verification-matrix.md) · [docs/testing/benchmarks.md](docs/testing/benchmarks.md)
- Third-party attributions: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)

</details>

## License

[MIT](LICENSE)
