use std::collections::{HashMap, HashSet};
use std::time::{Duration, Instant};

use ctrlshiftesc_core::DiskType;
use mach2::kern_return::KERN_SUCCESS;
use objc2_core_foundation::{
    CFDictionary, CFGetTypeID, CFNumber, CFRetained, CFString, CFType, ConcreteType,
    kCFAllocatorDefault,
};
use objc2_io_kit::{
    IOIteratorNext, IOObjectRelease, IORegistryEntryCreateCFProperty,
    IORegistryEntryGetParentEntry, IORegistryEntryGetRegistryEntryID, IOServiceGetMatchingServices,
    IOServiceMatching, io_iterator_t, io_registry_entry_t, kIOMainPortDefault, kIOServicePlane,
};

const PARENT_DEVICE_CACHE_TTL: Duration = Duration::from_secs(60);

#[derive(Debug, Clone, Copy, Default)]
pub(super) struct IoDiskCounters {
    pub(super) read_bytes: u64,
    pub(super) write_bytes: u64,
    pub(super) read_ops: u64,
    pub(super) write_ops: u64,
    pub(super) read_time_ns: u64,
    pub(super) write_time_ns: u64,
}

#[derive(Debug, Clone)]
pub(super) struct RawBlockDriverStats {
    pub(super) id: String,
    pub(super) model: String,
    pub(super) disk_type: DiskType,
    pub(super) counters: IoDiskCounters,
}

#[derive(Debug, Clone)]
pub(super) struct CachedBlockParent {
    model: String,
    disk_type: DiskType,
    cached_at: Instant,
}

/// Queries IOKit `IOBlockStorageDriver` instances for real physical disk I/O bytes, IOPS, and latency.
/// Static parent metadata (`model`, `disk_type`) is cached per IOKit registry entry ID with a 60s TTL
/// and unseen devices are pruned on every call.
pub(super) fn query_iokit_block_storage_drivers(
    parent_cache: &mut HashMap<u64, CachedBlockParent>,
) -> Vec<RawBlockDriverStats> {
    let mut results = Vec::new();
    let Some(matching) =
        // SAFETY: static C string literal passed to IOServiceMatching.
        (unsafe { IOServiceMatching(c"IOBlockStorageDriver".as_ptr()) })
    else {
        return results;
    };

    let matching_dict = CFRetained::<CFDictionary>::from(&matching);
    let mut iter: io_iterator_t = 0;

    // SAFETY: IOServiceGetMatchingServices consumes one reference to `matching_dict` on macOS;
    // objc2-io-kit's safe wrapper handles retain/consumption conventions.
    let kr = unsafe {
        IOServiceGetMatchingServices(kIOMainPortDefault, Some(matching_dict), &raw mut iter)
    };
    if kr != KERN_SUCCESS || iter == 0 {
        return results;
    }

    let stats_key = CFString::from_static_str("Statistics");
    let k_bytes_read = CFString::from_static_str("Bytes (Read)");
    let k_bytes_written = CFString::from_static_str("Bytes (Write)");
    let k_ops_read = CFString::from_static_str("Operations (Read)");
    let k_ops_written = CFString::from_static_str("Operations (Write)");
    let k_time_read = CFString::from_static_str("Total Time (Read)");
    let k_time_written = CFString::from_static_str("Total Time (Write)");

    let mut seen_ids = HashSet::new();
    let mut idx: usize = 0;
    loop {
        let entry: io_registry_entry_t = IOIteratorNext(iter);
        if entry == 0 {
            break;
        }

        let stats_opt = unsafe {
            IORegistryEntryCreateCFProperty(entry, Some(&stats_key), kCFAllocatorDefault, 0)
        };
        if let Some(stats_prop) = stats_opt
            && let Ok(dict) = stats_prop.downcast::<CFDictionary>()
        {
            let counters = IoDiskCounters {
                read_bytes: cf_dict_u64(&dict, &k_bytes_read).unwrap_or(0),
                write_bytes: cf_dict_u64(&dict, &k_bytes_written).unwrap_or(0),
                read_ops: cf_dict_u64(&dict, &k_ops_read).unwrap_or(0),
                write_ops: cf_dict_u64(&dict, &k_ops_written).unwrap_or(0),
                read_time_ns: cf_dict_u64(&dict, &k_time_read).unwrap_or(0),
                write_time_ns: cf_dict_u64(&dict, &k_time_written).unwrap_or(0),
            };

            let mut entry_id: u64 = 0;
            // SAFETY: `entry_id` points to a valid mutable u64 for IOKit to populate.
            let has_id = unsafe { IORegistryEntryGetRegistryEntryID(entry, &raw mut entry_id) }
                == KERN_SUCCESS;

            let (id, model, disk_type) = if has_id {
                seen_ids.insert(entry_id);
                let cached = parent_cache
                    .get(&entry_id)
                    .filter(|c| c.cached_at.elapsed() < PARENT_DEVICE_CACHE_TTL);
                let (m, dt) = if let Some(c) = cached {
                    (c.model.clone(), c.disk_type)
                } else {
                    let (m, dt) = inspect_parent_block_device(entry);
                    parent_cache.insert(
                        entry_id,
                        CachedBlockParent {
                            model: m.clone(),
                            disk_type: dt,
                            cached_at: Instant::now(),
                        },
                    );
                    (m, dt)
                };
                (format!("iokit-block-{entry_id}"), m, dt)
            } else {
                let (m, dt) = inspect_parent_block_device(entry);
                (format!("iokit-block-{idx}"), m, dt)
            };

            results.push(RawBlockDriverStats {
                id,
                model,
                disk_type,
                counters,
            });
            idx += 1;
        }

        IOObjectRelease(entry);
    }

    IOObjectRelease(iter);
    parent_cache.retain(|id, _| seen_ids.contains(id));
    results
}

fn inspect_parent_block_device(driver_entry: io_registry_entry_t) -> (String, DiskType) {
    let mut parent: io_registry_entry_t = 0;
    // SAFETY: query parent in kIOServicePlane.
    let kr = unsafe {
        IORegistryEntryGetParentEntry(
            driver_entry,
            kIOServicePlane.as_ptr().cast_mut().cast(),
            &raw mut parent,
        )
    };
    if kr != KERN_SUCCESS || parent == 0 {
        return ("Apple SSD".to_string(), DiskType::NvmeSsd);
    }

    let mut model = String::new();
    let mut disk_type = DiskType::Ssd;

    let dev_chars_key = CFString::from_static_str("Device Characteristics");
    if let Some(prop) = unsafe {
        IORegistryEntryCreateCFProperty(parent, Some(&dev_chars_key), kCFAllocatorDefault, 0)
    } && let Ok(dict) = prop.downcast::<CFDictionary>()
    {
        if let Some(prod) = cf_dict_string(&dict, &CFString::from_static_str("Product Name")) {
            model = prod.trim().to_string();
        }
        if let Some(medium) = cf_dict_string(&dict, &CFString::from_static_str("Medium Type")) {
            if medium.eq_ignore_ascii_case("Rotational") {
                disk_type = DiskType::Hdd;
            } else if medium.eq_ignore_ascii_case("Solid State") {
                disk_type = DiskType::Ssd;
            }
        }
    }

    let proto_key = CFString::from_static_str("Protocol Characteristics");
    if let Some(prop) =
        unsafe { IORegistryEntryCreateCFProperty(parent, Some(&proto_key), kCFAllocatorDefault, 0) }
        && let Ok(dict) = prop.downcast::<CFDictionary>()
        && let Some(interconnect) =
            cf_dict_string(&dict, &CFString::from_static_str("Physical Interconnect"))
    {
        let lower = interconnect.to_ascii_lowercase();
        if lower.contains("nvme") || lower.contains("apple fabric") || lower.contains("pci") {
            disk_type = DiskType::NvmeSsd;
        } else if lower.contains("usb") {
            disk_type = DiskType::Removable;
        }
    }

    IOObjectRelease(parent);

    if model.is_empty() {
        model = "Apple Storage".to_string();
    } else if model.eq_ignore_ascii_case("Disk Image") {
        disk_type = DiskType::Virtual;
    }
    (model, disk_type)
}

fn cf_dict_u64(dict: &CFDictionary, key: &CFString) -> Option<u64> {
    let key_ptr: *const std::ffi::c_void = std::ptr::from_ref(key).cast();
    // SAFETY: CFDictionary::value returns a borrowed CFType pointer or null.
    let val_ptr = unsafe { dict.value(key_ptr) };
    if val_ptr.is_null() {
        return None;
    }
    // SAFETY: val_ptr is a valid non-null borrowed CFType from `dict`; verify its runtime CFTypeID
    // before casting to CFNumber so unexpected IOKit property types cannot cause UB.
    let cf_val = unsafe { &*val_ptr.cast::<CFType>() };
    if CFGetTypeID(Some(cf_val)) != CFNumber::type_id() {
        return None;
    }
    let num = unsafe { &*val_ptr.cast::<CFNumber>() };
    num.as_i64().and_then(|v| u64::try_from(v).ok())
}

fn cf_dict_string(dict: &CFDictionary, key: &CFString) -> Option<String> {
    let key_ptr: *const std::ffi::c_void = std::ptr::from_ref(key).cast();
    // SAFETY: CFDictionary::value returns a borrowed CFType pointer or null.
    let val_ptr = unsafe { dict.value(key_ptr) };
    if val_ptr.is_null() {
        return None;
    }
    // SAFETY: val_ptr is a valid non-null borrowed CFType from `dict`; verify its runtime CFTypeID
    // before casting to CFString so unexpected IOKit property types cannot cause UB.
    let cf_val = unsafe { &*val_ptr.cast::<CFType>() };
    if CFGetTypeID(Some(cf_val)) != CFString::type_id() {
        return None;
    }
    let cf_str = unsafe { &*val_ptr.cast::<CFString>() };
    Some(cf_str.to_string())
}
