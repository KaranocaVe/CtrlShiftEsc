# Contributing to CtrlShiftEsc

Thank you for your interest in contributing to **CtrlShiftEsc**!

## Engineering Standards

- **Correctness over cosmetics:** Never fabricate metrics, substitute `0` for unavailable sensors, or mask OS differences. Every metric uses an explicit `MetricAvailability` status (`Available`, `Unsupported`, `PermissionDenied`, `TemporarilyUnavailable`, `NotApplicable`, `CollectionFailed`).
- **License hygiene:** CtrlShiftEsc is **MIT-licensed**. Do not introduce GPL, LGPL, AGPL, or proprietary/commercial dependencies (including commercial `Avalonia.Controls.TreeDataGrid >= 11.2.0`, `amdgpu_sysfs`, or `systemd` LGPL crates).
- **Minimal, idiomatic code:** Prefer mature upstream libraries over custom forks; keep OS providers thin, well-documented, and verified by tests.
- **No warning suppression:** Fix Rust Clippy (`-D warnings`, `--locked`) and .NET (`TreatWarningsAsErrors=true`, `EnableNETAnalyzers=true`, `EnableTrimAnalyzer=true`, `NuGetAuditLevel=low`) warnings at their source instead of disabling them.

## GitHub Workflow

1. Link every non-trivial change to a GitHub Issue.
2. Branch from `main` using descriptive names (e.g., `feat/12-macos-gpu-metrics`, `fix/34-pid-reuse-guard`).
3. Use [Conventional Commits](https://www.conventionalcommits.org/) (`feat:`, `fix:`, `perf:`, `docs:`, `refactor:`, `test:`, `ci:`, `build:`, `chore:`) — PR titles are validated automatically by `PR Hygiene`.
4. Keep commits atomic and scoped to a single concern.
5. Run the unified `just` quality gates locally before opening a Pull Request:
   - Formatting & static audit: `just lint` (run `just fmt` to auto-fix formatting across `justfile`, Rust, and `.NET`)
   - Full build & test pipeline: `just ci`
   - Optional Linux container verification: `just docker-test`
6. Include screenshots for GUI changes (`just screenshots` regenerates docs captures) and `just bench` / `--self-test` numbers for performance changes in your PR description.

## Automated Releases & 6-Platform Verification Gate

Releases are automated via [Release Please](https://github.com/googleapis/release-please) (`.github/workflows/release-please.yml`, `release-please-config.json`, `.release-please-manifest.json`):

1. Merge Conventional Commits (`feat:`, `fix:`, `perf:`, `revert:`) into `main`.
2. Release Please maintains a rolling Release PR (`chore(release): release X.Y.Z`) that bumps `core/Cargo.toml`, `core/Cargo.lock`, `Directory.Build.props`, `.release-please-manifest.json`, and `CHANGELOG.md`.
3. Merging the Release PR creates a **Draft GitHub Release** and triggers `.github/workflows/release.yml`:
   - Builds all 6 native platform packages (`osx-arm64`, `osx-x64`, `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`), generates an SPDX 2.3 SBOM and deterministic `SHA256SUMS.txt`, and stages them into the Draft Release.
   - Runs `.github/workflows/verify-release.yml` across **all 6 native OS/CPU runners** (`macos-15`, `macos-15-intel`, `windows-latest`, `windows-11-arm`, `ubuntu-latest`, `ubuntu-24.04-arm`), validating checksums, codesign/PE/AppStream/`.deb` clean install & uninstall, live OS telemetry, performance/memory budgets, and 9-page Dark+Light/CJK `--self-test` screenshots.
   - **On 6/6 pass:** verifies `SHA256SUMS.txt`, attests SLSA build provenance + SPDX SBOM, signs `SHA256SUMS.txt` with keyless Sigstore Cosign, attaches the performance/screenshot report + `contact-sheet.png`, publishes & seals the Immutable Release, and syncs `KaranocaVe/homebrew-tap` (stable releases only).
   - **On any failure:** automatically withdraws the Draft Release before publication, opens a `chore(release): revert unpublished <tag>` PR to restore manifest parity, and files a labeled `[Release Rollback]` alert issue with diagnostics.

## Development Setup

See [docs/development/environment.md](docs/development/environment.md), [AGENTS.md](AGENTS.md), and the root [justfile](justfile) for toolchain versions, local recipes, Docker Linux testing, and cross-platform validation requirements.
