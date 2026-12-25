# UI Behavior & Fluent 2 Design Token Specification

**Scope:** Visual tokens, typography, spacing, responsive geometry, interactive behaviors, keyboard shortcuts, accessibility, and internationalization (`en` / `zh-CN`) rules for **CtrlShiftEsc** built on **Avalonia 12.2.2** with **`Avalonia.Themes.Fluent2`**.

---

## 1. Visual Design System & Color Tokens

CtrlShiftEsc adopts WinUI 3 / Windows 11 Fluent 2 layering (`Avalonia.Themes.Fluent2`): a translucent Mica/vibrancy root frame (`TransparencyLevelHint="Mica, AcrylicBlur, Transparent"`), a rounded `LayerFillColorDefault` content container (`8 px` top-left corner radius), and elevated `CardBackgroundFillColorDefault` settings cards.

### 1.1 Surface, Fill, Stroke, Text & Status Tokens

| Semantic Token | WinUI 3 Equivalent | Light Mode (RGBA / Hex) | Light Ref | Dark Mode (RGBA / Hex) | Dark Ref | Usage |
|---|---|---|---|---|---|---|
| **Base Backdrop** | `SolidBackgroundFillColorBase` / `MicaBackdrop` | `#F3F3F3` *(Mica / Vibrancy fallback)* | `#F3F3F3` | `#202020` *(Mica Dark fallback)* | `#202020` | Window frame, title bar, NavigationView rail |
| **Content Layer** | `LayerFillColorDefault` | `rgba(255, 255, 255, 0.80)` | `#FAFAFA` | `rgba(58, 58, 58, 0.30)` | `#272727` | Main rounded page container |
| **Elevated Card** | `CardBackgroundFillColorDefault` | `rgba(255, 255, 255, 0.70)` | `#FBFBFB` | `rgba(255, 255, 255, 0.051)` | `#2B2B2B` | Settings cards, dialogs, summary blocks |
| **Card Secondary** | `CardBackgroundFillColorSecondary` | `rgba(246, 246, 246, 0.50)` | `#F5F5F5` | `rgba(255, 255, 255, 0.033)` | `#262626` | Expander bodies, subtle tier headers |
| **Control Fill Default** | `ControlFillColorDefault` | `rgba(255, 255, 255, 0.70)` | `#FBFBFB` | `rgba(255, 255, 255, 0.060)` | `#2D2D2D` | Buttons, search box, ComboBoxes |
| **Control Fill Hover** | `ControlFillColorSecondary` | `rgba(249, 249, 249, 0.50)` | `#F6F6F6` | `rgba(255, 255, 255, 0.084)` | `#323232` | Interactive control hover |
| **Subtle Hover** | `SubtleFillColorSecondary` | `rgba(0, 0, 0, 0.037)` | `#EAEAEA` | `rgba(255, 255, 255, 0.060)` | `#2D2D2D` | Nav item hover/selected, row hover, toolbar hover |
| **Subtle Pressed** | `SubtleFillColorTertiary` | `rgba(0, 0, 0, 0.024)` | `#EFEFEF` | `rgba(255, 255, 255, 0.042)` | `#292929` | Pressed nav item / row / toolbar button |
| **Control Stroke** | `ControlStrokeColorDefault` | `rgba(0, 0, 0, 0.082)` | `#E0E0E0` | `rgba(255, 255, 255, 0.070)` | `#383838` | Inputs, buttons, ComboBox borders |
| **Card Stroke** | `CardStrokeColorDefault` | `rgba(0, 0, 0, 0.058)` | `#E5E5E5` | `rgba(0, 0, 0, 0.100)` | `#1D1D1D` | Content layer frame, SettingsCard borders |
| **Divider Stroke** | `DividerStrokeColorDefault` | `rgba(0, 0, 0, 0.058)` | `#E5E5E5` | `rgba(255, 255, 255, 0.084)` | `#363636` | Table hairlines, menu separators |
| **Text Primary** | `TextFillColorPrimary` | `rgba(0, 0, 0, 0.896)` | `#1A1A1A` | `#FFFFFF` | `#FFFFFF` | Titles, process names, KPI values |
| **Text Secondary** | `TextFillColorSecondary` | `rgba(0, 0, 0, 0.606)` | `#5C5C5C` | `rgba(255, 255, 255, 0.773)` | `#CECECE` | Column/KPI labels, subtitles, counts `(12)` |
| **Text Tertiary** | `TextFillColorTertiary` | `rgba(0, 0, 0, 0.446)` | `#868686` | `rgba(255, 255, 255, 0.529)` | `#969696` | Search placeholder, axis labels (`60 seconds`) |
| **Text Disabled** | `TextFillColorDisabled` | `rgba(0, 0, 0, 0.361)` | `#9E9E9E` | `rgba(255, 255, 255, 0.365)` | `#717171` | Disabled buttons and menu items |
| **Accent Default** | `AccentFillColorDefault` | `#005FB8` *(or OS accent)* | `#005FB8` | `#60CDFF` *(or OS accent light-2)* | `#60CDFF` | Active Nav pill, primary CTA, focus underline |
| **Text On Accent** | `TextOnAccentFillColorPrimary` | `#FFFFFF` | `#FFFFFF` | `#000000` | `#000000` | Text inside solid accent buttons |
| **Status: Success** | `SystemFillColorSuccess` | `#0F7B0F` | `#0F7B0F` | `#6CCB5F` | `#6CCB5F` | Efficiency mode leaf, Running service dot |
| **Status: Caution** | `SystemFillColorCaution` | `#9D5D00` | `#9D5D00` | `#FCE100` | `#FCE100` | Suspended/Pending status, high-impact warning |
| **Status: Critical** | `SystemFillColorCritical` | `#C42B1C` | `#C42B1C` | `#FF99A4` | `#FF99A4` | Failed services, Not responding, destructive warning |

### 1.2 Subsystem Performance Chart Palettes

| Subsystem | Light Stroke | Light Area Fill | Light Grid / Border | Dark Stroke | Dark Area Fill | Dark Grid / Border | Series Convention |
|---|---|---|---|---|---|---|---|
| **CPU** | `#117DBB` | `rgba(17, 125, 187, 0.15)` | Grid `0.14` / Border `0.55` | `#4CC2FF` | `rgba(76, 194, 255, 0.18)` | Grid `0.16` / Border `0.55` | Kernel time inner fill: `0.34` (L) / `0.38` (D) |
| **Memory** | `#8B12AE` | `rgba(139, 18, 174, 0.15)` | Grid `0.14` / Border `0.55` | `#C58AF9` | `rgba(197, 138, 249, 0.18)` | Grid `0.16` / Border `0.55` | Composition bar alphas: In use `0.70`, Modified `0.38`, Standby `0.18`, Free `0.00` |
| **Disk** | `#4D8B31` | `rgba(77, 139, 49, 0.15)` | Grid `0.14` / Border `0.55` | `#6CCB5F` | `rgba(108, 203, 95, 0.18)` | Grid `0.16` / Border `0.55` | Read = solid stroke; Write = dashed (`4, 3`) |
| **Network** | `#A74F01` | `rgba(167, 79, 1, 0.15)` | Grid `0.14` / Border `0.55` | `#F7A35C` | `rgba(247, 163, 92, 0.18)` | Grid `0.16` / Border `0.55` | Receive = solid stroke + fill; Send = dashed (`4, 3`) |
| **GPU** | `#00828A` | `rgba(0, 130, 138, 0.15)` | Grid `0.14` / Border `0.55` | `#00B7C3` | `rgba(0, 183, 195, 0.18)` | Grid `0.16` / Border `0.55` | Fluent Teal/Cyan (deliberate distinction from CPU Blue) |
| **NPU** | `#B4009E` | `rgba(180, 0, 158, 0.15)` | Grid `0.14` / Border `0.55` | `#E374D0` | `rgba(227, 116, 208, 0.18)` | Grid `0.16` / Border `0.55` | Orchid/Magenta distinct from Memory Purple |

All chart strokes use `1.5 px` antialiased paths; borders and interior grid lines snap to `MathF.Floor(coord) + 0.5f` in physical device pixels so `1 px` hairlines remain sharp at 100%, 125%, 150%, 175%, and 200% DPI scaling.

### 1.3 Processes 5-Tier Heatmap Tokens & Thresholds

Two user-selectable palettes are supported in Settings: **Classic Amber** *(default — high visual recognizability and independent of blue selection highlights)* and **System Accent Dynamic** *(native Win11 22H2+ alpha ramp with WCAG fallback to `#0078D4` / `#4CC2FF`)*.

| Tier | CPU / GPU / NPU % | Memory (% of RAM) | Disk (MB/s) | Network (Mbps) | Power Usage | Classic Amber (Light) | Classic Amber (Dark) | Accent Dynamic (L / D) |
|---|---|---|---|---|---|---|---|---|
| **0 (Idle)** | `< 0.5%` | `< 0.5%` | `< 0.1` | `< 0.1` | `Very low` | `transparent` | `transparent` | `transparent` |
| **1 (Low)** | `0.5% – 4.9%` | `0.5% – 4.9%` | `0.1 – 4.9` | `0.1 – 4.9` | `Low` | `rgba(255, 224, 130, 0.35)` (`#FFF4CE`) | `rgba(245, 179, 51, 0.14)` | `10%` / `12%` accent |
| **2 (Moderate)** | `5.0% – 19.9%` | `5.0% – 14.9%` | `5.0 – 24.9` | `5.0 – 24.9` | `Moderate` | `rgba(255, 200, 61, 0.52)` (`#FFE596`) | `rgba(245, 166, 35, 0.26)` | `22%` / `24%` accent |
| **3 (High)** | `20.0% – 49.9%` | `15.0% – 34.9%` | `25.0 – 99.9` | `25.0 – 99.9` | `High` | `rgba(247, 165, 36, 0.68)` (`#FFCC66`) | `rgba(232, 128, 26, 0.42)` | `38%` / `40%` accent |
| **4 (Critical)** | `≥ 50.0%` | `≥ 35.0%` | `≥ 100.0` | `≥ 100.0` | `Very high` | `rgba(235, 130, 20, 0.80)` (`#F7A94B`) | `rgba(217, 95, 14, 0.58)` | `54%` / `56%` accent |

- **Contrast Rule:** Every heatmap cell text color MUST satisfy **WCAG AA ≥ 4.5:1** contrast against its composited background (automatically switching to `#1A1A1A` or `#FFFFFF` on Tiers 3–4 when custom OS accent colors reduce contrast).
- **Selected Row Interaction:** Selected rows draw a crisp `1.5 px` inset focus/selection outline plus a subtle tint on the `Name` cell so selection state and heatmap tier remain simultaneously legible.

---

## 2. Typography & Tabular Numerals (`+tnum`)

### 2.1 Font Stacks

- **Primary UI Font Chain:**
  - Windows: `Segoe UI Variable Text`, `Segoe UI` (CJK fallback: `Microsoft YaHei UI`)
  - macOS: `.AppleSystemUIFont` / `SF Pro Text` (CJK fallback: `PingFang SC`)
  - Linux & Headless CI: **`Inter`** bundled via `Avalonia.Fonts.Inter 12.2.2` (CJK fallback: `Noto Sans CJK`, `DejaVu Sans`)
  - Deterministic Visual Tests: Setting `CTRLSHIFTESC_TEST_FONT=Inter` forces bundled `Inter` on all OSes so headless Skia visual regression baselines are pixel-deterministic across macOS, Windows, and Linux.
- **Monospace Stack (Command Line, Paths, Diagnostic Dumps):** `Cascadia Mono, SF Mono, JetBrains Mono, Menlo, Consolas, monospace`.

### 2.2 Mandatory `+tnum` OpenType Rule

All dynamic numeric readouts — table metric columns, dual-line summary headers, Performance KPI values, chart axis ticks, PIDs, and `D:HH:MM:SS` uptime — MUST set Avalonia `FontFeatures="+tnum"` (`tabular-nums`, lining figures) so live `0.5 s` / `1.0 s` updates never shift horizontally.

### 2.3 Typographic Scale

| Role | Size | Line Height | Weight | Numeric Rule | Usage |
|---|---:|---:|---|---|---|
| **Subsystem Title** | `24 px` | `32 px` | `600` (SemiBold) | — | Performance detail heading (`CPU`, `Memory`, `GPU 0`) |
| **Page Title** | `20 px` | `28 px` | `600` (SemiBold) | — | Page command bar title (`Processes`, `Settings`) |
| **KPI Value** | `20 px` | `26 px` | `400` / `600` | `+tnum` | Performance primary live figures (`24%`, `4.82 GHz`, `18.4 GB`) |
| **Header Summary %** | `16 px` | `22 px` | `600` | `+tnum` | Processes & Users dual-line column summary totals (`28%`, `62%`) |
| **Subtitle / Section** | `14 px` | `20 px` | `600` (SemiBold) | — | Performance hardware subtitle, Settings section headers, Processes tier headers (`Apps (8)`) |
| **Body** | `14 px` | `20 px` | `400` (Regular) | — | Nav items, Settings card titles, command buttons, dialogs |
| **Table Cell** | `13 px` | `18 px` | `400` (Regular) | `+tnum` on numeric | Process/Service/Startup/User rows (`12–13 px` in Details) |
| **Caption** | `12 px` | `16 px` | `400` (Regular) | `+tnum` on axis/vals | Title bar caption, column labels, KPI labels, chart ticks (`60 seconds`, `100%`), card descriptions |

---

## 3. Spacing, Radii, Densities & Responsive Breakpoints

### 3.1 Geometry Tokens

| Element | Dimension / Rule |
|---|---|
| **Base Grid Unit** | `4 px` scale (`4, 8, 12, 16, 20, 24, 32`) |
| **Corner Radii** | Window: OS-native (`8 px` Win11 / `10–12 px` macOS); Content Layer: `8 px` top-left only; Cards / Dialogs / Flyouts: `8 px`; Buttons / Inputs / Nav items / Tiles: `4 px` |
| **Active Pill** | `3 px × 16 px` (`1.5 px` radius) in NavigationView; `3 px × 24 px` in Performance sidebar tiles |
| **Bar Heights** | Title Bar `48 px`; Page Header / Command Bar `48 px` (`16 px` horizontal padding) |
| **Table Header Heights** | `52 px` dual-line (Processes, Users); `36 px` single-line (Details, Services, Startup, App history) |
| **Row Density — Default** | `32 px` (Processes, App history, Startup, Users, Services); `28 px` (Details) |
| **Row Density — Compact** | `24 px` (all tables) |
| **Tree Indentation** | `20 px` per level; chevron hit target `20 × 20 px`; app icon `16 × 16 px` with `8 px` gap to text |
| **Flyout / Modal Shadow** | Light: `0 8px 16px rgba(0,0,0,0.14), 0 0 1px rgba(0,0,0,0.10)`; Dark: `0 8px 16px rgba(0,0,0,0.45), 0 0 0 1px rgba(255,255,255,0.08)` |

### 3.2 Responsive Breakpoints

| Surface | Breakpoint | Behavior |
|---|---|---|
| **Window Bounds** | Default `1080 × 720 px`; Min `600 × 440 px` (`260 × 180 px` in Summary / Graph summary views) | Restores persisted position clamped strictly inside the visible monitor work area on DPI/display changes. |
| **NavigationView** | `≥ 1008 px` | `240 px` inline Expanded pane (Hamburger toggles inline `240 px` ↔ `48 px`). |
| **NavigationView** | `641 px – 1007 px` | `48 px` Compact icon rail with hover tooltips (`500 ms` delay); Hamburger opens `240 px` elevated light-dismiss overlay. |
| **NavigationView** | `≤ 640 px` | `0 px` Minimal (hidden); Hamburger relocates to title bar and opens `240 px` overlay drawer. |
| **Command Bar** | `< 820 px` | Primary buttons collapse from icon + label to icon-only (`32 × 32 px`) with tooltips; excess actions overflow into `•••`. |
| **Performance Sidebar** | Default `236 px` (resizable `200 – 300 px`) | `64 px` tiles (`60 × 44 px` sparkline); `Hide graphs` shrinks tiles to `44 px`. |
| **Settings Column** | Centered `max-width: 1000 px` | `24 px` outer padding, `4 px` gap between stacked cards, `16 px` gap between sections. |

---

## 4. Pause Semantics & Interactive Ergonomics

### 4.1 Momentary `Ctrl`-Hold Pause vs. Explicit Pause

| Mode | Trigger | Table Sorting & Redraw | Background Telemetry & 60s Ring Buffers | Visual Indicator |
|---|---|---|---|---|
| **Momentary `Ctrl`-Hold** | Hold `Ctrl` (Win/Linux) or `Control` (macOS) while Processes, Users, or Details has focus | **Frozen immediately** — rows do not reshuffle or repaint values while held | **Continues uninterrupted** — zero gaps in Performance charts or App History | Subtle `[ ⏸ Paused (Ctrl) ]` pill beside page title |
| **Explicit `Paused`** | `View → Update speed → Paused`, Settings, or `Ctrl+P` / `Cmd+Shift+P` | **Frozen** until resumed or `F5` manual refresh | **Paused** — charts stop advancing; on resume, emits a clean gap marker without zero-drop spikes | Persistent `[ ⏸ Paused ]` pill beside page title |

- **Shortcut Chord Guard:** `Ctrl`-hold freeze MUST NOT intercept modifier chords (`Ctrl+C`, `Ctrl+F`, `Ctrl+Tab`, `Ctrl+Shift+Esc`, `Ctrl+,`). If a second non-modifier key is pressed while `Ctrl` is down, dispatch the shortcut cleanly and release momentary freeze state if focus leaves the grid.
- **Context Menu & Selection Locking:** Selection and open context menus lock to `(pid, start_time_ns)` so a process shift between right-click and menu activation can never execute `End task`, `Set priority`, or `Efficiency mode` on the wrong PID.
- **Occluded / Minimized Throttling:** When minimized or hidden to tray, suspend all Avalonia chart/table rendering immediately; retain only lightweight background ring-buffer / App History sampling (`< 0.2%` CPU budget).

### 4.2 Search & Tooltip Rules

- **Search Debounce:** `75–100 ms` on keystroke; `Esc` clears query on first press and returns keyboard focus to the active data grid on second press.
- **Empty Search State:** Displays `"No matching items found"` with a `"Clear search"` button.
- **Interactive Chart Crosshair:** Hovering any Performance chart renders a vertical hairline crosshair and floating tooltip with exact offset timestamp (`-18s`) and series value(s).
- **Unavailable Metric Tooltips:** Any `—` rendered for a non-`Available` `MetricAvailability` state MUST attach a concise tooltip explaining whether the metric is unsupported on the OS, requires elevation, is warming up, is sleeping in ACPI D3cold, or failed collection.

---

## 5. Complete Keyboard Shortcut Map

| Action | Windows / Linux | macOS | Scope |
|---|---|---|---|
| **Focus Search Box** | `Alt+F` / `Ctrl+F` | `Cmd+F` / `Alt+F` | Global (filterable pages) |
| **Run New Task** | `Alt+N` | `Cmd+N` / `Alt+N` | Global |
| **End Selected Task** | `Alt+E` / `Delete` | `Cmd+Backspace` / `Alt+E` / `Delete` | Processes, Users (child), Details |
| **End Process Tree** | `Shift+Delete` | `Shift+Delete` | Details |
| **Toggle Efficiency Mode** | `Alt+V` | `Alt+V` | Processes, Details |
| **Refresh Now** | `F5` | `Cmd+R` / `F5` | Global |
| **Momentary Pause Updates** | Hold `Ctrl` | Hold `Control` | Processes, Users, Details |
| **Toggle Persistent Pause** | `Ctrl+P` | `Cmd+Shift+P` | Global |
| **Switch Page 1–7** | `Alt+1` .. `Alt+7` | `Cmd+1` .. `Cmd+7` | Global |
| **Open Settings** | `Ctrl+,` / `Alt+,` | `Cmd+,` | Global |
| **Next / Previous Page** | `Ctrl+Tab` / `Ctrl+Shift+Tab` | `Ctrl+Tab` / `Ctrl+Shift+Tab` | Global |
| **Toggle Always on Top** | `Ctrl+Shift+T` | `Cmd+Shift+T` | Global |
| **Copy Summary / Selected Row** | `Ctrl+C` | `Cmd+C` | Performance (summary) / Tables (TSV row) |
| **Expand / Collapse Tree Row** | `Right` / `Left` Arrow | `Right` / `Left` Arrow | Processes, Users |
| **Open Context Menu** | `Shift+F10` / Menu Key | `Shift+F10` | All tables & graphs |
| **Clear Search / Dismiss Modal / Exit Summary View** | `Esc` | `Esc` | Contextual |

---

## 6. Accessibility (WCAG 2.1 AA & Native Screen Readers)

- **Automation & Semantic Roles:**
  - `NavigationView` exposes a `Navigation` landmark with selected-page state.
  - *Processes* and *Users* grids expose hierarchical tree-grid semantics (level, expanded state, sort direction, row index/count).
  - *Details*, *Startup*, *App history*, and *Services* expose standard virtualized data-grid roles.
  - Performance graphs expose an accessible image/summary name refreshed **at most every `5 seconds`** or on keyboard focus — **never** `Assertive` live announcements at 1 Hz (which flood NVDA, VoiceOver, and Orca).
- **Focus Indicators:** Fluent dual-ring keyboard focus visual (`2 px` outer primary stroke + `1 px` inner contrasting stroke, `4 px` radius), shown exclusively on keyboard navigation (`:focus-visible`).
- **High Contrast / Forced Colors:** When OS High Contrast is active, disable translucent alpha heatmaps, draw explicit `1 px` high-contrast borders around charts, cards, and active tiles, and bind text/surfaces to OS high-contrast system colors.
- **Reduced Motion:** Respect OS reduced-motion preferences by disabling navigation-pill translation animations, flyout transitions, and smooth-scroll interpolation while keeping discrete tick chart updates active.
- **DPI & Text Scaling:** All layouts, headers, dialogs, and KPI cards MUST remain legible and non-overlapping from `100%` through `200%` OS scale (`100%`, `125%`, `150%`, `175%`, `200%`).

---

## 7. Internationalization (`en` / `zh-CN`) & Layout Rules

- **Supported Locales:** `Use system language` (detected via `sys-locale`), `English` (`en`), and `简体中文` (`zh-CN`). Switching language in Settings hot-swaps all UI strings, column headers, tooltips, and formatted numbers immediately without restarting the application.
- **Expansion & Truncation Rules:**
  - Command bar buttons, navigation labels, Settings cards, and dialog buttons MUST use flexible sizing with **≥ 35% horizontal expansion headroom** over English strings rather than fixed pixel widths.
  - Table cells and hardware subtitles apply `TextTrimming="CharacterEllipsis"` with full-text hover tooltips when constrained.
  - Dual-line summary headers reserve sufficient minimum width so localized labels (`内存`, `磁盘`, `网络`, `Memory`, `Network`) never clip at `1008 px` default launch width.
- **Number, Unit & Time Formatting:**
  - Decimal and thousands grouping respect the active UI locale while preserving `+tnum` tabular digit width.
  - Standardized technical SI/IEC symbols (`%`, `GHz`, `MHz`, `MT/s`, `KB/s`, `MB/s`, `GB/s`, `Kbps`, `Mbps`, `Gbps`, `ms`, `°C`, `W`, `D:HH:MM:SS`) remain concise and untranslated for column alignment parity with localized Windows 11 Task Manager.
- **Untranslated System Identifiers:** Process executable names (`svchost.exe`, `WindowServer`), PIDs, `systemd` unit names, `launchd` reverse-DNS labels, hardware vendor/model strings, IP/MAC addresses, and filesystem paths are **never** translated.
- **CJK Font & Line-Height Parity:** Ensure `32 px` (`Default`) and `24 px` (`Compact`) row heights accommodate CJK glyph ascenders/descenders cleanly across `Microsoft YaHei UI` (Windows), `PingFang SC` (macOS), and `Noto Sans CJK` (Linux) without vertical clipping.
