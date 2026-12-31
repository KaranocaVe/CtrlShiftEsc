use std::collections::HashMap;
use std::mem::size_of;

use ctrlshiftesc_core::{
    DEFAULT_SLEEP_JUMP_THRESHOLD_NS, GpuEngineSnapshot, GpuSnapshot, MetricValue, SampleContext,
    safe_counter_delta,
};
use nvml_wrapper::Nvml;
use nvml_wrapper::enum_wrappers::device::{Clock, TemperatureSensor};
use windows::Wdk::Graphics::Direct3D::{
    D3DKMT_ADAPTER_PERFDATA, D3DKMT_ADAPTERADDRESS, D3DKMT_CLOSEADAPTER, D3DKMT_NODEMETADATA,
    D3DKMT_OPENADAPTERFROMLUID, D3DKMT_QUERYADAPTERINFO, D3DKMT_QUERYSTATISTICS,
    D3DKMT_QUERYSTATISTICS_ADAPTER, D3DKMT_QUERYSTATISTICS_NODE, D3DKMT_QUERYSTATISTICS_QUERY_NODE,
    D3DKMT_QUERYSTATISTICS_QUERY_SEGMENT, D3DKMT_QUERYSTATISTICS_SEGMENT, D3DKMT_SEGMENTSIZEINFO,
    D3DKMTCloseAdapter, D3DKMTOpenAdapterFromLuid, D3DKMTQueryAdapterInfo, D3DKMTQueryStatistics,
    DXGK_ENGINE_TYPE, DXGK_ENGINE_TYPE_3D, DXGK_ENGINE_TYPE_COPY, DXGK_ENGINE_TYPE_CRYPTO,
    DXGK_ENGINE_TYPE_OVERLAY, DXGK_ENGINE_TYPE_SCENE_ASSEMBLY, DXGK_ENGINE_TYPE_VIDEO_DECODE,
    DXGK_ENGINE_TYPE_VIDEO_ENCODE, DXGK_ENGINE_TYPE_VIDEO_PROCESSING, KMTQAITYPE_ADAPTERADDRESS,
    KMTQAITYPE_ADAPTERPERFDATA, KMTQAITYPE_GETSEGMENTSIZE, KMTQAITYPE_NODEMETADATA,
    KMTQUERYADAPTERINFOTYPE,
};
use windows::Win32::Foundation::{ERROR_SUCCESS, HMODULE, LUID};
use windows::Win32::Graphics::Direct3D::{
    D3D_DRIVER_TYPE_UNKNOWN, D3D_FEATURE_LEVEL, D3D_FEATURE_LEVEL_9_1, D3D_FEATURE_LEVEL_9_2,
    D3D_FEATURE_LEVEL_9_3, D3D_FEATURE_LEVEL_10_0, D3D_FEATURE_LEVEL_10_1, D3D_FEATURE_LEVEL_11_0,
    D3D_FEATURE_LEVEL_11_1, D3D_FEATURE_LEVEL_12_0, D3D_FEATURE_LEVEL_12_1, D3D_FEATURE_LEVEL_12_2,
};
use windows::Win32::Graphics::Direct3D11::{
    D3D11_CREATE_DEVICE_FLAG, D3D11_SDK_VERSION, D3D11CreateDevice,
};
use windows::Win32::Graphics::Direct3D12::{
    D3D12_FEATURE_DATA_FEATURE_LEVELS, D3D12_FEATURE_FEATURE_LEVELS, D3D12CreateDevice,
    ID3D12Device,
};
use windows::Win32::Graphics::Dxgi::{
    CreateDXGIFactory1, IDXGIAdapter, IDXGIAdapter1, IDXGIDevice, IDXGIFactory6,
};
use windows::Win32::System::Registry::{
    HKEY, HKEY_LOCAL_MACHINE, KEY_READ, REG_BINARY, REG_DWORD, REG_QWORD, REG_VALUE_TYPE,
    RegCloseKey, RegOpenKeyExW, RegQueryValueExW,
};
use windows::core::{Interface as _, PCWSTR};

use super::pdh::PdhSample;
use super::win_util::{format_luid, read_hklm_string, to_wide_null, utf16_slice_to_string};

const DISPLAY_CLASS_REG_ROOT: &str =
    r"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";

#[derive(Debug, Clone)]
struct DisplayClassRegEntry {
    driver_desc: String,
    matching_device_id: String,
    driver_version: Option<String>,
    driver_date_iso: Option<String>,
    installed_memory_bytes: Option<u64>,
}

#[derive(Debug, Clone)]
struct CachedWinGpuStatic {
    driver_version: Option<String>,
    driver_date_iso: Option<String>,
    graphics_api: Option<String>,
    pci_bus_id: Option<String>,
    pci_sort_key: (u32, u32, u32),
    dedicated_total_bytes: u64,
    shared_total_bytes: u64,
    hardware_reserved_bytes: Option<u64>,
    node_count: u32,
    segment_count: u32,
    aperture_segments: Vec<bool>,
    node_names: Vec<String>,
}

#[derive(Debug, Clone, Copy)]
struct PrevNodeSample {
    running_time_100ns: i64,
    monotonic_ns: u64,
}

/// Stateful Windows WDDM GPU monitor using `D3DKMTQueryStatistics` + `D3DKMTQueryAdapterInfo`
/// (the exact kernel thunk path used by Windows 11 Task Manager and System Informer), with
/// fixed PDH counters and NVML as supplementary telemetry sources.
pub(super) struct WindowsGpuMonitor {
    static_cache: HashMap<String, CachedWinGpuStatic>,
    prev_nodes: HashMap<(String, u32), PrevNodeSample>,
    reg_entries_cache: Option<Vec<DisplayClassRegEntry>>,
}

impl WindowsGpuMonitor {
    pub(super) fn new() -> Self {
        Self {
            static_cache: HashMap::new(),
            prev_nodes: HashMap::new(),
            reg_entries_cache: None,
        }
    }

    pub(super) fn collect(
        &mut self,
        nvml: Option<&Nvml>,
        pdh: &PdhSample,
        ctx: &SampleContext,
    ) -> Vec<GpuSnapshot> {
        let mut gpus_with_sort: Vec<((u32, u32, u32, u32), GpuSnapshot)> = Vec::new();
        // SAFETY: CreateDXGIFactory1 initializes a DXGI factory COM object.
        let Ok(factory) = (unsafe { CreateDXGIFactory1::<IDXGIFactory6>() }) else {
            return Vec::new();
        };

        struct NvmlTelemetry {
            temp_c: Option<f64>,
            power_w: Option<f64>,
            gfx_mhz: Option<f64>,
            mem_mhz: Option<f64>,
        }
        let mut nvml_by_name: HashMap<String, NvmlTelemetry> = HashMap::new();
        if let Some(nvml) = nvml
            && let Ok(cnt) = nvml.device_count()
        {
            for i in 0..cnt {
                if let Ok(dev) = nvml.device_by_index(i)
                    && let Ok(name) = dev.name()
                {
                    let temp = dev.temperature(TemperatureSensor::Gpu).ok().map(f64::from);
                    let power = dev.power_usage().ok().map(|mw| f64::from(mw) / 1000.0);
                    let gfx = dev.clock_info(Clock::Graphics).ok().map(f64::from);
                    let mem = dev.clock_info(Clock::Memory).ok().map(f64::from);
                    nvml_by_name.insert(
                        name.to_ascii_lowercase(),
                        NvmlTelemetry {
                            temp_c: temp,
                            power_w: power,
                            gfx_mhz: gfx,
                            mem_mhz: mem,
                        },
                    );
                }
            }
        }

        if ctx.gap_detected {
            self.prev_nodes.clear();
        }

        let mut idx = 0_u32;
        loop {
            // SAFETY: EnumAdapters1 returns DXGI_ERROR_NOT_FOUND when done.
            let Ok(adapter1) = (unsafe { factory.EnumAdapters1(idx) }) else {
                break;
            };
            let enum_order = idx;
            idx += 1;

            let Ok(desc) = (unsafe { adapter1.GetDesc1() }) else {
                continue;
            };
            // Skip Microsoft Basic Render Driver (software adapter, DXGI_ADAPTER_FLAG_SOFTWARE = 2).
            if (desc.Flags & 2) != 0 {
                continue;
            }

            let name = utf16_slice_to_string(&desc.Description);
            let vendor = match desc.VendorId {
                0x10DE => "NVIDIA",
                0x1002 | 0x1022 => "AMD",
                0x8086 => "Intel",
                0x5143 => "Qualcomm",
                _ => "Unknown",
            }
            .to_string();

            let luid = desc.AdapterLuid;
            let luid_key = format_luid(luid);

            if !self.static_cache.contains_key(&luid_key) {
                if self.reg_entries_cache.is_none() {
                    self.reg_entries_cache = Some(scan_display_class_registry());
                }
                let reg_list = self.reg_entries_cache.as_deref().unwrap_or(&[]);
                let info = query_static_gpu_info(
                    &adapter1,
                    luid,
                    &name,
                    desc.VendorId,
                    desc.DeviceId,
                    desc.DedicatedVideoMemory as u64,
                    desc.SharedSystemMemory as u64,
                    reg_list,
                );
                self.static_cache.insert(luid_key.clone(), info);
            }
            let Some(meta) = self.static_cache.get(&luid_key).cloned() else {
                continue;
            };

            // 1. Live per-engine utilization via D3DKMTQueryStatistics(NODE), falling back to fixed PDH.
            let mut engines: Vec<GpuEngineSnapshot> = Vec::new();
            let mut eng_3d = MetricValue::unsupported();
            let mut eng_copy = MetricValue::unsupported();
            let mut eng_dec = MetricValue::unsupported();
            let mut eng_enc = MetricValue::unsupported();
            let mut eng_compute = MetricValue::unsupported();
            let mut overall = MetricValue::unsupported();

            if meta.node_count > 0 && ctx.monotonic_ns > 0 {
                let mut any_d3dkmt_sample = false;
                let mut max_util = 0.0_f64;

                for node_id in 0..meta.node_count {
                    let Some(running_100ns) = query_node_running_time_100ns(luid, node_id) else {
                        continue;
                    };
                    let key = (luid_key.clone(), node_id);
                    let pct_opt = if let Some(prev) = self.prev_nodes.get(&key) {
                        let dt_ns = ctx.monotonic_ns.saturating_sub(prev.monotonic_ns);
                        if dt_ns > 0 && dt_ns <= DEFAULT_SLEEP_JUMP_THRESHOLD_NS {
                            let curr_u64 = u64::try_from(running_100ns.max(0)).unwrap_or(0);
                            let prev_u64 =
                                u64::try_from(prev.running_time_100ns.max(0)).unwrap_or(0);
                            safe_counter_delta(prev_u64, curr_u64).map(|d100ns| {
                                let busy_ns = (d100ns as f64) * 100.0;
                                (busy_ns / (dt_ns as f64) * 100.0).clamp(0.0, 100.0)
                            })
                        } else {
                            None
                        }
                    } else {
                        None
                    };
                    self.prev_nodes.insert(
                        key,
                        PrevNodeSample {
                            running_time_100ns: running_100ns,
                            monotonic_ns: ctx.monotonic_ns,
                        },
                    );

                    if let Some(pct) = pct_opt {
                        any_d3dkmt_sample = true;
                        max_util = max_util.max(pct);
                        let ename = meta
                            .node_names
                            .get(node_id as usize)
                            .cloned()
                            .unwrap_or_else(|| format!("Engine {node_id}"));
                        update_named_engine_slots(
                            &ename,
                            pct,
                            &mut eng_3d,
                            &mut eng_copy,
                            &mut eng_dec,
                            &mut eng_enc,
                            &mut eng_compute,
                        );
                        engines.push(GpuEngineSnapshot {
                            name: ename,
                            usage_pct: MetricValue::available(pct),
                        });
                    }
                }

                if any_d3dkmt_sample {
                    overall = MetricValue::available(max_util);
                }
            }

            // Fallback to fixed PDH per-node counters if D3DKMT node stats haven't warmed up yet or failed.
            if !overall.is_available()
                && let Some(eng_map) = pdh.gpu_engines_by_luid.get(&luid_key)
                && !eng_map.is_empty()
            {
                let mut max_util = 0.0_f64;
                let mut sorted: Vec<(&String, &f64)> = eng_map.iter().collect();
                sorted.sort_by(|a, b| a.0.cmp(b.0));
                for (ename, &u) in sorted {
                    let clamped = u.clamp(0.0, 100.0);
                    max_util = max_util.max(clamped);
                    update_named_engine_slots(
                        ename,
                        clamped,
                        &mut eng_3d,
                        &mut eng_copy,
                        &mut eng_dec,
                        &mut eng_enc,
                        &mut eng_compute,
                    );
                    engines.push(GpuEngineSnapshot {
                        name: ename.clone(),
                        usage_pct: MetricValue::available(clamped),
                    });
                }
                overall = MetricValue::available(max_util);
            }

            // 2. System-wide Dedicated & Shared GPU Memory used.
            // Prefer PDH `\GPU Adapter Memory` (exact VidMm system totals), fall back to D3DKMT segments.
            let (local_used, shared_used) = if let Some(&(pdh_ded, pdh_shr)) =
                pdh.gpu_adapter_mem_by_luid.get(&luid_key)
            {
                (
                    if meta.dedicated_total_bytes > 0 {
                        MetricValue::available(pdh_ded.min(meta.dedicated_total_bytes))
                    } else {
                        MetricValue::not_applicable()
                    },
                    if meta.shared_total_bytes > 0 {
                        MetricValue::available(pdh_shr.min(meta.shared_total_bytes))
                    } else {
                        MetricValue::unsupported()
                    },
                )
            } else if meta.segment_count > 0 {
                let (seg_ded, seg_shr, ok) =
                    query_adapter_segment_usage(luid, meta.segment_count, &meta.aperture_segments);
                if ok {
                    (
                        if meta.dedicated_total_bytes > 0 {
                            MetricValue::available(seg_ded.min(meta.dedicated_total_bytes))
                        } else {
                            MetricValue::not_applicable()
                        },
                        if meta.shared_total_bytes > 0 {
                            MetricValue::available(seg_shr.min(meta.shared_total_bytes))
                        } else {
                            MetricValue::unsupported()
                        },
                    )
                } else {
                    (
                        MetricValue::temporarily_unavailable(),
                        MetricValue::temporarily_unavailable(),
                    )
                }
            } else {
                (MetricValue::unsupported(), MetricValue::unsupported())
            };

            // 3. Cross-vendor temperature & clocks via WDDM D3DKMT_ADAPTER_PERFDATA, supplemented by NVML.
            let d3dkmt_perf = query_adapter_perf_data(luid);
            let nv = nvml_by_name.get(&name.to_ascii_lowercase());

            let temp_c = d3dkmt_perf
                .and_then(|p| p.temp_c)
                .or_else(|| nv.and_then(|v| v.temp_c));
            let mem_clk_mhz = nv
                .and_then(|v| v.mem_mhz)
                .or_else(|| d3dkmt_perf.and_then(|p| p.mem_clock_mhz));

            let is_unified = meta.dedicated_total_bytes == 0;
            let sort_key = (
                meta.pci_sort_key.0,
                meta.pci_sort_key.1,
                meta.pci_sort_key.2,
                enum_order,
            );

            gpus_with_sort.push((
                sort_key,
                GpuSnapshot {
                    id: luid_key,
                    name,
                    vendor,
                    driver_version: meta
                        .driver_version
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    driver_date: meta
                        .driver_date_iso
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    graphics_api: meta
                        .graphics_api
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    pci_bus_id: meta
                        .pci_bus_id
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    core_count: MetricValue::unsupported(),
                    is_unified_memory: is_unified,
                    is_sleeping_d3: false,
                    utilization_pct: overall,
                    scaled_utilization_pct: MetricValue::unsupported(),
                    engine_3d_pct: eng_3d,
                    engine_copy_pct: eng_copy,
                    engine_video_decode_pct: eng_dec,
                    engine_video_encode_pct: eng_enc,
                    engine_compute_pct: eng_compute,
                    engines,
                    dedicated_memory_total_bytes: if meta.dedicated_total_bytes > 0 {
                        MetricValue::available(meta.dedicated_total_bytes)
                    } else {
                        MetricValue::not_applicable()
                    },
                    dedicated_memory_used_bytes: local_used,
                    shared_memory_total_bytes: if meta.shared_total_bytes > 0 {
                        MetricValue::available(meta.shared_total_bytes)
                    } else {
                        MetricValue::unsupported()
                    },
                    shared_memory_used_bytes: shared_used,
                    hardware_reserved_memory_bytes: meta
                        .hardware_reserved_bytes
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    temperature_celsius: temp_c
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    power_watts: nv
                        .and_then(|v| v.power_w)
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    core_clock_mhz: nv
                        .and_then(|v| v.gfx_mhz)
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                    memory_clock_mhz: mem_clk_mhz
                        .map_or_else(MetricValue::unsupported, MetricValue::available),
                },
            ));
        }

        // Order GPUs by Physical Location (PCI bus, device, function), matching Win11 Task Manager.
        gpus_with_sort.sort_by_key(|(k, _)| *k);
        gpus_with_sort.into_iter().map(|(_, g)| g).collect()
    }
}

fn update_named_engine_slots(
    ename: &str,
    pct: f64,
    eng_3d: &mut MetricValue<f64>,
    eng_copy: &mut MetricValue<f64>,
    eng_dec: &mut MetricValue<f64>,
    eng_enc: &mut MetricValue<f64>,
    eng_compute: &mut MetricValue<f64>,
) {
    let lower = ename.to_ascii_lowercase();
    let max_into = |slot: &mut MetricValue<f64>, v: f64| {
        if slot.is_available() {
            slot.value = slot.value.max(v);
        } else {
            *slot = MetricValue::available(v);
        }
    };
    if lower == "3d" || lower.ends_with(" 3d") {
        max_into(eng_3d, pct);
    } else if lower == "copy" || lower.starts_with("copy ") {
        max_into(eng_copy, pct);
    } else if lower.contains("decode") {
        max_into(eng_dec, pct);
    } else if lower.contains("encode") {
        max_into(eng_enc, pct);
    } else if lower.contains("compute") || lower == "cuda" {
        max_into(eng_compute, pct);
    }
}

struct AdapterHandleGuard(u32);

impl AdapterHandleGuard {
    fn open(luid: LUID) -> Option<Self> {
        let mut req = D3DKMT_OPENADAPTERFROMLUID {
            AdapterLuid: luid,
            hAdapter: 0,
        };
        // SAFETY: D3DKMTOpenAdapterFromLuid opens a user-mode adapter handle for `luid`.
        let status = unsafe { D3DKMTOpenAdapterFromLuid(&raw mut req) };
        if status.0 >= 0 && req.hAdapter != 0 {
            Some(Self(req.hAdapter))
        } else {
            None
        }
    }

    fn query_info<T>(&self, info_type: KMTQUERYADAPTERINFOTYPE, out: &mut T) -> bool {
        let Ok(size) = u32::try_from(size_of::<T>()) else {
            return false;
        };
        let mut req = D3DKMT_QUERYADAPTERINFO {
            hAdapter: self.0,
            Type: info_type,
            pPrivateDriverData: (out as *mut T).cast(),
            PrivateDriverDataSize: size,
        };
        // SAFETY: `out` is a valid writable `T` buffer of `size` bytes.
        let status = unsafe { D3DKMTQueryAdapterInfo(&raw mut req) };
        status.0 >= 0
    }
}

impl Drop for AdapterHandleGuard {
    fn drop(&mut self) {
        let close = D3DKMT_CLOSEADAPTER { hAdapter: self.0 };
        // SAFETY: closes the adapter handle opened by D3DKMTOpenAdapterFromLuid.
        unsafe {
            let _ = D3DKMTCloseAdapter(&raw const close);
        }
    }
}

#[allow(clippy::too_many_arguments)]
fn query_static_gpu_info(
    adapter1: &IDXGIAdapter1,
    luid: LUID,
    name: &str,
    vendor_id: u32,
    device_id: u32,
    dxgi_dedicated: u64,
    dxgi_shared: u64,
    reg_entries: &[DisplayClassRegEntry],
) -> CachedWinGpuStatic {
    // 1. UMD driver version via DXGI CheckInterfaceSupport.
    let dxgi_driver_ver = match unsafe { adapter1.CheckInterfaceSupport(&IDXGIDevice::IID) } {
        Ok(raw_ver) if raw_ver != 0 => {
            let v = raw_ver as u64;
            Some(format!(
                "{}.{}.{}.{}",
                (v >> 48) & 0xFFFF,
                (v >> 32) & 0xFFFF,
                (v >> 16) & 0xFFFF,
                v & 0xFFFF
            ))
        }
        _ => None,
    };

    // 2. Match Display Class registry entry for DriverDate, fallback DriverVersion, and InstalledMemory.
    let reg_match = find_matching_reg_entry(reg_entries, vendor_id, device_id, name);
    let driver_version =
        dxgi_driver_ver.or_else(|| reg_match.and_then(|e| e.driver_version.clone()));
    let driver_date_iso = reg_match.and_then(|e| e.driver_date_iso.clone());
    let installed_mem = reg_match.and_then(|e| e.installed_memory_bytes);

    // 3. DirectX Version & Hardware Feature Level (e.g. "12 (FL 12.1)").
    let graphics_api = query_directx_version_and_fl(adapter1);

    // 4. WDDM D3DKMT static queries: Physical Location, Segment Sizes, Node Count & Metadata.
    let mut pci_bus_id = None;
    let mut pci_sort_key = (u32::MAX, u32::MAX, u32::MAX);
    let mut dedicated_total_bytes = dxgi_dedicated;
    let mut shared_total_bytes = dxgi_shared;
    let mut node_count = 0_u32;
    let mut segment_count = 0_u32;
    let mut aperture_segments = Vec::new();
    let mut node_names = Vec::new();

    if let Some(guard) = AdapterHandleGuard::open(luid) {
        let mut addr = D3DKMT_ADAPTERADDRESS::default();
        if guard.query_info(KMTQAITYPE_ADAPTERADDRESS, &mut addr) {
            pci_bus_id = Some(format!(
                "PCI bus {}, device {}, function {}",
                addr.BusNumber, addr.DeviceNumber, addr.FunctionNumber
            ));
            pci_sort_key = (addr.BusNumber, addr.DeviceNumber, addr.FunctionNumber);
        }

        let mut seg_size = D3DKMT_SEGMENTSIZEINFO::default();
        if guard.query_info(KMTQAITYPE_GETSEGMENTSIZE, &mut seg_size) {
            if seg_size.DedicatedVideoMemorySize > 0 {
                dedicated_total_bytes = seg_size.DedicatedVideoMemorySize;
            }
            if seg_size.SharedSystemMemorySize > 0 {
                shared_total_bytes = seg_size.SharedSystemMemorySize;
            }
        }

        // Adapter node & segment counts.
        let mut qs = D3DKMT_QUERYSTATISTICS {
            Type: D3DKMT_QUERYSTATISTICS_ADAPTER,
            AdapterLuid: luid,
            ..D3DKMT_QUERYSTATISTICS::default()
        };
        // SAFETY: D3DKMTQueryStatistics fills QueryResult.AdapterInformation for `luid`.
        if unsafe { D3DKMTQueryStatistics(&raw mut qs as *const _) }.0 >= 0 {
            let adp = unsafe { qs.QueryResult.AdapterInformation };
            node_count = adp.NodeCount.min(128);
            segment_count = adp.NbSegments.min(128);
        }

        // Classify each memory segment as aperture (shared system RAM) vs local VRAM.
        aperture_segments.reserve(segment_count as usize);
        for seg_id in 0..segment_count {
            let mut sqs = D3DKMT_QUERYSTATISTICS {
                Type: D3DKMT_QUERYSTATISTICS_SEGMENT,
                AdapterLuid: luid,
                ..D3DKMT_QUERYSTATISTICS::default()
            };
            sqs.Anonymous.QuerySegment = D3DKMT_QUERYSTATISTICS_QUERY_SEGMENT { SegmentId: seg_id };
            let is_aperture = if unsafe { D3DKMTQueryStatistics(&raw mut sqs as *const _) }.0 >= 0 {
                let seg = unsafe { sqs.QueryResult.SegmentInformation };
                seg.Aperture != 0
            } else {
                false
            };
            aperture_segments.push(is_aperture);
        }

        // Query each node's engine type and friendly name, disambiguating duplicates like Task Manager.
        let mut name_counts: HashMap<String, u32> = HashMap::new();
        node_names.reserve(node_count as usize);
        for node_id in 0..node_count {
            let mut meta = D3DKMT_NODEMETADATA {
                NodeOrdinalAndAdapterIndex: node_id,
                ..D3DKMT_NODEMETADATA::default()
            };
            let base_name = if guard.query_info(KMTQAITYPE_NODEMETADATA, &mut meta) {
                // Copy fields out of packed DXGK_NODEMETADATA before taking references.
                let engine_type = meta.NodeData.EngineType;
                let friendly_buf = meta.NodeData.FriendlyName;
                let friendly = utf16_slice_to_string(&friendly_buf);
                map_dxgk_engine_name(engine_type, &friendly, node_id)
            } else {
                format!("Engine {node_id}")
            };

            let entry = name_counts.entry(base_name.clone()).or_insert(0);
            let final_name = if *entry == 0 {
                base_name
            } else {
                format!("{base_name} {}", *entry)
            };
            *entry += 1;
            node_names.push(final_name);
        }
    }

    // Hardware reserved memory = installed physical GPU memory - OS-visible dedicated memory.
    let hardware_reserved_bytes = installed_mem.and_then(|installed| {
        let visible = if dedicated_total_bytes > 0 {
            dedicated_total_bytes
        } else {
            shared_total_bytes
        };
        if visible > 0 && installed > visible {
            let diff = installed - visible;
            // Guard against bogus registry blobs (e.g., 32-bit overflow).
            (diff < installed && diff <= 32 * 1024 * 1024 * 1024).then_some(diff)
        } else {
            None
        }
    });

    CachedWinGpuStatic {
        driver_version,
        driver_date_iso,
        graphics_api,
        pci_bus_id,
        pci_sort_key,
        dedicated_total_bytes,
        shared_total_bytes,
        hardware_reserved_bytes,
        node_count,
        segment_count,
        aperture_segments,
        node_names,
    }
}

fn map_dxgk_engine_name(engine_type: DXGK_ENGINE_TYPE, friendly: &str, node_id: u32) -> String {
    match engine_type {
        t if t == DXGK_ENGINE_TYPE_3D => "3D".to_string(),
        t if t == DXGK_ENGINE_TYPE_VIDEO_DECODE => "Video Decode".to_string(),
        t if t == DXGK_ENGINE_TYPE_VIDEO_ENCODE => "Video Encode".to_string(),
        t if t == DXGK_ENGINE_TYPE_VIDEO_PROCESSING => "Video Processing".to_string(),
        t if t == DXGK_ENGINE_TYPE_SCENE_ASSEMBLY => "Scene Assembly".to_string(),
        t if t == DXGK_ENGINE_TYPE_COPY => "Copy".to_string(),
        t if t == DXGK_ENGINE_TYPE_OVERLAY => "Legacy Overlay".to_string(),
        t if t == DXGK_ENGINE_TYPE_CRYPTO => "Security".to_string(),
        _ => {
            if !friendly.is_empty() {
                friendly.to_string()
            } else {
                format!("Engine {node_id}")
            }
        }
    }
}

fn query_node_running_time_100ns(luid: LUID, node_id: u32) -> Option<i64> {
    let mut qs = D3DKMT_QUERYSTATISTICS {
        Type: D3DKMT_QUERYSTATISTICS_NODE,
        AdapterLuid: luid,
        ..D3DKMT_QUERYSTATISTICS::default()
    };
    qs.Anonymous.QueryNode = D3DKMT_QUERYSTATISTICS_QUERY_NODE { NodeId: node_id };
    // SAFETY: D3DKMTQueryStatistics populates QueryResult.NodeInformation.
    if unsafe { D3DKMTQueryStatistics(&raw mut qs as *const _) }.0 >= 0 {
        let rt = unsafe { qs.QueryResult.NodeInformation.GlobalInformation.RunningTime };
        Some(rt)
    } else {
        None
    }
}

fn query_adapter_segment_usage(
    luid: LUID,
    segment_count: u32,
    aperture_segments: &[bool],
) -> (u64, u64, bool) {
    let mut dedicated = 0_u64;
    let mut shared = 0_u64;
    let mut any_ok = false;

    for seg_id in 0..segment_count {
        let mut qs = D3DKMT_QUERYSTATISTICS {
            Type: D3DKMT_QUERYSTATISTICS_SEGMENT,
            AdapterLuid: luid,
            ..D3DKMT_QUERYSTATISTICS::default()
        };
        qs.Anonymous.QuerySegment = D3DKMT_QUERYSTATISTICS_QUERY_SEGMENT { SegmentId: seg_id };
        // SAFETY: D3DKMTQueryStatistics populates QueryResult.SegmentInformation.
        if unsafe { D3DKMTQueryStatistics(&raw mut qs as *const _) }.0 >= 0 {
            any_ok = true;
            let seg = unsafe { qs.QueryResult.SegmentInformation };
            let used = seg.BytesCommitted;
            let is_aperture = aperture_segments
                .get(seg_id as usize)
                .copied()
                .unwrap_or(seg.Aperture != 0);
            if is_aperture {
                shared = shared.saturating_add(used);
            } else {
                dedicated = dedicated.saturating_add(used);
            }
        }
    }

    (dedicated, shared, any_ok)
}

#[derive(Debug, Clone, Copy)]
struct D3dkmtPerfSample {
    temp_c: Option<f64>,
    mem_clock_mhz: Option<f64>,
}

fn query_adapter_perf_data(luid: LUID) -> Option<D3dkmtPerfSample> {
    let guard = AdapterHandleGuard::open(luid)?;
    let mut perf = D3DKMT_ADAPTER_PERFDATA::default();
    if !guard.query_info(KMTQAITYPE_ADAPTERPERFDATA, &mut perf) {
        return None;
    }
    // WDDM reports Temperature in deci-Celsius (tenths of a degree C); guard against 0 / sentinel.
    let temp_c = (perf.Temperature > 0 && perf.Temperature < 1500)
        .then_some(f64::from(perf.Temperature) / 10.0);
    let mem_clock_mhz =
        (perf.MemoryFrequency > 0).then_some((perf.MemoryFrequency as f64) / 1_000_000.0);
    Some(D3dkmtPerfSample {
        temp_c,
        mem_clock_mhz,
    })
}

fn query_directx_version_and_fl(adapter1: &IDXGIAdapter1) -> Option<String> {
    const D3D12_LEVELS: [D3D_FEATURE_LEVEL; 5] = [
        D3D_FEATURE_LEVEL_12_2,
        D3D_FEATURE_LEVEL_12_1,
        D3D_FEATURE_LEVEL_12_0,
        D3D_FEATURE_LEVEL_11_1,
        D3D_FEATURE_LEVEL_11_0,
    ];

    // 1. Try Direct3D 12 device creation & query highest supported Hardware Feature Level.
    let mut d3d12_dev: Option<ID3D12Device> = None;
    // SAFETY: D3D12CreateDevice creates a lightweight temporary device on `adapter1` and drops it immediately.
    if unsafe { D3D12CreateDevice(adapter1, D3D_FEATURE_LEVEL_11_0, &raw mut d3d12_dev) }.is_ok()
        && let Some(dev) = d3d12_dev
    {
        let mut fl_data = D3D12_FEATURE_DATA_FEATURE_LEVELS {
            NumFeatureLevels: D3D12_LEVELS.len() as u32,
            pFeatureLevelsRequested: D3D12_LEVELS.as_ptr(),
            MaxSupportedFeatureLevel: D3D_FEATURE_LEVEL_11_0,
        };
        let fl = if unsafe {
            dev.CheckFeatureSupport(
                D3D12_FEATURE_FEATURE_LEVELS,
                (&raw mut fl_data).cast(),
                size_of::<D3D12_FEATURE_DATA_FEATURE_LEVELS>() as u32,
            )
        }
        .is_ok()
        {
            fl_data.MaxSupportedFeatureLevel
        } else {
            D3D_FEATURE_LEVEL_11_0
        };
        return Some(format!("12 (FL {})", format_feature_level(fl)));
    }

    // 2. Fallback to Direct3D 11 for older WDDM adapters.
    const D3D11_LEVELS: [D3D_FEATURE_LEVEL; 9] = [
        D3D_FEATURE_LEVEL_12_1,
        D3D_FEATURE_LEVEL_12_0,
        D3D_FEATURE_LEVEL_11_1,
        D3D_FEATURE_LEVEL_11_0,
        D3D_FEATURE_LEVEL_10_1,
        D3D_FEATURE_LEVEL_10_0,
        D3D_FEATURE_LEVEL_9_3,
        D3D_FEATURE_LEVEL_9_2,
        D3D_FEATURE_LEVEL_9_1,
    ];
    if let Ok(base_adapter) = adapter1.cast::<IDXGIAdapter>() {
        let mut achieved = D3D_FEATURE_LEVEL_11_0;
        let mut dev11 = None;
        if unsafe {
            D3D11CreateDevice(
                &base_adapter,
                D3D_DRIVER_TYPE_UNKNOWN,
                HMODULE::default(),
                D3D11_CREATE_DEVICE_FLAG(0),
                Some(&D3D11_LEVELS),
                D3D11_SDK_VERSION,
                Some(&raw mut dev11),
                Some(&raw mut achieved),
                None,
            )
        }
        .is_ok()
        {
            let major = match achieved {
                l if l == D3D_FEATURE_LEVEL_12_1
                    || l == D3D_FEATURE_LEVEL_12_0
                    || l == D3D_FEATURE_LEVEL_11_1
                    || l == D3D_FEATURE_LEVEL_11_0 =>
                {
                    "11"
                }
                l if l == D3D_FEATURE_LEVEL_10_1 || l == D3D_FEATURE_LEVEL_10_0 => "10",
                _ => "9",
            };
            return Some(format!("{major} (FL {})", format_feature_level(achieved)));
        }
    }

    None
}

fn format_feature_level(fl: D3D_FEATURE_LEVEL) -> &'static str {
    match fl {
        l if l == D3D_FEATURE_LEVEL_12_2 => "12.2",
        l if l == D3D_FEATURE_LEVEL_12_1 => "12.1",
        l if l == D3D_FEATURE_LEVEL_12_0 => "12.0",
        l if l == D3D_FEATURE_LEVEL_11_1 => "11.1",
        l if l == D3D_FEATURE_LEVEL_11_0 => "11.0",
        l if l == D3D_FEATURE_LEVEL_10_1 => "10.1",
        l if l == D3D_FEATURE_LEVEL_10_0 => "10.0",
        l if l == D3D_FEATURE_LEVEL_9_3 => "9.3",
        l if l == D3D_FEATURE_LEVEL_9_2 => "9.2",
        l if l == D3D_FEATURE_LEVEL_9_1 => "9.1",
        _ => "11.0",
    }
}

fn scan_display_class_registry() -> Vec<DisplayClassRegEntry> {
    let mut entries = Vec::new();
    for i in 0..32_u32 {
        let subkey = format!(r"{DISPLAY_CLASS_REG_ROOT}\{i:04}");
        let Some(driver_desc) = read_hklm_string(&subkey, "DriverDesc") else {
            continue;
        };
        let matching_device_id = read_hklm_string(&subkey, "MatchingDeviceId").unwrap_or_default();
        let driver_version = read_hklm_string(&subkey, "DriverVersion");
        let driver_date_iso = read_hklm_string(&subkey, "DriverDate")
            .and_then(|raw| normalize_driver_date_to_iso(&raw));
        let installed_memory_bytes =
            read_hklm_u64_or_binary(&subkey, "HardwareInformation.qwMemorySize")
                .or_else(|| read_hklm_u64_or_binary(&subkey, "HardwareInformation.MemorySize"));

        entries.push(DisplayClassRegEntry {
            driver_desc,
            matching_device_id,
            driver_version,
            driver_date_iso,
            installed_memory_bytes,
        });
    }
    entries
}

fn find_matching_reg_entry<'a>(
    entries: &'a [DisplayClassRegEntry],
    vendor_id: u32,
    device_id: u32,
    adapter_name: &str,
) -> Option<&'a DisplayClassRegEntry> {
    let ven_dev = format!("ven_{vendor_id:04x}&dev_{device_id:04x}");
    if let Some(found) = entries
        .iter()
        .find(|e| e.matching_device_id.to_ascii_lowercase().contains(&ven_dev))
    {
        return Some(found);
    }
    let name_lower = adapter_name.to_ascii_lowercase();
    entries
        .iter()
        .find(|e| e.driver_desc.to_ascii_lowercase() == name_lower)
        .or_else(|| {
            entries.iter().find(|e| {
                let d = e.driver_desc.to_ascii_lowercase();
                !d.is_empty() && (name_lower.contains(&d) || d.contains(&name_lower))
            })
        })
}

/// Converts Windows INF `DriverDate` (`"MM-DD-YYYY"` or `"M/D/YYYY"`) into ISO `"YYYY-MM-DD"`.
fn normalize_driver_date_to_iso(raw: &str) -> Option<String> {
    let parts: Vec<&str> = raw.trim().split(['-', '/']).collect();
    if parts.len() != 3 {
        return None;
    }
    let p0 = parts[0].parse::<u32>().ok()?;
    let p1 = parts[1].parse::<u32>().ok()?;
    let p2 = parts[2].parse::<u32>().ok()?;
    let (y, m, d) = if p0 >= 1990 {
        (p0, p1, p2)
    } else if p2 >= 1990 {
        (p2, p0, p1)
    } else {
        return None;
    };
    if (1..=12).contains(&m) && (1..=31).contains(&d) {
        Some(format!("{y:04}-{m:02}-{d:02}"))
    } else {
        None
    }
}

fn read_hklm_u64_or_binary(subkey: &str, value_name: &str) -> Option<u64> {
    let subkey_w = to_wide_null(subkey);
    let val_w = to_wide_null(value_name);
    let mut hkey = HKEY::default();
    if unsafe {
        RegOpenKeyExW(
            HKEY_LOCAL_MACHINE,
            PCWSTR(subkey_w.as_ptr()),
            None,
            KEY_READ,
            &raw mut hkey,
        )
    } != ERROR_SUCCESS
    {
        return None;
    }

    let mut reg_type = REG_VALUE_TYPE(0);
    let mut buf = [0_u8; 8];
    let mut len = 8_u32;
    let rc = unsafe {
        RegQueryValueExW(
            hkey,
            PCWSTR(val_w.as_ptr()),
            None,
            Some(&raw mut reg_type),
            Some(buf.as_mut_ptr()),
            Some(&raw mut len),
        )
    };
    unsafe {
        let _ = RegCloseKey(hkey);
    }
    if rc != ERROR_SUCCESS {
        return None;
    }
    let val = match (reg_type, len) {
        (t, 8) if t == REG_QWORD || t == REG_BINARY => u64::from_le_bytes(buf),
        (t, 4) if t == REG_DWORD || t == REG_BINARY => {
            u64::from(u32::from_le_bytes([buf[0], buf[1], buf[2], buf[3]]))
        }
        _ => return None,
    };
    (val > 0 && val != u64::MAX && val != u64::from(u32::MAX)).then_some(val)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn maps_named_engine_slots_including_high_priority_3d_and_copy_variants() {
        let mut e3d = MetricValue::unsupported();
        let mut ecopy = MetricValue::unsupported();
        let mut edec = MetricValue::unsupported();
        let mut eenc = MetricValue::unsupported();
        let mut ecomp = MetricValue::unsupported();

        update_named_engine_slots(
            "3D", 15.0, &mut e3d, &mut ecopy, &mut edec, &mut eenc, &mut ecomp,
        );
        update_named_engine_slots(
            "High Priority 3D",
            42.5,
            &mut e3d,
            &mut ecopy,
            &mut edec,
            &mut eenc,
            &mut ecomp,
        );
        update_named_engine_slots(
            "Copy 1", 12.0, &mut e3d, &mut ecopy, &mut edec, &mut eenc, &mut ecomp,
        );
        update_named_engine_slots(
            "Video Decode",
            22.0,
            &mut e3d,
            &mut ecopy,
            &mut edec,
            &mut eenc,
            &mut ecomp,
        );
        update_named_engine_slots(
            "Video Encode",
            8.0,
            &mut e3d,
            &mut ecopy,
            &mut edec,
            &mut eenc,
            &mut ecomp,
        );
        update_named_engine_slots(
            "CUDA", 60.0, &mut e3d, &mut ecopy, &mut edec, &mut eenc, &mut ecomp,
        );

        assert_eq!(e3d.copied_value(), Some(42.5));
        assert_eq!(ecopy.copied_value(), Some(12.0));
        assert_eq!(edec.copied_value(), Some(22.0));
        assert_eq!(eenc.copied_value(), Some(8.0));
        assert_eq!(ecomp.copied_value(), Some(60.0));
    }

    #[test]
    fn normalizes_windows_driver_dates_and_matches_registry_entries() {
        assert_eq!(
            normalize_driver_date_to_iso("12-31-2026").as_deref(),
            Some("2026-12-31")
        );
        assert_eq!(
            normalize_driver_date_to_iso("3/5/2025").as_deref(),
            Some("2025-03-05")
        );
        assert_eq!(
            normalize_driver_date_to_iso("2026-01-09").as_deref(),
            Some("2026-01-09")
        );
        assert_eq!(normalize_driver_date_to_iso("13-01-2025"), None);
        assert_eq!(normalize_driver_date_to_iso("01-01-1985"), None);
        assert_eq!(normalize_driver_date_to_iso("invalid"), None);

        let entries = vec![DisplayClassRegEntry {
            driver_desc: "NVIDIA GeForce RTX 4090".to_string(),
            driver_version: Some("32.0.15.6000".to_string()),
            driver_date_iso: Some("2026-01-10".to_string()),
            matching_device_id: "pci\\ven_10de&dev_2684".to_string(),
            installed_memory_bytes: Some(24 * 1024 * 1024 * 1024),
        }];
        let matched = find_matching_reg_entry(&entries, 0x10DE, 0x2684, "Other Name");
        assert!(matched.is_some());
        assert_eq!(
            matched.and_then(|m| m.driver_version.as_deref()),
            Some("32.0.15.6000")
        );
    }
}
