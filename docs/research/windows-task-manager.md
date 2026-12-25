# Reference Study: Windows 11 Task Manager (22H2–26H1 Fluent Redesign)

**Scope:** Authoritative functional, visual, behavioral, and telemetry reference for Microsoft Windows 11 Task Manager from the 22H2 Fluent/WinUI 3 redesign through the 24H2–26H1 servicing baseline.  
**Purpose:** Establish the behavioral baseline that informs CtrlShiftEsc's [Functional Parity Specification](../specifications/functional-parity.md), [Metrics Semantics](../specifications/metrics-semantics.md), and [UI Behavior Specification](../specifications/ui-behavior.md).

---

## 1. Verification Status & Provenance

| Source Layer | Status | Details |
|---|---|---|
| **Specification & Documentation Baseline** | **Verified** | Derived from Microsoft Windows 11 Task Manager documentation (22H2 Moment 2 through 24H2/25H2/26H1), WinUI 3 theme resource definitions (`Common_themeresources_any.xaml`), KB5053656+ standardized CPU utilization documentation, and WDDM/MCDM GPU & NPU performance counter specifications. |
| **Local Windows 11 VM Live Guest Inspection** | **Pending Guest Transport** | The reference development host runs VMware Fusion `26.5.0` with a `Windows 11 64-bit Arm` VM (`4 vCPU`, `8192 MB`, NAT `192.168.94.139`). That VM has vTPM encryption enabled and no OpenSSH, WinRM, or HGFS shared-folder transport configured; `vmrun` guest automation therefore awaits guest SSH/shared-folder setup or unlock credentials. Windows native runtime validation uses GitHub Actions (`windows-2025` x64 and `windows-11-arm`) until local guest transport is enabled (see [docs/development/environment.md](../development/environment.md)). |

---

## 2. Structural Evolution (22H2 through 26H1)

Windows 11 Task Manager replaced the Win32 ribbon/tab strip with a WinUI 3 `NavigationView` shell in 22H2 and introduced four structural refinements across 22H2 Moment 2 through 26H1:

1. **Title-Bar Integrated Search (`Alt+F`)** (22H2 Moment 2): Persistent filter input centered in the Mica title bar across filterable pages.
2. **Standardized CPU Utilization Formula** (24H2/25H2, KB5053656+): Unified CPU percentage across *Processes*, *Performance*, *Users*, and *Details* using standard normalized CPU time divided by total logical processors. The legacy *Processor Utility* metric (which can exceed 100% under turbo boost) was demoted to an optional `CPU Utility` column in *Details*.
3. **Hardware Modernization** (24H2+): Memory transfer rate switched from `MHz` to **`MT/s`** (Mega-transfers per second), and native **NPU** telemetry was added across *Performance*, *Processes*, *Users*, and *Details* for WDDM/MCDM AI accelerators.
4. **Live Diagnostics & Visual Accessibility** (23H2–26H1): Live kernel memory dumps on `System` (PID 4), faster sort re-indexing, improved top-edge window resize hit-testing, and WCAG contrast guards on accent-derived heatmaps.

---

## 3. Window Chrome, Navigation & Global Interaction

### 3.1 Shell Layout & Geometry

```text
+---------------------------------------------------------------------------------------------------+
| [Icon] Task Manager       [ 🔍 Type a name, publisher, or PID to search (Alt+F)   [x] ]  [─][□][×]| <- 48px Title Bar (Mica)
+----------+----------------------------------------------------------------------------------------+
| [ ≡ ]    |  Processes                                   [+ Run new task] [⊗ End task] [🍃] [•••]  | <- 48px Page Header + Command Bar
+----------+----------------------------------------------------------------------------------------+
| |▪ Proc  |  +----------------------------------------------------------------------------------+  |
|   Perf   |  |  LayerFillColorDefault surface (top-left radius 8px, 1px border)                |  |
|   App H  |  |  Scrollable page content (TreeGrid / Master-Detail Charts / DataGrid / Cards)    |  |
|   Start  |  |                                                                                  |  |
|   Users  |  |                                                                                  |  |
|   Detail |  |                                                                                  |  |
|   Serv   |  |                                                                                  |  |
|          |  |                                                                                  |  |
| -------- |  |                                                                                  |  |
|   Sett   |  +----------------------------------------------------------------------------------+  |
+----------+----------------------------------------------------------------------------------------+
   NavPane      Content Host
(48px / 240px)
```

- **Window Sizes:** Default `1080 × 720` logical px; standard minimum `600 × 440` logical px; *Summary view* / *Graph summary view* minimum `260 × 180` logical px.
- **Title Bar (`48 px`):** Left-aligned `16 × 16` app icon + `12 px` title; centered `AutoSuggestBox` search input (`width: clamp(240px, 38vw, 440px)`, `height: 32px`, `4px` radius, `2px` bottom accent focus stroke); right-aligned native window controls (`46 × 32 px` each; Close hover `#C42B1C`).
- **Global Window Behaviors:** `Always on top`, `Minimize on use` (auto-minimizes after `Switch to`), and `Hide when minimized` (collapses to System Tray with a live mini CPU utilization bar icon).

### 3.2 Integrated Search (`Alt+F`)

- **Placeholder:** `"Type a name, publisher, or PID to search"`.
- **Incremental Matching:** Case-insensitive substring matching across page-relevant fields:
  - *Processes / Users / Details:* Friendly name, executable name, publisher, command line, and exact/prefix PID. Matching a child process in *Processes* or *Users* expands its parent row automatically.
  - *App history:* App name.
  - *Startup apps:* Name, publisher, startup type, command line.
  - *Services:* Service name, description, PID, group.
  - *Performance & Settings:* Native Win11 disables the search box with `"Search is not available on this page"`.
- **Cross-Page State:** Active query text carries over when switching between filterable pages. `Esc` clears text on first press and returns focus to the active view on second press.

### 3.3 Collapsible `NavigationView` Sidebar

Follows WinUI 3 `PaneDisplayMode="Auto"` breakpoints:
- **Expanded (`≥ 1008 px`):** `240 px` inline pane showing `16 × 16` icons + `14 px` labels; Hamburger toggles between inline `240 px` and inline `48 px`.
- **Compact (`641 px – 1007 px`):** `48 px` icon rail with hover tooltips; Hamburger opens a `240 px` elevated overlay drawer (light-dismiss).
- **Minimal (`≤ 640 px`):** Sidebar hidden (`0 px`); Hamburger relocates into the title bar and opens a `240 px` overlay drawer.

| Order | Page Label | Segoe Fluent Glyph | Shortcut |
|---:|---|---|---|
| 0 | *(Hamburger toggle)* | `GlobalNavButton` (`E700`) | — |
| 1 | **Processes** | `E71D` / `F0E2` | `Alt+1` |
| 2 | **Performance** | `AreaChart` (`E9D2`) | `Alt+2` |
| 3 | **App history** | `History` (`E81C`) | `Alt+3` |
| 4 | **Startup apps** | `SpeedHigh` (`EC4A`) | `Alt+4` |
| 5 | **Users** | `People` (`E716`) | `Alt+5` |
| 6 | **Details** | `BulletedList` (`E8FD`) | `Alt+6` |
| 7 | **Services** | `Puzzle` (`EA86`) | `Alt+7` |
| 8 | **Settings** *(pinned bottom)* | `Settings` (`E713`) | `Alt+,` |

Active navigation item renders a `3 px × 16 px` left vertical pill (`1.5 px` radius, `AccentFillColorDefault`) with `SubtleFillColorSecondary` row fill.

### 3.4 Per-Page Command Bar Summary

Each page hosts a `48 px` header bar inside the rounded content surface with the page title (`20 px` SemiBold) on the left and contextual Fluent buttons (`32 px` height, collapsing to icon-only below `820 px` and overflowing into `•••`) on the right:

| Page | Primary Command Bar Actions | `•••` ("See more") Overflow |
|---|---|---|
| **Processes** | `Run new task`, `End task`, `Efficiency mode` | `View` (`Group by type`, `Expand all`, `Collapse all`, `Resource values` [Memory/Disk/Network: `Values`/`Percents`], `Update speed`), `Refresh now` (`F5`) |
| **Performance** | `Run new task`, `Copy`, `Open Resource Monitor` (`resmon.exe`) | `View` (`Summary view`, `Graph summary view`, `Hide graphs`, `Update speed`), `Refresh now` (`F5`) |
| **App history** | `Delete usage history` | `Show history for all processes`, `Refresh now` (`F5`) |
| **Startup apps** | `Enable` / `Disable` | `Open file location`, `Properties`, `Search online`, `Refresh now` (`F5`) |
| **Users** | `Run new task`, `Disconnect`, `Sign off` (or `End task` on child row) | `Expand all`, `Collapse all`, `Resource values`, `Update speed`, `Refresh now` (`F5`) |
| **Details** | `Run new task`, `End task` | `Select columns…`, `Update speed`, `Refresh now` (`F5`) |
| **Services** | `Start`, `Stop`, `Restart`, `Open Services` (`services.msc`) | `Refresh now` (`F5`) |
| **Settings** | *(None)* | *(None)* |

---

## 4. Page-by-Page Reference Breakdown

### 4.1 Page 1: Processes

- **3-Tier Grouping (`View → Group by type`, default ON):**
  1. `Apps (N)`: Processes owning visible top-level desktop windows (`IsWindowVisible`, non-tool windows) or active foreground UWP/AppContainer apps.
  2. `Background processes (N)`: Non-windowed user-session helpers, daemons, CLI processes, and third-party background services.
  3. `Windows processes (N)`: Core OS and Session 0 processes (`System` PID 4, `Registry`, `smss.exe`, `csrss.exe`, `wininit.exe`, `services.exe`, `lsass.exe`, `svchost.exe`, `dwm.exe`, `Memory Compression`, signed `%SystemRoot%` components).
- **Hierarchical Folding & Sorting:** Multi-window and multi-process apps collapse under an expandable parent row showing `[ > ] [16×16 Icon] App Name (count)` whose resource columns display the sum across children. With `Group by type` enabled, column sorting operates independently within each tier; when disabled, all rows sort globally while retaining expandable process trees.
- **Columns:**
  - *Default visible:* `Name` (locked leftmost), `Status` (blank, `🍃` Efficiency mode, `Suspended`, `Not responding`), `CPU`, `Memory`, `Disk`, `Network`, `GPU` (when GPU active), `GPU engine` (optional/default on GPU hosts), `Power usage` (default on battery/laptops).
  - *Optional:* `Power usage trend`, `NPU`, `NPU engine` (24H2+ AI PCs), `PID`, `Type`, `Publisher`, `Process name`.
  - *Dual-Line Summary Header (`52 px`):* `CPU`, `Memory`, `Disk`, `Network`, `GPU`, and `NPU` display global system utilization `%` (`16 px` SemiBold tabular numerals) above the `12 px` column label. Note that Disk header shows aggregate `% Disk Time` while individual rows default to `MB/s`.
- **Standardized CPU Formula (24H2/25H2):**
  $$\text{CPU\%}_{\text{proc}} = \operatorname{clamp}\!\left(\frac{\Delta(t_{\text{user}} + t_{\text{kernel}})}{\Delta t_{\text{wall}} \times N_{\text{logical}}} \times 100,\; 0,\; 100\right)$$
  A single-threaded saturated loop on a 16-logical-processor CPU reports `6.3%`, ensuring consistency across *Processes*, *Performance*, *Users*, and *Details*.
- **Heat-Map Shading:** Resource cells receive 5-tier intensity fills. Win11 22H2+ defaults to system-accent alpha ramps (with WCAG contrast fallback to Fluent Blue) while preserving strong visual continuity with classic amber/orange task-manager heatmaps.
- **Context Menu Rules:**
  - Group parent rows expose `Expand / Collapse`, `End task` (ends group), `Resource values`, `Search online`; **`Efficiency mode` is disabled on multi-PID group parents** (must target an individual process).
  - Single processes expose `Switch to` (Apps only), `End task`, `Efficiency mode` (`IDLE_PRIORITY_CLASS` + `PROCESS_POWER_THROTTLING_EXECUTION_SPEED` EcoQoS), `Create memory dump file` (`MiniDumpWriteDump`), `Resource values`, `Go to details`, `Open file location`, `Search online`, `Properties`.
  - Window child rows expose `Switch to`, `Bring to front`, `Maximize`, `Minimize`, `End task`.
  - `System` (PID 4) disables `End task`, `Efficiency mode`, `Open file location`, and `Properties`, and uniquely exposes `Create live kernel memory dump file →` (`Full live kernel memory dump` / `Kernel stacks memory dump`, writing to `%LocalAppData%\Microsoft\Windows\TaskManager\LiveKernelDumps`).
- **Pause Behavior:**
  - Holding `Ctrl` momentarily freezes UI re-sorting and value redraws while keeping background 60-second telemetry ring buffers running continuously.
  - `View → Update speed` selects `High (0.5 s)`, `Normal (1.0 s)`, `Low (4.0 s)`, or `Paused (∞)` (freezes both tables and graphs; `F5` forces a single manual sample).

### 4.2 Page 2: Performance

- **Master-Detail Split:** Left scrollable `PerformanceNavList` (`236 px` default) displays `64 px` tiles containing a `60 × 44 px` mini sparkline (`1 px` border in subsystem color, no grid) alongside subsystem name and live summary. `View → Hide graphs` collapses tiles to `44 px` text-only rows.
- **60-Tick Scrolling Graph:**
  - Fixed 61-sample ring buffer (60 intervals). Bottom-left axis label reflects actual span (`30 seconds` at High, `60 seconds` at Normal, `4 minutes` at Low).
  - 9 horizontal interior grid lines (10 equal bands); vertical grid lines spaced every 6 samples scroll smoothly left in lockstep with incoming ticks (`offset = (tickCount % 6) / 60 * plotWidth`).
  - Dual-series convention: Disk `Read` = solid line + fill, `Write` = dashed (`4, 3`); Network `Receive` = solid line + fill, `Send` = dashed (`4, 3`); CPU `Show kernel times` = darker nested area fill from `0` to `kernel%`.
  - Disk transfer rate and Network throughput Y-axes auto-scale upward immediately to clean power/metric steps (`100 KB/s`..`10 GB/s`, `100 Kbps`..`10 Gbps`) and step down only after peaks exit the 60-tick window.
- **Subsystems:**
  1. **CPU:** Utilization %, live effective Speed (`GHz`), Processes, Threads, Handles, Up time (`D:HH:MM:SS`); static Base speed, Sockets, Cores, Logical processors, Virtualization, L1/L2/L3 cache. Supports `Overall utilization`, `Logical processors` grid, `NUMA nodes` (when `> 1`), and `Show kernel times`.
  2. **Memory:** 60-tick usage chart + `28 px` 4-segment **Memory composition bar** (`In use`, `Modified`, `Standby`, `Free` with per-segment hover tooltips). KPIs: `In use (Compressed)`, `Available`, `Committed`, `Cached`, `Paged pool`, `Non-paged pool`. Static metadata: `Speed` (**`MT/s`**, never `MHz`), `Slots used`, `Form factor`, `Hardware reserved`.
  3. **Disk `0..N`:** One entry per physical disk (`Disk 0 (C:)` + model). Stacked `Active time` (`70%` height, `0–100%`) and `Disk transfer rate` (`30%` height, Read solid / Write dashed). KPIs: `Active time`, `Average response time (ms)`, `Read speed`, `Write speed`. Metadata: `Capacity`, `Formatted`, `System disk`, `Page file`, `Type` (`SSD (NVMe)`, `SSD`, `HDD`, `Removable`).
  4. **Network (`Ethernet` / `Wi-Fi`):** Dual-series throughput chart (Receive solid / Send dashed), KPIs (`Send`, `Receive` with dashed/solid legend markers), metadata (`Adapter name`, `SSID`, `Connection type`, `Signal strength`, `IPv4`, `IPv6`, `Link speed`).
  5. **GPU `0..N`:** `Multiple engines` (2×2 selectable engine charts: `3D`, `Copy`, `Video Decode`, `Video Encode`/`Video Processing`) or `Single engine`, plus `Dedicated GPU memory usage` and `Shared GPU memory usage`. KPIs: `Utilization` (max across active engines per WDDM convention), `Dedicated`/`Shared`/`GPU Memory`, `GPU Temperature`. Metadata: `Driver version`, `Driver date`, `DirectX version`, `Physical location`.
  6. **NPU `0` (24H2+):** Shown only when a WDDM MCDM NPU is present; charts `Utilization` and `Shared NPU memory usage` with driver and PCI location metadata.
- **Compact Modes & Clipboard Copy:**
  - `Summary view`: Collapses window to left sidebar tiles only (double-clicking sidebar blank area toggles).
  - `Graph summary view`: Displays only the active graph canvas (double-clicking canvas toggles).
  - `Copy`: Outputs tab-delimited structured plain text (`<Subsystem>\n\t<Hardware>\n\n\t<StaticKey>:\t<Val>...\n\n\t<LiveKey>\t<Val>...`).

### 4.3 Page 3: App History

- **Data Source:** Reads Windows SRUM (`Resource usage since <date>`) for packaged/UWP apps by default, or all apps when `Show history for all processes` is enabled.
- **Columns:** Default `Name`, `CPU time` (`H:MM:SS`), `Network`, `Metered network`, `Tile updates`; optional `Downloads`, `Uploads`, `Non-metered network`. Single-column heatmap shading highlights top consumers.
- **Actions:** `Delete usage history` (clears ledger and resets `"since"` date), `Switch to`, `Open file location`, `Properties`, `Search online`.

### 4.4 Page 4: Startup Apps

- **Header Metadata:** Displays `Last BIOS time: X.X seconds` (`HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Power\FwPOSTTime`).
- **Discovery & Non-Destructive Toggle:** Scans `HKCU`/`HKLM` `Run` & `RunOnce` (+ `WOW6432Node`), user/common Startup folders, and AppX `StartupTask` entries. Toggling `Enable`/`Disable` writes the 12-byte binary state to `Explorer\StartupApproved\Run` or `StartupApproved\StartupFolder` (`0x02` Enabled / `0x03` Disabled + FILETIME) rather than deleting registry keys; AppX tasks invoke `StartupTask` APIs.
- **Columns:** Default `Name`, `Publisher`, `Status`, `Startup impact` (`High` >1s CPU or >3MB disk; `Medium` 300ms–1s or 300KB–3MB; `Low` below; `None`; `Not measured`); optional `Startup type`, `Command line`, `Disk I/O at startup`, `CPU at startup`, `Running now`, `Disabled time`.

### 4.5 Page 5: Users

- **Hierarchy:** Expandable session rows via Windows Terminal Services (`WTSEnumerateSessionsW`, `ProcessIdToSessionId`) showing user name (or full `DOMAIN\user` when configured), live process count, and child processes.
- **Columns:** `User`, `Status` (`Active`, `Disconnected`, `Connected`), `ID` (Session ID), `Client name`, plus dual-line summary headers and heatmaps for `CPU`, `Memory`, `Disk`, `Network` (and optional `GPU`/`NPU`).
- **Actions:** `Disconnect` (`WTSDisconnectSession`), `Sign off` (`WTSLogoffSession`), `Manage user accounts`; child rows inherit *Processes* actions.

### 4.6 Page 6: Details

- **Visual Profile:** Ungrouped flat PID table, `28 px` row height, `36 px` single-line header, **no heatmaps**, exact executable filename per PID.
- **Default 7 Columns:** `Name`, `PID`, `Status`, `User name`, `CPU`, `Memory (active private working set)`, `Description`.
- **Optional Columns (`Select columns` modal):** Identity (`Session ID`, `Image path name`, `Command line`, `Platform`, `Elevated`, `UAC virtualization`, `Operating system context`, `Package name`), CPU/Scheduling (`CPU time`, `CPU Utility`, `Base priority`, `Threads`, `Power throttling`, `Efficiency mode`), Memory (`Working set`, `Peak working set`, `Working set delta`, `Private/Shared working set`, `Commit size`, `Paged pool`, `NP pool`, `Page faults`, `Page faults delta`), Kernel/I/O (`Handles`, `USER objects`, `GDI objects`, `I/O reads/writes/other` & byte counts), GPU/NPU (`GPU`, `GPU engine`, `Dedicated/Shared GPU memory`, `NPU`, `NPU engine`, `Dedicated/Shared NPU memory`).
- **Advanced Context Actions:** `End task`, `End process tree`, `Set priority` (6 Win32 classes: `Realtime`, `High`, `Above normal`, `Normal`, `Below normal`, `Low`), `Set affinity` (`SetProcessAffinityMask`), `Analyze wait chain` (`OpenThreadWaitChainSession` / `GetThreadWaitChain`), `Efficiency mode`, `Create dump file` / `Create live kernel memory dump file` (PID 4), `Go to service(s)`, `Open file location`, `Properties`, `Search online`.

### 4.7 Page 7: Services

- **Backend:** Win32 Service Control Manager (`EnumServicesStatusEx`, `QueryServiceConfig`, `StartService`, `ControlService`).
- **Columns:** Default `Name` (short service name), `PID`, `Description` (display name), `Status` (`Running`, `Stopped`, `Start Pending`, `Stop Pending`, `Paused`), `Group` (`svchost` group); optional `Startup type`, `Binary path`, `Log on as`.
- **Actions:** `Start`, `Stop`, `Restart`, `Open Services` (`services.msc`), `Go to details` (jumps to hosting PID in *Details*), `Search online`.

### 4.8 Page 8: Settings

Structured as centered WinUI Settings Cards and Expanders (`max-width: 1000 px`, `8 px` radius, `CardBackgroundFillColorDefault`):
- **General:** `Default start page`, `Real-time update speed`.
- **Window management:** `Always on top`, `Minimize on use`, `Hide when minimized`.
- **Appearance:** `App theme` (`Use system setting`, `Light`, `Dark`).
- **Other options:** `Show full account name`, `Show history for all processes`, `Live kernel memory dump settings` expander (`Full live kernel dump`, `Kernel stacks`, `Abort if insufficient memory`).
- **About:** App version, copyright, and feedback/diagnostic metadata.

---

## 5. Key Native Dialogs & Shortcuts Summary

- **Dialogs:** `Run new task` (`Alt+N`, editable MRU ComboBox, `Browse…`, `"Create this task with administrative privileges"` checkbox), Critical process confirmation warning, Efficiency mode confirmation (`"Do not ask me again"`), `Select columns`, `Set processor affinity` (`<All Processors>` + `CPU 0..N-1` grid).
- **Primary Shortcuts:** `Alt+F` (Search), `Alt+N` (Run new task), `Alt+E` / `Delete` (End task), `Shift+Delete` (End process tree), `Alt+V` (Efficiency mode), `F5` (Refresh now), Hold `Ctrl` (Momentary pause), `Alt+1..7` (Switch pages), `Alt+,` (Settings), `Ctrl+Tab` / `Ctrl+Shift+Tab` (Next/Previous page), `Shift+F10` (Context menu), `Esc` (Clear search / dismiss dialog / exit summary view).
