# ADR-0003: `.NET 10.0 LTS`, `Avalonia 12.2.2`, `Fluent2`, MIT `ProDataGrid`, Custom Skia Charts, and Build-Time Fluent Icons

- **Status:** Accepted *(Section 3 superseded during implementation: custom virtualized Avalonia `ListBox` tables replaced `ProDataGrid` for exact WinUI 3 `SysListView32` pixel parity and zero additional NuGet dependency surface.)*
- **Date:** 2026-12-25
- **Related:** [UI Behavior Specification](../../specifications/ui-behavior.md), [ADR-0002](./ADR-0002-ffi-flat-arena-protocol.md)

---

## Context

CtrlShiftEsc is an **MIT-licensed**, cross-platform (Windows, macOS, Linux) Windows 11 Task Manager-class system monitor. Its GUI stack must satisfy five strict constraints verified as of December 2026:

1. **Active LTS runtime:** Supported security baseline with mature NativeAOT and zero-allocation span primitives.
2. **100% MIT-compatible dependency graph:** Zero proprietary, commercial-fee, or GPL/LGPL dependencies.
3. **High-frequency live data grids:** Both hierarchical expandable trees (*Processes*, *Users*) with 5-tier cell heatmaps and dense flat grids (*Details*, *Services*, *Startup*, *App history*) updating at 1–2 Hz without scroll/selection jitter.
4. **High-throughput real-time charts:** 60-tick scrolling area charts, 6–12 live sidebar sparklines, and up to 64–128 simultaneous logical-processor mini graphs with `< 1%` UI rendering overhead and zero per-frame GC allocations.
5. **Deterministic headless visual testing & lean packaging:** Pure in-memory Skia rendering in CI (no `Xvfb`) and small binary footprint.

---

## Decision

### 1. Target Runtime: `.NET 10.0 LTS` (`net10.0`)

- Pin to **`.NET 10.0 LTS`** (Runtime `10.0.16` / SDK `10.0.405`, MIT), actively supported through **2028-11-14**.
- **Rejected:** `.NET 8.0` reached EOL on `2026-11-10`; `.NET 9.0` reached EOL on `2026-11-10`; `.NET 11.0` (`11.0.1`, STS) is too new for a stable cross-platform baseline.

### 2. UI Framework, Theme & MVVM: `Avalonia 12.2.2` + `Avalonia.Themes.Fluent2` + `CommunityToolkit.Mvvm 8.4.2`

- **`Avalonia` / `Avalonia.Desktop` / `Avalonia.Skia` `12.2.2` (MIT):** Mature Avalonia 12 line with compiled bindings (`x:CompileBindings="True"`), Avalonia property source generators, GPU-accelerated backdrop effects (`TransparencyLevelHint="Mica, AcrylicBlur, Transparent"`), and production NativeAOT support.
- **`Avalonia.Themes.Fluent2 12.2.2` (MIT):** Official first-party Windows 11 Fluent 2 theme maintained in lockstep by the Avalonia core team.
- **Lean Custom `NavigationRail` (~150 LOC):** Implements Task Manager's 3-breakpoint `SplitView`/sidebar (`240 px` / `48 px` / `0 px`) and title-bar search chrome directly on `Fluent2` without pulling heavy third-party control suites.
- **`CommunityToolkit.Mvvm 8.4.2` (MIT):** Source-generated `[ObservableProperty]` and `[RelayCommand]` — zero reflection, NativeAOT-ready.

### 3. Data Grid & Process Tree: MIT `ProDataGrid 12.2.0.1` + `ProDataGrid.SourceGenerators 12.2.0.1`

Adopt **`ProDataGrid 12.2.0.1`** and **`ProDataGrid.SourceGenerators 12.2.0.1`** (`wieslawsoltes/ProDataGrid`, MIT, targeting `net10.0` and `Avalonia >= 12.2.0`) for both hierarchical (*Processes*, *Users*) and flat (*Details*, *Services*, *Startup*, *App history*) tables:

- **`HierarchicalModel<T>` (`DataGridHierarchicalColumn`):** Provides an `O(1)` incremental flattened-list fast path when updated via incremental collection diffs (skipping collapsed subtrees).
- **Native Task Manager ergonomics:** Ships `ConditionalFormattingModel` (cleanly drives 5-tier heatmap shading), `SortingModel`, `FilteringModel`, `SearchModel`, `ColumnChooser`, `UseLogicalScrollable="True"` pixel virtualization, and reflection-free AOT source generators.
- Unused `ProDataGrid.FormulaEngine` assemblies are trimmed away under NativeAOT/trimming.

#### Explicitly Rejected Grid & Theme Alternatives

1. **Commercial `Avalonia.Controls.TreeDataGrid >= 11.2.0` (`11.2.0`–`12.3.4`) — REJECTED:**
   - Official `AvaloniaUI/Avalonia.Controls.TreeDataGrid` was archived on `2025-10-13` at `11.1.1` (MIT, incompatible with Avalonia 12).
   - Versions **`>= 11.2.0`** moved to **proprietary/commercial Avalonia Pro / Accelerate** with a mandatory **`AvaloniaUI.Licensing >= 3.2.1`** dependency requiring a paid `<AvaloniaUILicenseKey />`. This is incompatible with an open-source MIT application.
2. **`FluentAvaloniaUI 3.1.0` — REJECTED (Assembly Collision & Maintenance Risk):**
   - `ProDataGrid` preserves the assembly name **`Avalonia.Controls.DataGrid.dll`** as a drop-in fork of `Avalonia.Controls.DataGrid`.
   - `FluentAvaloniaUI 3.1.0` transitively references legacy **`Avalonia.Controls.DataGrid >= 12.1.0`**, creating a direct **`Avalonia.Controls.DataGrid.dll` assembly collision** with `ProDataGrid` that requires fragile NuGet asset exclusions.
   - Additionally, `FluentAvaloniaUI` carries single-maintainer risk (last release `2026-08-22`, open `FAAppWindow` titlebar/theme and `FAIconSource` leak issues `#777`, `#778`, `#780`, `#781`).
   - Selecting first-party `Avalonia.Themes.Fluent2 12.2.2` eliminates the assembly collision completely. *(Note: `TreeDataGrid.Controls.Avalonia 12.2.0`, MIT, `TreeDataGrid.Avalonia.dll` remains a clean documented fallback if a separate assembly name is ever required.)*

### 4. Real-Time Charts: Custom Zero-Allocation Skia `TelemetryChartControl` & `MultiCoreGridControl`

Implement an in-house Skia control (~350–450 LOC) supporting full Performance charts, dual-series dashed overlays, sparklines, and a unified `MultiCoreGridControl`:

- **Rendering path:** `ICustomDrawOperation` leasing `ISkiaSharpApiLeaseFeature` → `SKCanvas` (using the transitive `SkiaSharp 3.119.4` bundled with `Avalonia.Skia 12.2.2`; **never** reference a mismatched `SkiaSharp 4.x` package). Includes an automatic `DrawingContext` fallback if the Skia lease is unavailable.
- **Zero per-frame allocations:** Fixed-capacity `float[]` ring buffers (`61` samples) + cached `SKPaint` instances + reused `SKPath` cleared via `path.Rewind()` (preserving native backing memory) and disposed on `DetachedFromVisualTree`.
- **Single-control 64–128 core grid:** `MultiCoreGridControl` renders all logical-core mini graphs in **one** `ICustomDrawOperation` / single `SKCanvas` lease instead of 64–128 Avalonia visual controls (~0.5–1.5 ms total draw cost vs 5–40 ms in chart libraries).
- **Thread-safe render handoff:** Because `ICustomDrawOperation.Render` executes on Avalonia's compositor render thread while `Control.Render` runs on the UI thread, series data is handed off via an immutable/pooled fixed-size snapshot copy (~480 bytes for 120 floats) or short uncontended scratch copy.
- **Exact Win11 chart fidelity:** `MathF.Floor(coord) + 0.5f` physical device-pixel snapping for crisp `1 px` borders/grids across all DPI scales, scrolling vertical grid phase (`tickIndex % 6`), and explicit gap markers across pause/sleep breaks.
- **Rejected:** `ScottPlot.Avalonia 5.1.59` (+2.3 MB, scientific/MATLAB chrome overhead across 64 separate `AvaPlot` controls) and `LiveChartsCore.SkiaSharpView.Avalonia 2.2.0` (heavy animated MVVM series allocations and dashboard styling).

### 5. Icons & Typography: Build-Time MIT `StreamGeometry` + `Avalonia.Fonts.Inter`

- **Build-time icon extraction:** Maintain a declarative manifest (`assets/icons.json`) of ~50–80 monochrome icons (`20_regular` and `20_filled` variants) extracted at build/sync time from a pinned commit of **`microsoft/fluentui-system-icons`** (MIT) into a compiled XAML `ResourceDictionary` of `<StreamGeometry>` entries (`FluentIcons.axaml`, ~25–40 KB total). Consumed via `<PathIcon>` so icons inherit Light/Dark/High-Contrast foreground brushes automatically with zero runtime SVG parsing.
  - **Rejected:** `FluentIcons.Avalonia 2.1.348` (`3.15 MB` full `.ttf` font bloat) and `Svg.Controls.Skia.Avalonia 12.2.0.2` (runtime SVG XML/DOM parsing + transitive `SkiaSharp 4.151.1` version conflict with `Avalonia.Skia 12.2.2`).
- **Fonts:** Platform-native UI fonts (`Segoe UI Variable Text` / `.AppleSystemUIFont`) with **`Avalonia.Fonts.Inter 12.2.2`** (MIT) bundled for Linux and deterministic headless CI rendering, paired with mandatory `FontFeatures="+tnum"` on all live telemetry readouts.

### 6. Headless Testing Compatibility Pin

- Use **`Avalonia.Headless.XUnit 12.2.2`** with **`UseSkia()`** and **`UseHeadlessDrawing = false`** for pure in-memory Skia rendering on Linux, macOS, and Windows CI (**zero `Xvfb` required**).
- **Critical Dependency Pin:** Pin **`xunit.v3` to `3.2.2`** in `Directory.Packages.props`. `Avalonia.Headless.XUnit 12.2.2` declares `xunit.v3.extensibility.core [3.2.2, 4.0.0)`, whereas latest `xunit.v3` (`4.0.4`) violates that upper bound and breaks NuGet restore.

---

## Consequences

### Positive
- 100% MIT-licensed frontend dependency chain with zero commercial licensing traps and zero assembly collisions.
- Sub-millisecond Skia chart rendering and `O(1)` incremental tree updates keep monitor self-overhead below budget even on 64–128 thread workstations.
- NativeAOT-ready across `.NET 10`, `Avalonia 12.2`, `ProDataGrid.SourceGenerators`, `CommunityToolkit.Mvvm`, and build-time `StreamGeometry` icons.

### Negative / Trade-Offs
- Maintaining ~150 LOC of custom `NavigationRail` chrome and ~400 LOC of custom Skia chart code is our own engineering responsibility rather than a drop-in NuGet package.
- Must enforce central package management (`Directory.Packages.props`) to prevent accidental introduction of `Avalonia.Controls.DataGrid`, mismatched `SkiaSharp 4.x`, or `xunit.v3 >= 4.0.0`.
