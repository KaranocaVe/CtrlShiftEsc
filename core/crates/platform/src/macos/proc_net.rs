use std::collections::HashMap;
use std::io::Read;
use std::path::Path;
use std::process::{Command, Stdio};
use std::sync::{Arc, Condvar, Mutex};
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};

use ctrlshiftesc_core::safe_counter_rate;

const NETTOP_PATH: &str = "/usr/bin/nettop";
const POLL_INTERVAL: Duration = Duration::from_secs(2);
const NETTOP_TIMEOUT: Duration = Duration::from_secs(4);
const IDLE_PAUSE_THRESHOLD: Duration = Duration::from_secs(15);
const MAX_DELTA_SECS: f64 = 15.0;
const STALE_THRESHOLD: Duration = Duration::from_secs(10);

#[derive(Debug, Default)]
struct SharedNetState {
    rates: HashMap<u32, (f64, f64)>,
    has_baseline: bool,
    updated_at: Option<Instant>,
}

struct WorkerControl {
    stopped: bool,
    last_requested_at: Instant,
}

struct StopSignal {
    control: Mutex<WorkerControl>,
    cvar: Condvar,
}

/// Lightweight, lazy-started, unprivileged per-PID network rate sampler for macOS.
///
/// Uses Apple's signed `/usr/bin/nettop -n -P -x -L 1 -J bytes_in,bytes_out` (~23ms with `-n`,
/// zero DNS lookups, zero root privileges required) on a single background thread with a hard
/// per-invocation timeout and automatic idle sleep when process snapshots are not requested.
pub(super) struct MacProcessNetSampler {
    available: bool,
    shared: Arc<Mutex<SharedNetState>>,
    stop: Arc<StopSignal>,
    worker: Option<JoinHandle<()>>,
}

impl MacProcessNetSampler {
    pub(super) fn new() -> Self {
        Self {
            available: Path::new(NETTOP_PATH).is_file(),
            shared: Arc::new(Mutex::new(SharedNetState::default())),
            stop: Arc::new(StopSignal {
                control: Mutex::new(WorkerControl {
                    stopped: false,
                    last_requested_at: Instant::now(),
                }),
                cvar: Condvar::new(),
            }),
            worker: None,
        }
    }

    pub(super) const fn is_available(&self) -> bool {
        self.available
    }

    /// Returns the latest per-PID `(rx_bytes_per_sec, tx_bytes_per_sec)` map once a valid
    /// monotonic delta baseline has been established, or `None` during initial warmup / unavailability.
    pub(super) fn snapshot(&mut self) -> Option<HashMap<u32, (f64, f64)>> {
        if !self.available {
            return None;
        }

        if let Ok(mut ctrl) = self.stop.control.lock() {
            let was_idle = ctrl.last_requested_at.elapsed() >= IDLE_PAUSE_THRESHOLD;
            ctrl.last_requested_at = Instant::now();
            if was_idle {
                self.stop.cvar.notify_all();
            }
        }

        if self.worker.is_none() {
            self.start_worker();
        }

        let guard = self.shared.lock().ok()?;
        if !guard.has_baseline {
            return None;
        }
        if guard
            .updated_at
            .is_none_or(|ts| ts.elapsed() > STALE_THRESHOLD)
        {
            return None;
        }
        Some(guard.rates.clone())
    }

    fn start_worker(&mut self) {
        let shared = Arc::clone(&self.shared);
        let stop = Arc::clone(&self.stop);

        if let Ok(handle) = thread::Builder::new()
            .name("cse-macos-nettop".to_string())
            .spawn(move || run_nettop_loop(&shared, &stop))
        {
            self.worker = Some(handle);
        }
    }
}

impl Drop for MacProcessNetSampler {
    fn drop(&mut self) {
        if let Ok(mut ctrl) = self.stop.control.lock() {
            ctrl.stopped = true;
            self.stop.cvar.notify_all();
        }
        if let Some(handle) = self.worker.take() {
            let _ = handle.join();
        }
    }
}

fn is_stopped(stop: &StopSignal) -> bool {
    stop.control.lock().is_ok_and(|g| g.stopped)
}

fn run_nettop_loop(shared: &Mutex<SharedNetState>, stop: &StopSignal) {
    let mut prev_totals: HashMap<u32, (u64, u64)> = HashMap::new();
    let mut prev_ts: Option<Instant> = None;

    loop {
        // Sleep peacefully when no caller has requested process network metrics recently.
        {
            let Ok(mut ctrl) = stop.control.lock() else {
                break;
            };
            while !ctrl.stopped && ctrl.last_requested_at.elapsed() >= IDLE_PAUSE_THRESHOLD {
                prev_ts = None;
                prev_totals.clear();
                if let Ok(mut guard) = shared.lock() {
                    guard.rates.clear();
                    guard.has_baseline = false;
                    guard.updated_at = None;
                }
                ctrl = stop.cvar.wait(ctrl).unwrap_or_else(|e| e.into_inner());
            }
            if ctrl.stopped {
                break;
            }
        }

        if let Some(curr_totals) = run_nettop_once(stop) {
            let now = Instant::now();
            if let Some(last_ts) = prev_ts {
                let dt = now.duration_since(last_ts).as_secs_f64();
                if dt > 0.05 && dt <= MAX_DELTA_SECS {
                    let mut next_rates = HashMap::with_capacity(curr_totals.len());
                    for (&pid, &(rx_tot, tx_tot)) in &curr_totals {
                        if let Some(&(prev_rx, prev_tx)) = prev_totals.get(&pid) {
                            let rx_bps = safe_counter_rate(prev_rx, rx_tot, dt).unwrap_or(0.0);
                            let tx_bps = safe_counter_rate(prev_tx, tx_tot, dt).unwrap_or(0.0);
                            next_rates.insert(pid, (rx_bps, tx_bps));
                        } else {
                            next_rates.insert(pid, (0.0, 0.0));
                        }
                    }

                    if let Ok(mut guard) = shared.lock() {
                        guard.rates = next_rates;
                        guard.has_baseline = true;
                        guard.updated_at = Some(now);
                    }
                } else if dt > MAX_DELTA_SECS {
                    // Sleep/wake gap: invalidate stale rates and re-seed baseline cleanly.
                    if let Ok(mut guard) = shared.lock() {
                        guard.rates.clear();
                        guard.has_baseline = false;
                        guard.updated_at = None;
                    }
                }
            }
            prev_totals = curr_totals;
            prev_ts = Some(now);
        }

        let wait_dur = if prev_ts.is_some() && !shared.lock().is_ok_and(|g| g.has_baseline) {
            Duration::from_secs(1)
        } else {
            POLL_INTERVAL
        };

        if let Ok(guard) = stop.control.lock() {
            if guard.stopped {
                break;
            }
            let (guard, _) = stop
                .cvar
                .wait_timeout(guard, wait_dur)
                .unwrap_or_else(|e| e.into_inner());
            if guard.stopped {
                break;
            }
        } else {
            break;
        }
    }
}

fn run_nettop_once(stop: &StopSignal) -> Option<HashMap<u32, (u64, u64)>> {
    let mut child = Command::new(NETTOP_PATH)
        .args(["-n", "-P", "-x", "-L", "1", "-J", "bytes_in,bytes_out"])
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .spawn()
        .ok()?;

    let stdout_pipe = child.stdout.take();
    let reader = thread::spawn(move || {
        let mut buf = Vec::new();
        if let Some(mut r) = stdout_pipe {
            let _ = r.read_to_end(&mut buf);
        }
        buf
    });

    let deadline = Instant::now() + NETTOP_TIMEOUT;
    let status = loop {
        match child.try_wait() {
            Ok(Some(status)) => break status,
            Ok(None) => {
                if is_stopped(stop) || Instant::now() >= deadline {
                    let _ = child.kill();
                    let _ = child.wait();
                    return None;
                }
                thread::sleep(Duration::from_millis(20));
            }
            Err(_) => {
                let _ = child.kill();
                let _ = child.wait();
                return None;
            }
        }
    };

    if !status.success() {
        let _ = reader.join();
        return None;
    }

    let stdout = reader.join().ok()?;
    let text = String::from_utf8_lossy(&stdout);
    Some(parse_nettop_csv(&text))
}

pub(super) fn parse_nettop_csv(text: &str) -> HashMap<u32, (u64, u64)> {
    let mut out: HashMap<u32, (u64, u64)> = HashMap::new();
    for line in text.lines() {
        let trimmed = line.trim();
        if trimmed.is_empty() || trimmed.starts_with(',') {
            continue;
        }

        let mut parts = trimmed.split(',');
        let Some(name_pid) = parts.next() else {
            continue;
        };
        let Some(rx_str) = parts.next() else {
            continue;
        };
        let Some(tx_str) = parts.next() else {
            continue;
        };

        let Some((_, pid_str)) = name_pid.rsplit_once('.') else {
            continue;
        };
        let Ok(pid) = pid_str.trim().parse::<u32>() else {
            continue;
        };
        if pid == 0 {
            continue;
        }

        let rx = rx_str.trim().parse::<u64>().unwrap_or(0);
        let tx = tx_str.trim().parse::<u64>().unwrap_or(0);
        let entry = out.entry(pid).or_insert((0, 0));
        entry.0 = entry.0.saturating_add(rx);
        entry.1 = entry.1.saturating_add(tx);
    }
    out
}

#[cfg(test)]
mod tests {
    use super::parse_nettop_csv;

    #[test]
    fn parses_nettop_csv_with_spaces_and_dots_in_process_names() {
        let sample = "\
,bytes_in,bytes_out,
Microsoft Edge .792,707471961,7459434,
com.apple.WebKit.1234,1024,2048,
WeChat.703,3328699,1690072,
invalid_line_without_pid,10,20,
";
        let parsed = parse_nettop_csv(sample);
        assert_eq!(parsed.get(&792), Some(&(707_471_961, 7_459_434)));
        assert_eq!(parsed.get(&1234), Some(&(1024, 2048)));
        assert_eq!(parsed.get(&703), Some(&(3_328_699, 1_690_072)));
        assert_eq!(parsed.len(), 3);
    }

    #[test]
    fn parses_nettop_csv_edge_cases_duplicate_pids_zero_pid_and_crlf() {
        let sample = "\r\n,bytes_in,bytes_out,\r\nkernel_task.0,999,888,\r\nApp.42,100,200,\r\nApp.42,50,bad,\r\nShortLine.99,10\r\n";
        let parsed = parse_nettop_csv(sample);
        assert!(!parsed.contains_key(&0));
        assert!(!parsed.contains_key(&99));
        assert_eq!(parsed.get(&42), Some(&(150, 200)));
        assert!(parse_nettop_csv("").is_empty());
    }
}
