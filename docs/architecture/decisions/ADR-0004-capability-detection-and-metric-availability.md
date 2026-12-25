# ADR-0004: Platform Capability Detection and Explicit 6-State `MetricAvailability` Contract

- **Status:** Accepted
- **Date:** 2026-12-25
- **Related:** [Functional Parity Specification](../../specifications/functional-parity.md), [Metrics Semantics](../../specifications/metrics-semantics.md), [ADR-0002](./ADR-0002-ffi-flat-arena-protocol.md)

---

## Context

A cross-platform system monitor operates across wildly heterogeneous hardware, kernels, virtualization layers, and privilege contexts:

- **Hardware differences:** Apple Silicon Unified Memory Architecture has no separate dedicated VRAM; desktop PCs often lack NPU devices; VMs lack SMBIOS DIMM tables and thermal sensors; Linux laptops suspend discrete GPUs into ACPI `D3cold`.
- **Kernel & OS differences:** macOS XNU does not support deterministic per-core CPU affinity pinning; Windows lacks unprivileged CPU temperature/power APIs without third-party kernel drivers; Linux non-systemd distros lack `org.freedesktop.systemd1`.
- **Privilege boundaries:** CtrlShiftEsc launches unprivileged by default ([ADR-0005](./ADR-0005-privilege-and-process-identity-safety.md)). Unprivileged readers cannot inspect Linux `/proc/<pid>/io` for other users, Linux `intel-rapl` energy counters (PLATYPUS CVE-2020-8694), Windows ETW per-process network bytes, or macOS Wi-Fi SSID without Location Services.
- **Temporal transitions:** Tick 0 has no prior sample for rate deltas; laptop sleep/wake and explicit pauses create temporal discontinuities; processes exit mid-enumeration.

Many cross-platform system monitors mask these conditions by returning `0`, `0%`, `0.0 MB/s`, or `0 °C`. That misleads users into diagnosing idle hardware, zero I/O, or freezing temperatures when the metric was actually blocked, unsupported, or sleeping.

---

## Decision

### 1. Ban Zero-Substitution

**Substituting `0`, `0.0`, `false`, or an empty string to represent an unavailable, unpermitted, unsupported, or failed metric is strictly forbidden across both Rust collectors and C# view models.**

### 2. Canonical 6-State `MetricAvailability` Contract

Every optional, platform-dependent, privilege-gated, or delta-derived metric MUST be paired with an explicit `MetricAvailability` discriminator (`#[repr(u8)]` in Rust, projected to C# via `csbindgen` in the flat arena):

```rust
#[repr(u8)]
#[derive(Copy, Clone, Debug, Eq, PartialEq)]
pub enum MetricAvailability {
    /// Valid measurement collected for the current tick.
    Available = 0,
    /// OS, kernel, architecture, or hardware lacks this capability.
    Unsupported = 1,
    /// Capability exists on this OS/host, but current privileges cannot read it.
    PermissionDenied = 2,
    /// Supported and permitted, but no valid reading exists for this tick
    /// (e.g., tick-0 warmup, sleep/wake gap, ACPI D3cold sleeping dGPU, exited PID).
    TemporarilyUnavailable = 3,
    /// Structurally meaningless for this entity or hardware topology
    /// (e.g., Dedicated VRAM on Apple Silicon UMA, SSID on wired Ethernet).
    NotApplicable = 4,
    /// Unexpected OS API error, malformed sysfs/PDH response, or parse failure.
    CollectionFailed = 5,
}
```

### 3. Startup & Hotplug Capability Detection (`PlatformCapabilities`)

At collector creation (`cse_collector_create`, tier `T0`) and on slow discovery/hotplug ticks (`T3`), the Rust core probes and publishes an immutable `PlatformCapabilities` bitmask/record inside `CseSystemSummary`:

- **Execution context:** `platform_id` (`Windows`/`macOS`/`Linux`), CPU architecture (`x64`/`arm64`), `privilege_level` (`Standard`/`Elevated`), guest VM flag (`kern.hv_vmm_present` / hypervisor CPUID).
- **Subsystem probes:**
  - *macOS:* Apple Silicon `macmon` (`IOReport` / `AppleCLPC` / `PMP` / `AppleSMC` / `IOHID`) vs Intel Mac fallback; Unified Memory Architecture flag.
  - *Linux:* `systemd1` / `login1` D-Bus presence, PSI (`/proc/pressure/memory`) presence, PCI D3 runtime power management paths, dynamic `dlopen("libnvidia-ml.so.1")` availability, DRM `amdgpu`/`i915`/`xe` drivers.
  - *Windows:* WDDM/MCDM NPU presence, DXGI adapters, NVML (`nvml.dll`), PDH counter availability, SMBIOS firmware table availability.
- **Demand-driven gating:** The UI reads `PlatformCapabilities` once to hide genuinely `Unsupported` OS-exclusive pages/controls (e.g., `NPU 0`, Windows-only `Live kernel memory dump` settings) and computes the active `include_flags` (`SamplingMask`) so unsupported or hidden subsystems incur **zero** polling cost.

### 4. UI Rendering & Aggregation Rules

| `MetricAvailability` | Table Cell / KPI Rendering | Chart Rendering | Tooltip / Diagnostic Behavior |
|---|---|---|---|
| `Available` | Formatted value (`+tnum`) | Plotted sample point | Normal value / unit metadata |
| `Unsupported` | Column/card hidden where whole-platform; else `—` | Series omitted | Explains OS/hardware limitation |
| `PermissionDenied` | `—` (with subtle lock/shield cue when actionable) | Series omitted or gap | Names exact missing privilege (e.g., *"Requires Administrator"*, *"Requires root / CAP_SYS_PTRACE"*) |
| `TemporarilyUnavailable` | `—` (no false `0.0`) | Explicit **gap marker** (never drops to `0` or interpolates falsely) | Explains transient reason (e.g., *"Calculating initial rate…"*, *"GPU sleeping in D3cold"*, *"Resumed after sleep"*) |
| `NotApplicable` | Omitted or `—` | Omitted | Explains topology (e.g., *"Unified memory architecture"*, *"Wired Ethernet"*) |
| `CollectionFailed` | `—` | Gap marker | Concise failure reason + throttled `Warn` log entry |

- **Aggregation Invariant (Parent Rollups & Headers):** When aggregating child rows (e.g., multi-process app parent row or Users session rollup), summations MUST skip non-`Available` children rather than adding `0`. If all children are non-`Available`, propagate the highest-priority status (`PermissionDenied` > `TemporarilyUnavailable` > `CollectionFailed` > `NotApplicable` > `Unsupported`) instead of rendering `0.0`.
- **Heatmap Guard:** Non-`Available` cells MUST render at heatmap Tier `0` (`transparent`).

---

## Consequences

### Positive
- Eliminates silent metric lies (`0 °C`, `0.0 MB/s`, `0%` on D3cold GPUs or unprivileged Linux `/proc/<pid>/io`).
- Gives users immediate, actionable transparency when elevation or OS support is the limiting factor.
- Keeps diagnostic telemetry failures isolated (`CollectionFailed` degrades one field without crashing the tick or poisoning other subsystems).

### Negative / Trade-Offs
- Slightly increases wire-struct size (~1 byte per optional scalar or packed 4-bit nibbles for groups of fields) — negligible inside a ~250–500 KB snapshot arena.
- Requires every ViewModel formatter, aggregator, and chart renderer to handle all 6 states explicitly rather than binding raw `double` / `ulong` properties directly.

---

## Verification & Invariants

1. Golden `.csesnap` fixtures include dedicated test cases exercising all 6 `MetricAvailability` states across tables, rollups, heatmaps, and Performance charts.
2. Unit tests verify that tick-0 snapshots emit `TemporarilyUnavailable` (never `0.0`) for all delta-derived rates and that parent-row rollups never collapse all-`PermissionDenied` children to `0`.
3. Linux CI/hardware tests verify that a simulated PCI `runtime_status = "suspended"` device skips NVML/hwmon reads and reports `TemporarilyUnavailable`.
