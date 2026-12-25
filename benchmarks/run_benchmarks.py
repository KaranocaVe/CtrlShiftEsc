#!/usr/bin/env python3
"""
CtrlShiftEsc Performance Benchmark & Data-Correctness Verification Harness.

Zero third-party dependencies (Python 3 standard library only).
Runs read-only invocations against the compiled `cse-cli` release binary and
produces reproducible structured JSON and Markdown reports.

Usage:
    python3 benchmarks/run_benchmarks.py
    python3 benchmarks/run_benchmarks.py --format json
    python3 benchmarks/run_benchmarks.py --output docs/testing/benchmarks.md
"""

from __future__ import annotations

import argparse
import datetime
import json
import math
import os
import platform
import re
import shutil
import signal
import statistics
import subprocess
import sys
import threading
import time
from pathlib import Path
from typing import Any

MIB = 1024 * 1024
GIB = 1024 * 1024 * 1024


# ---------------------------------------------------------------------------
# Low-level measurement helpers
# ---------------------------------------------------------------------------


def rusage_maxrss_bytes(rusage: Any) -> int:
    """Convert os.wait4 rusage.ru_maxrss to bytes (bytes on macOS, KiB on Linux)."""
    if sys.platform == "darwin":
        return int(rusage.ru_maxrss)
    return int(rusage.ru_maxrss) * 1024


def run_measured_command(
    cmd: list[str],
    *,
    capture_stdout: bool = False,
    capture_stderr: bool = False,
    timeout_s: float = 120.0,
) -> dict[str, Any]:
    """
    Execute a subprocess and capture wall-clock duration, per-child peak RSS
    (via os.wait4 rusage), and CPU user/sys time without cross-child contamination.
    """
    stdout_opt = subprocess.PIPE if capture_stdout else subprocess.DEVNULL
    stderr_opt = subprocess.PIPE if capture_stderr else subprocess.DEVNULL

    t0 = time.perf_counter()
    proc = subprocess.Popen(cmd, stdout=stdout_opt, stderr=stderr_opt)
    stdout_bytes = b""
    stderr_bytes = b""

    try:
        # Read pipes to EOF before wait4 so the child cannot deadlock on pipe buffer
        # while remaining waitable for exact per-child rusage via os.wait4.
        if capture_stdout and proc.stdout is not None:
            stdout_bytes = proc.stdout.read()
            proc.stdout.close()
        if capture_stderr and proc.stderr is not None:
            stderr_bytes = proc.stderr.read()
            proc.stderr.close()

        deadline = t0 + timeout_s
        while True:
            pid, status, rusage = os.wait4(proc.pid, os.WNOHANG)
            if pid == proc.pid:
                break
            if time.perf_counter() > deadline:
                proc.kill()
                _, status, rusage = os.wait4(proc.pid, 0)
                raise subprocess.TimeoutExpired(cmd, timeout_s)
            time.sleep(0.002)
    except BaseException:
        if proc.poll() is None:
            proc.kill()
            try:
                os.wait4(proc.pid, 0)
            except ChildProcessError:
                pass
        raise

    wall_ms = (time.perf_counter() - t0) * 1000.0
    exit_code = os.waitstatus_to_exitcode(status)
    # Prevent Popen.__del__ ResourceWarning now that we reaped the child manually.
    proc.returncode = exit_code

    rss_bytes = rusage_maxrss_bytes(rusage)
    return {
        "cmd": cmd,
        "exit_code": exit_code,
        "wall_ms": wall_ms,
        "user_ms": float(rusage.ru_utime) * 1000.0,
        "sys_ms": float(rusage.ru_stime) * 1000.0,
        "cpu_ms": (float(rusage.ru_utime) + float(rusage.ru_stime)) * 1000.0,
        "peak_rss_bytes": rss_bytes,
        "peak_rss_mib": rss_bytes / MIB,
        "stdout": stdout_bytes.decode("utf-8", errors="replace") if capture_stdout else "",
        "stderr": stderr_bytes.decode("utf-8", errors="replace") if capture_stderr else "",
    }


def percentile_nearest_rank(sorted_vals: list[float], pct: float) -> float:
    """Nearest-rank percentile matching cse-cli bench calculation."""
    if not sorted_vals:
        return 0.0
    idx = min(len(sorted_vals) - 1, max(0, math.ceil(len(sorted_vals) * pct) - 1))
    return sorted_vals[idx]


def summarize_series(values: list[float]) -> dict[str, Any]:
    """Compute descriptive statistics for a numeric series."""
    if not values:
        return {
            "count": 0,
            "min": 0.0,
            "median": 0.0,
            "mean": 0.0,
            "p95": 0.0,
            "max": 0.0,
            "stdev": 0.0,
        }
    s = sorted(values)
    return {
        "count": len(s),
        "min": s[0],
        "median": statistics.median(s),
        "mean": statistics.fmean(s),
        "p95": percentile_nearest_rank(s, 0.95),
        "max": s[-1],
        "stdev": statistics.stdev(s) if len(s) >= 2 else 0.0,
    }


def linear_slope(xs: list[float], ys: list[float]) -> float:
    """Ordinary least squares slope dy/dx; returns 0.0 for degenerate inputs."""
    n = len(xs)
    if n < 2 or len(ys) != n:
        return 0.0
    mx = statistics.fmean(xs)
    my = statistics.fmean(ys)
    denom = sum((x - mx) ** 2 for x in xs)
    if denom <= 1e-12:
        return 0.0
    numer = sum((x - mx) * (y - my) for x, y in zip(xs, ys))
    return numer / denom


def run_text(cmd: list[str], timeout_s: float = 15.0) -> str | None:
    try:
        out = subprocess.check_output(
            cmd, stderr=subprocess.DEVNULL, text=True, timeout=timeout_s
        )
        return out.strip()
    except (OSError, subprocess.SubprocessError):
        return None


def get_process_rss_kib(pid: int) -> int | None:
    """Read live RSS in KiB for a running PID via ps (macOS & Linux)."""
    out = run_text(["ps", "-o", "rss=", "-p", str(pid)], timeout_s=5.0)
    if not out:
        return None
    try:
        return int(out.strip())
    except ValueError:
        return None


# ---------------------------------------------------------------------------
# OS Ground-Truth Readers (macOS & Linux)
# ---------------------------------------------------------------------------


def read_macos_vm_stat() -> dict[str, Any] | None:
    """Parse `vm_stat` into exact byte totals matching macOS Activity Monitor semantics."""
    raw = run_text(["vm_stat"])
    if not raw:
        return None

    m_page = re.search(r"page size of (\d+) bytes", raw)
    if not m_page:
        return None
    page_size = int(m_page.group(1))

    pages: dict[str, int] = {}
    for line in raw.splitlines()[1:]:
        m = re.match(r'^"?([^":]+)"?:\s+(\d+)\.?$', line.strip())
        if m:
            pages[m.group(1).strip()] = int(m.group(2))

    internal = pages.get("Anonymous pages", 0) * page_size
    external = pages.get("File-backed pages", 0) * page_size
    purgeable = pages.get("Pages purgeable", 0) * page_size
    wired = pages.get("Pages wired down", 0) * page_size
    compressor = pages.get("Pages occupied by compressor", 0) * page_size
    active = pages.get("Pages active", 0) * page_size
    free = pages.get("Pages free", 0) * page_size

    app_mem = max(0, internal - purgeable)
    used_bytes = app_mem + wired + compressor
    cached_bytes = external + purgeable

    return {
        "page_size": page_size,
        "internal_bytes": internal,
        "external_bytes": external,
        "purgeable_bytes": purgeable,
        "wired_bytes": wired,
        "compressed_bytes": compressor,
        "active_bytes": active,
        "free_bytes": free,
        "app_memory_bytes": app_mem,
        "used_bytes": used_bytes,
        "cached_bytes": cached_bytes,
    }


def read_linux_meminfo() -> dict[str, Any] | None:
    """Parse `/proc/meminfo` on Linux."""
    meminfo_path = Path("/proc/meminfo")
    if not meminfo_path.exists():
        return None
    vals: dict[str, int] = {}
    for line in meminfo_path.read_text(encoding="utf-8", errors="replace").splitlines():
        m = re.match(r"^([^:]+):\s+(\d+)\s+kB", line)
        if m:
            vals[m.group(1)] = int(m.group(2)) * 1024
    total = vals.get("MemTotal", 0)
    avail = vals.get("MemAvailable", vals.get("MemFree", 0))
    return {
        "total_bytes": total,
        "available_bytes": avail,
        "used_bytes": max(0, total - avail),
        "free_bytes": vals.get("MemFree", 0),
        "cached_bytes": vals.get("Cached", 0),
        "buffers_bytes": vals.get("Buffers", 0),
    }


def read_os_ground_truth() -> dict[str, Any]:
    """Read authoritative OS CPU & memory totals for cross-checking."""
    if sys.platform == "darwin":
        memsize = int(run_text(["sysctl", "-n", "hw.memsize"]) or "0")
        logical_cpu = int(run_text(["sysctl", "-n", "hw.logicalcpu"]) or "0")
        physical_cpu = int(run_text(["sysctl", "-n", "hw.physicalcpu"]) or "0")
        vm = read_macos_vm_stat()
        return {
            "platform": "darwin",
            "total_memory_bytes": memsize,
            "logical_cores": logical_cpu,
            "physical_cores": physical_cpu,
            "vm_stat": vm,
        }

    # Linux fallback
    meminfo = read_linux_meminfo() or {}
    return {
        "platform": sys.platform,
        "total_memory_bytes": meminfo.get("total_bytes", 0),
        "logical_cores": os.cpu_count() or 0,
        "physical_cores": os.cpu_count() or 0,
        "meminfo": meminfo,
    }


def collect_environment(binary: Path, repo_root: Path) -> dict[str, Any]:
    """Gather exact host, OS, hardware, and binary metadata."""
    now_utc = datetime.datetime.now(datetime.timezone.utc)
    now_local = datetime.datetime.now().astimezone()

    os_pretty = f"{platform.system()} {platform.release()}"
    os_build = ""
    cpu_brand = platform.processor() or platform.machine()
    physical_cores = os.cpu_count() or 0
    logical_cores = os.cpu_count() or 0
    total_mem_bytes = 0

    if sys.platform == "darwin":
        prod = run_text(["sw_vers", "-productName"]) or "macOS"
        ver = run_text(["sw_vers", "-productVersion"]) or platform.mac_ver()[0]
        os_build = run_text(["sw_vers", "-buildVersion"]) or ""
        os_pretty = f"{prod} {ver}" + (f" (Build {os_build})" if os_build else "")
        cpu_brand = run_text(["sysctl", "-n", "machdep.cpu.brand_string"]) or cpu_brand
        physical_cores = int(run_text(["sysctl", "-n", "hw.physicalcpu"]) or physical_cores)
        logical_cores = int(run_text(["sysctl", "-n", "hw.logicalcpu"]) or logical_cores)
        total_mem_bytes = int(run_text(["sysctl", "-n", "hw.memsize"]) or "0")
    else:
        os_release = Path("/etc/os-release")
        if os_release.exists():
            for line in os_release.read_text(encoding="utf-8", errors="replace").splitlines():
                if line.startswith("PRETTY_NAME="):
                    os_pretty = line.split("=", 1)[1].strip().strip('"')
                    break
        cpuinfo = Path("/proc/cpuinfo")
        if cpuinfo.exists():
            for line in cpuinfo.read_text(encoding="utf-8", errors="replace").splitlines():
                if line.lower().startswith("model name"):
                    cpu_brand = line.split(":", 1)[1].strip()
                    break
        mi = read_linux_meminfo()
        if mi:
            total_mem_bytes = mi.get("total_bytes", 0)

    cli_version = run_text([str(binary), "--version"]) or "unknown"
    git_sha = run_text(["git", "-C", str(repo_root), "rev-parse", "--short", "HEAD"]) or "unknown"
    bin_size = binary.stat().st_size if binary.exists() else 0

    return {
        "timestamp_utc": now_utc.strftime("%Y-%m-%dT%H:%M:%SZ"),
        "timestamp_local": now_local.isoformat(timespec="seconds"),
        "date": now_local.strftime("%Y-%m-%d"),
        "os": os_pretty,
        "os_build": os_build,
        "kernel": f"{platform.system()} {platform.release()}",
        "arch": platform.machine(),
        "cpu_model": cpu_brand,
        "physical_cores": physical_cores,
        "logical_cores": logical_cores,
        "total_memory_bytes": total_mem_bytes,
        "total_memory_gib": round(total_mem_bytes / GIB, 2) if total_mem_bytes else 0.0,
        "python_version": platform.python_version(),
        "binary_path": str(binary),
        "binary_version": cli_version,
        "binary_size_bytes": bin_size,
        "binary_size_mib": round(bin_size / MIB, 2),
        "git_commit": git_sha,
    }


# ---------------------------------------------------------------------------
# Benchmark 1: Startup Time
# ---------------------------------------------------------------------------


def benchmark_startup(binary: Path, runs: int) -> dict[str, Any]:
    """Measure cold/warm wall-clock startup time and peak RSS of capabilities & info."""
    results: dict[str, Any] = {"runs_per_command": runs, "commands": {}}
    for subcmd in ("capabilities", "info"):
        wall_ms: list[float] = []
        cpu_ms: list[float] = []
        rss_mib: list[float] = []
        for _ in range(runs):
            r = run_measured_command([str(binary), subcmd])
            if r["exit_code"] != 0:
                raise RuntimeError(f"`cse-cli {subcmd}` failed with exit code {r['exit_code']}")
            wall_ms.append(r["wall_ms"])
            cpu_ms.append(r["cpu_ms"])
            rss_mib.append(r["peak_rss_mib"])

        results["commands"][subcmd] = {
            "command": f"cse-cli {subcmd}",
            "cold_first_run_ms": wall_ms[0],
            "all_runs_ms": summarize_series(wall_ms),
            "warm_runs_ms": summarize_series(wall_ms[1:]) if len(wall_ms) > 1 else summarize_series(wall_ms),
            "cpu_time_ms": summarize_series(cpu_ms),
            "peak_rss_mib": summarize_series(rss_mib),
            "samples_ms": [round(v, 3) for v in wall_ms],
        }
    return results


# ---------------------------------------------------------------------------
# Benchmark 2: Core Sampling Latency & Process Throughput
# ---------------------------------------------------------------------------


def benchmark_core_sampling(binary: Path, iterations: int, interval_ms: int) -> dict[str, Any]:
    """Run `cse-cli bench --iterations N --interval-ms M --json` and compute throughput."""
    cmd = [
        str(binary),
        "bench",
        "--iterations",
        str(iterations),
        "--interval-ms",
        str(interval_ms),
        "--json",
    ]
    r = run_measured_command(cmd, capture_stdout=True, capture_stderr=True)
    if r["exit_code"] != 0:
        raise RuntimeError(f"`cse-cli bench` failed ({r['exit_code']}): {r['stderr']}")

    data = json.loads(r["stdout"])
    procs = int(data["processes_sampled"])
    median_ms = float(data["median_ms"])
    mean_ms = float(data["mean_ms"])
    min_ms = float(data["min_ms"])
    p95_ms = float(data["p95_ms"])
    max_ms = float(data["max_ms"])

    procs_per_sec_median = procs / (median_ms / 1000.0) if median_ms > 0 else 0.0
    procs_per_sec_mean = procs / (mean_ms / 1000.0) if mean_ms > 0 else 0.0

    return {
        "command": f"cse-cli bench --iterations {iterations} --interval-ms {interval_ms} --json",
        "iterations": int(data["iterations"]),
        "interval_ms": interval_ms,
        "processes_sampled": procs,
        "min_ms": min_ms,
        "median_ms": median_ms,
        "mean_ms": mean_ms,
        "p95_ms": p95_ms,
        "max_ms": max_ms,
        "processes_per_sec_median": procs_per_sec_median,
        "processes_per_sec_mean": procs_per_sec_mean,
        "budget_pct_at_1hz": (median_ms / 1000.0) * 100.0,
        "total_wall_ms": r["wall_ms"],
        "cpu_time_ms": r["cpu_ms"],
        "peak_rss_mib": r["peak_rss_mib"],
        "samples_ms": [round(float(x), 3) for x in data.get("samples_ms", [])],
    }


# ---------------------------------------------------------------------------
# Benchmark 3: Baseline Comparison vs Native OS Utilities
# ---------------------------------------------------------------------------


def benchmark_baseline_comparison(
    binary: Path, runs: int, core_bench: dict[str, Any]
) -> dict[str, Any]:
    """Compare cse-cli snapshot latency & RSS against native `ps aux` and `top`."""
    if sys.platform == "darwin":
        top_cmd = ["top", "-l", "2", "-n", "20"]
        top_label = "top -l 2 -n 20"
        top_scope = (
            "2-sample delta (1 s default interval), top 20 processes + basic CPU/VM/disk/net header; "
            "no per-core freq/power/temp, no GPU, no startup/users/services"
        )
    else:
        top_cmd = ["top", "-b", "-n", "2", "-d", "1"]
        top_label = "top -b -n 2 -d 1"
        top_scope = "2-sample batch delta (1 s interval), process list + basic CPU/mem header"

    # Count entities returned by a single full cse-cli snapshot for transparent scope notes.
    scope_probe = run_measured_command(
        [str(binary), "snapshot", "--warmup-ms", "50", "--json"], capture_stdout=True
    )
    snap_counts: dict[str, int] = {}
    if scope_probe["exit_code"] == 0 and scope_probe["stdout"]:
        try:
            sd = json.loads(scope_probe["stdout"])
            snap_counts = {
                "cpu_cores": len(sd.get("cpu", {}).get("cores", [])),
                "processes": len(sd.get("processes", [])),
                "disks": len(sd.get("disks", [])),
                "networks": len(sd.get("networks", [])),
                "gpus": len(sd.get("gpus", [])),
                "startup_apps": len(sd.get("startup_apps", [])),
                "users": len(sd.get("users", [])),
                "services": len(sd.get("services", [])),
            }
        except json.JSONDecodeError:
            pass

    cse_full_scope = (
        f"2-sample delta (SamplingMask::ALL): {snap_counts.get('cpu_cores', '?')} CPU cores + "
        f"DVFS freq/power/temp + Memory + {snap_counts.get('disks', '?')} Disks + "
        f"{snap_counts.get('networks', '?')} NICs + {snap_counts.get('gpus', '?')} GPU + "
        f"{snap_counts.get('startup_apps', '?')} Startup apps + {snap_counts.get('users', '?')} Users + "
        f"{snap_counts.get('services', '?')} Services + {snap_counts.get('processes', '?')} Processes"
    )

    entries_spec = [
        (
            "cse_snapshot_default",
            "cse-cli snapshot (default 300ms warmup)",
            [str(binary), "snapshot"],
            f"300 ms warmup sleep + {cse_full_scope}",
        ),
        (
            "cse_snapshot_min_warmup",
            "cse-cli snapshot --warmup-ms 50",
            [str(binary), "snapshot", "--warmup-ms", "50"],
            f"50 ms warmup sleep + {cse_full_scope}",
        ),
        (
            "ps_aux",
            "ps aux",
            ["ps", "aux"],
            "Single instantaneous process table dump only; no delta CPU window, no hardware/GPU/disk/net/services",
        ),
        (
            "top_2_samples",
            top_label,
            top_cmd,
            top_scope,
        ),
    ]

    comparisons: list[dict[str, Any]] = []
    for key, label, cmd, scope in entries_spec:
        if not shutil.which(cmd[0]) and not Path(cmd[0]).exists():
            continue
        wall_ms: list[float] = []
        cpu_ms: list[float] = []
        rss_mib: list[float] = []
        for _ in range(runs):
            r = run_measured_command(cmd)
            if r["exit_code"] != 0:
                raise RuntimeError(f"Baseline command `{label}` failed ({r['exit_code']})")
            wall_ms.append(r["wall_ms"])
            cpu_ms.append(r["cpu_ms"])
            rss_mib.append(r["peak_rss_mib"])

        comparisons.append(
            {
                "key": key,
                "label": label,
                "command": " ".join(cmd),
                "runs": runs,
                "wall_ms": summarize_series(wall_ms),
                "cpu_ms": summarize_series(cpu_ms),
                "peak_rss_mib": summarize_series(rss_mib),
                "scope": scope,
            }
        )

    # Also include steady-state single-tick T1 reference from core_bench for apples-to-apples context.
    steady_t1_ref = {
        "key": "cse_bench_single_tick",
        "label": "cse-cli bench (steady-state T1 tick)",
        "command": core_bench["command"],
        "runs": core_bench["iterations"],
        "wall_ms": {
            "count": core_bench["iterations"],
            "min": core_bench["min_ms"],
            "median": core_bench["median_ms"],
            "mean": core_bench["mean_ms"],
            "p95": core_bench["p95_ms"],
            "max": core_bench["max_ms"],
            "stdev": 0.0,
        },
        "peak_rss_mib": {
            "count": 1,
            "min": core_bench["peak_rss_mib"],
            "median": core_bench["peak_rss_mib"],
            "mean": core_bench["peak_rss_mib"],
            "p95": core_bench["peak_rss_mib"],
            "max": core_bench["peak_rss_mib"],
            "stdev": 0.0,
        },
        "scope": (
            f"Single in-process T1 live tick (no spawn/sleep overhead): CPU cores/freq/power/temp + "
            f"Memory + Disks + NICs + GPU + {core_bench['processes_sampled']} Processes"
        ),
    }

    return {
        "runs_per_tool": runs,
        "snapshot_entity_counts": snap_counts,
        "steady_state_t1_reference": steady_t1_ref,
        "tools": comparisons,
    }


# ---------------------------------------------------------------------------
# Benchmark 4: Long-Running Stability Check
# ---------------------------------------------------------------------------


def benchmark_stability(
    binary: Path,
    stability_seconds: float,
    stability_snapshots: int,
    est_tick_ms: float,
) -> dict[str, Any]:
    """
    Two-part stability check:
      A) Long-lived single-process collector (`cse-cli bench`) running ~`stability_seconds`
         while polling live RSS every 0.5 s to verify absence of memory leaks.
      B) `stability_snapshots` consecutive `cse-cli snapshot --warmup-ms 50 --json`
         invocations checking latency, peak RSS consistency, and zero errors.
    """
    # Part A: Long-lived collector process
    interval_ms = 100
    est_period_s = max(0.11, (est_tick_ms + interval_ms) / 1000.0)
    target_iters = max(25, int(round(stability_seconds / est_period_s)))

    cmd = [
        str(binary),
        "bench",
        "--iterations",
        str(target_iters),
        "--interval-ms",
        str(interval_ms),
        "--json",
    ]
    t0 = time.perf_counter()
    proc = subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    rss_trace: list[dict[str, float]] = []
    stdout_chunks: list[bytes] = []
    stderr_chunks: list[bytes] = []

    def _drain(stream: Any, bucket: list[bytes]) -> None:
        if stream is not None:
            bucket.append(stream.read())
            stream.close()

    t_out = threading.Thread(target=_drain, args=(proc.stdout, stdout_chunks), daemon=True)
    t_err = threading.Thread(target=_drain, args=(proc.stderr, stderr_chunks), daemon=True)
    t_out.start()
    t_err.start()

    status = 0
    rusage = None
    try:
        while True:
            pid, st, ru = os.wait4(proc.pid, os.WNOHANG)
            if pid == proc.pid:
                status = st
                rusage = ru
                break
            elapsed = time.perf_counter() - t0
            rss_kib = get_process_rss_kib(proc.pid)
            if rss_kib is not None and rss_kib > 0:
                rss_trace.append({"elapsed_s": round(elapsed, 2), "rss_mib": rss_kib / 1024.0})
            time.sleep(0.5)

        t_out.join(timeout=10.0)
        t_err.join(timeout=10.0)
        stdout_bytes = b"".join(stdout_chunks)
        stderr_bytes = b"".join(stderr_chunks)
        exit_code = os.waitstatus_to_exitcode(status)
        proc.returncode = exit_code
    except BaseException:
        if proc.returncode is None:
            try:
                proc.kill()
                os.wait4(proc.pid, 0)
            except (OSError, ChildProcessError):
                pass
        raise

    duration_s = time.perf_counter() - t0
    if exit_code != 0:
        raise RuntimeError(
            f"Long-running `cse-cli bench` failed ({exit_code}): "
            f"{stderr_bytes.decode('utf-8', errors='replace')}"
        )

    bench_json = json.loads(stdout_bytes.decode("utf-8", errors="replace"))
    peak_rss_mib = rusage_maxrss_bytes(rusage) / MIB

    # Exclude first 1.0s of cold initialization when computing steady-state drift/slope.
    steady_samples = [p for p in rss_trace if p["elapsed_s"] >= 1.0]
    if len(steady_samples) < 2:
        steady_samples = rss_trace

    rss_vals = [p["rss_mib"] for p in steady_samples]
    rss_times = [p["elapsed_s"] for p in steady_samples]
    initial_rss = rss_vals[0] if rss_vals else peak_rss_mib
    final_rss = rss_vals[-1] if rss_vals else peak_rss_mib
    drift_mib = final_rss - initial_rss
    slope_kib_per_sec = linear_slope(rss_times, rss_vals) * 1024.0

    long_lived = {
        "command": f"cse-cli bench --iterations {target_iters} --interval-ms {interval_ms} --json",
        "iterations": int(bench_json["iterations"]),
        "duration_s": round(duration_s, 2),
        "processes_sampled": int(bench_json["processes_sampled"]),
        "tick_latency_ms": {
            "min": float(bench_json["min_ms"]),
            "median": float(bench_json["median_ms"]),
            "mean": float(bench_json["mean_ms"]),
            "p95": float(bench_json["p95_ms"]),
            "max": float(bench_json["max_ms"]),
        },
        "rss_polls_count": len(rss_trace),
        "steady_initial_rss_mib": initial_rss,
        "steady_final_rss_mib": final_rss,
        "steady_rss_mib": summarize_series(rss_vals),
        "kernel_peak_rss_mib": peak_rss_mib,
        "rss_drift_mib": drift_mib,
        "rss_slope_kib_per_sec": slope_kib_per_sec,
        "stable": abs(drift_mib) < 8.0 and abs(slope_kib_per_sec) < 256.0,
        "rss_trace": [
            {"elapsed_s": p["elapsed_s"], "rss_mib": round(p["rss_mib"], 3)}
            for p in rss_trace
        ],
    }

    # Part B: Consecutive snapshot invocations
    snap_wall_ms: list[float] = []
    snap_rss_mib: list[float] = []
    snap_proc_counts: list[int] = []
    failures = 0

    t_snaps_0 = time.perf_counter()
    for _ in range(stability_snapshots):
        r = run_measured_command(
            [str(binary), "snapshot", "--warmup-ms", "50", "--json"],
            capture_stdout=True,
            capture_stderr=True,
        )
        if r["exit_code"] != 0:
            failures += 1
            continue
        try:
            payload = json.loads(r["stdout"])
            procs = payload.get("processes", [])
            if not procs:
                failures += 1
                continue
            snap_wall_ms.append(r["wall_ms"])
            snap_rss_mib.append(r["peak_rss_mib"])
            snap_proc_counts.append(len(procs))
        except json.JSONDecodeError:
            failures += 1

    snaps_duration_s = time.perf_counter() - t_snaps_0
    head_n = min(5, len(snap_rss_mib))
    first5_med = statistics.median(snap_rss_mib[:head_n]) if head_n else 0.0
    last5_med = statistics.median(snap_rss_mib[-head_n:]) if head_n else 0.0

    consecutive_snapshots = {
        "command": "cse-cli snapshot --warmup-ms 50 --json",
        "requested_runs": stability_snapshots,
        "successful_runs": len(snap_wall_ms),
        "failed_runs": failures,
        "total_duration_s": round(snaps_duration_s, 2),
        "wall_ms": summarize_series(snap_wall_ms),
        "peak_rss_mib": summarize_series(snap_rss_mib),
        "first5_median_rss_mib": first5_med,
        "last5_median_rss_mib": last5_med,
        "rss_drift_mib": last5_med - first5_med,
        "process_count_min": min(snap_proc_counts) if snap_proc_counts else 0,
        "process_count_max": max(snap_proc_counts) if snap_proc_counts else 0,
        "stable": failures == 0 and abs(last5_med - first5_med) < 8.0,
    }

    return {
        "long_lived_collector": long_lived,
        "consecutive_snapshots": consecutive_snapshots,
    }


# ---------------------------------------------------------------------------
# Verification 5: Controlled Workload Data-Correctness Verification
# ---------------------------------------------------------------------------

WORKER_SCRIPT = r"""
import os
import signal
import sys
import tempfile
import time

ram_mib = int(sys.argv[1])
io_mib = int(sys.argv[2])

ram_bytes = ram_mib * 1024 * 1024
# Allocate anonymous memory and fill with incompressible random 64 KiB chunks so
# every 4 KiB / 16 KiB physical page is faulted in and stays non-zero resident.
buf = bytearray(ram_bytes)
chunk = os.urandom(65536)
chunk_len = len(chunk)
for off in range(0, ram_bytes, chunk_len):
    end = min(off + chunk_len, ram_bytes)
    buf[off:end] = chunk[: end - off]

fd, tmp_path = tempfile.mkstemp(prefix="cse_bench_workload_", suffix=".bin", dir="/tmp")
os.close(fd)

stop = False

def _handle_signal(signum, frame):
    global stop
    stop = True

signal.signal(signal.SIGTERM, _handle_signal)
signal.signal(signal.SIGINT, _handle_signal)

io_block = os.urandom(1024 * 1024)

def perform_io_cycle():
    written = 0
    with open(tmp_path, "wb") as f:
        for _ in range(io_mib):
            f.write(io_block)
            written += len(io_block)
        f.flush()
        os.fsync(f.fileno())
    read_total = 0
    with open(tmp_path, "rb") as f:
        while True:
            data = f.read(1024 * 1024)
            if not data:
                break
            read_total += len(data)
    return written, read_total

try:
    w_bytes, r_bytes = perform_io_cycle()
    print(f"READY {tmp_path} {w_bytes} {r_bytes}", flush=True)

    acc = 0x12345678
    last_io = time.monotonic()
    while not stop:
        # Deterministic single-core CPU burn loop
        for i in range(150000):
            acc = (acc * 1664525 + 1013904223 + i) & 0xFFFFFFFF
        # Touch buffer pages periodically to keep working set hot
        buf[acc % ram_bytes] = acc & 0xFF
        # Refresh 32 MiB temp file periodically so both snapshot delta windows see live disk I/O
        now = time.monotonic()
        if not stop and (now - last_io) >= 0.30:
            perform_io_cycle()
            last_io = time.monotonic()
finally:
    try:
        if os.path.exists(tmp_path):
            os.unlink(tmp_path)
    except OSError:
        pass
"""


def metric_val(field: Any) -> tuple[Any, str]:
    """Extract (value, availability) from a CtrlShiftEsc MetricValue JSON object."""
    if isinstance(field, dict) and "availability" in field:
        return field.get("value"), str(field.get("availability"))
    return field, "Available"


def find_process(snapshot: dict[str, Any], pid: int) -> dict[str, Any] | None:
    for proc in snapshot.get("processes", []):
        ident = proc.get("identity") or {}
        if ident.get("pid") == pid:
            return proc
    return None


def verify_controlled_workload(
    binary: Path,
    ram_mib: int,
    io_mib: int,
    gap_secs: float,
) -> dict[str, Any]:
    """
    Spawn an isolated controlled worker (128 MiB RAM + 1-core CPU burn + 32 MiB /tmp I/O),
    take two `cse-cli snapshot --json` samples spaced `gap_secs` apart, assert strict
    metric correctness and OS ground-truth cross-checks, then terminate and verify cleanup.
    """
    checks: list[dict[str, Any]] = []

    def add_check(
        check_id: str,
        description: str,
        expected: str,
        observed: str,
        passed: bool,
        notes: str = "",
    ) -> None:
        checks.append(
            {
                "id": check_id,
                "description": description,
                "expected": expected,
                "observed": observed,
                "passed": bool(passed),
                "notes": notes,
            }
        )

    worker = subprocess.Popen(
        [sys.executable, "-c", WORKER_SCRIPT, str(ram_mib), str(io_mib)],
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
    )
    worker_pid = worker.pid
    tmp_path: str | None = None
    bytes_written = 0
    bytes_read = 0
    sample_records: list[dict[str, Any]] = []

    try:
        # Wait for worker READY line (with timeout via poll loop)
        deadline = time.monotonic() + 30.0
        ready_line = ""
        if worker.stdout is not None:
            # Blocking readline is safe here because worker prints READY immediately after setup;
            # guard with alarm on POSIX.
            def _alarm_handler(signum: int, frame: Any) -> None:
                raise TimeoutError("Timed out waiting for controlled worker READY signal")

            prev_handler = signal.signal(signal.SIGALRM, _alarm_handler)
            signal.alarm(max(1, int(deadline - time.monotonic())))
            try:
                ready_line = worker.stdout.readline().strip()
            finally:
                signal.alarm(0)
                signal.signal(signal.SIGALRM, prev_handler)

        if not ready_line.startswith("READY "):
            err = worker.stderr.read() if worker.stderr else ""
            raise RuntimeError(f"Controlled worker failed to start: {ready_line!r} stderr={err!r}")

        parts = ready_line.split()
        tmp_path = parts[1]
        bytes_written = int(parts[2])
        bytes_read = int(parts[3])

        # Take Sample 1 and Sample 2 separated by `gap_secs`
        for idx in (1, 2):
            if idx == 2:
                time.sleep(gap_secs)

            gt_before = read_os_ground_truth()
            snap_res = run_measured_command(
                [str(binary), "snapshot", "--json", "--warmup-ms", "500"],
                capture_stdout=True,
                capture_stderr=True,
            )
            gt_after = read_os_ground_truth()
            if snap_res["exit_code"] != 0:
                raise RuntimeError(
                    f"Controlled workload snapshot {idx} failed ({snap_res['exit_code']}): "
                    f"{snap_res['stderr']}"
                )
            snap = json.loads(snap_res["stdout"])
            proc = find_process(snap, worker_pid)
            sample_records.append(
                {
                    "index": idx,
                    "wall_ms": snap_res["wall_ms"],
                    "snapshot": snap,
                    "worker_proc": proc,
                    "gt_before": gt_before,
                    "gt_after": gt_after,
                }
            )
    finally:
        # Always terminate worker cleanly and verify temp file cleanup
        worker_exit_code: int | None = None
        if worker.poll() is None:
            worker.terminate()
            try:
                worker_exit_code = worker.wait(timeout=10.0)
            except subprocess.TimeoutExpired:
                worker.kill()
                worker_exit_code = worker.wait(timeout=5.0)
        else:
            worker_exit_code = worker.returncode

        if worker.stdout:
            worker.stdout.close()
        if worker.stderr:
            worker.stderr.close()

        tmp_deleted_by_worker = (tmp_path is not None) and (not os.path.exists(tmp_path))
        if tmp_path and os.path.exists(tmp_path):
            try:
                os.unlink(tmp_path)
            except OSError:
                pass

    # Follow-up Sample 3 after worker termination
    time.sleep(0.15)
    post_res = run_measured_command(
        [str(binary), "snapshot", "--json", "--warmup-ms", "200"],
        capture_stdout=True,
        capture_stderr=True,
    )
    if post_res["exit_code"] != 0:
        raise RuntimeError(
            f"Post-termination snapshot failed ({post_res['exit_code']}): {post_res['stderr']}"
        )
    post_snap = json.loads(post_res["stdout"])
    post_proc = find_process(post_snap, worker_pid)

    # Evaluate strict assertions across Sample 1 & Sample 2
    min_working_bytes = int(ram_mib * 0.75) * MIB  # 96 MiB for 128 MiB target
    sample_summaries: list[dict[str, Any]] = []
    disk_write_rates: list[float] = []
    start_times: list[int] = []

    for rec in sample_records:
        idx = rec["index"]
        snap = rec["snapshot"]
        proc = rec["worker_proc"]
        gt = rec["gt_after"]

        logical_cores = max(1, int(gt.get("logical_cores") or snap["cpu"]["logical_cores"] or 1))
        # Strict > 3.0% threshold on machines up to 16 logical cores (including 10-core Apple M5);
        # scales proportionally only on very high-core servers (> 16 logical cores).
        cpu_threshold = 3.0 if logical_cores <= 16 else max(0.5, 40.0 / logical_cores)

        present = proc is not None
        add_check(
            f"worker_present_s{idx}",
            f"Worker PID present in Sample {idx}",
            f"PID {worker_pid} in processes[]",
            f"Found (PID {worker_pid})" if present else f"Missing (PID {worker_pid})",
            present,
        )

        if proc is not None:
            ident = proc.get("identity") or {}
            start_ns = int(ident.get("start_time_ns") or 0)
            start_times.append(start_ns)

            mem_w, mem_w_av = metric_val(proc.get("memory_working_bytes"))
            mem_rss, _ = metric_val(proc.get("memory_rss_bytes"))
            cpu_pct, cpu_av = metric_val(proc.get("cpu_pct"))
            cpu_raw, _ = metric_val(proc.get("cpu_raw_pct"))
            disk_r, disk_r_av = metric_val(proc.get("disk_read_bytes_per_sec"))
            disk_w, disk_w_av = metric_val(proc.get("disk_write_bytes_per_sec"))
            threads, _ = metric_val(proc.get("thread_count"))

            mem_w_bytes = int(mem_w or 0)
            mem_w_mib = mem_w_bytes / MIB
            cpu_pct_val = float(cpu_pct or 0.0)
            cpu_raw_val = float(cpu_raw or 0.0)
            disk_w_val = float(disk_w or 0.0)
            disk_r_val = float(disk_r or 0.0)

            if disk_w_av == "Available":
                disk_write_rates.append(disk_w_val)

            add_check(
                f"worker_mem_s{idx}",
                f"Worker working memory >= {min_working_bytes // MIB} MiB (Sample {idx})",
                f"Available and >= {min_working_bytes // MIB:.1f} MiB (target {ram_mib} MiB alloc)",
                f"{mem_w_mib:.2f} MiB ({mem_w_av}; RSS {int(mem_rss or 0) / MIB:.2f} MiB)",
                mem_w_av == "Available" and mem_w_bytes >= min_working_bytes,
            )
            add_check(
                f"worker_cpu_s{idx}",
                f"Worker normalized CPU % > {cpu_threshold:.1f}% (Sample {idx})",
                f"Available and > {cpu_threshold:.1f}% (1 core / {logical_cores} ≈ {100.0 / logical_cores:.1f}%)",
                f"{cpu_pct_val:.2f}% ({cpu_av}; raw {cpu_raw_val:.2f}%)",
                cpu_av == "Available" and cpu_pct_val > cpu_threshold,
            )

            sample_summaries.append(
                {
                    "sample": idx,
                    "wall_ms": round(rec["wall_ms"], 2),
                    "worker_pid": worker_pid,
                    "start_time_ns": start_ns,
                    "cpu_pct": round(cpu_pct_val, 3),
                    "cpu_raw_pct": round(cpu_raw_val, 3),
                    "memory_working_mib": round(mem_w_mib, 2),
                    "memory_rss_mib": round(int(mem_rss or 0) / MIB, 2),
                    "disk_read_mibs": round(disk_r_val / MIB, 3),
                    "disk_write_mibs": round(disk_w_val / MIB, 3),
                    "thread_count": threads,
                    "system_cpu_pct": round(float(metric_val(snap["cpu"]["total_usage_pct"])[0] or 0.0), 2),
                    "system_mem_used_gib": round(snap["memory"]["used_bytes"] / GIB, 3),
                    "system_mem_avail_gib": round(snap["memory"]["available_bytes"] / GIB, 3),
                }
            )
        else:
            add_check(
                f"worker_mem_s{idx}",
                f"Worker working memory >= {min_working_bytes // MIB} MiB (Sample {idx})",
                f">= {min_working_bytes // MIB:.1f} MiB",
                "Worker missing",
                False,
            )
            add_check(
                f"worker_cpu_s{idx}",
                f"Worker normalized CPU % > {cpu_threshold:.1f}% (Sample {idx})",
                f"> {cpu_threshold:.1f}%",
                "Worker missing",
                False,
            )

    # PID-reuse identity consistency across Sample 1 & Sample 2
    if len(start_times) == 2:
        add_check(
            "worker_identity_stable",
            "Worker (pid, start_time_ns) identity consistent across Sample 1 & 2",
            "start_time_ns > 0 and s1 == s2",
            f"s1={start_times[0]}, s2={start_times[1]}",
            start_times[0] > 0 and start_times[0] == start_times[1],
        )

    # Disk I/O workload & telemetry check
    expected_io_bytes = io_mib * MIB
    io_files_ok = bytes_written == expected_io_bytes and bytes_read == expected_io_bytes
    max_disk_w_mibs = (max(disk_write_rates) / MIB) if disk_write_rates else 0.0
    add_check(
        "worker_disk_io",
        f"Worker wrote & read {io_mib} MiB temp file and telemetry observed write I/O",
        f"Wrote/read {io_mib} MiB and disk_write_bytes_per_sec > 0 B/s",
        f"Wrote {bytes_written / MIB:.1f} MiB, read {bytes_read / MIB:.1f} MiB; max observed write {max_disk_w_mibs:.2f} MiB/s",
        io_files_ok and (max(disk_write_rates, default=0.0) > 0.0),
        notes="Read hits OS unified buffer cache on fast repeat; write is fsynced to storage.",
    )

    # System totals cross-check (evaluated on Sample 2)
    s2_rec = sample_records[-1]
    s2 = s2_rec["snapshot"]
    gt2 = s2_rec["gt_after"]

    gt_mem_total = int(gt2.get("total_memory_bytes") or 0)
    gt_lcpu = int(gt2.get("logical_cores") or 0)
    snap_mem_total = int(s2["memory"]["total_bytes"])
    host_mem_total = int(s2["host"]["total_memory_bytes"])
    snap_lcpu = int(s2["cpu"]["logical_cores"])
    snap_cores_len = len(s2["cpu"].get("cores", []))

    add_check(
        "sys_mem_total_exact",
        "System total RAM matches OS ground truth (`sysctl hw.memsize` / `/proc/meminfo`)",
        f"{gt_mem_total} bytes ({gt_mem_total / GIB:.2f} GiB)",
        f"memory={snap_mem_total}, host={host_mem_total} ({snap_mem_total / GIB:.2f} GiB)",
        gt_mem_total > 0 and snap_mem_total == gt_mem_total and host_mem_total == gt_mem_total,
    )
    add_check(
        "sys_logical_cpu_exact",
        "System logical CPU count matches OS ground truth (`sysctl hw.logicalcpu`)",
        f"{gt_lcpu} logical cores",
        f"cpu.logical_cores={snap_lcpu}, len(cpu.cores)={snap_cores_len}",
        gt_lcpu > 0 and snap_lcpu == gt_lcpu and snap_cores_len == gt_lcpu,
    )

    sys_cpu_val, sys_cpu_av = metric_val(s2["cpu"]["total_usage_pct"])
    sys_cpu_pct = float(sys_cpu_val or 0.0)
    s2_worker_cpu = sample_summaries[-1]["cpu_pct"] if sample_summaries else 0.0
    add_check(
        "sys_cpu_bounds",
        "System total CPU % is valid and reflects active worker load",
        f"Available, in (0, 100], and >= {s2_worker_cpu * 0.5:.2f}%",
        f"{sys_cpu_pct:.2f}% ({sys_cpu_av})",
        sys_cpu_av == "Available" and 0.0 < sys_cpu_pct <= 100.0 and sys_cpu_pct >= s2_worker_cpu * 0.5,
    )

    used_b = int(s2["memory"]["used_bytes"])
    avail_b = int(s2["memory"]["available_bytes"])
    sum_diff = abs((used_b + avail_b) - snap_mem_total)
    add_check(
        "sys_mem_partition_invariant",
        "Memory partition invariant: used_bytes + available_bytes == total_bytes",
        f"diff <= {snap_mem_total * 0.01 / MIB:.1f} MiB (exact on macOS)",
        f"used={used_b / GIB:.3f} GiB + avail={avail_b / GIB:.3f} GiB (diff={sum_diff} B)",
        0 < used_b < snap_mem_total and sum_diff <= int(snap_mem_total * 0.01),
    )

    if sys.platform == "darwin" and gt2.get("vm_stat"):
        vm = gt2["vm_stat"]
        vm_used = int(vm["used_bytes"])
        rel_err_used = abs(used_b - vm_used) / max(1, vm_used)
        add_check(
            "sys_mem_vmstat_used",
            "System memory `used_bytes` cross-checks against concurrent `vm_stat`",
            f"Within ±10% of vm_stat Activity Monitor formula ({vm_used / GIB:.3f} GiB)",
            f"cse-cli={used_b / GIB:.3f} GiB vs vm_stat={vm_used / GIB:.3f} GiB (Δ={rel_err_used * 100:.2f}%)",
            rel_err_used <= 0.10,
            notes="vm_stat formula: (Anonymous - Purgeable + Wired + Compressor) * page_size.",
        )

        wired_val, wired_av = metric_val(s2["memory"]["wired_bytes"])
        comp_val, comp_av = metric_val(s2["memory"]["compressed_bytes"])
        vm_wired = int(vm["wired_bytes"])
        vm_comp = int(vm["compressed_bytes"])
        rel_err_wired = abs(int(wired_val or 0) - vm_wired) / max(1, vm_wired)
        rel_err_comp = abs(int(comp_val or 0) - vm_comp) / max(1, vm_comp)
        add_check(
            "sys_mem_vmstat_wired_compressed",
            "System `wired_bytes` & `compressed_bytes` cross-check against `vm_stat`",
            "Both Available and within ±15% of concurrent vm_stat",
            (
                f"wired={int(wired_val or 0) / GIB:.3f} vs {vm_wired / GIB:.3f} GiB (Δ={rel_err_wired * 100:.2f}%); "
                f"compressed={int(comp_val or 0) / GIB:.3f} vs {vm_comp / GIB:.3f} GiB (Δ={rel_err_comp * 100:.2f}%)"
            ),
            (
                wired_av == "Available"
                and comp_av == "Available"
                and rel_err_wired <= 0.15
                and rel_err_comp <= 0.15
            ),
        )
    elif gt2.get("meminfo"):
        mi = gt2["meminfo"]
        mi_used = int(mi["used_bytes"])
        rel_err_used = abs(used_b - mi_used) / max(1, mi_used)
        add_check(
            "sys_mem_meminfo_used",
            "System memory `used_bytes` cross-checks against `/proc/meminfo`",
            f"Within ±10% of MemTotal - MemAvailable ({mi_used / GIB:.3f} GiB)",
            f"cse-cli={used_b / GIB:.3f} GiB vs meminfo={mi_used / GIB:.3f} GiB (Δ={rel_err_used * 100:.2f}%)",
            rel_err_used <= 0.10,
        )

    # Cleanup & post-exit absence verification
    clean_exit = worker_exit_code in (0, -signal.SIGTERM)
    add_check(
        "worker_clean_exit_and_tmp_deleted",
        "Worker terminated cleanly and 32 MiB `/tmp` file deleted on exit",
        "Clean exit (0 or -SIGTERM) and temp file removed",
        f"exit_code={worker_exit_code}, tmp_deleted_by_worker={tmp_deleted_by_worker}",
        clean_exit and tmp_deleted_by_worker,
    )
    add_check(
        "worker_absent_post_exit",
        "Follow-up `cse-cli snapshot --json` confirms terminated worker PID is gone",
        f"PID {worker_pid} absent from processes[]",
        "Absent (confirmed gone)" if post_proc is None else f"Still present (PID {worker_pid})",
        post_proc is None,
    )

    passed_count = sum(1 for c in checks if c["passed"])
    return {
        "worker_pid": worker_pid,
        "target_ram_mib": ram_mib,
        "target_io_mib": io_mib,
        "sample_gap_secs": gap_secs,
        "all_passed": passed_count == len(checks),
        "passed_count": passed_count,
        "total_checks": len(checks),
        "samples": sample_summaries,
        "checks": checks,
    }


# ---------------------------------------------------------------------------
# Markdown Renderer
# ---------------------------------------------------------------------------


def fmt_ms(v: float) -> str:
    return f"{v:.2f} ms"


def fmt_mib(v: float) -> str:
    return f"{v:.2f} MiB"


def render_markdown(report: dict[str, Any]) -> str:
    env = report["environment"]
    startup = report["startup"]
    core = report["core_sampling"]
    base = report["baseline_comparison"]
    stab = report["stability"]
    ver = report["data_correctness"]

    ll = stab["long_lived_collector"]
    cs = stab["consecutive_snapshots"]

    lines: list[str] = []
    lines.append("# CtrlShiftEsc Benchmarks & Data-Correctness Baseline Report")
    lines.append("")
    lines.append(
        "> Verified native telemetry performance baseline and controlled workload "
        "data-correctness audit for `cse-cli` (`ctrlshiftesc_core` + platform providers)."
    )
    lines.append("")

    # Section 1: Test Environment & Reproducibility
    lines.append("## 1. Test Environment & Reproducibility")
    lines.append("")
    lines.append("| Field | Value |")
    lines.append("|---|---|")
    lines.append(f"| **Date / Timestamp** | `{env['timestamp_local']}` (`{env['timestamp_utc']}`) |")
    lines.append(f"| **Hardware (CPU)** | {env['cpu_model']} ({env['physical_cores']}P / {env['logical_cores']}L cores) |")
    lines.append(f"| **Memory** | {env['total_memory_gib']:.2f} GiB (`{env['total_memory_bytes']}` bytes) |")
    lines.append(f"| **Operating System** | {env['os']} (`{env['kernel']}`, `{env['arch']}`) |")
    lines.append(f"| **Binary** | `{env['binary_version']}` (release, {env['binary_size_mib']:.2f} MiB) |")
    lines.append(f"| **Git Commit** | `{env['git_commit']}` |")
    lines.append(f"| **Python Harness** | Python `{env['python_version']}` (zero third-party dependencies) |")
    lines.append("")
    lines.append("### Reproducible Command")
    lines.append("")
    lines.append("```bash")
    lines.append("python3 benchmarks/run_benchmarks.py --output docs/testing/benchmarks.md")
    lines.append("# Or emit structured JSON to stdout (writes no files):")
    lines.append("python3 benchmarks/run_benchmarks.py --format json")
    lines.append("```")
    lines.append("")

    # Section 2: Startup Time
    lines.append("## 2. CLI Startup Time Benchmark")
    lines.append("")
    lines.append(
        f"Wall-clock invocation time and per-process kernel peak RSS (`os.wait4` `ru_maxrss`) "
        f"over **{startup['runs_per_command']} runs** per command."
    )
    lines.append("")
    lines.append(
        "| Command | Cold (Run 1) | Min | Median | Mean | P95 | Max | Warm Median (Runs 2–10) | Median Peak RSS |"
    )
    lines.append("|---|---:|---:|---:|---:|---:|---:|---:|---:|")
    for subcmd in ("capabilities", "info"):
        c = startup["commands"][subcmd]
        a = c["all_runs_ms"]
        w = c["warm_runs_ms"]
        rss = c["peak_rss_mib"]
        lines.append(
            f"| `{c['command']}` | {fmt_ms(c['cold_first_run_ms'])} | {fmt_ms(a['min'])} | "
            f"**{fmt_ms(a['median'])}** | {fmt_ms(a['mean'])} | {fmt_ms(a['p95'])} | "
            f"{fmt_ms(a['max'])} | {fmt_ms(w['median'])} | {fmt_mib(rss['median'])} |"
        )
    lines.append("")

    # Section 3: Core Sampling Latency & Process Throughput
    lines.append("## 3. Core Sampling Latency & Process Throughput")
    lines.append("")
    lines.append(
        f"Measured via `{core['command']}` — steady-state `T1` full live-tick mask "
        "(`SYSTEM_SUMMARY | CPU_CORES | MEMORY | DISKS | NETWORKS | GPUS | PROCESSES`)."
    )
    lines.append("")
    lines.append("| Metric | Measured Value |")
    lines.append("|---|---:|")
    lines.append(f"| Iterations | {core['iterations']} (interval {core['interval_ms']} ms) |")
    lines.append(f"| Processes Sampled / Tick | {core['processes_sampled']} |")
    lines.append(f"| Min Latency | {fmt_ms(core['min_ms'])} |")
    lines.append(f"| **Median Latency** | **{fmt_ms(core['median_ms'])}** |")
    lines.append(f"| Mean Latency | {fmt_ms(core['mean_ms'])} |")
    lines.append(f"| **P95 Latency** | **{fmt_ms(core['p95_ms'])}** |")
    lines.append(f"| Max Latency | {fmt_ms(core['max_ms'])} |")
    lines.append(f"| **Process Throughput (Median)** | **{core['processes_per_sec_median']:,.0f} proc/s** |")
    lines.append(f"| Process Throughput (Mean) | {core['processes_per_sec_mean']:,.0f} proc/s |")
    lines.append(f"| 1 Hz Refresh Budget Used (Median) | {core['budget_pct_at_1hz']:.2f}% |")
    lines.append(f"| Process Peak RSS | {fmt_mib(core['peak_rss_mib'])} |")
    lines.append("")

    # Section 4: Baseline Comparison
    lines.append("## 4. Baseline Comparison vs Native OS Utilities")
    lines.append("")
    lines.append(
        f"Measured on the same machine under identical conditions (**{base['runs_per_tool']} runs** each). "
        "Latency and RSS must be interpreted alongside each tool's telemetry scope:"
    )
    lines.append("")
    lines.append(
        "| Tool / Invocation | Min Wall | Median Wall | P95 Wall | Max Wall | Median CPU (U+S) | Median Peak RSS | Telemetry Scope |"
    )
    lines.append("|---|---:|---:|---:|---:|---:|---:|---|")
    ref = base["steady_state_t1_reference"]
    lines.append(
        f"| `{ref['label']}` | {fmt_ms(ref['wall_ms']['min'])} | "
        f"**{fmt_ms(ref['wall_ms']['median'])}** | {fmt_ms(ref['wall_ms']['p95'])} | "
        f"{fmt_ms(ref['wall_ms']['max'])} | — (in-process) | "
        f"{fmt_mib(ref['peak_rss_mib']['median'])} | {ref['scope']} |"
    )
    for t in base["tools"]:
        w = t["wall_ms"]
        c = t["cpu_ms"]
        r = t["peak_rss_mib"]
        lines.append(
            f"| `{t['label']}` | {fmt_ms(w['min'])} | **{fmt_ms(w['median'])}** | "
            f"{fmt_ms(w['p95'])} | {fmt_ms(w['max'])} | {fmt_ms(c['median'])} | "
            f"{fmt_mib(r['median'])} | {t['scope']} |"
        )
    lines.append("")
    lines.append(
        "> **Scope note:** `cse-cli snapshot` intentionally executes a warmup pass, sleeps "
        "`--warmup-ms` (default 300 ms, minimum 50 ms) to form a valid delta window, and then "
        "samples **all** subsystems (`SamplingMask::ALL`: per-core DVFS frequency, SMC/CLPC power "
        "& temperature, unified memory & pressure, IOKit disks, all NICs, Apple Silicon GPU, "
        "startup apps, user sessions, ~1,000+ `launchd` services, and ~800+ processes). "
        "`ps aux` dumps only static process rows without a delta window or hardware telemetry; "
        "`top -l 2 -n 20` sleeps 1 s between 2 samples and omits per-core clocks, power/thermals, "
        "GPU, startup apps, and services. For live UI ticks (where `launchd`/startup are T4 on-demand), "
        "the steady-state `cse-cli bench` row reflects true per-tick collector cost."
    )
    lines.append("")

    # Section 5: Long-Running Stability Check
    lines.append("## 5. Long-Running Stability Check")
    lines.append("")
    lines.append("### 5.1 Long-Lived Collector Process (Continuous T1 Loop)")
    lines.append("")
    lines.append("| Metric | Value |")
    lines.append("|---|---:|")
    lines.append(f"| Command | `{ll['command']}` |")
    lines.append(f"| Wall Duration | {ll['duration_s']:.2f} s ({ll['iterations']} ticks, {ll['processes_sampled']} procs/tick) |")
    lines.append(
        f"| Tick Latency (min / median / p95 / max) | "
        f"{fmt_ms(ll['tick_latency_ms']['min'])} / **{fmt_ms(ll['tick_latency_ms']['median'])}** / "
        f"{fmt_ms(ll['tick_latency_ms']['p95'])} / {fmt_ms(ll['tick_latency_ms']['max'])} |"
    )
    lines.append(f"| Live RSS Polls (0.5 s cadence) | {ll['rss_polls_count']} samples |")
    lines.append(f"| Post-Warmup Initial RSS | {fmt_mib(ll['steady_initial_rss_mib'])} |")
    lines.append(f"| Final RSS | {fmt_mib(ll['steady_final_rss_mib'])} |")
    lines.append(
        f"| Steady-State RSS (min / median / max) | "
        f"{fmt_mib(ll['steady_rss_mib']['min'])} / **{fmt_mib(ll['steady_rss_mib']['median'])}** / "
        f"{fmt_mib(ll['steady_rss_mib']['max'])} |"
    )
    lines.append(f"| Kernel Peak RSS (`ru_maxrss`) | {fmt_mib(ll['kernel_peak_rss_mib'])} |")
    lines.append(f"| Net RSS Drift (Final − Initial) | {ll['rss_drift_mib']:+.2f} MiB |")
    lines.append(f"| Linear RSS Slope | {ll['rss_slope_kib_per_sec']:+.2f} KiB/s |")
    lines.append(f"| **Stability Verdict** | **{'PASS (flat RSS, no leak observed)' if ll['stable'] else 'WARN (RSS drift above threshold)'}** |")
    lines.append("")

    lines.append("### 5.2 Consecutive Snapshot Subprocess Stability")
    lines.append("")
    lines.append("| Metric | Value |")
    lines.append("|---|---:|")
    lines.append(f"| Command | `{cs['command']}` × {cs['requested_runs']} runs |")
    lines.append(f"| Success / Failure | {cs['successful_runs']} / {cs['failed_runs']} (total {cs['total_duration_s']:.2f} s) |")
    lines.append(
        f"| Wall Latency (min / median / p95 / max) | "
        f"{fmt_ms(cs['wall_ms']['min'])} / **{fmt_ms(cs['wall_ms']['median'])}** / "
        f"{fmt_ms(cs['wall_ms']['p95'])} / {fmt_ms(cs['wall_ms']['max'])} |"
    )
    lines.append(
        f"| Peak RSS (min / median / max) | "
        f"{fmt_mib(cs['peak_rss_mib']['min'])} / **{fmt_mib(cs['peak_rss_mib']['median'])}** / "
        f"{fmt_mib(cs['peak_rss_mib']['max'])} |"
    )
    lines.append(
        f"| RSS Drift (Last-5 Median − First-5 Median) | "
        f"{cs['rss_drift_mib']:+.2f} MiB ({fmt_mib(cs['first5_median_rss_mib'])} → {fmt_mib(cs['last5_median_rss_mib'])}) |"
    )
    lines.append(f"| Observed Process Count Range | {cs['process_count_min']} – {cs['process_count_max']} |")
    lines.append(f"| **Stability Verdict** | **{'PASS' if cs['stable'] else 'FAIL'}** |")
    lines.append("")

    # Section 6: Controlled Workload Data-Correctness Verification
    lines.append("## 6. Controlled Workload Data-Correctness Verification")
    lines.append("")
    status_badge = "ALL PASSED" if ver["all_passed"] else "FAILURES DETECTED"
    lines.append(
        f"**Overall Result:** **{status_badge} ({ver['passed_count']} / {ver['total_checks']} assertions)**"
    )
    lines.append("")
    lines.append(
        f"An isolated Python worker child process (`PID {ver['worker_pid']}`) allocated and "
        f"touched **{ver['target_ram_mib']} MiB** of incompressible anonymous RAM, saturated "
        f"**1 CPU core** with a deterministic arithmetic loop, and wrote/fsynced/read a "
        f"**{ver['target_io_mib']} MiB** temporary file in `/tmp` (deleted cleanly on exit). "
        f"Two `cse-cli snapshot --json --warmup-ms 500` samples were captured "
        f"**{ver['sample_gap_secs']:.1f} s** apart while running, followed by clean termination "
        "and a post-exit verification snapshot."
    )
    lines.append("")

    if ver["samples"]:
        lines.append("### Observed Worker Telemetry")
        lines.append("")
        lines.append(
            "| Sample | Snapshot Wall | Worker CPU % (Norm) | Worker CPU % (Raw) | Working Memory (`ri_phys_footprint`) | RSS | Disk Write Rate | System CPU % | System RAM Used |"
        )
        lines.append("|---|---:|---:|---:|---:|---:|---:|---:|---:|")
        for s in ver["samples"]:
            lines.append(
                f"| Sample {s['sample']} | {fmt_ms(s['wall_ms'])} | **{s['cpu_pct']:.2f}%** | "
                f"{s['cpu_raw_pct']:.2f}% | **{s['memory_working_mib']:.2f} MiB** | "
                f"{s['memory_rss_mib']:.2f} MiB | {s['disk_write_mibs']:.2f} MiB/s | "
                f"{s['system_cpu_pct']:.2f}% | {s['system_mem_used_gib']:.3f} GiB |"
            )
        lines.append("")

    lines.append("### Assertion Pass / Fail Matrix")
    lines.append("")
    lines.append("| # | Check | Expected | Observed | Result |")
    lines.append("|---:|---|---|---|---|")
    for i, chk in enumerate(ver["checks"], 1):
        res_str = "**PASS**" if chk["passed"] else "**FAIL**"
        lines.append(
            f"| {i} | {chk['description']} | {chk['expected']} | {chk['observed']} | {res_str} |"
        )
    lines.append("")

    # Section 7: Honest Measurement Boundaries & Next Measurements
    lines.append("## 7. Honest Scope & Not-Yet-Measured Coverage")
    lines.append("")
    lines.append("### Measured & Verified in This Baseline")
    lines.append("- Native Rust core (`ctrlshiftesc_core` + `ctrlshiftesc_platform` macOS ARM64 provider) via `cse-cli` release binary.")
    lines.append("- Cold & warm CLI startup latency (`capabilities`, `info`).")
    lines.append("- Steady-state `T1` full-tick sampling latency, p95 tail latency, and process throughput (`cse-cli bench`).")
    lines.append("- End-to-end `SamplingMask::ALL` delta snapshot latency & kernel peak RSS compared against native `ps aux` and `top -l 2 -n 20`.")
    lines.append("- ~20 s continuous long-lived collector live-RSS stability and 30-run consecutive snapshot stability.")
    lines.append("- Controlled synthetic workload verification (128 MiB anonymous RAM, 1-core CPU saturation, 32 MiB fsynced disk I/O, OS `sysctl`/`vm_stat` ground-truth cross-check, clean `/tmp` deletion, and post-exit PID absence).")
    lines.append("")
    lines.append("### Not Yet Measured (To Be Appended Once Desktop App & Cross-Platform Runners Complete)")
    lines.append("- **Avalonia 12.2 Desktop GUI (`CtrlShiftEsc.App`):** Idle & active GUI RSS (CLR + Avalonia + Skia), 60 fps / 120 fps chart render frame time & p99 frame pacing, FFI arena decode latency (`ReadOnlySpan<T>`), and 30-minute soak test memory stability.")
    lines.append("- **Linux Native & Windows Native Hardware Baselines:** Equivalent `run_benchmarks.py` runs on bare-metal Linux (`/proc`, `/sys/class/drm`, NVML D3-guarded, systemd) and bare-metal Windows 11 (`NtQuerySystemInformation`, PDH wildcard GPU, DXGI, SCM).")
    lines.append("- **High-Process-Count Stress (>2,000 processes) & Sleep/Wake Gap Recovery:** Planned for post-GUI release hardening.")
    lines.append("")

    return "\n".join(lines)


# ---------------------------------------------------------------------------
# Entry Point
# ---------------------------------------------------------------------------


def default_repo_root() -> Path:
    return Path(__file__).resolve().parent.parent


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    root = default_repo_root()
    parser = argparse.ArgumentParser(
        description="CtrlShiftEsc CLI benchmark & controlled data-correctness verification harness."
    )
    parser.add_argument(
        "--binary",
        type=Path,
        default=root / "core" / "target" / "release" / "cse-cli",
        help="Path to the compiled cse-cli binary.",
    )
    parser.add_argument("--startup-runs", type=int, default=10, help="Runs per startup subcommand.")
    parser.add_argument("--bench-iterations", type=int, default=30, help="Iterations for cse-cli bench.")
    parser.add_argument("--bench-interval-ms", type=int, default=100, help="Interval ms for cse-cli bench.")
    parser.add_argument("--baseline-runs", type=int, default=5, help="Runs per baseline comparison tool.")
    parser.add_argument(
        "--stability-seconds",
        type=float,
        default=20.0,
        help="Target duration (seconds) for long-lived collector RSS stability run.",
    )
    parser.add_argument(
        "--stability-snapshots",
        type=int,
        default=30,
        help="Number of consecutive snapshot invocations for subprocess stability check.",
    )
    parser.add_argument(
        "--workload-gap-secs",
        type=float,
        default=1.2,
        help="Seconds between Sample 1 and Sample 2 in controlled workload verification.",
    )
    parser.add_argument(
        "--workload-ram-mib",
        type=int,
        default=128,
        help="Anonymous RAM allocation (MiB) for controlled workload worker.",
    )
    parser.add_argument(
        "--workload-io-mib",
        type=int,
        default=32,
        help="Temp file I/O payload (MiB) for controlled workload worker.",
    )
    parser.add_argument(
        "--format",
        choices=("markdown", "json"),
        default="markdown",
        help="Output format for --output / stdout (default: markdown).",
    )
    parser.add_argument(
        "--output",
        type=Path,
        default=None,
        help="Optional output file path (defaults to stdout so no untracked files are created).",
    )
    parser.add_argument(
        "--json-output",
        type=Path,
        default=None,
        help="Optional path to also write the full structured JSON report.",
    )
    parser.add_argument(
        "--no-strict",
        action="store_true",
        help="Always exit 0 even if a controlled data-correctness check fails.",
    )
    return parser.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    binary = args.binary.resolve()
    if not binary.exists():
        print(f"error: cse-cli binary not found at {binary}", file=sys.stderr)
        return 2

    repo_root = default_repo_root()
    env = collect_environment(binary, repo_root)

    print("[1/5] Running startup latency benchmark (capabilities, info)...", file=sys.stderr)
    startup = benchmark_startup(binary, args.startup_runs)

    print(
        f"[2/5] Running core sampling benchmark (cse-cli bench --iterations {args.bench_iterations})...",
        file=sys.stderr,
    )
    core_sampling = benchmark_core_sampling(binary, args.bench_iterations, args.bench_interval_ms)

    print(
        f"[3/5] Running baseline comparison (cse-cli snapshot vs ps aux / top, {args.baseline_runs} runs)...",
        file=sys.stderr,
    )
    baseline = benchmark_baseline_comparison(binary, args.baseline_runs, core_sampling)

    print(
        f"[4/5] Running long-running stability check (~{args.stability_seconds:.0f}s collector + "
        f"{args.stability_snapshots} snapshots)...",
        file=sys.stderr,
    )
    stability = benchmark_stability(
        binary,
        args.stability_seconds,
        args.stability_snapshots,
        est_tick_ms=core_sampling["median_ms"],
    )

    print(
        f"[5/5] Running controlled workload data-correctness verification "
        f"({args.workload_ram_mib} MiB RAM, 1-core CPU, {args.workload_io_mib} MiB I/O)...",
        file=sys.stderr,
    )
    verification = verify_controlled_workload(
        binary,
        args.workload_ram_mib,
        args.workload_io_mib,
        args.workload_gap_secs,
    )

    report = {
        "schema_version": 1,
        "environment": env,
        "startup": startup,
        "core_sampling": core_sampling,
        "baseline_comparison": baseline,
        "stability": stability,
        "data_correctness": verification,
    }

    if args.json_output is not None:
        args.json_output.parent.mkdir(parents=True, exist_ok=True)
        args.json_output.write_text(json.dumps(report, indent=2) + "\n", encoding="utf-8")

    primary_text = (
        json.dumps(report, indent=2) + "\n"
        if args.format == "json"
        else render_markdown(report)
    )

    if args.output is not None:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(primary_text, encoding="utf-8")
    else:
        sys.stdout.write(primary_text)

    if not args.no_strict and not verification["all_passed"]:
        print(
            f"FAIL: {verification['passed_count']}/{verification['total_checks']} "
            "data-correctness assertions passed.",
            file=sys.stderr,
        )
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
