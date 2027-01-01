use std::collections::{BTreeMap, HashMap, HashSet};
use std::ffi::CStr;
use std::fs;
use std::path::{Path, PathBuf};
use std::process::Command;
use std::time::{Duration, SystemTime};

use crate::common::run_command_with_timeout;

use ctrlshiftesc_core::{
    MetricValue, ProcessSnapshot, ServiceInfo, StartupAppInfo, UserSessionInfo,
};

#[derive(Debug, Clone)]
struct CachedLaunchdPlist {
    label: Option<String>,
    program_or_first_arg: Option<String>,
    command: String,
    plist_disabled: bool,
    run_at_load: bool,
}

/// Shared mtime-keyed cache for parsed launchd `.plist` files across Startup Apps and Services.
#[derive(Debug, Default)]
pub(super) struct PlistCache {
    entries: HashMap<PathBuf, (SystemTime, CachedLaunchdPlist)>,
}

impl PlistCache {
    fn get_or_parse(
        &mut self,
        path: &Path,
        seen_paths: &mut HashSet<PathBuf>,
    ) -> Option<CachedLaunchdPlist> {
        let path_buf = path.to_path_buf();
        seen_paths.insert(path_buf.clone());

        let mtime = fs::metadata(path).and_then(|m| m.modified()).ok();
        if let (Some(mt), Some((cached_mt, cached_val))) = (mtime, self.entries.get(&path_buf))
            && *cached_mt == mt
        {
            return Some(cached_val.clone());
        }

        let val = plist::Value::from_file(path).ok()?;
        let dict = val.as_dictionary()?;

        let label = dict
            .get("Label")
            .and_then(plist::Value::as_string)
            .map(str::to_string);
        let program_or_first_arg = dict
            .get("Program")
            .and_then(plist::Value::as_string)
            .map(str::to_string)
            .or_else(|| {
                dict.get("ProgramArguments")
                    .and_then(plist::Value::as_array)
                    .and_then(|a| a.first())
                    .and_then(plist::Value::as_string)
                    .map(str::to_string)
            });
        let command = if let Some(args) = dict
            .get("ProgramArguments")
            .and_then(plist::Value::as_array)
        {
            args.iter()
                .filter_map(plist::Value::as_string)
                .collect::<Vec<_>>()
                .join(" ")
        } else if let Some(prog) = dict.get("Program").and_then(plist::Value::as_string) {
            prog.to_string()
        } else {
            path.to_string_lossy().into_owned()
        };
        let plist_disabled = dict
            .get("Disabled")
            .and_then(plist::Value::as_boolean)
            .unwrap_or(false);
        let run_at_load = dict
            .get("RunAtLoad")
            .and_then(plist::Value::as_boolean)
            .unwrap_or(true);

        let parsed = CachedLaunchdPlist {
            label,
            program_or_first_arg,
            command,
            plist_disabled,
            run_at_load,
        };
        if let Some(mt) = mtime {
            self.entries.insert(path_buf, (mt, parsed.clone()));
        }
        Some(parsed)
    }

    /// Prunes entries removed from directories scanned in the current pass without evicting
    /// entries belonging to other directories (e.g. LaunchDaemons when scanning Startup Apps).
    fn prune_dirs(&mut self, scanned_dirs: &[PathBuf], seen_paths: &HashSet<PathBuf>) {
        self.entries.retain(|path, _| {
            let in_scanned = path
                .parent()
                .is_some_and(|parent| scanned_dirs.iter().any(|d| d == parent));
            !in_scanned || seen_paths.contains(path)
        });
    }
}

pub(super) fn resolve_console_gui_uid() -> u32 {
    // SAFETY: geteuid is always safe to call.
    let euid = unsafe { libc::geteuid() };
    if euid != 0 {
        return euid;
    }
    if let Ok(sudo_uid) = std::env::var("SUDO_UID")
        && let Ok(parsed) = sudo_uid.trim().parse::<u32>()
        && parsed != 0
    {
        return parsed;
    }
    #[cfg(unix)]
    {
        use std::os::unix::fs::MetadataExt;
        if let Ok(meta) = fs::metadata("/dev/console") {
            let uid = meta.uid();
            if uid != 0 {
                return uid;
            }
        }
    }
    euid
}

fn read_launchd_disabled_overrides() -> HashMap<String, bool> {
    let mut map = HashMap::new();
    let uid = resolve_console_gui_uid();
    let domain = format!("gui/{uid}");
    let mut cmd = Command::new("/bin/launchctl");
    cmd.args(["print-disabled", &domain]);
    let Ok(output) = run_command_with_timeout(&mut cmd, Duration::from_secs(3)) else {
        return map;
    };
    if !output.status.success() {
        return map;
    }
    parse_launchctl_disabled_output(&String::from_utf8_lossy(&output.stdout), &mut map);
    map
}

fn parse_launchctl_disabled_output(text: &str, map: &mut HashMap<String, bool>) {
    for line in text.lines() {
        let trimmed = line.trim();
        let Some((lhs, rhs)) = trimmed.split_once("=>") else {
            continue;
        };
        let label = lhs.trim().trim_matches('"');
        if label.is_empty() {
            continue;
        }
        let val = rhs.trim();
        if val.starts_with("disabled") || val.starts_with("true") {
            map.insert(label.to_string(), true);
        } else if val.starts_with("enabled") || val.starts_with("false") {
            map.insert(label.to_string(), false);
        }
    }
}

pub(super) fn collect_startup_apps(
    is_elevated: bool,
    plist_cache: &mut PlistCache,
) -> Vec<StartupAppInfo> {
    let disabled_overrides = read_launchd_disabled_overrides();
    let mut dirs: Vec<(PathBuf, &str, bool)> = Vec::new();
    if let Ok(home) = std::env::var("HOME") {
        dirs.push((
            PathBuf::from(home).join("Library/LaunchAgents"),
            "User LaunchAgent",
            true,
        ));
    }
    dirs.push((
        PathBuf::from("/Library/LaunchAgents"),
        "Global LaunchAgent",
        is_elevated,
    ));

    let mut apps = Vec::new();
    let mut scanned_dirs = Vec::new();
    let mut seen_paths = HashSet::new();

    for (dir, source, can_toggle) in dirs {
        let Ok(entries) = fs::read_dir(&dir) else {
            continue;
        };
        scanned_dirs.push(dir);
        for entry in entries.flatten() {
            let path = entry.path();
            if path.extension().and_then(|s| s.to_str()) != Some("plist") {
                continue;
            }
            let Some(parsed) = plist_cache.get_or_parse(&path, &mut seen_paths) else {
                continue;
            };
            let Some(label) = parsed.label.or_else(|| {
                path.file_stem()
                    .and_then(|s| s.to_str())
                    .map(str::to_string)
            }) else {
                continue;
            };

            let enabled = match disabled_overrides.get(&label) {
                Some(&override_disabled) => !override_disabled,
                None => !parsed.plist_disabled && parsed.run_at_load,
            };

            let publisher = extract_reverse_dns_publisher(&label);
            let display_name = label.rsplit('.').next().unwrap_or(&label).to_string();

            apps.push(StartupAppInfo {
                id: label,
                name: display_name,
                publisher,
                command: parsed.command,
                source: source.to_string(),
                enabled,
                can_toggle,
                impact: MetricValue::unsupported(),
            });
        }
    }

    plist_cache.prune_dirs(&scanned_dirs, &seen_paths);
    apps.sort_by(|a, b| a.name.cmp(&b.name));
    apps
}

fn extract_reverse_dns_publisher(label: &str) -> Option<String> {
    let mut parts = label.split('.');
    let first = parts.next()?;
    let second = parts.next()?;
    if matches!(first, "com" | "org" | "net" | "io" | "dev" | "app") && !second.is_empty() {
        Some(second.to_string())
    } else {
        None
    }
}

pub(super) fn collect_user_sessions(processes: &[ProcessSnapshot]) -> Vec<UserSessionInfo> {
    struct UserAgg {
        uid: Option<u32>,
        process_count: u32,
        cpu_pct: f64,
        memory_bytes: u64,
        disk_bps: f64,
        has_disk: bool,
    }

    let mut per_user: HashMap<String, UserAgg> = HashMap::new();
    for p in processes {
        let Some(username) = p.user.as_ref() else {
            continue;
        };
        let entry = per_user.entry(username.clone()).or_insert(UserAgg {
            uid: p.uid,
            process_count: 0,
            cpu_pct: 0.0,
            memory_bytes: 0,
            disk_bps: 0.0,
            has_disk: false,
        });
        entry.process_count = entry.process_count.saturating_add(1);
        if let Some(cpu) = p.cpu_pct.copied_value() {
            entry.cpu_pct += cpu;
        }
        if let Some(mem) = p.memory_working_bytes.copied_value() {
            entry.memory_bytes = entry.memory_bytes.saturating_add(mem);
        }
        if let Some(r) = p.disk_read_bytes_per_sec.copied_value() {
            entry.disk_bps += r;
            entry.has_disk = true;
        }
        if let Some(w) = p.disk_write_bytes_per_sec.copied_value() {
            entry.disk_bps += w;
            entry.has_disk = true;
        }
    }

    let mut sessions_by_user: BTreeMap<String, UserSessionInfo> = BTreeMap::new();

    // Read POSIX utmpx active login sessions.
    // SAFETY: setutxent/getutxent/endutxent follow standard POSIX iteration; pointer is valid
    // until the next getutxent or endutxent call.
    unsafe {
        libc::setutxent();
        loop {
            let entry = libc::getutxent();
            if entry.is_null() {
                break;
            }
            let ut = &*entry;
            if ut.ut_type != libc::USER_PROCESS {
                continue;
            }
            let username = c_char_buf_to_string(&ut.ut_user);
            if username.is_empty() {
                continue;
            }
            let line = c_char_buf_to_string(&ut.ut_line);
            let host = c_char_buf_to_string(&ut.ut_host);
            let session_id = if line.is_empty() {
                format!("tty-{}", ut.ut_pid)
            } else {
                line.clone()
            };

            sessions_by_user
                .entry(username.clone())
                .and_modify(|existing| {
                    if existing.tty_or_station.as_deref() != Some("console") && line == "console" {
                        existing.tty_or_station = Some(line.clone());
                        existing.session_id = session_id.clone();
                    }
                })
                .or_insert_with(|| {
                    let agg = per_user.get(&username);
                    UserSessionInfo {
                        session_id,
                        username: username.clone(),
                        domain_or_host: (!host.is_empty()).then_some(host),
                        uid: agg.and_then(|a| a.uid),
                        tty_or_station: (!line.is_empty()).then_some(line),
                        status: "Active".to_string(),
                        process_count: agg.map_or(0, |a| a.process_count),
                        cpu_pct: MetricValue::available(
                            agg.map_or(0.0, |a| a.cpu_pct.clamp(0.0, 100.0)),
                        ),
                        memory_bytes: MetricValue::available(agg.map_or(0, |a| a.memory_bytes)),
                        disk_bytes_per_sec: match agg {
                            Some(a) if a.has_disk => MetricValue::available(a.disk_bps),
                            _ => MetricValue::temporarily_unavailable(),
                        },
                        network_bytes_per_sec: MetricValue::unsupported(),
                    }
                });
        }
        libc::endutxent();
    }

    // Ensure the current effective user appears even in non-interactive shells without utmpx rows.
    if sessions_by_user.is_empty()
        && let Ok(current_user) = std::env::var("USER")
        && !current_user.is_empty()
    {
        let agg = per_user.get(&current_user);
        sessions_by_user.insert(
            current_user.clone(),
            UserSessionInfo {
                session_id: "current".to_string(),
                username: current_user,
                domain_or_host: None,
                uid: agg.and_then(|a| a.uid),
                tty_or_station: None,
                status: "Active".to_string(),
                process_count: agg.map_or(0, |a| a.process_count),
                cpu_pct: MetricValue::available(agg.map_or(0.0, |a| a.cpu_pct.clamp(0.0, 100.0))),
                memory_bytes: MetricValue::available(agg.map_or(0, |a| a.memory_bytes)),
                disk_bytes_per_sec: match agg {
                    Some(a) if a.has_disk => MetricValue::available(a.disk_bps),
                    _ => MetricValue::temporarily_unavailable(),
                },
                network_bytes_per_sec: MetricValue::unsupported(),
            },
        );
    }

    sessions_by_user.into_values().collect()
}

fn c_char_buf_to_string(buf: &[libc::c_char]) -> String {
    let bytes: Vec<u8> = buf
        .iter()
        .take_while(|&&c| c != 0)
        .map(|&c| c as u8)
        .collect();
    if let Ok(cstr) = CStr::from_bytes_until_nul(&[bytes.as_slice(), &[0]].concat()) {
        cstr.to_string_lossy().trim().to_string()
    } else {
        String::from_utf8_lossy(&bytes).trim().to_string()
    }
}

pub(super) fn collect_launchd_services(plist_cache: &mut PlistCache) -> Vec<ServiceInfo> {
    let uid = unsafe { libc::geteuid() };
    let user_domain = format!("gui/{uid}");
    let mut services: BTreeMap<String, ServiceInfo> = BTreeMap::new();

    // 1. Live jobs from `launchctl list`.
    let mut list_cmd = Command::new("/bin/launchctl");
    list_cmd.arg("list");
    if let Ok(output) = run_command_with_timeout(&mut list_cmd, Duration::from_secs(3))
        && output.status.success()
    {
        let text = String::from_utf8_lossy(&output.stdout);
        for line in text.lines().skip(1) {
            let mut cols = line.split('\t');
            let Some(pid_col) = cols.next() else {
                continue;
            };
            let Some(status_col) = cols.next() else {
                continue;
            };
            let Some(label) = cols.next().map(str::trim) else {
                continue;
            };
            if label.is_empty() {
                continue;
            }
            let pid = pid_col.trim().parse::<u32>().ok();
            let status = if pid.is_some() {
                "Running".to_string()
            } else if status_col.trim() == "0" {
                "Stopped".to_string()
            } else {
                format!("Exited ({})", status_col.trim())
            };
            let is_apple =
                label.starts_with("com.apple.") || label.starts_with("application.com.apple.");
            services.insert(
                label.to_string(),
                ServiceInfo {
                    name: label.to_string(),
                    display_name: label.to_string(),
                    description: None,
                    pid,
                    status,
                    startup_type: "LaunchAgent".to_string(),
                    domain: user_domain.clone(),
                    is_read_only: is_apple,
                    can_start: !is_apple,
                    can_stop: !is_apple && pid.is_some(),
                    can_restart: !is_apple,
                    group: extract_reverse_dns_publisher(label),
                },
            );
        }
    }

    // 2. Enrich with LaunchAgents / LaunchDaemons plist metadata (including SIP /System detection).
    let mut plist_dirs: Vec<(PathBuf, &str, &str, bool)> = Vec::new();
    if let Ok(home) = std::env::var("HOME") {
        plist_dirs.push((
            PathBuf::from(home).join("Library/LaunchAgents"),
            "User LaunchAgent",
            "user",
            false,
        ));
    }
    plist_dirs.push((
        PathBuf::from("/Library/LaunchAgents"),
        "Global LaunchAgent",
        "gui",
        false,
    ));
    plist_dirs.push((
        PathBuf::from("/Library/LaunchDaemons"),
        "Global LaunchDaemon",
        "system",
        uid != 0,
    ));
    plist_dirs.push((
        PathBuf::from("/System/Library/LaunchAgents"),
        "System LaunchAgent (SIP)",
        "system",
        true,
    ));
    plist_dirs.push((
        PathBuf::from("/System/Library/LaunchDaemons"),
        "System LaunchDaemon (SIP)",
        "system",
        true,
    ));

    let mut scanned_dirs = Vec::new();
    let mut seen_paths = HashSet::new();

    for (dir, kind, domain_tag, read_only) in plist_dirs {
        let Ok(entries) = fs::read_dir(&dir) else {
            continue;
        };
        scanned_dirs.push(dir);
        for entry in entries.flatten() {
            let path = entry.path();
            if path.extension().and_then(|s| s.to_str()) != Some("plist") {
                continue;
            }
            let Some(parsed) = plist_cache.get_or_parse(&path, &mut seen_paths) else {
                continue;
            };
            let Some(label) = parsed.label else {
                continue;
            };
            let prog = parsed.program_or_first_arg;
            let domain = if domain_tag == "user" {
                user_domain.clone()
            } else {
                domain_tag.to_string()
            };

            services
                .entry(label.clone())
                .and_modify(|svc| {
                    svc.startup_type = kind.to_string();
                    svc.domain = domain.clone();
                    if svc.description.is_none() {
                        svc.description = prog.clone();
                    }
                    if read_only {
                        svc.is_read_only = true;
                        svc.can_start = false;
                        svc.can_stop = false;
                        svc.can_restart = false;
                    }
                })
                .or_insert_with(|| ServiceInfo {
                    name: label.clone(),
                    display_name: label.clone(),
                    description: prog,
                    pid: None,
                    status: "Loaded/Idle".to_string(),
                    startup_type: kind.to_string(),
                    domain,
                    is_read_only: read_only,
                    can_start: !read_only,
                    can_stop: false,
                    can_restart: !read_only,
                    group: extract_reverse_dns_publisher(&label),
                });
        }
    }

    plist_cache.prune_dirs(&scanned_dirs, &seen_paths);
    services.into_values().collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn extracts_reverse_dns_publisher_cleanly() {
        assert_eq!(
            extract_reverse_dns_publisher("com.apple.Finder"),
            Some("apple".to_string())
        );
        assert_eq!(
            extract_reverse_dns_publisher("io.github.karanocave.ctrlshiftesc"),
            Some("github".to_string())
        );
        assert_eq!(extract_reverse_dns_publisher("com."), None);
        assert_eq!(extract_reverse_dns_publisher("single_label"), None);
        assert_eq!(extract_reverse_dns_publisher("unknown.vendor.app"), None);
    }

    #[test]
    fn parses_launchctl_disabled_overrides() {
        let sample = r#"
disabled services = {
    "com.apple.Siri.agent" => disabled
    "com.vendor.updater" => true
    "io.demo.helper" => enabled
    "org.test.runner" => false
    "" => disabled
    malformed line without arrow
}
"#;
        let mut map = HashMap::new();
        parse_launchctl_disabled_output(sample, &mut map);
        assert_eq!(map.get("com.apple.Siri.agent"), Some(&true));
        assert_eq!(map.get("com.vendor.updater"), Some(&true));
        assert_eq!(map.get("io.demo.helper"), Some(&false));
        assert_eq!(map.get("org.test.runner"), Some(&false));
        assert_eq!(map.len(), 4);
    }

    #[test]
    fn converts_c_char_buffers_safely() {
        let with_nul: Vec<libc::c_char> = b"  alice \0garbage"
            .iter()
            .map(|&b| b as libc::c_char)
            .collect();
        assert_eq!(c_char_buf_to_string(&with_nul), "alice");

        let full_no_nul: Vec<libc::c_char> =
            b"console".iter().map(|&b| b as libc::c_char).collect();
        assert_eq!(c_char_buf_to_string(&full_no_nul), "console");
    }
}
