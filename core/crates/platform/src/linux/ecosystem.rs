use std::collections::{BTreeMap, HashSet};
use std::fs;
use std::path::{Path, PathBuf};
use std::process::Command;
use std::time::Duration;

use crate::common::run_command_with_timeout;

use ctrlshiftesc_core::{
    MetricValue, ProcessSnapshot, ProcessTier, ServiceInfo, StartupAppInfo, UserSessionInfo,
};

/// Scans standard XDG desktop application directories once to collect executable basenames
/// of installed GUI applications (excluding `NoDisplay=true`, `Hidden=true`, and `Terminal=true`).
pub(super) fn collect_desktop_app_binaries() -> HashSet<String> {
    let mut bins = HashSet::new();
    let mut dirs = vec![
        PathBuf::from("/usr/share/applications"),
        PathBuf::from("/usr/local/share/applications"),
        PathBuf::from("/var/lib/flatpak/exports/share/applications"),
        PathBuf::from("/var/lib/snapd/desktop/applications"),
    ];
    if let Ok(xdg_data) = std::env::var("XDG_DATA_HOME")
        && !xdg_data.is_empty()
    {
        dirs.push(PathBuf::from(xdg_data).join("applications"));
    } else if let Ok(home) = std::env::var("HOME") {
        dirs.push(PathBuf::from(&home).join(".local/share/applications"));
        dirs.push(PathBuf::from(home).join(".local/share/flatpak/exports/share/applications"));
    }

    for dir in dirs {
        let Ok(rd) = fs::read_dir(&dir) else {
            continue;
        };
        for item in rd.flatten() {
            let path = item.path();
            if path.extension().and_then(|s| s.to_str()) != Some("desktop") {
                continue;
            }
            let Ok(content) = fs::read_to_string(&path) else {
                continue;
            };
            if let Some(bin) = parse_desktop_gui_exec_binary(&content) {
                bins.insert(bin);
            }
        }
    }
    bins
}

pub(super) fn parse_desktop_gui_exec_binary(content: &str) -> Option<String> {
    let mut in_entry = false;
    let mut is_app_type = false;
    let mut hidden_or_no_display = false;
    let mut is_terminal = false;
    let mut exec_val: Option<&str> = None;

    for line in content.lines() {
        let trimmed = line.trim();
        if trimmed.starts_with('[') && trimmed.ends_with(']') {
            in_entry = trimmed == "[Desktop Entry]";
            continue;
        }
        if !in_entry || trimmed.starts_with('#') {
            continue;
        }
        if let Some((k, v)) = trimmed.split_once('=') {
            let val = v.trim();
            match k.trim() {
                "Type" => is_app_type = val.eq_ignore_ascii_case("Application"),
                "Hidden" | "NoDisplay" if val.eq_ignore_ascii_case("true") => {
                    hidden_or_no_display = true;
                }
                "Terminal" if val.eq_ignore_ascii_case("true") => is_terminal = true,
                "Exec" if exec_val.is_none() => exec_val = Some(val),
                _ => {}
            }
        }
    }

    if !is_app_type || hidden_or_no_display || is_terminal {
        return None;
    }

    let raw = exec_val?;
    // Skip leading env assignments (`env FOO=bar ...`) to find the actual binary token.
    let mut token = None;
    for part in raw.split_whitespace() {
        let clean = part.trim_matches('"').trim_matches('\'');
        if clean == "env" || clean.contains('=') {
            continue;
        }
        token = Some(clean);
        break;
    }
    let bin = Path::new(token?).file_name()?.to_str()?;
    let lower = bin.to_ascii_lowercase();
    (!lower.is_empty()
        && !matches!(
            lower.as_str(),
            "sh" | "bash" | "zsh" | "fish" | "python" | "python3" | "flatpak" | "snap"
        ))
    .then_some(lower)
}

pub(super) fn classify_linux_process(
    pid: u32,
    uid: Option<u32>,
    exe_path: Option<&str>,
    name: &str,
    desktop_bins: &HashSet<String>,
) -> ProcessTier {
    if pid <= 2 || uid == Some(0) || exe_path.is_none() {
        return ProcessTier::System;
    }
    if uid.is_some_and(|u| u < 1000) {
        return ProcessTier::System;
    }
    if let Ok(cg) = fs::read_to_string(format!("/proc/{pid}/cgroup"))
        && ((cg.contains("app-") && cg.contains(".scope"))
            || cg.contains("app-flatpak-")
            || cg.contains("snap."))
    {
        return ProcessTier::App;
    }
    // Non-systemd desktop environments (i3, Sway, Hyprland, XFCE, WSLg, AppImage):
    // match user processes backed by an installed GUI .desktop entry or AppImage mount.
    let exe_base = exe_path
        .and_then(|p| Path::new(p).file_name())
        .and_then(|f| f.to_str())
        .unwrap_or(name)
        .to_ascii_lowercase();
    if desktop_bins.contains(&exe_base)
        || desktop_bins.contains(&name.to_ascii_lowercase())
        || exe_path.is_some_and(|p| p.contains(".mount_") || p.contains("/app/bin/"))
    {
        return ProcessTier::App;
    }
    ProcessTier::Background
}

pub(super) fn xdg_autostart_user_dir() -> Option<PathBuf> {
    if let Ok(xdg) = std::env::var("XDG_CONFIG_HOME")
        && !xdg.is_empty()
    {
        return Some(PathBuf::from(xdg).join("autostart"));
    }
    std::env::var("HOME")
        .ok()
        .map(|h| PathBuf::from(h).join(".config/autostart"))
}

pub(super) fn collect_xdg_autostart() -> Vec<StartupAppInfo> {
    let mut entries: BTreeMap<String, StartupAppInfo> = BTreeMap::new();
    let mut dirs = vec![(PathBuf::from("/etc/xdg/autostart"), "System XDG Autostart")];
    if let Some(user_dir) = xdg_autostart_user_dir() {
        dirs.push((user_dir, "User XDG Autostart"));
    }

    for (dir, source) in dirs {
        let Ok(rd) = fs::read_dir(&dir) else {
            continue;
        };
        for item in rd.flatten() {
            let path = item.path();
            if path.extension().and_then(|s| s.to_str()) != Some("desktop") {
                continue;
            }
            let Some(file_name) = path.file_name().and_then(|s| s.to_str()) else {
                continue;
            };
            let Ok(content) = fs::read_to_string(&path) else {
                continue;
            };
            let (name, exec, hidden, gnome_enabled) = parse_desktop_file(&content);
            entries.insert(
                file_name.to_string(),
                StartupAppInfo {
                    id: file_name.to_string(),
                    name: name
                        .unwrap_or_else(|| file_name.trim_end_matches(".desktop").to_string()),
                    publisher: None,
                    command: exec.unwrap_or_default(),
                    source: source.to_string(),
                    enabled: !hidden && gnome_enabled,
                    can_toggle: true,
                    impact: MetricValue::unsupported(),
                },
            );
        }
    }

    entries.into_values().collect()
}

pub(super) fn parse_desktop_file(content: &str) -> (Option<String>, Option<String>, bool, bool) {
    let mut in_entry = false;
    let mut name = None;
    let mut exec = None;
    let mut hidden = false;
    let mut gnome_enabled = true;

    for line in content.lines() {
        let trimmed = line.trim();
        if trimmed.starts_with('[') && trimmed.ends_with(']') {
            in_entry = trimmed == "[Desktop Entry]";
            continue;
        }
        if !in_entry || trimmed.starts_with('#') {
            continue;
        }
        if let Some((k, v)) = trimmed.split_once('=') {
            match k.trim() {
                "Name" if name.is_none() => name = Some(v.trim().to_string()),
                "Exec" if exec.is_none() => exec = Some(v.trim().to_string()),
                "Hidden" => hidden = v.trim().eq_ignore_ascii_case("true"),
                "X-GNOME-Autostart-enabled" => {
                    gnome_enabled = !v.trim().eq_ignore_ascii_case("false");
                }
                _ => {}
            }
        }
    }
    (name, exec, hidden, gnome_enabled)
}

pub(super) fn set_desktop_entry_enabled(content: &str, enable: bool) -> String {
    let hidden_val = if enable { "false" } else { "true" };
    let gnome_val = if enable { "true" } else { "false" };

    let mut out: Vec<String> = Vec::new();
    let mut in_entry = false;
    let mut saw_entry = false;
    let mut replaced_hidden = false;
    let mut replaced_gnome = false;

    for line in content.lines() {
        let trimmed = line.trim();
        if trimmed.starts_with('[') && trimmed.ends_with(']') {
            if in_entry {
                if !replaced_hidden {
                    out.push(format!("Hidden={hidden_val}"));
                    replaced_hidden = true;
                }
                if !replaced_gnome {
                    out.push(format!("X-GNOME-Autostart-enabled={gnome_val}"));
                    replaced_gnome = true;
                }
            }
            in_entry = trimmed == "[Desktop Entry]";
            if in_entry {
                saw_entry = true;
            }
            out.push(line.to_string());
            continue;
        }

        if in_entry && let Some((k, _)) = trimmed.split_once('=') {
            match k.trim() {
                "Hidden" => {
                    out.push(format!("Hidden={hidden_val}"));
                    replaced_hidden = true;
                    continue;
                }
                "X-GNOME-Autostart-enabled" => {
                    out.push(format!("X-GNOME-Autostart-enabled={gnome_val}"));
                    replaced_gnome = true;
                    continue;
                }
                _ => {}
            }
        }
        out.push(line.to_string());
    }

    if !saw_entry {
        out.push("[Desktop Entry]".to_string());
    }
    if in_entry || !saw_entry {
        if !replaced_hidden {
            out.push(format!("Hidden={hidden_val}"));
        }
        if !replaced_gnome {
            out.push(format!("X-GNOME-Autostart-enabled={gnome_val}"));
        }
    }

    out.join("\n") + "\n"
}

pub(super) fn collect_linux_users(processes: &[ProcessSnapshot]) -> Vec<UserSessionInfo> {
    struct Agg {
        uid: Option<u32>,
        count: u32,
        cpu: f64,
        mem: u64,
        disk: f64,
        has_disk: bool,
    }
    let mut per_user: BTreeMap<String, Agg> = BTreeMap::new();
    for p in processes {
        let user = p
            .user
            .clone()
            .or_else(|| p.uid.map(|u| format!("uid:{u}")))
            .unwrap_or_else(|| "unknown".to_string());
        let e = per_user.entry(user).or_insert(Agg {
            uid: p.uid,
            count: 0,
            cpu: 0.0,
            mem: 0,
            disk: 0.0,
            has_disk: false,
        });
        e.count = e.count.saturating_add(1);
        if let Some(c) = p.cpu_pct.copied_value() {
            e.cpu += c;
        }
        if let Some(m) = p.memory_working_bytes.copied_value() {
            e.mem = e.mem.saturating_add(m);
        }
        if let Some(r) = p.disk_read_bytes_per_sec.copied_value() {
            e.disk += r;
            e.has_disk = true;
        }
        if let Some(w) = p.disk_write_bytes_per_sec.copied_value() {
            e.disk += w;
            e.has_disk = true;
        }
    }

    // Try loginctl sessions first; fall back cleanly to UID process aggregation (works inside containers).
    let mut loginctl_cmd = Command::new("loginctl");
    loginctl_cmd.args(["list-sessions", "--no-legend", "--no-pager"]);
    if let Ok(out) = run_command_with_timeout(&mut loginctl_cmd, Duration::from_secs(3))
        && out.status.success()
    {
        let mut sessions = Vec::new();
        for line in String::from_utf8_lossy(&out.stdout).lines() {
            let cols: Vec<&str> = line.split_whitespace().collect();
            if cols.len() >= 3 {
                let sid = cols[0].to_string();
                let uid = cols[1].parse::<u32>().ok();
                let username = cols[2].to_string();
                let tty = cols.get(4).map(|s| (*s).to_string());
                let agg = per_user.get(&username);
                sessions.push(UserSessionInfo {
                    session_id: sid,
                    username,
                    domain_or_host: None,
                    uid,
                    tty_or_station: tty,
                    status: "Active".to_string(),
                    process_count: agg.map_or(0, |a| a.count),
                    cpu_pct: MetricValue::available(agg.map_or(0.0, |a| a.cpu.clamp(0.0, 100.0))),
                    memory_bytes: MetricValue::available(agg.map_or(0, |a| a.mem)),
                    disk_bytes_per_sec: match agg {
                        Some(a) if a.has_disk => MetricValue::available(a.disk),
                        _ => MetricValue::temporarily_unavailable(),
                    },
                    network_bytes_per_sec: MetricValue::unsupported(),
                });
            }
        }
        if !sessions.is_empty() {
            return sessions;
        }
    }

    per_user
        .into_iter()
        .filter(|(_, a)| a.uid.is_none_or(|u| u == 0 || u >= 1000))
        .map(|(username, a)| UserSessionInfo {
            session_id: a
                .uid
                .map_or_else(|| "uid".to_string(), |u| format!("uid-{u}")),
            username,
            domain_or_host: None,
            uid: a.uid,
            tty_or_station: None,
            status: "Active".to_string(),
            process_count: a.count,
            cpu_pct: MetricValue::available(a.cpu.clamp(0.0, 100.0)),
            memory_bytes: MetricValue::available(a.mem),
            disk_bytes_per_sec: if a.has_disk {
                MetricValue::available(a.disk)
            } else {
                MetricValue::temporarily_unavailable()
            },
            network_bytes_per_sec: MetricValue::unsupported(),
        })
        .collect()
}

pub(super) fn collect_systemd_services() -> Vec<ServiceInfo> {
    let mut services = Vec::new();
    collect_systemd_scope_services("system", &mut services);
    collect_systemd_scope_services("user", &mut services);
    services
}

fn collect_systemd_scope_services(scope: &str, services: &mut Vec<ServiceInfo>) {
    let mut cmd = Command::new("systemctl");
    if scope == "user" {
        cmd.arg("--user");
    }
    cmd.args([
        "--no-ask-password",
        "list-units",
        "--type=service",
        "--all",
        "--no-legend",
        "--no-pager",
        "--plain",
    ]);
    let Ok(out) = run_command_with_timeout(&mut cmd, Duration::from_secs(3)) else {
        return;
    };
    if !out.status.success() {
        return;
    }

    for line in String::from_utf8_lossy(&out.stdout).lines() {
        let mut parts = line.split_whitespace();
        let Some(unit) = parts.next() else {
            continue;
        };
        let load = parts.next().unwrap_or("loaded");
        let active = parts.next().unwrap_or("unknown");
        let sub = parts.next().unwrap_or("");
        let desc: String = parts.collect::<Vec<_>>().join(" ");
        let running = active == "active" && sub == "running";
        let masked_or_not_found = load == "masked" || load == "not-found";

        services.push(ServiceInfo {
            name: unit.to_string(),
            display_name: unit.trim_end_matches(".service").to_string(),
            description: (!desc.is_empty()).then_some(desc),
            pid: None,
            status: if sub.is_empty() {
                active.to_string()
            } else {
                format!("{active} ({sub})")
            },
            startup_type: "systemd".to_string(),
            domain: scope.to_string(),
            is_read_only: masked_or_not_found,
            can_start: !running && !masked_or_not_found,
            can_stop: running,
            can_restart: running && !masked_or_not_found,
            group: None,
        });
    }
}
