## What Changed

<!-- PR title MUST follow Conventional Commits (e.g., `feat(ui): ...`, `fix(linux): ...`) because squash-merge commits drive Release Please. -->

Closes #

## Why

<!-- Technical motivation, issue context, or architectural rationale. -->

## How It Was Tested

- [ ] PR title follows Conventional Commits (`feat:`, `fix:`, `perf:`, `docs:`, `refactor:`, `test:`, `ci:`, `build:`, `chore:`)
- [ ] MIT license hygiene preserved (zero GPL/LGPL/AGPL/proprietary dependencies; `just deny` passes)
- [ ] Formatting, Clippy (`--locked`), workflow security (`zizmor`), and vulnerability audit (`just lint`)
- [ ] Full Rust + FFI + Avalonia Headless build & tests (`just ci`)
- [ ] Platform runtime verified (macOS / Windows / Linux)

## Screenshots (GUI changes)

<!-- Attach before/after screenshots for Light and Dark themes when modifying UI. -->

## Benchmark Results (Performance changes)

<!-- Attach reproducible `just bench` or `--self-test` comparison numbers when changing hot paths. -->

## Known Limitations

<!-- Document any platform gaps, privilege constraints, or follow-up issues. -->
