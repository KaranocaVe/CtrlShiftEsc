<p align="center">
  <img src="docs/assets/icon-macos.png" width="112" height="112" alt="CtrlShiftEsc macOS Liquid Glass Icon" />
</p>

<h1 align="center">CtrlShiftEsc</h1>

<p align="center">
  <strong>Windows 11 Task Manager for macOS and Linux. Yes, really.</strong><br />
  <sub>Put an unmistakably real Windows 11 Task Manager on your MacBook and watch people do a double take.</sub>
</p>

<p align="center">
  <a href="https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest">Download Latest Release</a> ·
  <a href="README.zh-CN.md">简体中文</a> ·
  <a href="LICENSE">MIT License</a>
</p>

<p align="center">
  <img src="docs/assets/screenshots/hero-cpu-light.png" alt="Windows 11 Task Manager running natively on macOS displaying an Apple M5 CPU" />
</p>

---

## Wait… what is this?

**CtrlShiftEsc** started as a simple prank: *what happens when someone glances at your MacBook or Linux desktop and sees Windows 11's Task Manager casually monitoring an Apple Silicon chip?*

We just took the bit a little too far.

Instead of a fake mockup or a heavy web wrapper, it's an actually fast, native desktop task manager. Every graph moves in real time, every button works, and underneath the Windows 11 disguise it respects your actual operating system — showing real Apple Silicon cores, temperatures, watts, Unified Memory, and `launchd` on macOS, real `/proc` and `systemd` on Linux, and real Win32 services on Windows (in case you want to open Task Manager next to Task Manager for maximum confusion).

## More Screenshots

*(Real Retina captures taken live on macOS — no fake demo numbers.)*

| Dark Mode — `Apple M5 GPU` running `Metal` | Dark Mode — `32.0 GB Unified memory` |
|---|---|
| ![GPU 0 Apple M5 Metal Dark](docs/assets/screenshots/performance-gpu-dark.png) | ![Memory Unified Dark](docs/assets/screenshots/performance-memory-dark.png) |

<p align="center">
  <img src="docs/assets/screenshots/hero-cpu-zh-light.png" alt="CtrlShiftEsc in Simplified Chinese showing Apple M5 CPU" />
  <br />
  <sub>Full English & 简体中文 support — switches live without restarting.</sub>
</p>

## What Actually Works

- **All 7 familiar pages:** Processes (3-tier grouping, expandable app trees, heatmaps, and `Ctrl`-hold freeze), Performance (CPU, logical processor grid, Memory, Disk, Network, GPU), App history, Startup apps, Users, Details, and Services.
- **No made-up metrics:** If your OS doesn't expose a particular Windows sensor (like CPU core pinning on macOS), CtrlShiftEsc honestly displays `—` with an explanation instead of faking a zero.
- **Feels at home in your Dock:** On macOS, the app icon is rebuilt in Apple's **Icon Composer** with Liquid Glass layers so it blends right into your Dock — right up until someone clicks it.
- **Light, fast, and MIT-licensed:** Native performance, ~50 MB footprint, zero telemetry, zero ads, 100% open source.

## Download

Grab a prebuilt binary from [**GitHub Releases**](https://github.com/KaranocaVe/CtrlShiftEsc/releases/latest):

| Platform | Package | Notes |
|---|---|---|
| **macOS** (Apple Silicon & Intel) | `.dmg` / `.app.tar.gz` | Drag `CtrlShiftEsc.app` to Applications. Unsigned (ad-hoc signed), so on first launch right-click → **Open** or run `xattr -cr /Applications/CtrlShiftEsc.app`. |
| **Linux** (x64 & ARM64) | `.deb` / `-portable.tar.gz` | Debian/Ubuntu: `sudo apt install ./ctrlshiftesc_*.deb`, or extract the tarball and run `./ctrlshiftesc`. |
| **Windows** (x64 & ARM64) | `-portable.zip` | Unzip and launch `CtrlShiftEsc.exe`. |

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

- Built with a **Rust** telemetry core and an **Avalonia** desktop UI communicating over a C ABI binary arena.
- Engineering guide: [AGENTS.md](AGENTS.md) · Contributing: [CONTRIBUTING.md](CONTRIBUTING.md)
- Architecture decisions: [docs/architecture/decisions/](docs/architecture/decisions/)
- Platform verification & benchmarks: [docs/testing/verification-matrix.md](docs/testing/verification-matrix.md) · [docs/testing/benchmarks.md](docs/testing/benchmarks.md)
- Third-party attributions: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)

</details>

## License

[MIT](LICENSE)
