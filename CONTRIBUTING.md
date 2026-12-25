# Contributing to CtrlShiftEsc

Thank you for your interest in contributing to **CtrlShiftEsc**!

## Engineering Standards

- **Correctness over cosmetics:** Never fabricate metrics, substitute `0` for unavailable sensors, or mask OS differences. Every metric uses an explicit `MetricAvailability` status (`Available`, `Unsupported`, `PermissionDenied`, `TemporarilyUnavailable`, `NotApplicable`, `CollectionFailed`).
- **License hygiene:** CtrlShiftEsc is **MIT-licensed**. Do not introduce GPL, LGPL, AGPL, or proprietary/commercial dependencies (including commercial `Avalonia.Controls.TreeDataGrid >= 11.2.0`, `amdgpu_sysfs`, or `systemd` LGPL crates).
- **Minimal, idiomatic code:** Prefer mature upstream libraries over custom forks; keep OS providers thin, well-documented, and verified by tests.
- **No warning suppression:** Fix Rust Clippy and .NET analyzer warnings instead of globally disabling them.

## GitHub Workflow

1. Link every non-trivial change to a GitHub Issue.
2. Branch from `main` using descriptive names (e.g., `feat/12-macos-gpu-metrics`, `fix/34-pid-reuse-guard`).
3. Use [Conventional Commits](https://www.conventionalcommits.org/) (`feat:`, `fix:`, `docs:`, `refactor:`, `perf:`, `test:`, `ci:`, `build:`, `chore:`).
4. Keep commits atomic and scoped to a single concern.
5. Verify formatting, lints, and tests locally before opening a Pull Request:
   - Rust: `cargo fmt --check && cargo clippy --workspace --all-targets -- -D warnings && cargo test --workspace`
   - .NET: `dotnet format --verify-no-changes && dotnet test`
6. Include screenshots for GUI changes and benchmark measurements for performance changes in your PR description.

## Development Setup

See [docs/development/environment.md](docs/development/environment.md) and [AGENTS.md](AGENTS.md) for toolchain versions, local build commands, Docker Linux testing, and cross-platform validation requirements.
