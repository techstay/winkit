//! Process enumeration and termination.

use std::collections::HashMap;
use std::time::{Duration, Instant};

use serde_json::{Value, json};
use windows::Win32::Foundation::{CloseHandle, FILETIME, HANDLE};
use windows::Win32::System::Diagnostics::ToolHelp::{
    CreateToolhelp32Snapshot, PROCESSENTRY32W, Process32FirstW, Process32NextW, TH32CS_SNAPPROCESS,
};
use windows::Win32::System::ProcessStatus::{GetProcessMemoryInfo, PROCESS_MEMORY_COUNTERS};
use windows::Win32::System::Threading::{
    ABOVE_NORMAL_PRIORITY_CLASS, BELOW_NORMAL_PRIORITY_CLASS, GetPriorityClass, GetProcessTimes,
    HIGH_PRIORITY_CLASS, IDLE_PRIORITY_CLASS, NORMAL_PRIORITY_CLASS, OpenProcess,
    PROCESS_CREATION_FLAGS, PROCESS_QUERY_LIMITED_INFORMATION, PROCESS_SET_INFORMATION,
    PROCESS_TERMINATE, REALTIME_PRIORITY_CLASS, SetPriorityClass, TerminateProcess,
};

use crate::cli::{Priority, SortKey};
use crate::error::{Result, WinError};
use crate::util::{bytes_human, from_wide, matches_selector, win32_err};

/// Processes whose termination reliably breaks a live session. Refusing these
/// by default is the difference between a tool and a footgun.
const PROTECTED: &[&str] = &[
    "system",
    "registry",
    "smss.exe",
    "csrss.exe",
    "wininit.exe",
    "winlogon.exe",
    "services.exe",
    "lsass.exe",
    "svchost.exe",
];

/// Pids 0 and 4 are the idle process and the System process. They have no image
/// name to match against — pid 0 shows up as `[System Process]`, which the name
/// list above cannot catch — and terminating pid 0 is not a thing Windows allows.
const PROTECTED_PIDS: [u32; 2] = [0, 4];

#[derive(Clone)]
struct Process {
    pid: u32,
    ppid: u32,
    name: String,
    threads: u32,
    memory: u64,
    cpu_seconds: f64,
}

fn filetime_ticks(ft: FILETIME) -> u64 {
    ((ft.dwHighDateTime as u64) << 32) | ft.dwLowDateTime as u64
}

fn sample(handle: HANDLE) -> (u64, f64) {
    let mut counters = PROCESS_MEMORY_COUNTERS {
        cb: std::mem::size_of::<PROCESS_MEMORY_COUNTERS>() as u32,
        ..Default::default()
    };
    let memory = if unsafe { GetProcessMemoryInfo(handle, &mut counters, counters.cb) }.is_ok() {
        counters.WorkingSetSize as u64
    } else {
        0
    };

    let (mut created, mut exited, mut kernel, mut user) = (
        FILETIME::default(),
        FILETIME::default(),
        FILETIME::default(),
        FILETIME::default(),
    );
    let cpu =
        if unsafe { GetProcessTimes(handle, &mut created, &mut exited, &mut kernel, &mut user) }
            .is_ok()
        {
            // FILETIME ticks are 100 ns.
            (filetime_ticks(kernel) + filetime_ticks(user)) as f64 / 10_000_000.0
        } else {
            0.0
        };

    (memory, cpu)
}

fn enumerate() -> Vec<Process> {
    let mut out = Vec::new();
    let Ok(snapshot) = (unsafe { CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0) }) else {
        return out;
    };

    let mut entry = PROCESSENTRY32W {
        dwSize: std::mem::size_of::<PROCESSENTRY32W>() as u32,
        ..Default::default()
    };

    if unsafe { Process32FirstW(snapshot, &mut entry) }.is_ok() {
        loop {
            let name = from_wide(&entry.szExeFile);
            let pid = entry.th32ProcessID;

            let (memory, cpu_seconds) =
                match unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) } {
                    Ok(handle) => {
                        let result = sample(handle);
                        unsafe {
                            let _ = CloseHandle(handle);
                        }
                        result
                    }
                    Err(_) => (0, 0.0),
                };

            out.push(Process {
                pid,
                ppid: entry.th32ParentProcessID,
                name,
                threads: entry.cntThreads,
                memory,
                cpu_seconds,
            });

            if unsafe { Process32NextW(snapshot, &mut entry) }.is_err() {
                break;
            }
        }
    }

    unsafe {
        let _ = CloseHandle(snapshot);
    }
    out
}

/// Window used to turn two cumulative CPU-time readings into a rate.
///
/// `GetProcessTimes` only reports total CPU time since the process started, and
/// sorting by that puts whatever has been running longest on top — a browser
/// open for two days always outranks the thing currently pinning a core. A rate
/// needs two samples, so `--sort cpu` pays this window once.
const CPU_SAMPLE: Duration = Duration::from_millis(250);

/// Per-process CPU usage as a percentage of the whole machine, which is the
/// number Task Manager shows: one saturated core on an 8-core box is 12.5%.
fn cpu_percent() -> HashMap<u32, f64> {
    let before: HashMap<u32, f64> = enumerate()
        .into_iter()
        .map(|p| (p.pid, p.cpu_seconds))
        .collect();

    let started = Instant::now();
    std::thread::sleep(CPU_SAMPLE);
    let after = enumerate();
    let elapsed = started.elapsed().as_secs_f64().max(0.001);
    let cores = f64::from(crate::domains::sys::logical_processors().max(1));

    let mut rates = HashMap::with_capacity(after.len());
    for process in after {
        // A pid that was not in the first sample is newly created; its delta is
        // unknown, not zero, but zero is the safe answer for a display.
        let delta = before
            .get(&process.pid)
            .map(|prev| (process.cpu_seconds - prev).max(0.0))
            .unwrap_or(0.0);
        rates.insert(process.pid, delta / elapsed * 100.0 / cores);
    }
    rates
}

pub fn list(filter: Option<&str>, sort: SortKey, limit: usize) -> Result<Value> {
    let mut list = enumerate();
    if let Some(f) = filter {
        let needle = f.to_lowercase();
        list.retain(|p| p.name.to_lowercase().contains(&needle));
    }

    // Only the CPU sort needs the second sample; memory and name sorts must stay
    // instant, so the cost is paid where it buys something.
    let rates = (sort == SortKey::Cpu).then(cpu_percent);

    match sort {
        SortKey::Memory => list.sort_by_key(|a| std::cmp::Reverse(a.memory)),
        SortKey::Cpu => list.sort_by(|a, b| {
            let rate = |p: &Process| rates.as_ref().and_then(|r| r.get(&p.pid)).copied();
            rate(b)
                .partial_cmp(&rate(a))
                .unwrap_or(std::cmp::Ordering::Equal)
        }),
        SortKey::Name => list.sort_by_key(|a| a.name.to_lowercase()),
        SortKey::Pid => list.sort_by_key(|p| p.pid),
    }

    let truncated = list.len().saturating_sub(limit);
    list.truncate(limit.max(1));

    Ok(json!({
        "count": list.len(),
        "truncated": truncated,
        "processes": list
            .iter()
            .map(|p| {
                let percent = rates
                    .as_ref()
                    .and_then(|r| r.get(&p.pid))
                    .map(|v| (v * 10.0).round() / 10.0);
                json!({
                    "pid": p.pid,
                    "ppid": p.ppid,
                    "name": p.name,
                    "threads": p.threads,
                    "memory_bytes": p.memory,
                    "memory_human": bytes_human(p.memory),
                    "cpu_seconds": (p.cpu_seconds * 10.0).round() / 10.0,
                    // Null unless `--sort cpu` asked for the sampling pass:
                    // presenting a stale lifetime total as a rate would be worse
                    // than admitting the field is absent.
                    "cpu_percent": percent,
                })
            })
            .collect::<Vec<_>>(),
    }))
}

/// Resolve a selector to exactly one process. Ambiguity is never guessed away:
/// the namesake list is returned so the caller can retry with `pid:<n>`.
fn resolve(target: &str) -> Result<Process> {
    let mut matches: Vec<Process> = enumerate()
        .into_iter()
        .filter(|p| matches_selector(target, [p.name.as_str()], p.pid))
        .collect();

    if matches.is_empty() {
        return Err(WinError::NotFound(format!("process `{target}`")));
    }
    if matches.len() > 1 {
        let sample = matches
            .iter()
            .take(6)
            .map(|p| format!("{} (pid {})", p.name, p.pid))
            .collect::<Vec<_>>()
            .join("; ");
        return Err(WinError::InvalidInput(format!(
            "`{target}` matches {} processes; pass `pid:<n>` or a bare pid: {sample}",
            matches.len()
        )));
    }

    // Exactly one match: the two guards above cover empty and ambiguous.
    Ok(matches.remove(0))
}

pub fn kill(target: &str, force: bool) -> Result<Value> {
    let process = resolve(target)?;
    let lowered = process.name.to_lowercase();
    let critical = PROTECTED_PIDS.contains(&process.pid) || PROTECTED.iter().any(|p| *p == lowered);
    if !force && critical {
        return Err(WinError::AccessDenied(format!(
            "`{}` (pid {}) is a critical system process; pass --force if you really mean it",
            process.name, process.pid
        )));
    }

    let handle = unsafe { OpenProcess(PROCESS_TERMINATE, false, process.pid) }.map_err(|_| {
        WinError::AccessDenied(format!("opening `{}` (pid {})", process.name, process.pid))
    })?;
    let terminated = unsafe { TerminateProcess(handle, 1) };
    unsafe {
        let _ = CloseHandle(handle);
    }
    terminated.map_err(|e| win32_err("TerminateProcess", &e))?;

    Ok(json!({
        "pid": process.pid,
        "name": process.name,
        "terminated": true,
    }))
}

fn priority_flag(level: Priority) -> PROCESS_CREATION_FLAGS {
    match level {
        Priority::Idle => IDLE_PRIORITY_CLASS,
        Priority::BelowNormal => BELOW_NORMAL_PRIORITY_CLASS,
        Priority::Normal => NORMAL_PRIORITY_CLASS,
        Priority::AboveNormal => ABOVE_NORMAL_PRIORITY_CLASS,
        Priority::High => HIGH_PRIORITY_CLASS,
        Priority::Realtime => REALTIME_PRIORITY_CLASS,
    }
}

fn priority_name(value: u32) -> &'static str {
    const KNOWN: [(u32, &str); 6] = [
        (0x0000_0040, "idle"),
        (0x0000_4000, "below-normal"),
        (0x0000_0020, "normal"),
        (0x0000_8000, "above-normal"),
        (0x0000_0080, "high"),
        (0x0000_0100, "realtime"),
    ];
    KNOWN
        .iter()
        .find(|(flag, _)| *flag == value)
        .map(|(_, name)| *name)
        .unwrap_or("unknown")
}

/// Read a process priority class, or change it when `level` is given.
///
/// Setting `realtime` almost always fails without elevation, so that case is
/// reported as access-denied with the privilege named rather than as a raw
/// Win32 code the caller would have to look up.
pub fn priority(target: &str, level: Option<Priority>) -> Result<Value> {
    let process = resolve(target)?;

    let access = match level {
        Some(_) => PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_INFORMATION,
        None => PROCESS_QUERY_LIMITED_INFORMATION,
    };

    let handle = unsafe { OpenProcess(access, false, process.pid) }.map_err(|_| {
        WinError::AccessDenied(format!("opening `{}` (pid {})", process.name, process.pid))
    })?;

    let previous = unsafe { GetPriorityClass(handle) };
    if previous == 0 {
        unsafe {
            let _ = CloseHandle(handle);
        }
        return Err(crate::util::win32("GetPriorityClass"));
    }

    let applied = match level {
        None => previous,
        Some(want) => {
            let wanted = priority_flag(want).0;
            if wanted == previous {
                // Idempotent: re-applying a value that already holds is not an
                // error, and it keeps `priority` safe to call unconditionally.
                previous
            } else {
                unsafe { SetPriorityClass(handle, priority_flag(want)) }.map_err(|_| {
                    let code = unsafe { windows::Win32::Foundation::GetLastError().0 };
                    if code == 5 || want == Priority::Realtime {
                        WinError::AccessDenied(format!(
                            "changing `{}` to {} priority needs SeIncreaseBasePriority; run elevated",
                            process.name,
                            want.as_str()
                        ))
                    } else {
                        WinError::Win32 { api: "SetPriorityClass", code }
                    }
                })?;
                wanted
            }
        }
    };

    unsafe {
        let _ = CloseHandle(handle);
    }

    Ok(json!({
        "pid": process.pid,
        "name": process.name,
        "priority": priority_name(applied),
        "previous": priority_name(previous),
        "changed": applied != previous,
    }))
}
