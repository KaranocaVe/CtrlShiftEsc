# CtrlShiftEsc Benchmarks & Data-Correctness Baseline Report

> Verified native telemetry performance baseline and controlled workload data-correctness audit for `cse-cli` (`ctrlshiftesc_core` + platform providers).

## 1. Test Environment & Reproducibility

| Field | Value |
|---|---|
| **Date / Timestamp** | `2026-12-25T22:29:46+08:00` (`2026-12-25T14:29:46Z`) |
| **Hardware (CPU)** | Apple M5 (10P / 10L cores) |
| **Memory** | 32.00 GiB (`34359738368` bytes) |
| **Operating System** | macOS 27.3 (Build 26C62) (`Darwin 27.3.0`, `arm64`) |
| **Binary** | `cse-cli 0.1.0` (release, 2.50 MiB) |
| **Git Commit** | `db7c1bf` |
| **Python Harness** | Python `3.15.3` (zero third-party dependencies) |

### Reproducible Command

```bash
# Run steady-state Rust Core telemetry benchmark via just (default: 50 iterations, 100 ms interval)
just bench
# Or customize iterations / emit JSON directly via cse-cli:
./core/target/aarch64-apple-darwin/release/cse-cli bench --iterations 30 --interval-ms 100 --json
```

## 2. CLI Startup Time Benchmark

Wall-clock invocation time and per-process kernel peak RSS (`os.wait4` `ru_maxrss`) over **10 runs** per command.

| Command | Cold (Run 1) | Min | Median | Mean | P95 | Max | Warm Median (Runs 2–10) | Median Peak RSS |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| `cse-cli capabilities` | 114.36 ms | 99.52 ms | **103.38 ms** | 104.25 ms | 114.36 ms | 114.36 ms | 103.09 ms | 15.94 MiB |
| `cse-cli info` | 105.45 ms | 101.13 ms | **105.60 ms** | 108.36 ms | 134.64 ms | 134.64 ms | 105.76 ms | 15.99 MiB |

## 3. Core Sampling Latency & Process Throughput

Measured via `cse-cli bench --iterations 30 --interval-ms 100 --json` — steady-state `T1` full live-tick mask (`SYSTEM_SUMMARY | CPU_CORES | MEMORY | DISKS | NETWORKS | GPUS | PROCESSES`).

| Metric | Measured Value |
|---|---:|
| Iterations | 30 (interval 100 ms) |
| Processes Sampled / Tick | 816 |
| Min Latency | 26.86 ms |
| **Median Latency** | **42.17 ms** |
| Mean Latency | 41.59 ms |
| **P95 Latency** | **45.16 ms** |
| Max Latency | 64.94 ms |
| **Process Throughput (Median)** | **19,350 proc/s** |
| Process Throughput (Mean) | 19,621 proc/s |
| 1 Hz Refresh Budget Used (Median) | 4.22% |
| Process Peak RSS | 20.45 MiB |

## 4. Baseline Comparison vs Native OS Utilities

Measured on the same machine under identical conditions (**5 runs** each). Latency and RSS must be interpreted alongside each tool's telemetry scope:

| Tool / Invocation | Min Wall | Median Wall | P95 Wall | Max Wall | Median CPU (U+S) | Median Peak RSS | Telemetry Scope |
|---|---:|---:|---:|---:|---:|---:|---|
| `cse-cli bench (steady-state T1 tick)` | 26.86 ms | **42.17 ms** | 45.16 ms | 64.94 ms | — (in-process) | 20.45 MiB | Single in-process T1 live tick (no spawn/sleep overhead): CPU cores/freq/power/temp + Memory + Disks + NICs + GPU + 816 Processes |
| `cse-cli snapshot (default 300ms warmup)` | 532.23 ms | **561.48 ms** | 565.70 ms | 565.70 ms | 249.76 ms | 24.08 MiB | 300 ms warmup sleep + 2-sample delta (SamplingMask::ALL): 10 CPU cores + DVFS freq/power/temp + Memory + 3 Disks + 33 NICs + 1 GPU + 11 Startup apps + 1 Users + 1042 Services + 816 Processes |
| `cse-cli snapshot --warmup-ms 50` | 274.14 ms | **276.79 ms** | 281.62 ms | 281.62 ms | 212.22 ms | 23.80 MiB | 50 ms warmup sleep + 2-sample delta (SamplingMask::ALL): 10 CPU cores + DVFS freq/power/temp + Memory + 3 Disks + 33 NICs + 1 GPU + 11 Startup apps + 1 Users + 1042 Services + 816 Processes |
| `ps aux` | 41.73 ms | **42.27 ms** | 42.48 ms | 42.48 ms | 32.99 ms | 4.25 MiB | Single instantaneous process table dump only; no delta CPU window, no hardware/GPU/disk/net/services |
| `top -l 2 -n 20` | 1970.60 ms | **1973.25 ms** | 1978.19 ms | 1978.19 ms | 963.82 ms | 7.89 MiB | 2-sample delta (1 s default interval), top 20 processes + basic CPU/VM/disk/net header; no per-core freq/power/temp, no GPU, no startup/users/services |

> **Scope note:** `cse-cli snapshot` intentionally executes a warmup pass, sleeps `--warmup-ms` (default 300 ms, minimum 50 ms) to form a valid delta window, and then samples **all** subsystems (`SamplingMask::ALL`: per-core DVFS frequency, SMC/CLPC power & temperature, unified memory & pressure, IOKit disks, all NICs, Apple Silicon GPU, startup apps, user sessions, ~1,000+ `launchd` services, and ~800+ processes). `ps aux` dumps only static process rows without a delta window or hardware telemetry; `top -l 2 -n 20` sleeps 1 s between 2 samples and omits per-core clocks, power/thermals, GPU, startup apps, and services. For live UI ticks (where `launchd`/startup are T4 on-demand), the steady-state `cse-cli bench` row reflects true per-tick collector cost.

## 5. Long-Running Stability Check

### 5.1 Long-Lived Collector Process (Continuous T1 Loop)

| Metric | Value |
|---|---:|
| Command | `cse-cli bench --iterations 141 --interval-ms 100 --json` |
| Wall Duration | 20.43 s (141 ticks, 817 procs/tick) |
| Tick Latency (min / median / p95 / max) | 26.76 ms / **38.35 ms** / 45.22 ms / 104.46 ms |
| Live RSS Polls (0.5 s cadence) | 40 samples |
| Post-Warmup Initial RSS | 20.69 MiB |
| Final RSS | 20.75 MiB |
| Steady-State RSS (min / median / max) | 20.69 MiB / **20.73 MiB** / 20.78 MiB |
| Kernel Peak RSS (`ru_maxrss`) | 20.80 MiB |
| Net RSS Drift (Final − Initial) | +0.06 MiB |
| Linear RSS Slope | +1.78 KiB/s |
| **Stability Verdict** | **PASS (flat RSS, no leak observed)** |

### 5.2 Consecutive Snapshot Subprocess Stability

| Metric | Value |
|---|---:|
| Command | `cse-cli snapshot --warmup-ms 50 --json` × 30 runs |
| Success / Failure | 30 / 0 (total 9.05 s) |
| Wall Latency (min / median / p95 / max) | 275.53 ms / **285.29 ms** / 330.83 ms / 348.67 ms |
| Peak RSS (min / median / max) | 27.03 MiB / **27.38 MiB** / 27.75 MiB |
| RSS Drift (Last-5 Median − First-5 Median) | -0.02 MiB (27.42 MiB → 27.41 MiB) |
| Observed Process Count Range | 817 – 824 |
| **Stability Verdict** | **PASS** |

## 6. Controlled Workload Data-Correctness Verification

**Overall Result:** **ALL PASSED (16 / 16 assertions)**

An isolated Python worker child process (`PID 34867`) allocated and touched **128 MiB** of incompressible anonymous RAM, saturated **1 CPU core** with a deterministic arithmetic loop, and wrote/fsynced/read a **32 MiB** temporary file in `/tmp` (deleted cleanly on exit). Two `cse-cli snapshot --json --warmup-ms 500` samples were captured **1.2 s** apart while running, followed by clean termination and a post-exit verification snapshot.

### Observed Worker Telemetry

| Sample | Snapshot Wall | Worker CPU % (Norm) | Worker CPU % (Raw) | Working Memory (`ri_phys_footprint`) | RSS | Disk Write Rate | System CPU % | System RAM Used |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Sample 1 | 751.31 ms | **9.92%** | 99.21% | **139.83 MiB** | 146.69 MiB | 110.08 MiB/s | 38.32% | 27.332 GiB |
| Sample 2 | 738.17 ms | **9.81%** | 98.15% | **139.83 MiB** | 146.69 MiB | 110.46 MiB/s | 26.33% | 27.125 GiB |

### Assertion Pass / Fail Matrix

| # | Check | Expected | Observed | Result |
|---:|---|---|---|---|
| 1 | Worker PID present in Sample 1 | PID 34867 in processes[] | Found (PID 34867) | **PASS** |
| 2 | Worker working memory >= 96 MiB (Sample 1) | Available and >= 96.0 MiB (target 128 MiB alloc) | 139.83 MiB (Available; RSS 146.69 MiB) | **PASS** |
| 3 | Worker normalized CPU % > 3.0% (Sample 1) | Available and > 3.0% (1 core / 10 ≈ 10.0%) | 9.92% (Available; raw 99.21%) | **PASS** |
| 4 | Worker PID present in Sample 2 | PID 34867 in processes[] | Found (PID 34867) | **PASS** |
| 5 | Worker working memory >= 96 MiB (Sample 2) | Available and >= 96.0 MiB (target 128 MiB alloc) | 139.83 MiB (Available; RSS 146.69 MiB) | **PASS** |
| 6 | Worker normalized CPU % > 3.0% (Sample 2) | Available and > 3.0% (1 core / 10 ≈ 10.0%) | 9.82% (Available; raw 98.15%) | **PASS** |
| 7 | Worker (pid, start_time_ns) identity consistent across Sample 1 & 2 | start_time_ns > 0 and s1 == s2 | s1=2695147695720, s2=2695147695720 | **PASS** |
| 8 | Worker wrote & read 32 MiB temp file and telemetry observed write I/O | Wrote/read 32 MiB and disk_write_bytes_per_sec > 0 B/s | Wrote 32.0 MiB, read 32.0 MiB; max observed write 110.46 MiB/s | **PASS** |
| 9 | System total RAM matches OS ground truth (`sysctl hw.memsize` / `/proc/meminfo`) | 34359738368 bytes (32.00 GiB) | memory=34359738368, host=34359738368 (32.00 GiB) | **PASS** |
| 10 | System logical CPU count matches OS ground truth (`sysctl hw.logicalcpu`) | 10 logical cores | cpu.logical_cores=10, len(cpu.cores)=10 | **PASS** |
| 11 | System total CPU % is valid and reflects active worker load | Available, in (0, 100], and >= 4.91% | 26.33% (Available) | **PASS** |
| 12 | Memory partition invariant: used_bytes + available_bytes == total_bytes | diff <= 327.7 MiB (exact on macOS) | used=27.125 GiB + avail=4.875 GiB (diff=0 B) | **PASS** |
| 13 | System memory `used_bytes` cross-checks against concurrent `vm_stat` | Within ±10% of vm_stat Activity Monitor formula (27.090 GiB) | cse-cli=27.125 GiB vs vm_stat=27.090 GiB (Δ=0.13%) | **PASS** |
| 14 | System `wired_bytes` & `compressed_bytes` cross-check against `vm_stat` | Both Available and within ±15% of concurrent vm_stat | wired=4.341 vs 4.209 GiB (Δ=3.14%); compressed=11.870 vs 11.870 GiB (Δ=0.00%) | **PASS** |
| 15 | Worker terminated cleanly and 32 MiB `/tmp` file deleted on exit | Clean exit (0 or -SIGTERM) and temp file removed | exit_code=0, tmp_deleted_by_worker=True | **PASS** |
| 16 | Follow-up `cse-cli snapshot --json` confirms terminated worker PID is gone | PID 34867 absent from processes[] | Absent (confirmed gone) | **PASS** |

## 7. Honest Scope & Not-Yet-Measured Coverage

### Measured & Verified in This Baseline
- Native Rust core (`ctrlshiftesc_core` + `ctrlshiftesc_platform` macOS ARM64 provider) via `cse-cli` release binary.
- Cold & warm CLI startup latency (`capabilities`, `info`).
- Steady-state `T1` full-tick sampling latency, p95 tail latency, and process throughput (`cse-cli bench`).
- End-to-end `SamplingMask::ALL` delta snapshot latency & kernel peak RSS compared against native `ps aux` and `top -l 2 -n 20`.
- ~20 s continuous long-lived collector live-RSS stability and 30-run consecutive snapshot stability.
- Controlled synthetic workload verification (128 MiB anonymous RAM, 1-core CPU saturation, 32 MiB fsynced disk I/O, OS `sysctl`/`vm_stat` ground-truth cross-check, clean `/tmp` deletion, and post-exit PID absence).

### Managed FFI & Live Desktop GUI Baseline (Apple M5 / macOS 27.3)

Measured on the same Apple M5 host with live ~815–860 processes:

| Metric | Measured Result | Notes |
|---|---|---|
| **FFI Native Sample + Arena Encode (150 iters, 815 procs, 472 KB)** | median **37.51 ms**, p95 **105.49 ms** | Single contiguous 8-byte-aligned arena via `cse_collector_sample` |
| **C# Zero-Copy `ArenaReader.Parse` (150 iters, 815 procs)** | median **0.300 ms**, p95 **1.433 ms** | `ReadOnlySpan<T>` zero-JSON decoding; +1.72 MiB heap delta across 150 cycles |
| **Live Self-Contained Desktop GUI (`CtrlShiftEsc.App`, 6s live run)** | steady RSS **48.4 MiB**, raw CPU **0.7%** (**0.07%** normalized) | Full Fluent 2 Avalonia 12.2 + Skia UI polling live Apple M5 telemetry at 1 Hz |
| **Packaged macOS ARM64 Footprint** | `.app.tar.gz` **46 MB** / `.dmg` **53 MB** | Self-contained `.NET 10` + Rust `libctrlshiftesc_core.dylib`, `codesign --verify --deep --strict` valid |

### Not Yet Measured (Tracked for Future Releases)
- **GUI Frame Pacing & Soak Test:** 60/120 fps chart render frame time p99 and 30-minute continuous GUI soak memory curve.
- **Linux Native & Windows Native Bare-Metal Baselines:** Equivalent `just bench` (`cse-cli bench`) runs on bare-metal Linux (physical GPU/NVML/systemd) and bare-metal Windows 11 (physical WDDM GPU/PDH/DXGI/SCM).
- **High-Process-Count Stress (>2,000 processes) & Sleep/Wake Gap Recovery:** Planned for post-v0.1.0 release hardening.
