# Security Policy

## Supported Versions

CtrlShiftEsc is currently under active pre-1.0 development. Security fixes are applied to the `main` branch and the latest tagged release.

## Privilege Model & Design Commitments

Because a task manager interacts closely with operating system internals, CtrlShiftEsc adheres strictly to least-privilege engineering:

- **No default elevation:** CtrlShiftEsc never requests Administrator or `root` privileges on launch.
- **On-demand elevation only:** Elevated operations (e.g., modifying system services, inspecting protected processes, or toggling system-wide startup entries) are explicitly gated and clearly marked.
- **PID-reuse verification:** All destructive process actions verify `(pid, start_time)` identity before signaling or terminating a target process.
- **No telemetry:** CtrlShiftEsc collects and transmits zero user analytics or telemetry data.
- **Memory safety at FFI:** The Rust-to-.NET boundary uses explicit ownership (`SafeHandle` + `cse_snapshot_free`), panic firewalls (`catch_unwind`), bounds-checked slices, and ABI version verification.

## Reporting a Vulnerability

Please **do not** report security vulnerabilities through public GitHub issues.

Instead, open a [GitHub Private Security Advisory](https://github.com/KaranocaVe/CtrlShiftEsc/security/advisories/new) with:

- Affected version / commit SHA and OS / architecture
- Reproduction steps or proof of concept
- Expected security boundary and observed impact

We aim to acknowledge reports within 72 hours and coordinate a fix before public disclosure.
