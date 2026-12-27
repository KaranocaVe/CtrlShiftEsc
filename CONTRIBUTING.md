# Contributing to CtrlShiftEsc

Thank you for your interest in contributing to **CtrlShiftEsc**!

## Engineering Standards

- **Correctness over cosmetics:** Never fabricate metrics, substitute `0` for unavailable sensors, or mask OS differences. Every metric uses an explicit `MetricAvailability` status (`Available`, `Unsupported`, `PermissionDenied`, `TemporarilyUnavailable`, `NotApplicable`, `CollectionFailed`).
- **License hygiene:** CtrlShiftEsc is **MIT-licensed**. Do not introduce GPL, LGPL, AGPL, or proprietary/commercial dependencies (including commercial `Avalonia.Controls.TreeDataGrid >= 11.2.0`, `amdgpu_sysfs`, or `systemd` LGPL crates).
- **Minimal, idiomatic code:** Prefer mature upstream libraries over custom forks; keep OS providers thin, well-documented, and verified by tests.
- **No warning suppression:** Fix Rust Clippy (`-D warnings`) and .NET (`TreatWarningsAsErrors=true`, `NuGetAuditMode=all`) warnings at their source instead of disabling them.

## GitHub Workflow

1. Link every non-trivial change to a GitHub Issue.
2. Branch from `main` using descriptive names (e.g., `feat/12-macos-gpu-metrics`, `fix/34-pid-reuse-guard`).
3. Use [Conventional Commits](https://www.conventionalcommits.org/) (`feat:`, `fix:`, `docs:`, `refactor:`, `perf:`, `test:`, `ci:`, `build:`, `chore:`).
4. Keep commits atomic and scoped to a single concern.
5. Run the unified `just` quality gates locally before opening a Pull Request:
   - Formatting & static audit: `just lint` (run `just fmt` to auto-fix formatting across `justfile`, Rust, and `.NET`)
   - Full build & test pipeline: `just ci`
   - Optional Linux container verification: `just docker-test`
6. Include screenshots for GUI changes (`just screenshots` regenerates docs captures) and `just bench` numbers for performance changes in your PR description.

## Automated Releases

Releases are automated via [Release Please](https://github.com/googleapis/release-please) (`.github/workflows/release-please.yml`, `release-please-config.json`, `.release-please-manifest.json`):

1. Merge Conventional Commits (`feat:`, `fix:`, `perf:`, `revert:`) into `main`.
2. Release Please maintains a rolling Release PR (`chore(release): release X.Y.Z`) that bumps `core/Cargo.toml`, `Directory.Build.props`, `.release-please-manifest.json`, and `CHANGELOG.md`.
3. Merging the Release PR creates a draft GitHub Release and automatically invokes `.github/workflows/release.yml` to build all 6 platform packages, generate `SHA256SUMS.txt` and SLSA provenance attestations, upload artifacts into the draft, publish & seal the immutable release, and sync `KaranocaVe/homebrew-tap`.

## Development Setup

See [docs/development/environment.md](docs/development/environment.md), [AGENTS.md](AGENTS.md), and the root [justfile](justfile) for toolchain versions, local recipes, Docker Linux testing, and cross-platform validation requirements.
