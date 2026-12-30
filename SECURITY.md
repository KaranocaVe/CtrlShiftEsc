# Security Policy

## Supported Versions

CtrlShiftEsc is currently under active pre-1.0 development. Security fixes are applied to `main` and shipped in the latest tagged release:

| Version | Supported |
|---|---|
| Latest release (`v0.16+`) | Yes |
| Older `0.x` releases | No (upgrade to latest) |

## Verifying Release Integrity & Provenance

Every CtrlShiftEsc release is verified end-to-end across all 6 native OS/architecture runners before publication, sealed as an **Immutable GitHub Release**, and accompanied by:

1. **SHA-256 Checksums (`SHA256SUMS.txt`):**
   ```bash
   sha256sum -c SHA256SUMS.txt --ignore-missing
   ```
2. **Keyless Sigstore Signature (`SHA256SUMS.txt.sigstore.json`):**
   ```bash
   cosign verify-blob SHA256SUMS.txt \
     --bundle SHA256SUMS.txt.sigstore.json \
     --certificate-identity-regexp "^https://github.com/KaranocaVe/CtrlShiftEsc/.github/workflows/release.yml@" \
     --certificate-oidc-issuer "https://token.actions.githubusercontent.com"
   ```
3. **GitHub SLSA Build Provenance & SPDX 2.3 SBOM Attestations:**
   ```bash
   gh attestation verify <downloaded-artifact> --repo KaranocaVe/CtrlShiftEsc
   ```
   A polyglot SPDX 2.3 SBOM (`CtrlShiftEsc-<version>.spdx.json`) covering both Rust (`Cargo.lock`) and `.NET` dependencies is attached directly to every release.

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
