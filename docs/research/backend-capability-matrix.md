# Backend Telemetry Capability Matrix

**Project:** CtrlShiftEsc  
**Verification Date:** 2026-12-25  
**Scope:** Granular per-metric comparison across 10 telemetry & control domains comparing all surveyed reference codebases against CtrlShiftEsc's chosen implementation per OS (macOS, Windows, Linux).  
**Related Documents:** [Backend Survey](./backend-survey.md) · [License Review](./license-review.md) · [ADR-0001: Backend Core Stack](../architecture/decisions/ADR-0001-backend-core-stack.md)

---

## Legend

| Badge | Meaning |
|---|---|
| **Direct** | Production-ready metric provided directly on all target OSes of that tool. |
| **Partial** | Supported with material platform gaps, accuracy bugs, or privilege/overhead caveats (detailed in notes). |
| **Win / macOS / Linux** | Supported only on the named OS(es); absent on others. |
| **App-only** | Implemented inside the tool's CLI/TUI `app` module (not exported by its library API; portable under MIT if noted). |
| **No** | Not implemented. |
| **Unpriv / Elev** | Privilege boundary in CtrlShiftEsc: `Unpriv` = works for standard users without `sudo`/UAC; `Elev` = requires Administrator / `CAP_PERFMON` / root / Polkit (gracefully degrades via `CseMetricAvailability::PermissionDenied`). |

---

## Executive Domain Coverage Overview

| Domain | `sysinfo 0.40.5` | `macmon 0.13.0` | `bottom 0.16.0` | `btop` / `btop4win` | `psutil` / `gopsutil` | `fastfetch` | `System Informer` | `Stats` | `nvtop` | CtrlShiftEsc Target |
|---|---|---|---|---|---|---|---|---|---|---|
| **1. CPU** | Partial | macOS ARM64 | Partial | Partial | Partial | Static/Direct | Win Direct | macOS Direct | No | **Full (3 OSes)** |
| **2. Memory** | Partial | macOS ARM64 | Partial | Partial | Partial | Static + Basic | Win Direct | macOS Direct | No | **Full (3 OSes)** |
| **3. Disk & Storage** | Partial | macOS Basic | Partial | Partial | Direct (basic) | Static + SMART | Win Direct | macOS Direct | No | **Full (3 OSes)** |
| **4. Network** | Direct (NICs) | macOS Basic | Direct (NICs) | Direct (NICs) | Direct + Socks | Static + Wi-Fi | Win Direct | macOS Direct | No | **Full (3 OSes)** |
| **5. GPU** | Partial | macOS ARM64 | Partial | Partial | No | Static + Util | Win Direct | macOS Direct | Linux+macOS | **Full (3 OSes)** |
| **6. Processes** | Partial | App-only | Partial | Partial | Direct | No | Win Direct | macOS Partial | GPU Procs | **Full (3 OSes)** |
| **7. Process Control** | Partial | App-only | Partial | Partial | Direct | No | Win Direct | No | No | **Full (3 OSes)** |
| **8. Startup Apps** | No | No | No | No | No | No | Win Plugin | LoginItem | No | **Full (3 OSes)** |
| **9. Users / Sessions** | No *(static)* | No | No | No | Partial *(utmp)* | Basic | Win Basic | No | No | **Full (3 OSes)** |
| **10. Services** | No | No | No | No | Win-only (`psutil`) | No | Win Direct | No | No | **Full (3 OSes)** |

---

## 1. CPU

### 1.1 Upstream Capability Comparison

| Metric | `sysinfo 0.40.5` | `macmon 0.13.0` | `bottom 0.16.0` | `btop` / `btop4win` | `psutil` / `gopsutil` | `fastfetch` | `System Informer` | `Stats` | `nvtop` |
|---|---|---|---|---|---|---|---|---|---|
| Brand / Vendor / Core Counts | Direct *(Win >64 grp caveat)* | macOS ARM64 *(E/P/S tiers)* | Direct *(via `sysinfo`)* | Direct *(Win Group 0 cap)* | Direct *(`gopsutil` >64 Win)* | Direct *(all 3 + P/E)* | Win *(>64 groups)* | macOS *(E/P/M)* | No |
| Overall & Per-Core Usage % | Direct | macOS ARM64 *(active & scaled)* | Direct *(+ Linux cgroups)* | Direct | Direct | No *(static)* | Win *(cycle-based)* | macOS | No |
| Live CPU Frequency (MHz) | Partial *(Linux live; Win base; macOS static)* | macOS ARM64 *(live per-core/tier)* | No | Partial *(Linux live; Win base)* | Partial *(macOS static max)* | Static base/max | Win *(PDH/% Perf)* | macOS *(IOReport)* | No |
| L1 / L2 / L3 Cache Sizes | No | No | No | No | No | Direct *(all 3 OSes)* | Win | No | No |
| CPU Temperature | Partial *(Linux no D3; Win WMI broken)* | macOS ARM64 *(SMC + IOHID)* | Partial *(Linux D3 guard)* | Partial *(Win needs LHM/WinRing0)* | Linux + macOS (`gopsutil`) | Partial | No *(no driver)* | macOS *(SMC+IOHID)* | No |
| CPU Power (Watts) | No | macOS ARM64 *(CLPC/PMP/SMC)* | No | Linux *(RAPL root)* | No | No | No | macOS *(IOReport)* | No |
| Context Switches / Interrupts / Virtualization | No *(uptime + Unix loadavg)* | `SocInfo::vm` | Loadavg only | Loadavg only | `cpu_stats()` | Virtualization | Win *(full kernel)* | Loadavg / uptime | No |

### 1.2 CtrlShiftEsc Chosen Implementation

| Metric | macOS | Windows | Linux | Privilege |
|---|---|---|---|---|
| **Model / Brand / Topology / P+E Cores** | `sysinfo` + `macmon` `SocInfo` (ARM64 E/P/S tiers) + `sysctl` (`hw.nperflevels`, `hw.perflevelN.*`) + `AppleARMPE` `cluster-type` | `sysinfo` + `windows` `GetLogicalProcessorInformationEx(RelationAll)` (`EfficiencyClass`, >64 CPU processor groups) | `sysinfo` + `/sys/devices/system/cpu/cpufreq/policy*` + `raw-cpuid` (x86) + cgroup v1/v2 quota awareness | Unpriv |
| **Overall & Per-Core Usage %** | ARM64: **`macmon`** (IOReport active & freq-scaled ratios, VM fallback to `host_processor_info`); Intel: `sysinfo` | `NtQuerySystemInformationEx(SystemProcessorPerformanceInformationEx)` across all groups (subtracting `IdleTime`, avoiding `irq`/`dpc` double-count) | `sysinfo` / `/proc/stat` with per-field `max(0, t2 - t1)` clamp (prevents `iowait` regression spikes) and `guest` subtraction | Unpriv |
| **Live CPU Frequency (MHz)** | ARM64: **`macmon`** (live IOReport residency × `pmgr`/`pmgr-child` DVFS); Intel: `sysctl` | Unified PDH query `\Processor Information(_Total)\% Processor Performance` × nominal MHz (matches Win11 Task Manager Turbo speed) | `sysinfo` (`/sys/devices/system/cpu/cpuN/cpufreq/scaling_cur_freq`) | Unpriv |
| **L1 / L2 / L3 Cache Sizes** | `sysctl` (`hw.perflevelN.l1icachesize`/`l1dcachesize`/`l2cachesize`/`l3cachesize` or `hw.l*cachesize`) | `GetLogicalProcessorInformationEx(RelationCache)` (+ `raw-cpuid` on x86) | `/sys/devices/system/cpu/cpu*/cache/index*` deduplicated by `shared_cpu_list` | Unpriv |
| **CPU Temperature** | ARM64: **`macmon`** (SMC + IOHID); Intel: `sysinfo` (SMC) | Graceful `SensorMissing` / best-effort unprivileged only (explicitly **no** WinRing0/LHM driver) | Custom `/sys/class/hwmon` + `/sys/class/thermal` guarded by PCI `is_device_awake()` | Unpriv |
| **CPU Power (Watts)** | ARM64: **`macmon`** (`cpu_power`, `chip_power`, `sys_power` via CLPC/PMP/SMC); Intel: `Unavailable` | `UnsupportedOnPlatform` without kernel driver | `/sys/class/powercap/intel-rapl*` (modulo `max_energy_range_uj`, graceful `PermissionDenied` on modern `0400` kernels) + AMD `hwmon` | Unpriv (macOS) / Elev (Linux RAPL) |
| **Context Switches / Interrupts / Virtualization / Uptime** | `sysinfo::uptime()` + `sysctl` (`kern.hv_support`, `kern.hv_vmm_present`) + `host_statistics` | `NtQuerySystemInformation(SystemPerformanceInformation)` + `SystemTimeOfDayInformation` (hibernate-aware boot) + `raw-cpuid` | `/proc/stat` (`ctxt`, `intr`, `procs_running`) + `/proc/cpuinfo` (`vmx`/`svm`) + `sysinfo::uptime()` | Unpriv |

---

## 2. Memory

### 2.1 Upstream Capability Comparison

| Metric | `sysinfo 0.40.5` | `macmon 0.13.0` | `bottom 0.16.0` | `btop` / `btop4win` | `psutil` / `gopsutil` | `fastfetch` | `System Informer` | `Stats` | `nvtop` |
|---|---|---|---|---|---|---|---|---|---|
| Physical Total / Used / Available | Direct | macOS ARM64 | Direct *(+ cgroups)* | Partial *(Win 1% quant; macOS bug)* | Partial *(macOS omits compressor)* | Basic | Win Direct | macOS *(exact)* | No |
| Cached / Buffers / Standby / Reclaimable | No *(hidden)* | Derivable | Partial *(0 on Win)* | Linux + macOS | Linux + Win | No | Win Direct | macOS Direct | No |
| Committed / Commit Limit / Kernel Pools | No *(Win discarded)* | No | No | No | Partial *(Win commit)* | No | Win Direct | No | No |
| Swap / Pagefile Usage | Partial *(Win broken)* | macOS ARM64 | Direct *(Win PDH fix)* | Direct | Direct | Direct | Win Direct | macOS Direct | No |
| Compressed RAM / ZRAM / Zswap | No | macOS ARM64 | Linux *(zram/zswap)* | Linux *(partial)* | No | No | Win Direct | macOS Direct | No |
| Memory Pressure | No | macOS ARM64 | No | No | No | No | Derived | macOS Direct | No |
| DIMM Hardware Specs (MT/s, Slots, Form Factor) | No | Unified GB | No | No | No | Direct *(all 3 unpriv)* | Win *(SMBIOS)* | No | No |

### 2.2 CtrlShiftEsc Chosen Implementation

| Metric | macOS | Windows | Linux | Privilege |
|---|---|---|---|---|
| **Physical Breakdown (App / Wired / Cached / Available)** | `host_statistics64(HOST_VM_INFO64)` + `macmon` (ARM64): `App = (internal - purgeable) * ps`, `Wired`, `Compressed`, `Cached = (external + purgeable) * ps` | `GlobalMemoryStatusEx` + `K32GetPerformanceInfo` (`SystemCache`) + `NtQuerySystemInformation(SystemMemoryListInformation)` (Standby/Modified/Free) | `procfs::Meminfo` (`MemTotal`, `MemAvailable`, `Buffers`, `Cached`, `SReclaimable`, `Shmem`) + cgroup v1/v2 limits + optional ZFS ARC clamp | Unpriv |
| **Committed / Commit Limit / Kernel Pools** | Derived from VM + swap limits (`Unavailable` for Win-specific Paged/Nonpaged pools) | `K32GetPerformanceInfo` (`CommitTotal`, `CommitLimit`, `KernelPaged`, `KernelNonpaged`, `PageSize`) | `/proc/meminfo` (`Committed_AS`, `CommitLimit`, `Slab`, `SUnreclaim`) | Unpriv |
| **Swap / Pagefile** | `sysinfo` / `macmon` (`sysctl("vm.swapusage")`) | Unified PDH `\Paging File(_Total)\% Usage` + `MEMORYSTATUSEX` (replaces `sysinfo`'s broken commit-minus-RAM formula) | `sysinfo` / `procfs::Meminfo` (`SwapTotal`, `SwapFree`) | Unpriv |
| **Compressed / ZRAM / Zswap** | `macmon` (`ram_compressed`) / `vm_statistics64.compressor_page_count` | PDH `\Process(Memory Compression)\Working Set - Private` / `SystemStoreInformation` | `/sys/block/zram*` + `/proc/meminfo` (`Zswap`, `Zswapped`) | Unpriv |
| **Memory Pressure** | `macmon` / `sysctl`: `kern.memorystatus_level` (`100 - level` %) & `kern.memorystatus_vm_pressure_level` (Normal/Warn/Critical) | Derived commit & available headroom + `QueryMemoryResourceNotification` | `/proc/pressure/memory` (PSI `some`/`full` `avg10`/`avg60` via `procfs`) | Unpriv |
| **Hardware Specs (Speed, Slots, Type)** | `IODeviceTree:/chosen` (`dram-type`/`dram-size`/`dram-vendor`, ARM64); `system_profiler SPMemoryDataType -json` once at startup (Intel) | `smbios-lib 0.9` / `GetSystemFirmwareTable('RSMB', 0)` Type 17 | World-readable `/run/udev/data/+dmi:id` (`E:MEMORY_DEVICE_N_*`, zero root); fallback `smbios-lib` if privileged | Unpriv |

---

## 3. Disk & Storage

### 3.1 Upstream Capability Comparison

| Metric | `sysinfo 0.40.5` | `macmon 0.13.0` | `bottom 0.16.0` | `btop` / `btop4win` | `psutil` / `gopsutil` | `fastfetch` | `System Informer` | `Stats` | `nvtop` |
|---|---|---|---|---|---|---|---|---|---|
| Mounted Volumes / Capacity / FS | Direct | Startup disk | Direct | Direct *(async `statvfs`)* | Direct | Direct | Win Direct | macOS Direct | No |
| Physical Disk Model & Bus (NVMe/SATA/SSD/HDD) | Partial *(kind only, no model)* | No | No | No | No | Direct *(all 3)* | Win Direct | macOS Direct | No |
| Read / Write Throughput (B/s) | Direct *(per volume)* | System total | Direct *(per device)* | Direct *(Win bug)* | Direct | No | Win Direct | macOS Direct | No |
| Active Time % / IOPS / Avg Latency (ms) | No | No | No | Partial *(Win 10× bug)* | Partial *(io_counters)* | No | Win Direct | macOS Partial | No |
| SMART Health / Disk Temp | No | No | No | No | No | Direct *(all 3 unpriv)* | Win Direct | macOS Direct | No |

### 3.2 CtrlShiftEsc Chosen Implementation

| Metric | macOS | Windows | Linux | Privilege |
|---|---|---|---|---|
| **Mounted Volumes & Space** | `sysinfo::Disks` (optionally APFS purgeable-aware `kCFURLVolumeAvailableCapacityForImportantUsageKey`), pipelined off UI thread | `sysinfo::Disks` | `sysinfo::Disks` + async non-blocking `statvfs` guard for hung NFS/SMB/FUSE | Unpriv |
| **Physical Disk Inventory & Type** | `objc2-io-kit` `IOBlockStorageDevice` (`Device Characteristics`: `Product Name`, `Medium Type`; `Protocol Characteristics`: NVMe/USB) | `CM_Get_Device_Interface_ListW` + `CreateFileW(FILE_READ_ATTRIBUTES)` + `IOCTL_STORAGE_QUERY_PROPERTY` (`StorageDeviceProperty`, `SeekPenalty`) | `/sys/block/<dev>/device/model`, `/sys/block/<dev>/queue/rotational`, NVMe/Virtio/USB bus detection | Unpriv |
| **Throughput (B/s), Active Time %, IOPS & Avg Latency (ms)** | `IOBlockStorageDriver` `Statistics` (`Bytes (Read/Write)`, `Operations (Read/Write)`, `Total Time (Read/Write)` ns → exact throughput, IOPS, avg latency) | Unified PDH `\PhysicalDisk(*)\Disk Read/Write Bytes/sec`, `% Disk Time`, `Disk Reads/Writes/sec`, `Avg. Disk sec/Transfer` | `procfs` `/proc/diskstats` (`sectors_*`, `reads/writes_completed`, `time_reading/writing_ms`, `io_time_ms` → exact Active %, IOPS, avg await ms) | Unpriv |
| **SMART / Drive Temperature** | `IOCreatePlugInInterfaceForService` (`NVMeSMART` / `ATASMART`) | `IOCTL_STORAGE_QUERY_PROPERTY` (`StorageDeviceTemperatureProperty`, `NVME_LOG_PAGE_HEALTH_INFO`) | `zbus` `org.freedesktop.UDisks2` (`NVMe.Controller` / `Drive.Ata`) + `/sys/block/<dev>/device/hwmon*/temp1_input` | Unpriv |

---

## 4. Network

### 4.1 Upstream Capability Comparison

| Metric | `sysinfo 0.40.5` | `macmon 0.13.0` | `bottom 0.16.0` | `btop` / `btop4win` | `psutil` / `gopsutil` | `fastfetch` | `System Informer` | `Stats` | `nvtop` |
|---|---|---|---|---|---|---|---|---|---|
| Send / Recv Throughput & 64-bit Counters | Direct *(all 3)* | Aggregate only | Direct *(via `sysinfo`)* | Direct *(Win 32-bit acc bug)* | Direct *(`gopsutil` drops NUcast)* | No | Win Direct | macOS Direct | No |
| IPv4 / IPv6 + CIDR, MAC, MTU | Direct | No | No | Partial | Direct | Direct | Win Direct | macOS Direct | No |
| Link Speed (Tx/Rx bps) & Operational State | Direct | No | No | No | Direct | Direct | Win Direct | macOS Direct | No |
| Adapter Hardware Description / Wi-Fi SSID & Signal | No *(alias only)* | No | No | No | No | Direct | Win Direct | macOS *(TCC Location)* | No |
| Per-Process Open Ports / Active Connections | No | App-only (`fds.rs`) | No | No | Direct *(`gopsutil` uses `lsof`)* | No | Win Direct *(+ svc tags)* | No | No |
| Per-Process Network Throughput (B/s) | No | App-only (`nettop.rs`) | No | No | No | No | Win *(ETW Elev; 24H2 Unpriv)* | macOS (`nettop`) | No |

### 4.2 CtrlShiftEsc Chosen Implementation

| Metric | macOS | Windows | Linux | Privilege |
|---|---|---|---|---|
| **Throughput, Packets, Errors, IPv4/IPv6, MAC, MTU, Link Speed, OperState** | **`sysinfo::Networks`** (64-bit `IFMIB_IFDATA`, monotonic elapsed delta, wrap-clamped) | **`sysinfo::Networks`** (`GetIfEntry2` / `MIB_IF_ROW2`, monotonic elapsed delta, wrap-clamped) | **`sysinfo::Networks`** (supplement wireless link speed via `nl80211`/NetworkManager if `/sys/class/net/*/speed` returns `-1`) | Unpriv |
| **Hardware Adapter Name & Wi-Fi Details** | `SCNetworkInterface` + optional `CoreWLAN` (SSID requires Location TCC on macOS 14+; degrades gracefully) | `GetAdaptersAddresses` (`Description`) + `WlanQueryInterface` | `/sys/class/net/<if>/device` PCI/USB product + `zbus` NetworkManager | Unpriv *(TCC for macOS SSID)* |
| **Per-Process Open Ports / Sockets** | `listeners 0.6` (lazy) + `proc_pidfdinfo(PROC_PIDFDSOCKETINFO)` | `listeners 0.6` / `GetExtendedTcpTable(OWNER_MODULE_ALL)` + `I_QueryTagInformation` | `listeners 0.6` / `netstat2` (lazy, on-demand) | Unpriv *(own procs on macOS/Linux)* |
| **Per-Process Network Throughput (B/s)** | Port `macmon`'s lazy PTY `/usr/bin/nettop -P -L 0 -s 1 -d -x -t external` (started only when Network column visible; `SIGHUP` on exit) | Win11 24H2+: unprivileged `NtQueryInformationProcess(ProcessNetworkIoCounters)` (own procs); optional Admin ETW (`EVENT_TRACE_FLAG_NETWORK_TCPIP`) for all PIDs | `PermissionDenied` / `UnsupportedOnPlatform` without root (Linux has no unprivileged kernel per-PID byte counter; show socket count + graceful `"—"`) | Unpriv (macOS & Win11 24H2 own) / Elev (Win ETW, Linux) |

---

## 5. GPU

### 5.1 Upstream Capability Comparison

| Metric | `sysinfo 0.40.5` | `macmon 0.13.0` | `bottom 0.16.0` | `btop` / `btop4win` | `psutil` / `gopsutil` | `fastfetch` | `System Informer` | `Stats` | `nvtop` |
|---|---|---|---|---|---|---|---|---|---|
| Adapter List / Model / Vendor | Direct *(Linux NVML wakes D3!)* | macOS ARM64 | Direct *(Linux D3 guard)* | Linux+macOS *(Win LHM only)* | No | Direct | Win Direct | macOS Direct | Linux + macOS *(21 vendors)* |
| Dedicated VRAM (Total / Used) | Linux+Win *(macOS `None`)* | N/A *(unified)* | Linux+Win | Linux *(no Intel)* | No | Direct | Win Direct | macOS | Linux + macOS |
| Shared GPU / Apple Unified GPU Memory | No *(Win ignores NonLocal; macOS `None`)* | macOS ARM64 (`Alloc`/`In use`) | No | macOS Partial | No | Direct | Win Direct | macOS Direct | macOS + Linux APU |
| Overall GPU Utilization % | Win+macOS+Linux *(no Linux Intel)* | macOS ARM64 *(active & scaled)* | Direct *(incl. Intel `i915`/`xe`)* | Linux+macOS *(no `xe`)* | No | Partial | Win Direct | macOS Direct | Linux + macOS |
| Per-Engine Utilization (3D / Copy / Video Enc / Dec / Compute) | No *(collapsed)* | ANE + M6 Media power | Internal only | Partial *(NVML enc/dec)* | No | No | Win Direct *(all nodes)* | Renderer / Tiler | Linux *(gfx/comp/enc/dec)* |
| GPU Temp / Power / Core & Mem Clocks | No | macOS ARM64 *(all)* | NVML temp only | Linux+macOS | No | Temp + Freq | Win *(D3DKMT PerfData)* | macOS Direct | Linux + macOS |
| Per-Process GPU Utilization & Memory | Partial *(Win PDH perf+mem bug; macOS root-walk)* | App-only *(targeted `IOAccelerator`)* | Linux NVML+fdinfo; Win NVML | No | No | No | Win Direct *(Perflib V2 + D3DKMT, all PIDs)* | macOS *(AppUsage)* | Linux + macOS *(fdinfo/NVML/KFD/AGX)* |

### 5.2 CtrlShiftEsc Chosen Implementation

| Metric | macOS | Windows | Linux | Privilege |
|---|---|---|---|---|
| **Adapter Discovery & Dedicated/Shared VRAM** | ARM64: **`macmon`** (`gpu_mem_alloc`, `gpu_mem_in_use`) + `IOAccelerator` / Metal `recommendedMaxWorkingSetSize`; Intel: `sysinfo::Gpus` | DXGI `IDXGIFactory6` + `IDXGIAdapter3::QueryVideoMemoryInfo` (`LOCAL` + `NON_LOCAL`) + `D3DKMTQueryAdapterInfo` | `/sys/class/drm/card*` + `nvml-wrapper 0.13` (**D3 guard!**) + AMD sysfs (`mem_info_vram_*`, `mem_info_gtt_*`) + Intel `i915`/`xe` DRM ioctls (`bottom` pattern) | Unpriv *(Intel VRAM `used` fallback to `fdinfo` sum without `CAP_PERFMON`)* |
| **Overall & Per-Engine Utilization %** | ARM64: **`macmon`** (IOReport `gpu_active_ratio`/`gpu_scaled_ratio`) + `IOAccelerator` Renderer/Tiler %; Intel: `sysinfo::Gpus` | Single wildcard PDH / Perflib V2 sweep (`\GPU Engine(*)\Utilization Percentage`) parsing `luid_*` + `engtype_{3D,Copy,VideoDecode,VideoEncode,Compute}` in one pass | `nvml-wrapper` (util + enc/dec) + AMD sysfs `gpu_busy_percent` + Intel `i915` (`drm-engine-*` ns) / `xe` (`drm-cycles-*` GPU ticks) | Unpriv |
| **Temperature / Power / Clocks** | ARM64: **`macmon`** (`gpu_temp_avg`, `gpu_power`, `ane_power`, `gpu_freq_mhz`); Intel: SMC | NVIDIA: `nvml-wrapper`; AMD/Intel: `D3DKMTQueryAdapterInfo(ADAPTERPERFDATA)` where supported, else graceful `Unavailable` | NVIDIA: `nvml-wrapper` (D3-guarded); AMD/Intel: `/sys/class/drm/card*/device/hwmon` (`temp1_input`, `power1_average`, `pp_dpm_sclk` / `xe` sysfs `act_freq` — **never** `xe` PMU) | Unpriv |
| **Per-Process GPU Util & Memory** | Port `macmon`/`Stats` targeted `IOAccelerator` direct-child walk (`IOUserClientCreator` + `AppUsage` `accumulatedGPUTime` with `queue_count` guard; per-proc VRAM = `UnsupportedOnPlatform`) | Same single wildcard PDH / Perflib V2 sweep (`\GPU Engine(*)` + `\GPU Process Memory(*)\{Local,Shared} Usage`) grouped by `pid_(\d+)` — sees **all PIDs incl. PPL** without O(N) counter churn! | `nvml-wrapper` (`max(usedGpuMemory)` across Graphics/Compute/MPS) + gated single-sweep DRM `fdinfo` (`openat`+`fstatat` major-226 prefilter, `(dev, drm-client-id)` dedup, skipped during D3 autosuspend) | Unpriv *(Linux `fdinfo` own-user only without root)* |

---

## 6. Processes

### 6.1 Upstream Capability Comparison

| Metric | `sysinfo 0.40.5` | `macmon 0.13.0` | `bottom 0.16.0` | `btop` / `btop4win` | `psutil` / `gopsutil` | `fastfetch` | `System Informer` | `Stats` | `nvtop` |
|---|---|---|---|---|---|---|---|---|---|
| PID / PPID (Tree) / Start Time / Identity | Partial *(Win unchecked if no handle)* | App-only *(`abstime` + `uuid`)* | Direct | Partial *(no reuse check)* | Direct *(`psutil` monotonic)* | No | Win Direct *(`SeqNum`)* | Partial *(uses `ps`)* | Partial *(bare `pid_t`)* |
| App Grouping ("Apps" vs "Background") | No | App-only (`responsibility_*`) | No | No | No | No | Win Direct | macOS (`responsibility_*`) | No |
| Process CPU % & Time | Direct | App-only | Direct | Partial *(macOS/Win bugs)* | Direct *(Rosetta-safe in `psutil`)* | No | Win *(cycle-accurate)* | macOS | No |
| Process Memory (Task Manager / Activity Monitor Accurate) | Partial *(macOS RSS inflated; Win WS)* | App-only (`ri_phys_footprint`) | Direct *(Linux PSS/Private/Swap)* | Partial | Direct *(`psutil` `memory_footprint`)* | No | Win Direct (`WorkingSetPrivate`) | macOS (`phys_footprint`) | No |
| Per-Process Disk I/O | Direct *(Win counts all I/O)* | App-only (`ri_diskio_*`) | Direct | Direct | Direct *(`gopsutil` macOS rusage)* | No | Win *(RS3+ `DiskCounters` / ETW)* | macOS (`rusage`) | No |
| Thread Count & Thread List | Linux-only (`None` on Win/macOS) | No | Direct *(count)* | Direct *(count)* | Direct *(count + list)* | No | Win Direct | macOS | No |
| Handle / FD Count & Inspector | Count only | App-only (`fds.rs`) | No | No | Direct *(timeout-safe on Win)* | No | Win Direct *(20-thread pool)* | No | No |
| Native App Icon & Metadata (Cmdline/Exe/User) | Metadata only | Metadata only | Metadata only | Metadata only | Metadata only | No | Win Direct *(+ icons)* | macOS | Metadata only |

### 6.2 CtrlShiftEsc Chosen Implementation

| Metric | macOS | Windows | Linux | Privilege |
|---|---|---|---|---|
| **Process List, Tree & Identity `(pid, start_time)`** | `sysinfo` + `proc_pid_rusage(RUSAGE_INFO_V6)` (`ri_proc_start_abstime`, `ri_uuid`) + `kinfo_proc` | `NtQuerySystemInformation(SystemProcessInformation)` + RS3+ `ProcessSequenceNumber` + `CreationTime` | `sysinfo` (`.without_tasks()`) + `/proc/<pid>/stat` (atomic 32 KiB read, `rfind(b')'`, field 22 raw ticks) + `Tgid:` check | Unpriv |
| **App Grouping ("Apps" vs "Background")** | `NSWorkspace.runningApplications` (`ActivationPolicyRegular`) + `responsibility_get_pid_responsible_for_pid` + outer `.app` bundle | `EnumWindows` (visible top-level windows → PIDs) + UWP `GetPackageFullName` | XDG `.desktop` matching + `/proc/<pid>/cgroup` systemd app slice (`app-*.scope`) | Unpriv |
| **Process CPU %** | `sysinfo` / `PROC_PIDTASKINFO` scaled by **`sysctl("hw.tbfrequency")`** (Rosetta 2 safe); optional toggle 0–100% total vs 0–N×100% | Per-process `CycleTime` deltas from `SystemProcessInformation` (summed across active procs to avoid exited-process underflow) | `sysinfo` / `/proc/<pid>/stat` `utime+stime` deltas | Unpriv *(macOS other-user fallback via throttled `/bin/ps`)* |
| **Process Memory (Default Column)** | **`proc_pid_rusage(RUSAGE_INFO_V6).ri_phys_footprint`** (matches Activity Monitor) + RSS/VSZ details | `WorkingSetPrivateSize` from `SystemProcessInformation` (matches Win11 Task Manager) + WorkingSet/Commit | `sysinfo` RSS + optional on-demand `smaps_rollup` PSS/Private/Shared + `VmSwap` | Unpriv *(Linux `smaps_rollup` own-user)* |
| **Per-Process Disk I/O** | `proc_pid_rusage(RUSAGE_INFO_V6).ri_diskio_bytesread/written` | Unprivileged Win10 RS3+ `SYSTEM_PROCESS_INFORMATION_EXTENSION.DiskCounters` (true disk I/O!); fallback `GetProcessIoCounters`; optional Admin ETW | `sysinfo` / `/proc/<pid>/io` (graceful `PermissionDenied` for other users) | Unpriv *(other users Elev on Linux/macOS)* |
| **Thread Count & On-Demand Threads** | `proc_pidinfo(PROC_PIDTASKINFO).pti_threadnum`; lazy `PROC_PIDLISTTHREADS` + `PROC_PIDTHREADINFO` | `SystemProcessInformation.NumberOfThreads` + inline `Threads[]` array (zero extra syscalls!) | `/proc/<pid>/stat` field 20 (`num_threads`, zero extra syscalls!); lazy `/proc/<pid>/task` (`rfind(b')'`) on inspect | Unpriv |
| **Handles / Open FDs** | Lazy count (`PROC_PIDLISTFDS`); inspector via `proc_pidfdinfo` (`macmon/src/app/fds.rs` pattern) | `SystemProcessInformation.HandleCount`; inspector via `ProcessHandleInformation` + **syscall-only timeout worker pool** (named-pipe deadlock guard!) | Lazy `/proc/<pid>/fd` count + `readlink` inspector | Unpriv *(own procs)* / Elev *(other users)* |
| **Native Icons & Static Metadata** | `sysinfo` (`OnlyIfNotSet`) + `file_icon_provider 1.0.3` (outer `.app` + RGBA unpremultiplication inside `autoreleasepool`, keyed by `(pid, start_time)`) | `SystemProcessIdInformation` (unpriv image path for all PIDs) + `ProcessCommandLineInformation` + `file_icon_provider 1.0.3` | `sysinfo` (`OnlyIfNotSet`) + `freedesktop-icons 0.4.0` + bounded `(PathBuf, mtime)` cache | Unpriv |

---

## 7. Process Control

### 7.1 Upstream Capability Comparison

| Action | `sysinfo 0.40.5` | `macmon 0.13.0` | `bottom 0.16.0` | `btop` / `btop4win` | `psutil` / `gopsutil` | `fastfetch` | `System Informer` | `Stats` | `nvtop` |
|---|---|---|---|---|---|---|---|---|---|
| Graceful Terminate / Force Kill | Partial *(Win spawns `taskkill.exe`)* | App-only *(Unix)* | Direct *(Win `TerminateProcess`)* | Direct | Direct *(`gopsutil` Win handle-pinned)* | No | Win Direct | No | No |
| Kill Process Tree | No | No | No | No | Composable (`children()`) | No | Win Direct | No | No |
| Suspend / Resume | Unix only | No | Unix only | Unix only | Direct *(all 3)* | No | Win Direct | No | No |
| Priority / Nice / Efficiency Mode (QoS) | No | No | Read-only | Linux `setpriority` | Direct *(`psutil`)* | No | Win Direct *(+ EcoQoS)* | No | No |
| CPU Affinity | No | No | No | No | Linux+Win (`psutil`) | No | Win Direct | No | No |
| PID-Reuse Safe Signaling | No | No | No | No | `psutil` *(all 3)*; `gopsutil` *(Win only)* | No | Win Direct | No | No |

### 7.2 CtrlShiftEsc Chosen Implementation

All actions accept `(pid, start_time_ns)` across FFI (`cse_process_action`) to prevent stale-UI misdirected signals:

| Action | macOS | Windows | Linux | Privilege |
|---|---|---|---|---|
| **Graceful Terminate / Force Kill** | Verify `p_starttime` immediately prior → `libc::kill(pid, SIGTERM \| SIGKILL)` | `OpenProcess(PROCESS_TERMINATE \| PROCESS_QUERY_LIMITED_INFORMATION)` → verify `CreationTime` **while holding handle** → `WM_CLOSE` (graceful) or `TerminateProcess` (force) | `pidfd_open(pid, 0)` → verify `/proc/<pid>/stat` `starttime` → `pidfd_send_signal(pidfd, SIGTERM \| SIGKILL)` (zero-TOCTOU on Linux 5.1+) | Own procs Unpriv / Other users Elev |
| **Kill Process Tree** | Snapshot PPID graph verified by `parent.start_time <= child.start_time`, terminate bottom-up | Snapshot PPID graph verified by `CreationTime`, terminate bottom-up with handle-pinned check | Snapshot PPID graph verified by `starttime`, signal bottom-up via `pidfd_send_signal` | Own procs Unpriv / Other users Elev |
| **Suspend / Resume** | Verify `p_starttime` → `SIGSTOP` / `SIGCONT` | Handle-pinned `NtSuspendProcess` / `NtResumeProcess` (`ntdll.dll`) | `pidfd_open` + verify → `SIGSTOP` / `SIGCONT` | Own procs Unpriv / Other users Elev |
| **Priority / Nice / Efficiency Mode** | `getpriority`/`setpriority` + `setiopolicy_np` / `task_policy_set` (QoS Eco tier) | `GetPriorityClass`/`SetPriorityClass` + Win11 **Efficiency Mode** (`SetProcessInformation(ProcessPowerThrottling)` `EXECUTION_SPEED`) | `nix` `getpriority`/`setpriority` (nice -20..19) + `ioprio_set` | Lower priority Unpriv / Raise Elev |
| **CPU Affinity** | `CseMetricAvailability::UnsupportedOnPlatform` (XNU exposes no hard core-pinning API; display disabled tooltip) | Handle-pinned `GetProcessAffinityMask` / `SetProcessAffinityMask` (group-aware) | `nix::sched::sched_getaffinity` / `sched_setaffinity` | Own procs Unpriv / Other users Elev |

---

## 8. Startup Apps

### 8.1 Upstream Capability Comparison

| Capability | `sysinfo 0.40.5` | `macmon 0.13.0` | `bottom 0.16.0` | `btop` / `btop4win` | `psutil` / `gopsutil` | `fastfetch` | `System Informer` | `Stats` | `nvtop` |
|---|---|---|---|---|---|---|---|---|---|
| Enumerate Startup Items | No | No | No | No | No | No | Win Plugin (`AgentTools/toolstart.c`) | Self only (`SMAppService`) | No |
| Enable / Disable Non-Destructively | No | No | No | No | No | No | Partial *(missing `StartupApproved`)* | Self only | No |

### 8.2 CtrlShiftEsc Chosen Implementation

| Capability | macOS | Windows | Linux | Privilege |
|---|---|---|---|---|
| **Enumerate Entries** | `plist 1.11` scan of `~/Library/LaunchAgents`, `/Library/LaunchAgents`, `/Library/LaunchDaemons` (`Label`, `ProgramArguments`, `RunAtLoad`, `Disabled`) + Background Task Management (`sfltool dumpbtm` / `/var/db/com.apple.xpc.launchd/disabled.*.plist`) | `windows` Registry `HKCU`/`HKLM` `\Software\Microsoft\Windows\CurrentVersion\Run` & `RunOnce` (+ `WOW6432Node`), `%APPDATA%`/`%ProgramData%` Startup `.lnk` folders, UWP StartupTasks, plus **`Explorer\StartupApproved\{Run,Run32,StartupFolder}`** binary flags | Parse `~/.config/autostart/*.desktop` and `/etc/xdg/autostart/*.desktop` (`Name`, `Exec`, `Icon`, `Hidden`, `X-GNOME-Autostart-enabled`) + enabled `systemd --user` autostart units via `zbus` | Unpriv (read all) |
| **Enable / Disable Toggle** | `launchctl enable` / `launchctl disable` (`gui/<uid>/<label>`) for user agents; privilege prompt for system daemons | Toggle binary enabled/disabled byte in `Explorer\StartupApproved\*` (exact non-destructive Windows 11 Task Manager mechanism!) | Write user override in `~/.config/autostart/<name>.desktop` with `Hidden=true` / `false` (never mutates `/etc/xdg`) | User items Unpriv / Machine-wide Elev |

---

## 9. Users & Active Sessions

### 9.1 Upstream Capability Comparison

| Capability | `sysinfo 0.40.5` | `macmon 0.13.0` | `bottom 0.16.0` | `btop` / `btop4win` | `psutil` / `gopsutil` | `fastfetch` | `System Informer` | `Stats` | `nvtop` |
|---|---|---|---|---|---|---|---|---|---|
| Active Logged-In Sessions (ID, State, Seat/Client) | No *(`Users` lists static accounts only)* | No | No | No | Partial *(`users()` utmp/WTS basic)* | Basic *(login1/utmp)* | Win *(WTS/Token)* | No | No |
| Per-Session CPU / Mem / Disk / Net Rollup | No | No | No | No | No | No | Win *(via process session ID)* | No | No |
| Disconnect / Logoff Session | No | No | No | No | No | No | Win (`WTS*`) | No | No |

### 9.2 CtrlShiftEsc Chosen Implementation

| Capability | macOS | Windows | Linux | Privilege |
|---|---|---|---|---|
| **Active Sessions List** | `libc::getutxent` (`utmpx`, filtering `USER_PROCESS`) + `SCDynamicStoreCopyConsoleUser` (active console user) | `WTSEnumerateSessionsW` + `WTSQuerySessionInformationW` (`WTSUserName`, `WTSDomainName`, `WTSConnectState`, `WTSClientName`) | `zbus` + `zbus_systemd::login1` (`org.freedesktop.login1.Manager`: `ListSessions`, `ListUsers` → session ID, UID, seat, TTY, state, remote host); fallback `utmpx` on non-systemd | Unpriv |
| **Per-Session Resource Rollup** | Group tracked processes by `pbi_ruid`/`pbi_uid` (handles Fast User Switching) and aggregate CPU, `ri_phys_footprint`, Disk, Net | Correlate tracked processes via `ProcessIdToSessionId` (or `SystemProcessInformation.SessionId`) and aggregate CPU, Private WS, Disk, Net | Correlate via `/proc/<pid>/cgroup` (`session-N.scope` / `user-UID.slice`) or process UID and aggregate | Unpriv |
| **Disconnect / Logoff** | `Unavailable` / `UnsupportedOnPlatform` without root (`launchctl bootout gui/<uid>` requires auth) | `WTSDisconnectSession` / `WTSLogoffSession` | `org.freedesktop.login1.Manager` `LockSession` / `TerminateSession` (Polkit interactive auth) | Self Unpriv / Other sessions Elev |

---

## 10. Services

### 10.1 Upstream Capability Comparison

| Capability | `sysinfo 0.40.5` | `macmon 0.13.0` | `bottom 0.16.0` | `btop` / `btop4win` | `psutil` / `gopsutil` | `fastfetch` | `System Informer` | `Stats` | `nvtop` |
|---|---|---|---|---|---|---|---|---|---|
| Enumerate OS Services (Name, PID, State, Startup Type) | No | No | No | No | Win-only (`psutil.win_service_iter`) | No | Win Direct *(SCM + event-driven)* | No | No |
| Start / Stop / Restart / Pause Control | No | No | No | No | No | No | Win Direct | No | No |
| Linux `org.freedesktop.systemd1` D-Bus | No | No | No | No | No | No | No | No | No |

### 10.2 CtrlShiftEsc Chosen Implementation

Note: **None** of the 12 surveyed projects implement Linux `systemd` service management over D-Bus; CtrlShiftEsc closes this ecosystem gap using pure-Rust MIT `zbus` + `zbus_systemd`.

| Capability | macOS | Windows | Linux | Privilege |
|---|---|---|---|---|
| **Enumerate Services** | Combine `plist 1.11` (`LaunchAgents` / `LaunchDaemons`) with runtime status/PID from `launchctl list` / `launchctl print gui/<uid>` & `system` | `OpenSCManagerW(SC_MANAGER_ENUMERATE_SERVICE)` + `EnumServicesStatusExW(SC_ENUM_PROCESS_INFO)` including `SERVICE_USER_SERVICE \| SERVICE_USERSERVICE_INSTANCE` + `QueryServiceConfig2W` (description, delayed auto-start, triggers) + `SubscribeServiceChangeNotifications` + `PhServiceWorkaroundWindowsServiceTypeBug` (`0x30` fix) | `zbus` + `zbus_systemd::systemd1` on system & user buses (`ListUnitsByPatterns(&["*.service"])`, `GetUnitFileState`, `MainPID`, `ActiveState`, `SubState`, `Description`) + live `PropertiesChanged` signal subscription | Unpriv (read all) |
| **Start / Stop / Restart** | `launchctl kickstart -k` / `bootout` / `bootstrap` (user agents unpriv; system daemons escalate via Authorization Services) | `StartServiceW` / `ControlService(STOP \| PAUSE \| CONTINUE)` (elevate on demand via UAC helper when standard user receives `ERROR_ACCESS_DENIED`) | `systemd1` `StartUnit` / `StopUnit` / `RestartUnit` over D-Bus (Polkit automatically presents native OS authentication prompt—zero custom sudo dialog needed) | User units Unpriv / System units Elev |
