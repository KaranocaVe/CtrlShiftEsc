# ADR-0002: Single-Call Flat Arena FFI Snapshot Protocol and `csbindgen` Integration

- **Status:** Accepted
- **Date:** 2026-12-25
- **Related:** [Metrics Semantics](../../specifications/metrics-semantics.md), [ADR-0003](./ADR-0003-avalonia-fluent2-prodatagrid-skia.md), [ADR-0004](./ADR-0004-capability-detection-and-metric-availability.md), [ADR-0005](./ADR-0005-privilege-and-process-identity-safety.md)

---

## Context

CtrlShiftEsc pairs a Rust native telemetry core (`ctrlshiftesc_core` compiled as a C ABI `cdylib`) with a `.NET 10` / Avalonia UI frontend. At `High` (`500 ms`) or `Normal` (`1000 ms`) refresh cadences, the boundary must transfer snapshots containing 300–2,000 processes, up to 128 logical CPU cores, multiple physical disks, network interfaces, GPUs, services, and variable-length UTF-8 strings (`name`, `exe_path`, `cmdline`, `user`, `description`) with:

- `< 1.5%` total normalized CPU self-overhead when visible (`< 0.2%` when minimized/hidden).
- Near-zero steady-state .NET GC allocation pressure over multi-day uptimes.
- Full `.NET 10` NativeAOT and trimming compatibility.
- Strict memory safety, zero undefined behavior on Rust panics, and zero struct-layout drift across rapid OS backend iterations.

Passing per-row callbacks across FFI or serializing JSON/MessagePack per tick introduces unacceptable marshalling, allocation, and serialization churn. Hand-mirroring dozens of evolving `#[repr(C)]` structs across Rust and C# invites silent ABI corruption.

---

## Decision

### 1. Single-Call 8-Byte-Aligned Flat Arena Snapshot Protocol

Each telemetry tick invokes **one** FFI call (`cse_collector_sample`) that packs the complete requested snapshot into **one contiguous, 8-byte-aligned byte buffer** allocated by Rust and returned as a `CseSnapshotBuffer { ptr, len, cap, _reserved }`:

```text
Offset 0 (8-byte aligned throughout; zero raw pointers inside buffer)
┌────────────────────────────────────────────────────────────────────┐
│ CseSnapshotHeader (fixed 128 bytes)                                │
│  - magic: u32 (0x43534531 = "CSE1")                                │
│  - abi_version: u32 ((MAJOR << 16) | MINOR)                        │
│  - total_bytes: u32                                                │
│  - timestamp_unix_ns: u64 / monotonic_ns: u64                      │
│  - platform_id: u8 (Win=1, macOS=2, Linux=3)                       │
│  - privilege_level: u8 (Standard=0, Elevated=1)                    │
│  - CseSliceDesc { offset: u32, count: u32, stride: u32, flags: u32 }│
│    for: system_summary, cpu_cores, processes, disks, nics, gpus,   │
│         services, startup_items, users, string_pool                │
├────────────────────────────────────────────────────────────────────┤
│ Section 1: CseSystemSummary (1 fixed #[repr(C)] struct)            │
├────────────────────────────────────────────────────────────────────┤
│ Section 2: CseCpuCoreRow[N_cores] (fixed stride, 8-byte aligned)   │
├────────────────────────────────────────────────────────────────────┤
│ Section 3: CseProcessRow[N_procs] (fixed stride, 8-byte aligned)   │
│   Fixed metrics + CseStrRef { offset: u32, len: u32 } + status bits│
├────────────────────────────────────────────────────────────────────┤
│ Sections 4..N: CseDiskRow[], CseNicRow[], CseGpuRow[], ...         │
├────────────────────────────────────────────────────────────────────┤
│ Final Section: Deduplicated UTF-8 String Pool (raw UTF-8 bytes)    │
│   Referenced via bounds-checked CseStrRef { offset, len }          │
└────────────────────────────────────────────────────────────────────┘
```

- **Pre-sized single allocation & string interning:** Rust builds into a single `Vec<u8>` pre-sized from the previous tick (`total_bytes + 10%`), deduplicating repeated usernames (`SYSTEM`, `root`, active user) and repeated executable names via a scratch string interner (reducing string-pool bytes by ~40–60%).
- **Stride-validated zero-copy slices in C#:** C# validates `magic == 0x43534531`, `abi_version`, buffer bounds, and `desc.stride == sizeof(TRow)` before creating typed `ReadOnlySpan<TRow>` views via `MemoryMarshal.CreateReadOnlySpan`.
- **Lazy cached string materialization:** The C# diffing layer keys process view models by `(uint Pid, ulong StartTimeNs)`. If identity and `(name_hash, cmdline_hash)` match the prior tick, numeric properties update in place without allocating any managed `string`.
- **On-demand icon extraction:** Running process icons (`file_icon_provider` / `freedesktop-icons`) are fetched lazily via a separate cached FFI call (`cse_extract_app_icon`) keyed by `(pid, start_time_ns)` rather than bloating the 1 Hz snapshot buffer.

### 2. Minimal Exported C ABI Surface

```rust
#[repr(u32)]
pub enum CseStatus {
    Ok = 0,
    InvalidArg = 1,
    AbiMismatch = 2,
    PermissionDenied = 3,
    NotSupported = 4,
    NotFound = 5,
    OsError = 6,
    InternalPanic = 255,
}

#[repr(C)]
pub struct CseSnapshotBuffer {
    pub ptr: *const u8,
    pub len: u32,
    pub cap: u32,
    pub _reserved: u32,
}

#[no_mangle] pub extern "C" fn cse_abi_version() -> u32;
#[no_mangle] pub extern "C" fn cse_collector_create(out_handle: *mut *mut CseCollector) -> CseStatus;
#[no_mangle] pub extern "C" fn cse_collector_destroy(handle: *mut CseCollector);
#[no_mangle] pub extern "C" fn cse_collector_sample(
    handle: *mut CseCollector,
    include_flags: u32,
    out_buf: *mut CseSnapshotBuffer,
) -> CseStatus;
#[no_mangle] pub extern "C" fn cse_snapshot_free(buf: CseSnapshotBuffer);
#[no_mangle] pub extern "C" fn cse_process_action(
    handle: *mut CseCollector,
    pid: u32,
    start_time_ns: u64,
    action: CseProcessAction,
    arg: i64,
) -> CseStatus;
#[no_mangle] pub extern "C" fn cse_extract_app_icon(
    handle: *mut CseCollector,
    pid: u32,
    start_time_ns: u64,
    out_buf: *mut CseSnapshotBuffer,
) -> CseStatus;
#[no_mangle] pub extern "C" fn cse_last_error(out_ptr: *mut *const u8, out_len: *mut u32) -> bool;
```

### 3. Binding Generation with `csbindgen 1.9.8` (MIT)

- Use **`csbindgen 1.9.8`** (MIT) in `ctrlshiftesc_core/build.rs` to generate `NativeMethods.g.cs` directly from Rust `#[repr(C)]` definitions and `extern "C"` signatures.
- **NativeAOT & zero-marshalling confirmation:** `csbindgen` emits `[DllImport("ctrlshiftesc_core", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]`. Because every parameter and struct field across our boundary is strictly blittable (`u8`, `u32`, `u64`, `i64`, `f32`, raw pointers, `#[repr(C)]` structs), `[DllImport]` incurs zero runtime marshalling (~10–25 ns call overhead) and is 100% NativeAOT/trimming-safe.
- **GC Safepoint Guard:** Do **not** apply `[SuppressGCTransition]` to `cse_collector_sample`, `cse_process_action`, or `cse_extract_app_icon` — these invoke blocking OS syscalls (hundreds of microseconds to milliseconds) that would stall .NET GC safepoints. Only pure leaf getters (`cse_abi_version`) may consider it.
- **Cross-Platform Library Loading:** Register `NativeLibrary.SetDllImportResolver` in a handwritten `partial class NativeMethods` checking (1) app base directory (`ctrlshiftesc_core.dll` / `libctrlshiftesc_core.dylib` / `libctrlshiftesc_core.so`) and (2) `runtimes/{win|osx|linux}-{x64|arm64}/native/`.

### 4. Explicit Ownership (`SafeHandle`), Panic Firewall & Thread Safety

- **Allocator-Matched Ownership:** Rust allocates via `Vec<u8>::into_raw_parts()` and frees exclusively inside `cse_snapshot_free` via `Vec::from_raw_parts(ptr, len, cap)`. C# MUST NEVER pass Rust pointers to `Marshal.FreeHGlobal`.
- **`SafeHandle` / Lease Wrappers:** Both `CseCollector` and `CseSnapshotBuffer` are wrapped in C# `SafeHandle` / `SnapshotLease : IDisposable` types with finalizer safety nets so unhandled exceptions never leak native memory or OS handles.
- **Mandatory Panic Firewall:** Every `extern "C"` entrypoint wraps its body in `std::panic::catch_unwind`. Unwinding across `extern "C"` is Undefined Behavior in Rust. Any caught panic stores a diagnostic message in a `thread_local!` `RefCell<String>` (queried via `cse_last_error`) and returns `CseStatus::InternalPanic`.
- **Thread Safety:** `CseCollector` protects mutable OS handles and delta baselines behind an internal mutex (`parking_lot::Mutex` or `std::sync::Mutex`). Polling executes on a dedicated C# `PeriodicTimer` background worker; returned snapshot bytes are strictly immutable until `cse_snapshot_free`.

### 5. `.csesnap` Deterministic Golden Replay Fixtures

Because the arena buffer contains **zero raw pointers** and uses exclusively relative byte offsets, writing raw `CseSnapshotBuffer` bytes verbatim to `.csesnap` files yields self-contained, OS-independent golden fixtures. Any `.csesnap` fixture can be loaded directly into C# unit tests and `Avalonia.Headless.XUnit` visual regression tests on Windows, macOS, or Linux without invoking live OS telemetry.

---

## Consequences

### Positive
- Eliminates JSON/per-row FFI overhead and steady-state GC churn during 1–2 Hz updates.
- Rust remains the single source of truth for ABI structs; compile-time `size_of` assertions in Rust paired with xUnit `sizeof` assertions in C# catch any layout discrepancy immediately.
- Enables deterministic cross-platform UI testing and bug reproduction via `.csesnap` capture dumps.

### Negative / Trade-Offs
- Requires running `cargo build` (or an MSBuild pre-build step) to refresh `NativeMethods.g.cs` whenever Rust FFI structs change (generated `.g.cs` is checked into git so C#-only builds remain fast and deterministic).
- Unsafe span slicing in C# requires strict header, offset, length, and stride validation before any `MemoryMarshal` cast.

---

## Alternatives Considered

| Alternative | Reason Rejected |
|---|---|
| **JSON / MessagePack over FFI** | High serialization CPU cost and continuous managed string/object allocations every 500–1000 ms. |
| **Per-row FFI callbacks / getter calls** | Thousands of P/Invoke boundary crossings per tick; complex re-entrancy and lifetime rules. |
| **Manual `[LibraryImport]` mirroring** | High risk of silent struct-layout drift across dozens of rapidly evolving telemetry structs without meaningful runtime speedup over blittable `[DllImport]`. |
| **`interoptopus 0.16.8`** | Unnecessary proc-macro/inventory ceremony for a single consumer language (C#) and narrow ~8-function C ABI. |

---

## Verification & Invariants

1. Startup handshake asserts `(cse_abi_version() >> 16) == EXPECTED_ABI_MAJOR` before creating `CseCollector`.
2. Rust `const _: () = assert!(size_of::<T>() == ...)` and `align_of::<T>() <= 8` checks exist for every exported wire struct, mirrored by C# xUnit `Assert.Equal(expected, sizeof(T))` tests.
3. Fuzz / malformed-buffer tests verify C# `SnapshotLease` rejects truncated buffers, bad magic, invalid `CseStrRef` ranges, and stride mismatches without out-of-bounds reads.
4. Intentional Rust panic test verifies `cse_last_error` captures the message and returns `CseStatus::InternalPanic` without aborting the host process.
