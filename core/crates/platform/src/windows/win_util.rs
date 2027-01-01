use std::ffi::OsString;
use std::os::windows::ffi::{OsStrExt as _, OsStringExt as _};
use std::path::Path;

use windows::Win32::Foundation::{ERROR_SUCCESS, LUID, UNICODE_STRING};
use windows::Win32::Storage::FileSystem::QueryDosDeviceW;
use windows::Win32::System::Environment::ExpandEnvironmentStringsW;
use windows::Win32::System::Registry::{
    HKEY, HKEY_LOCAL_MACHINE, KEY_READ, RegCloseKey, RegOpenKeyExW, RegQueryValueExW,
};
use windows::Win32::System::SystemInformation::GetSystemWindowsDirectoryW;
use windows::Win32::UI::Shell::SHLoadIndirectString;
use windows::core::{PCWSTR, PWSTR};

pub(super) fn to_wide_null(s: &str) -> Vec<u16> {
    std::ffi::OsStr::new(s)
        .encode_wide()
        .chain(std::iter::once(0))
        .collect()
}

pub(super) fn utf16_slice_to_string(slice: &[u16]) -> String {
    let len = slice.iter().position(|&c| c == 0).unwrap_or(slice.len());
    OsString::from_wide(&slice[..len])
        .to_string_lossy()
        .trim()
        .to_string()
}

pub(super) unsafe fn pwstr_to_string(ptr: PWSTR) -> String {
    if ptr.0.is_null() {
        return String::new();
    }
    unsafe { ptr.to_string() }.unwrap_or_default()
}

pub(super) fn extract_unicode_string_in_buf(
    us: UNICODE_STRING,
    buf_start: usize,
    buf_end: usize,
) -> String {
    if us.Buffer.0.is_null() || us.Length < 2 {
        return String::new();
    }
    let byte_len = usize::from(us.Length) & !1;
    let ptr_addr = us.Buffer.0 as usize;
    if ptr_addr < buf_start || ptr_addr.saturating_add(byte_len) > buf_end {
        return String::new();
    }
    // SAFETY: pointer and byte_len are strictly within the live NT query buffer.
    let bytes = unsafe { std::slice::from_raw_parts(us.Buffer.0.cast::<u8>(), byte_len) };
    let words: Vec<u16> = bytes
        .as_chunks::<2>()
        .0
        .iter()
        .map(|c| u16::from_ne_bytes(*c))
        .take_while(|&w| w != 0)
        .collect();
    OsString::from_wide(&words)
        .to_string_lossy()
        .trim()
        .to_string()
}

pub(super) fn read_cstr_at_offset(buf: &[u8], offset: u32) -> Option<String> {
    let start = usize::try_from(offset).ok()?;
    if start == 0 || start >= buf.len() {
        return None;
    }
    let slice = &buf[start..];
    let end = slice.iter().position(|&b| b == 0).unwrap_or(slice.len());
    let text = String::from_utf8_lossy(&slice[..end]).trim().to_string();
    (!text.is_empty()).then_some(text)
}

pub(super) fn format_luid(luid: LUID) -> String {
    format!("0x{:08x}_0x{:08x}", luid.HighPart as u32, luid.LowPart)
}

pub(super) fn load_indirect_string(source: &str) -> Option<String> {
    let src_w = to_wide_null(source);
    let mut out = [0_u16; 512];
    unsafe { SHLoadIndirectString(PCWSTR(src_w.as_ptr()), &mut out, None) }.ok()?;
    let s = utf16_slice_to_string(&out);
    (!s.is_empty()).then_some(s)
}

pub(super) fn read_hklm_string(subkey: &str, value_name: &str) -> Option<String> {
    let subkey_w = to_wide_null(subkey);
    let val_w = to_wide_null(value_name);
    let mut hkey = HKEY::default();
    // SAFETY: read-only HKLM registry lookup.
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

    let mut buf = vec![0_u8; 512];
    let mut len = u32::try_from(buf.len()).unwrap_or(512);
    let rc = unsafe {
        RegQueryValueExW(
            hkey,
            PCWSTR(val_w.as_ptr()),
            None,
            None,
            Some(buf.as_mut_ptr()),
            Some(&raw mut len),
        )
    };
    unsafe {
        let _ = RegCloseKey(hkey);
    }
    if rc != ERROR_SUCCESS || len < 2 {
        return None;
    }
    let words: Vec<u16> = buf[..(len as usize).min(buf.len())]
        .as_chunks::<2>()
        .0
        .iter()
        .map(|c| u16::from_le_bytes(*c))
        .take_while(|&w| w != 0)
        .collect();
    let s = OsString::from_wide(&words)
        .to_string_lossy()
        .trim()
        .to_string();
    (!s.is_empty()).then_some(s)
}

pub(super) fn expand_windows_env_vars(input: &str) -> String {
    if !input.contains('%') {
        return input.to_string();
    }
    let wide = to_wide_null(input);
    // SAFETY: first call with None queries required UTF-16 buffer length including NUL.
    let needed = unsafe { ExpandEnvironmentStringsW(PCWSTR(wide.as_ptr()), None) };
    if needed == 0 {
        return input.to_string();
    }
    let mut out = vec![0_u16; needed as usize];
    // SAFETY: `out` has capacity `needed` UTF-16 code units.
    let written = unsafe { ExpandEnvironmentStringsW(PCWSTR(wide.as_ptr()), Some(&mut out)) };
    if written == 0 {
        return input.to_string();
    }
    utf16_slice_to_string(&out)
}

pub(super) fn extract_executable_path(raw_cmd: &str) -> Option<String> {
    let trimmed = raw_cmd.trim();
    if trimmed.is_empty() {
        return None;
    }

    let expanded = expand_windows_env_vars(trimmed);
    let candidate = if let Some(rest) = expanded.strip_prefix('"') {
        let end = rest.find('"')?;
        rest[..end].trim().to_string()
    } else if Path::new(&expanded).is_file() {
        expanded
    } else {
        let lower = expanded.to_ascii_lowercase();
        let mut found_exe = None;
        let mut search_from = 0_usize;
        while let Some(rel) = lower[search_from..].find(".exe") {
            let end = search_from + rel + 4;
            let boundary_ok = expanded
                .as_bytes()
                .get(end)
                .is_none_or(|b| b.is_ascii_whitespace() || *b == b'"');
            if boundary_ok {
                let slice = expanded[..end].trim();
                if Path::new(slice).is_file() || found_exe.is_none() {
                    found_exe = Some(slice.to_string());
                    if Path::new(slice).is_file() {
                        break;
                    }
                }
            }
            search_from = end;
        }
        match found_exe {
            Some(p) => p,
            None => expanded
                .split_whitespace()
                .next()
                .unwrap_or_default()
                .to_string(),
        }
    };

    if candidate.is_empty() {
        return None;
    }

    if !candidate.contains('\\') && !candidate.contains('/') {
        for base in [r"%SystemRoot%\System32\", r"%SystemRoot%\"] {
            let resolved = expand_windows_env_vars(&format!("{base}{candidate}"));
            if Path::new(&resolved).is_file() {
                return Some(resolved);
            }
        }
    }

    Some(candidate)
}

pub(super) fn query_system_drive_root() -> String {
    let mut buf = [0_u16; 260];
    let len = unsafe { GetSystemWindowsDirectoryW(Some(&mut buf)) } as usize;
    if len >= 2 && len <= buf.len() {
        let s = OsString::from_wide(&buf[..len])
            .to_string_lossy()
            .into_owned();
        if let Some(prefix) = s.get(..2)
            && prefix.as_bytes().get(1) == Some(&b':')
        {
            return format!("{prefix}\\");
        }
    }
    "C:\\".to_string()
}

pub(super) fn build_dos_device_map() -> Vec<(String, String)> {
    let mut map = Vec::new();
    let mut buf = vec![0_u16; 512];
    for letter in b'A'..=b'Z' {
        let drive = format!("{}:", letter as char);
        let drive_w = to_wide_null(&drive);
        let n = unsafe { QueryDosDeviceW(PCWSTR(drive_w.as_ptr()), Some(&mut buf)) } as usize;
        if n > 0 {
            let dev = utf16_slice_to_string(&buf[..n.min(buf.len())]);
            if !dev.is_empty() {
                map.push((dev, drive));
            }
        }
    }
    map.sort_by_key(|a| std::cmp::Reverse(a.0.len()));
    map
}

pub(super) fn nt_device_path_to_win32(
    nt_path: &str,
    dos_device_map: &[(String, String)],
) -> String {
    let lower = nt_path.to_ascii_lowercase();
    for (dev, drive) in dos_device_map {
        let dev_lower = dev.to_ascii_lowercase();
        if lower.starts_with(&dev_lower) {
            let rest = &nt_path[dev.len()..];
            if rest.is_empty() || rest.starts_with('\\') {
                return format!("{drive}{rest}");
            }
        }
    }
    nt_path.to_string()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn maps_nt_device_paths_with_boundary_safety() {
        let map = vec![
            (r"\Device\HarddiskVolume10".to_string(), "D:".to_string()),
            (r"\Device\HarddiskVolume1".to_string(), "C:".to_string()),
        ];
        assert_eq!(
            nt_device_path_to_win32(r"\Device\HarddiskVolume1\Windows\explorer.exe", &map),
            r"C:\Windows\explorer.exe"
        );
        assert_eq!(
            nt_device_path_to_win32(r"\Device\HarddiskVolume10\Apps\tool.exe", &map),
            r"D:\Apps\tool.exe"
        );
        // Must NOT match HarddiskVolume1 as a prefix of HarddiskVolume12
        assert_eq!(
            nt_device_path_to_win32(r"\Device\HarddiskVolume12\foo.exe", &map),
            r"\Device\HarddiskVolume12\foo.exe"
        );
    }

    #[test]
    fn reads_cstr_at_offset_and_roundtrips_utf16() {
        let buf = b"xxxxhello\0world";
        assert_eq!(read_cstr_at_offset(buf, 0), None);
        assert_eq!(read_cstr_at_offset(buf, 4).as_deref(), Some("hello"));
        assert_eq!(read_cstr_at_offset(buf, 99), None);

        let wide = to_wide_null("任务管理器");
        assert_eq!(wide.last(), Some(&0));
        assert_eq!(utf16_slice_to_string(&wide), "任务管理器");
    }
}
