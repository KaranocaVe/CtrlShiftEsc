use std::collections::BTreeMap;
use std::fs;
use std::path::PathBuf;
use std::process::Command;

use ctrlshiftesc_core::{
    MetricValue, ProcessSnapshot, ProcessTier, ServiceInfo, StartupAppInfo, UserSessionInfo,
};

pub(super) fn classify_linux_process(
    pid: u32,
    uid: Option<u32>,
    exe_path: Option<&str>,
) -> ProcessTier {
    if pid <= 2 || uid == Some(0) || exe_path.is_none() {
        return ProcessTier::System;
    }
    if let Ok(cg) = fs::read_to_string(format!("/proc/{pid}/cgroup"))
        && cg.contains("app-")
        && cg.contains(".scope")
    {
        return ProcessTier::App;
    }
    if uid.is_some_and(|u| u < 1000) {
        return ProcessTier::System;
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
    if let Ok(out) = Command::new("loginctl")
        .args(["list-sessions", "--no-legend", "--no-pager"])
        .output()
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
    let Ok(out) = cmd
        .args([
            "--no-ask-password",
            "list-units",
            "--type=service",
            "--all",
            "--no-legend",
            "--no-pager",
            "--plain",
        ])
        .output()
    else {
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
