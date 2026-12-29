use std::collections::HashMap;
use std::mem::size_of;
use std::net::{Ipv4Addr, Ipv6Addr};

use ctrlshiftesc_core::{
    DiskType, GpuEngineSnapshot, GpuSnapshot, MetricValue, NetworkInterfaceType, NetworkOperState,
};
use nvml_wrapper::Nvml;
use nvml_wrapper::enum_wrappers::device::{Clock, TemperatureSensor};
use windows::Win32::Foundation::{CloseHandle, ERROR_BUFFER_OVERFLOW, ERROR_SUCCESS, FILETIME};
use windows::Win32::Graphics::Dxgi::{
    CreateDXGIFactory1, DXGI_MEMORY_SEGMENT_GROUP_LOCAL, DXGI_MEMORY_SEGMENT_GROUP_NON_LOCAL,
    DXGI_QUERY_VIDEO_MEMORY_INFO, IDXGIAdapter3, IDXGIDevice, IDXGIFactory6,
};
use windows::Win32::NetworkManagement::IpHelper::{
    GAA_FLAG_INCLUDE_PREFIX, GetAdaptersAddresses, IF_TYPE_ETHERNET_CSMACD, IF_TYPE_IEEE80211,
    IF_TYPE_PROP_VIRTUAL, IF_TYPE_SOFTWARE_LOOPBACK, IF_TYPE_TUNNEL, IF_TYPE_WWANPP,
    IF_TYPE_WWANPP2, IP_ADAPTER_ADDRESSES_LH,
};
use windows::Win32::NetworkManagement::Ndis::{
    IfOperStatusDormant, IfOperStatusDown, IfOperStatusLowerLayerDown, IfOperStatusUp,
};
use windows::Win32::Networking::WinSock::{
    AF_INET, AF_INET6, AF_UNSPEC, SOCKADDR_IN, SOCKADDR_IN6,
};
use windows::Win32::Storage::FileSystem::{
    BusTypeFileBackedVirtual, BusTypeNvme, BusTypeVirtual, CreateFileW, FILE_FLAGS_AND_ATTRIBUTES,
    FILE_SHARE_READ, FILE_SHARE_WRITE, OPEN_EXISTING, STORAGE_BUS_TYPE,
};
use windows::Win32::System::IO::DeviceIoControl;
use windows::Win32::System::Ioctl::{
    DEVICE_SEEK_PENALTY_DESCRIPTOR, DISK_GEOMETRY_EX, GET_LENGTH_INFORMATION,
    IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, IOCTL_DISK_GET_LENGTH_INFO, IOCTL_STORAGE_QUERY_PROPERTY,
    PropertyStandardQuery, STORAGE_DEVICE_DESCRIPTOR, STORAGE_PROPERTY_QUERY,
    StorageDeviceProperty, StorageDeviceSeekPenaltyProperty,
};
use windows::Win32::System::ProcessStatus::{K32GetPerformanceInfo, PERFORMANCE_INFORMATION};
use windows::Win32::System::SystemInformation::{
    GetLogicalProcessorInformationEx, GetSystemFirmwareTable, RSMB, RelationAll,
    SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX,
};
use windows::Win32::System::Threading::{
    GetSystemTimes, IsProcessorFeaturePresent, PF_VIRT_FIRMWARE_ENABLED,
};
use windows::core::{Interface as _, PCWSTR};

use crate::common::classify_interface_type;

use super::pdh::PdhSample;
use super::win_util::{
    format_luid, pwstr_to_string, read_cstr_at_offset, read_hklm_string, to_wide_null,
    utf16_slice_to_string,
};

#[derive(Debug, Clone)]
pub(super) struct PhysicalDriveHardwareInfo {
    pub(super) model: Option<String>,
    pub(super) disk_type: DiskType,
    pub(super) is_removable: bool,
    pub(super) capacity_bytes: Option<u64>,
}

#[derive(Debug, Clone, Default)]
pub(super) struct SmbiosMemoryInfo {
    pub(super) speed_mts: Option<u32>,
    pub(super) slots_used: Option<u32>,
    pub(super) slots_total: Option<u32>,
    pub(super) form_factor: Option<String>,
}

impl SmbiosMemoryInfo {
    pub(super) fn has_any(&self) -> bool {
        self.speed_mts.is_some()
            || self.slots_used.is_some()
            || self.slots_total.is_some()
            || self.form_factor.is_some()
    }
}

#[derive(Debug, Clone, Copy, Default)]
pub(super) struct CpuTopologyInfo {
    pub(super) sockets: u32,
    pub(super) physical_cores: u32,
    pub(super) l1_bytes: u64,
    pub(super) l2_bytes: u64,
    pub(super) l3_bytes: u64,
}

pub(super) struct WinAdapterInfo {
    pub(super) friendly_name: String,
    pub(super) description: String,
    pub(super) interface_type: NetworkInterfaceType,
    pub(super) oper_state: NetworkOperState,
    pub(super) mac_address: String,
    pub(super) ipv4_addresses: Vec<String>,
    pub(super) ipv6_addresses: Vec<String>,
    pub(super) mtu: u64,
    pub(super) link_speed_rx_bps: MetricValue<u64>,
    pub(super) link_speed_tx_bps: MetricValue<u64>,
}

pub(super) fn query_system_times() -> Option<(u64, u64, u64)> {
    let mut idle = FILETIME::default();
    let mut kernel = FILETIME::default();
    let mut user = FILETIME::default();
    unsafe {
        GetSystemTimes(
            Some(&raw mut idle),
            Some(&raw mut kernel),
            Some(&raw mut user),
        )
    }
    .ok()?;
    let to_u64 = |ft: FILETIME| (u64::from(ft.dwHighDateTime) << 32) | u64::from(ft.dwLowDateTime);
    Some((to_u64(idle), to_u64(kernel), to_u64(user)))
}

pub(super) fn query_performance_info() -> Option<PERFORMANCE_INFORMATION> {
    let mut pi = PERFORMANCE_INFORMATION {
        cb: u32::try_from(size_of::<PERFORMANCE_INFORMATION>()).ok()?,
        ..PERFORMANCE_INFORMATION::default()
    };
    // SAFETY: K32GetPerformanceInfo populates PERFORMANCE_INFORMATION of size `cb`.
    if !unsafe { K32GetPerformanceInfo(&raw mut pi, pi.cb) }.as_bool() {
        return None;
    }
    Some(pi)
}

pub(super) fn query_cpu_topology() -> CpuTopologyInfo {
    let mut info = CpuTopologyInfo::default();
    let mut buf_len = 0_u32;
    // SAFETY: first call with null buffer queries required byte length.
    let _ = unsafe { GetLogicalProcessorInformationEx(RelationAll, None, &raw mut buf_len) };
    if buf_len == 0 {
        return info;
    }

    let mut buf = vec![0_u8; buf_len as usize];
    // SAFETY: `buf` has length `buf_len` bytes.
    if unsafe {
        GetLogicalProcessorInformationEx(
            RelationAll,
            Some(
                buf.as_mut_ptr()
                    .cast::<SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX>(),
            ),
            &raw mut buf_len,
        )
    }
    .is_err()
    {
        return info;
    }

    let mut offset = 0_usize;
    let total_len = buf_len as usize;
    while offset + 8 <= total_len {
        let rec_size = u32::from_ne_bytes([
            buf[offset + 4],
            buf[offset + 5],
            buf[offset + 6],
            buf[offset + 7],
        ]) as usize;
        if rec_size < 8 || offset.saturating_add(rec_size) > total_len {
            break;
        }
        if offset + size_of::<SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX>() <= total_len {
            // SAFETY: bounds verified against `total_len`; `read_unaligned` handles arbitrary alignment.
            let rec = unsafe {
                buf.as_ptr()
                    .add(offset)
                    .cast::<SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX>()
                    .read_unaligned()
            };
            match rec.Relationship.0 {
                0 => info.physical_cores = info.physical_cores.saturating_add(1),
                2 => {
                    let cache = unsafe { rec.Anonymous.Cache };
                    match cache.Level {
                        1 => {
                            info.l1_bytes = info.l1_bytes.saturating_add(u64::from(cache.CacheSize))
                        }
                        2 => {
                            info.l2_bytes = info.l2_bytes.saturating_add(u64::from(cache.CacheSize))
                        }
                        3 => {
                            info.l3_bytes = info.l3_bytes.saturating_add(u64::from(cache.CacheSize))
                        }
                        _ => {}
                    }
                }
                3 => info.sockets = info.sockets.saturating_add(1),
                _ => {}
            }
        }
        offset = offset.saturating_add(rec_size);
    }

    info
}

pub(super) fn query_smbios_memory_info() -> SmbiosMemoryInfo {
    let size = unsafe { GetSystemFirmwareTable(RSMB, 0, None) } as usize;
    if size <= 8 || size > 4 * 1024 * 1024 {
        return SmbiosMemoryInfo::default();
    }
    let mut buf = vec![0_u8; size];
    let written = unsafe { GetSystemFirmwareTable(RSMB, 0, Some(&mut buf)) } as usize;
    if written <= 8 {
        return SmbiosMemoryInfo::default();
    }
    // RawSMBIOSData header: 8 bytes (Used20CallingMethod, Major, Minor, DmiRevision, Length: u32).
    let table_len = u32::from_le_bytes([buf[4], buf[5], buf[6], buf[7]]) as usize;
    let end = (8 + table_len).min(written);
    let data = &buf[8..end];

    let mut slots_total = 0_u32;
    let mut slots_used = 0_u32;
    let mut speed_mts: Option<u32> = None;
    let mut form_factor: Option<String> = None;

    let mut pos = 0_usize;
    while pos + 4 <= data.len() {
        let rec_type = data[pos];
        let rec_len = usize::from(data[pos + 1]);
        if rec_len < 4 || pos + rec_len > data.len() {
            break;
        }
        let rec = &data[pos..pos + rec_len];

        if rec_type == 16 && rec_len >= 15 {
            let num_devs = u16::from_le_bytes([rec[13], rec[14]]);
            slots_total = slots_total.saturating_add(u32::from(num_devs));
        } else if rec_type == 17 && rec_len >= 21 {
            let size_word = u16::from_le_bytes([rec[12], rec[13]]);
            let installed = size_word != 0 && size_word != 0xFFFF;
            if installed {
                slots_used = slots_used.saturating_add(1);
                if form_factor.is_none() && rec_len > 14 {
                    form_factor = match rec[14] {
                        0x09 => Some("DIMM".to_string()),
                        0x0D => Some("SODIMM".to_string()),
                        0x0B => Some("RIMM".to_string()),
                        0x0F => Some("Row of chips".to_string()),
                        _ => None,
                    };
                }
                let cfg_speed = if rec_len >= 34 {
                    u16::from_le_bytes([rec[32], rec[33]])
                } else {
                    0
                };
                let max_speed = if rec_len >= 23 {
                    u16::from_le_bytes([rec[21], rec[22]])
                } else {
                    0
                };
                let picked = if cfg_speed > 0 && cfg_speed != 0xFFFF {
                    u32::from(cfg_speed)
                } else if max_speed > 0 && max_speed != 0xFFFF {
                    u32::from(max_speed)
                } else {
                    0
                };
                if picked > 0 && speed_mts.is_none() {
                    speed_mts = Some(picked);
                }
            }
        } else if rec_type == 127 {
            break;
        }

        // Skip unformatted string-set terminated by double NUL.
        let mut next = pos + rec_len;
        while next + 1 < data.len() {
            if data[next] == 0 && data[next + 1] == 0 {
                next += 2;
                break;
            }
            next += 1;
        }
        if next <= pos {
            break;
        }
        pos = next;
    }

    if detect_windows_vm() && slots_total >= 16 {
        return SmbiosMemoryInfo::default();
    }

    SmbiosMemoryInfo {
        speed_mts,
        slots_used: (slots_used > 0).then_some(slots_used),
        slots_total: (slots_total > 0).then_some(slots_total.max(slots_used)),
        form_factor,
    }
}

pub(super) fn query_physical_drive_hardware(drive_num: u32) -> PhysicalDriveHardwareInfo {
    let path = to_wide_null(&format!(r"\\.\PhysicalDrive{drive_num}"));
    // SAFETY: dwDesiredAccess = 0 queries device metadata without requiring admin rights.
    let Ok(handle) = (unsafe {
        CreateFileW(
            PCWSTR(path.as_ptr()),
            0,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            None,
            OPEN_EXISTING,
            FILE_FLAGS_AND_ATTRIBUTES(0),
            None,
        )
    }) else {
        return PhysicalDriveHardwareInfo {
            model: None,
            disk_type: DiskType::Unknown,
            is_removable: false,
            capacity_bytes: None,
        };
    };

    let mut model = None;
    let mut bus_type = STORAGE_BUS_TYPE(0);
    let mut is_removable = false;

    let dev_query = STORAGE_PROPERTY_QUERY {
        PropertyId: StorageDeviceProperty,
        QueryType: PropertyStandardQuery,
        AdditionalParameters: [0],
    };
    let mut dev_buf = vec![0_u8; 4096];
    let mut bytes_returned = 0_u32;
    // SAFETY: passes valid STORAGE_PROPERTY_QUERY input and 4096-byte output buffer.
    if unsafe {
        DeviceIoControl(
            handle,
            IOCTL_STORAGE_QUERY_PROPERTY,
            Some((&raw const dev_query).cast()),
            u32::try_from(size_of::<STORAGE_PROPERTY_QUERY>()).unwrap_or(0),
            Some(dev_buf.as_mut_ptr().cast()),
            u32::try_from(dev_buf.len()).unwrap_or(0),
            Some(&raw mut bytes_returned),
            None,
        )
    }
    .is_ok()
        && (bytes_returned as usize) >= size_of::<STORAGE_DEVICE_DESCRIPTOR>()
    {
        let valid_len = (bytes_returned as usize).min(dev_buf.len());
        let valid_slice = &dev_buf[..valid_len];
        // SAFETY: valid_len >= size_of::<STORAGE_DEVICE_DESCRIPTOR>().
        let desc = unsafe {
            valid_slice
                .as_ptr()
                .cast::<STORAGE_DEVICE_DESCRIPTOR>()
                .read_unaligned()
        };
        bus_type = desc.BusType;
        is_removable = desc.RemovableMedia != 0;

        let vendor = read_cstr_at_offset(valid_slice, desc.VendorIdOffset);
        let product = read_cstr_at_offset(valid_slice, desc.ProductIdOffset);
        model = match (vendor, product) {
            (Some(v), Some(p)) => {
                if p.to_ascii_lowercase().starts_with(&v.to_ascii_lowercase()) {
                    Some(p)
                } else {
                    Some(format!("{v} {p}"))
                }
            }
            (None, Some(p)) => Some(p),
            (Some(v), None) => Some(v),
            (None, None) => None,
        };
    }

    let seek_query = STORAGE_PROPERTY_QUERY {
        PropertyId: StorageDeviceSeekPenaltyProperty,
        QueryType: PropertyStandardQuery,
        AdditionalParameters: [0],
    };
    let mut seek_desc = DEVICE_SEEK_PENALTY_DESCRIPTOR::default();
    let mut seek_returned = 0_u32;
    let incurs_seek_penalty = if unsafe {
        DeviceIoControl(
            handle,
            IOCTL_STORAGE_QUERY_PROPERTY,
            Some((&raw const seek_query).cast()),
            u32::try_from(size_of::<STORAGE_PROPERTY_QUERY>()).unwrap_or(0),
            Some((&raw mut seek_desc).cast()),
            u32::try_from(size_of::<DEVICE_SEEK_PENALTY_DESCRIPTOR>()).unwrap_or(0),
            Some(&raw mut seek_returned),
            None,
        )
    }
    .is_ok()
        && (seek_returned as usize) >= size_of::<DEVICE_SEEK_PENALTY_DESCRIPTOR>()
    {
        Some(seek_desc.IncursSeekPenalty != 0)
    } else {
        None
    };

    let mut len_info = GET_LENGTH_INFORMATION::default();
    let mut len_returned = 0_u32;
    let capacity_bytes = if unsafe {
        DeviceIoControl(
            handle,
            IOCTL_DISK_GET_LENGTH_INFO,
            None,
            0,
            Some((&raw mut len_info).cast()),
            u32::try_from(size_of::<GET_LENGTH_INFORMATION>()).unwrap_or(0),
            Some(&raw mut len_returned),
            None,
        )
    }
    .is_ok()
        && len_info.Length > 0
    {
        Some(len_info.Length as u64)
    } else {
        // Fallback: IOCTL_DISK_GET_DRIVE_GEOMETRY_EX uses FILE_ANY_ACCESS and works with access=0.
        let mut geom_ex = DISK_GEOMETRY_EX::default();
        let mut geom_returned = 0_u32;
        if unsafe {
            DeviceIoControl(
                handle,
                IOCTL_DISK_GET_DRIVE_GEOMETRY_EX,
                None,
                0,
                Some((&raw mut geom_ex).cast()),
                u32::try_from(size_of::<DISK_GEOMETRY_EX>()).unwrap_or(0),
                Some(&raw mut geom_returned),
                None,
            )
        }
        .is_ok()
            && geom_ex.DiskSize > 0
        {
            Some(geom_ex.DiskSize as u64)
        } else {
            None
        }
    };

    // SAFETY: closes handle opened by CreateFileW.
    unsafe {
        let _ = CloseHandle(handle);
    }

    let disk_type = if bus_type == BusTypeNvme {
        DiskType::NvmeSsd
    } else if bus_type == BusTypeVirtual || bus_type == BusTypeFileBackedVirtual {
        DiskType::Virtual
    } else if is_removable {
        DiskType::Removable
    } else {
        match incurs_seek_penalty {
            Some(false) => DiskType::Ssd,
            Some(true) => DiskType::Hdd,
            None => DiskType::Unknown,
        }
    };

    PhysicalDriveHardwareInfo {
        model,
        disk_type,
        is_removable,
        capacity_bytes,
    }
}

pub(super) fn query_windows_adapter_addresses() -> Vec<WinAdapterInfo> {
    let mut buf_len = 16_384_u32;
    let mut buf: Vec<u64>;

    let mut attempt = 0_u8;
    loop {
        let words = (buf_len as usize).div_ceil(size_of::<u64>());
        buf = vec![0_u64; words];
        buf_len = u32::try_from(buf.len().saturating_mul(size_of::<u64>())).unwrap_or(u32::MAX);

        // SAFETY: `buf` is 8-byte aligned with capacity `buf_len` bytes.
        let rc = unsafe {
            GetAdaptersAddresses(
                u32::from(AF_UNSPEC.0),
                GAA_FLAG_INCLUDE_PREFIX,
                None,
                Some(buf.as_mut_ptr().cast::<IP_ADAPTER_ADDRESSES_LH>()),
                &raw mut buf_len,
            )
        };

        if rc == ERROR_SUCCESS.0 {
            break;
        }
        if rc == ERROR_BUFFER_OVERFLOW.0 && attempt < 4 && buf_len > 0 {
            attempt += 1;
            continue;
        }
        return Vec::new();
    }

    let mut out = Vec::new();
    let mut cur = buf.as_ptr().cast::<IP_ADAPTER_ADDRESSES_LH>();

    while !cur.is_null() {
        // SAFETY: `cur` walks the valid linked list populated by GetAdaptersAddresses inside `buf`.
        let adapter = unsafe { &*cur };
        let friendly_name = unsafe { pwstr_to_string(adapter.FriendlyName) };
        let description = unsafe { pwstr_to_string(adapter.Description) };

        let interface_type = match adapter.IfType {
            IF_TYPE_ETHERNET_CSMACD | 62 | 69 | 117 => NetworkInterfaceType::Ethernet,
            IF_TYPE_IEEE80211 => NetworkInterfaceType::Wifi,
            IF_TYPE_SOFTWARE_LOOPBACK => NetworkInterfaceType::Loopback,
            IF_TYPE_TUNNEL | IF_TYPE_PROP_VIRTUAL => NetworkInterfaceType::Virtual,
            IF_TYPE_WWANPP | IF_TYPE_WWANPP2 => NetworkInterfaceType::Cellular,
            _ => {
                let by_name = classify_interface_type(&friendly_name);
                if by_name != NetworkInterfaceType::Unknown {
                    by_name
                } else {
                    classify_interface_type(&description)
                }
            }
        };

        let oper_state = match adapter.OperStatus {
            s if s == IfOperStatusUp => NetworkOperState::Up,
            s if s == IfOperStatusDown => NetworkOperState::Down,
            s if s == IfOperStatusDormant => NetworkOperState::Dormant,
            s if s == IfOperStatusLowerLayerDown => NetworkOperState::LowerLayerDown,
            _ => NetworkOperState::Unknown,
        };

        let mac_address = if adapter.PhysicalAddressLength > 0 {
            let len = (adapter.PhysicalAddressLength as usize).min(adapter.PhysicalAddress.len());
            adapter.PhysicalAddress[..len]
                .iter()
                .map(|b| format!("{b:02x}"))
                .collect::<Vec<_>>()
                .join(":")
        } else {
            String::new()
        };

        let mut ipv4_addresses = Vec::new();
        let mut ipv6_addresses = Vec::new();
        let mut ua_ptr = adapter.FirstUnicastAddress;
        while !ua_ptr.is_null() {
            // SAFETY: unicast address list lives inside `buf`.
            let ua = unsafe { &*ua_ptr };
            let sock = ua.Address.lpSockaddr;
            let sock_len = ua.Address.iSockaddrLength;
            if !sock.is_null() && sock_len > 0 {
                // SAFETY: `sock` points to a valid SOCKADDR header.
                let family = unsafe { (*sock).sa_family };
                if family == AF_INET && (sock_len as usize) >= size_of::<SOCKADDR_IN>() {
                    // SAFETY: family == AF_INET and length verified.
                    let sin = unsafe { sock.cast::<SOCKADDR_IN>().read_unaligned() };
                    let b = unsafe { sin.sin_addr.S_un.S_un_b };
                    let ip = Ipv4Addr::new(b.s_b1, b.s_b2, b.s_b3, b.s_b4);
                    ipv4_addresses.push(format!("{ip}/{}", ua.OnLinkPrefixLength));
                } else if family == AF_INET6 && (sock_len as usize) >= size_of::<SOCKADDR_IN6>() {
                    // SAFETY: family == AF_INET6 and length verified.
                    let sin6 = unsafe { sock.cast::<SOCKADDR_IN6>().read_unaligned() };
                    let ip = Ipv6Addr::from(unsafe { sin6.sin6_addr.u.Byte });
                    let scope_id = unsafe { sin6.Anonymous.sin6_scope_id };
                    if (ip.segments()[0] & 0xFFC0) == 0xFE80 && scope_id > 0 {
                        ipv6_addresses.push(format!("{ip}%{scope_id}/{}", ua.OnLinkPrefixLength));
                    } else {
                        ipv6_addresses.push(format!("{ip}/{}", ua.OnLinkPrefixLength));
                    }
                }
            }
            ua_ptr = ua.Next;
        }

        // Prefer global unicast IPv6 addresses ahead of link-local (fe80::) so UI displays routable IPv6 first.
        ipv6_addresses.sort_by_key(|addr| {
            let lower = addr.to_ascii_lowercase();
            if lower.starts_with("fe80:") {
                2_u8
            } else if lower.starts_with("fc") || lower.starts_with("fd") {
                1_u8
            } else {
                0_u8
            }
        });

        let mtu = if adapter.Mtu == u32::MAX {
            0
        } else {
            u64::from(adapter.Mtu)
        };

        let link_speed_rx_bps =
            if adapter.ReceiveLinkSpeed > 0 && adapter.ReceiveLinkSpeed != u64::MAX {
                MetricValue::available(adapter.ReceiveLinkSpeed)
            } else {
                MetricValue::unsupported()
            };
        let link_speed_tx_bps =
            if adapter.TransmitLinkSpeed > 0 && adapter.TransmitLinkSpeed != u64::MAX {
                MetricValue::available(adapter.TransmitLinkSpeed)
            } else {
                MetricValue::unsupported()
            };

        out.push(WinAdapterInfo {
            friendly_name,
            description,
            interface_type,
            oper_state,
            mac_address,
            ipv4_addresses,
            ipv6_addresses,
            mtu,
            link_speed_rx_bps,
            link_speed_tx_bps,
        });

        cur = adapter.Next;
    }

    out
}

pub(super) fn detect_windows_virtualization() -> (bool, MetricValue<bool>) {
    let is_vm = detect_windows_vm();
    // SAFETY: IsProcessorFeaturePresent is a safe read-only Win32 query.
    let virt_fw = unsafe { IsProcessorFeaturePresent(PF_VIRT_FIRMWARE_ENABLED) }.as_bool();
    let virtualization_enabled = if virt_fw {
        MetricValue::available(true)
    } else if is_vm || cfg!(target_arch = "aarch64") {
        // Inside VMs (or ARM64 EL1 guests without exposed EL2 virtualization), firmware feature
        // leaf is not reliably exposed; report honest Unsupported instead of misleading "Disabled".
        MetricValue::unsupported()
    } else {
        MetricValue::available(false)
    };
    (is_vm, virtualization_enabled)
}

fn detect_windows_vm() -> bool {
    let bios_keys = [
        read_hklm_string(r"HARDWARE\DESCRIPTION\System\BIOS", "SystemManufacturer"),
        read_hklm_string(r"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName"),
    ];
    for val in bios_keys.into_iter().flatten() {
        let lower = val.to_ascii_lowercase();
        if lower.contains("vmware")
            || lower.contains("parallels")
            || lower.contains("virtualbox")
            || lower.contains("innotek")
            || lower.contains("qemu")
            || lower.contains("kvm")
            || lower.contains("xen")
            || lower.contains("virtual machine")
        {
            return true;
        }
    }

    #[cfg(target_arch = "x86_64")]
    {
        // CPUID leaf 1 ECX bit 31 = Hypervisor Present bit.
        // On bare-metal Win11 PCs with Hyper-V/WSL2/VBS enabled, Microsoft Hv exposes the root
        // partition with CreatePartitions (leaf 0x40000003 EBX bit 0) set — do NOT misclassify as VM.
        let leaf1 = core::arch::x86_64::__cpuid(1);
        if (leaf1.ecx & (1 << 31)) != 0 {
            let hv0 = core::arch::x86_64::__cpuid(0x4000_0000);
            let mut vendor = [0_u8; 12];
            vendor[0..4].copy_from_slice(&hv0.ebx.to_le_bytes());
            vendor[4..8].copy_from_slice(&hv0.ecx.to_le_bytes());
            vendor[8..12].copy_from_slice(&hv0.edx.to_le_bytes());
            if &vendor == b"Microsoft Hv" {
                if hv0.eax >= 0x4000_0003 {
                    let hv3 = core::arch::x86_64::__cpuid(0x4000_0003);
                    // Root partition (bare-metal host running Hyper-V/VBS) has CreatePartitions bit 0 set.
                    return (hv3.ebx & 1) == 0;
                }
                return false;
            }
            return true;
        }
    }

    false
}

pub(super) fn collect_windows_gpus(nvml: Option<&Nvml>, pdh: &PdhSample) -> Vec<GpuSnapshot> {
    let mut gpus = Vec::new();
    // SAFETY: CreateDXGIFactory1 initializes a DXGI factory COM object.
    let Ok(factory) = (unsafe { CreateDXGIFactory1::<IDXGIFactory6>() }) else {
        return gpus;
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

    let mut idx = 0_u32;
    loop {
        // SAFETY: EnumAdapters1 returns DXGI_ERROR_NOT_FOUND when done.
        let Ok(adapter1) = (unsafe { factory.EnumAdapters1(idx) }) else {
            break;
        };
        idx += 1;

        let Ok(desc) = (unsafe { adapter1.GetDesc1() }) else {
            continue;
        };
        // Skip Microsoft Basic Render Driver (software adapter).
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

        // Query UMD driver version packed in a 64-bit LARGE_INTEGER (a.b.c.d).
        // SAFETY: CheckInterfaceSupport queries UMD driver version for IDXGIDevice.
        let driver_version = match unsafe { adapter1.CheckInterfaceSupport(&IDXGIDevice::IID) } {
            Ok(raw_ver) if raw_ver != 0 => {
                let v = raw_ver as u64;
                MetricValue::available(format!(
                    "{}.{}.{}.{}",
                    (v >> 48) & 0xFFFF,
                    (v >> 32) & 0xFFFF,
                    (v >> 16) & 0xFFFF,
                    v & 0xFFFF
                ))
            }
            _ => MetricValue::unsupported(),
        };

        let luid_key = format_luid(desc.AdapterLuid);
        let mut local_used = MetricValue::unsupported();
        let mut shared_used = MetricValue::unsupported();

        if let Ok(adapter3) = adapter1.cast::<IDXGIAdapter3>() {
            let mut local_info = DXGI_QUERY_VIDEO_MEMORY_INFO::default();
            // SAFETY: QueryVideoMemoryInfo writes local segment usage.
            if unsafe {
                adapter3.QueryVideoMemoryInfo(
                    0,
                    DXGI_MEMORY_SEGMENT_GROUP_LOCAL,
                    &raw mut local_info,
                )
            }
            .is_ok()
            {
                local_used = MetricValue::available(local_info.CurrentUsage);
            }

            let mut shared_info = DXGI_QUERY_VIDEO_MEMORY_INFO::default();
            // SAFETY: QueryVideoMemoryInfo writes non-local/shared segment usage.
            if unsafe {
                adapter3.QueryVideoMemoryInfo(
                    0,
                    DXGI_MEMORY_SEGMENT_GROUP_NON_LOCAL,
                    &raw mut shared_info,
                )
            }
            .is_ok()
            {
                shared_used = MetricValue::available(shared_info.CurrentUsage);
            }
        }

        let mut eng_3d = MetricValue::unsupported();
        let mut eng_copy = MetricValue::unsupported();
        let mut eng_dec = MetricValue::unsupported();
        let mut eng_enc = MetricValue::unsupported();
        let mut eng_compute = MetricValue::unsupported();
        let mut engines = Vec::new();
        let mut overall = MetricValue::unsupported();

        if let Some(eng_map) = pdh.gpu_engines_by_luid.get(&luid_key) {
            let mut max_util = 0.0_f64;
            for (ename, &u) in eng_map {
                let clamped = u.clamp(0.0, 100.0);
                max_util = max_util.max(clamped);
                engines.push(GpuEngineSnapshot {
                    name: ename.clone(),
                    usage_pct: MetricValue::available(clamped),
                });
                let lower = ename.to_ascii_lowercase();
                if lower == "3d" {
                    eng_3d = MetricValue::available(clamped);
                } else if lower.contains("copy") {
                    eng_copy = MetricValue::available(clamped);
                } else if lower.contains("decode") {
                    eng_dec = MetricValue::available(clamped);
                } else if lower.contains("encode") {
                    eng_enc = MetricValue::available(clamped);
                } else if lower.contains("compute") {
                    eng_compute = MetricValue::available(clamped);
                }
            }
            overall = MetricValue::available(max_util);
        }

        let nv = nvml_by_name.get(&name.to_ascii_lowercase());

        gpus.push(GpuSnapshot {
            id: luid_key,
            name,
            vendor,
            driver_version,
            pci_bus_id: MetricValue::unsupported(),
            core_count: MetricValue::unsupported(),
            is_unified_memory: desc.DedicatedVideoMemory == 0,
            is_sleeping_d3: false,
            utilization_pct: overall,
            scaled_utilization_pct: MetricValue::unsupported(),
            engine_3d_pct: eng_3d,
            engine_copy_pct: eng_copy,
            engine_video_decode_pct: eng_dec,
            engine_video_encode_pct: eng_enc,
            engine_compute_pct: eng_compute,
            engines,
            dedicated_memory_total_bytes: MetricValue::available(desc.DedicatedVideoMemory as u64),
            dedicated_memory_used_bytes: local_used,
            shared_memory_total_bytes: MetricValue::available(desc.SharedSystemMemory as u64),
            shared_memory_used_bytes: shared_used,
            temperature_celsius: nv
                .and_then(|v| v.temp_c)
                .map_or_else(MetricValue::unsupported, MetricValue::available),
            power_watts: nv
                .and_then(|v| v.power_w)
                .map_or_else(MetricValue::unsupported, MetricValue::available),
            core_clock_mhz: nv
                .and_then(|v| v.gfx_mhz)
                .map_or_else(MetricValue::unsupported, MetricValue::available),
            memory_clock_mhz: nv
                .and_then(|v| v.mem_mhz)
                .map_or_else(MetricValue::unsupported, MetricValue::available),
        });
    }

    gpus
}
