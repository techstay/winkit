//! System information, session control and power state.

use serde_json::{Value, json};
use windows::Win32::Foundation::{LPARAM, WPARAM};
use windows::Win32::System::Power::{GetSystemPowerStatus, SYSTEM_POWER_STATUS, SetSuspendState};
use windows::Win32::System::Shutdown::{
    AbortSystemShutdownW, EWX_FORCE, EWX_LOGOFF, EWX_REBOOT, EWX_SHUTDOWN, ExitWindowsEx,
    InitiateSystemShutdownExW, LockWorkStation, SHTDN_REASON_FLAG_PLANNED,
    SHTDN_REASON_MAJOR_APPLICATION, SHTDN_REASON_MINOR_OTHER,
};
use windows::Win32::System::SystemInformation::{
    GetSystemInfo, GetTickCount64, GlobalMemoryStatusEx, MEMORYSTATUSEX, SYSTEM_INFO,
};
use windows::Win32::System::WindowsProgramming::GetComputerNameW;
use windows::Win32::UI::WindowsAndMessaging::{
    HWND_BROADCAST, SMTO_ABORTIFHUNG, SendMessageTimeoutW, WM_SETTINGCHANGE,
};
use windows::core::{PCWSTR, PWSTR};

use crate::domains::reg;
use crate::error::{Result, WinError};
use crate::util::{bytes_human, from_wide, human_duration, is_elevated, win32_err};

const VERSION_KEY: &str = r"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
const CPU_KEY: &str = r"HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0";

pub fn hostname() -> String {
    let mut buf = [0u16; 256];
    let mut len = buf.len() as u32;
    let ok = unsafe { GetComputerNameW(Some(PWSTR(buf.as_mut_ptr())), &mut len) };
    if ok.is_err() {
        return "unknown".into();
    }
    from_wide(&buf[..len as usize])
}

pub fn logical_processors() -> u32 {
    let mut info = SYSTEM_INFO::default();
    unsafe { GetSystemInfo(&mut info) };
    info.dwNumberOfProcessors.max(1)
}

pub fn uptime_seconds() -> u64 {
    (unsafe { GetTickCount64() }) / 1000
}

fn memory() -> (u64, u64) {
    let mut status = MEMORYSTATUSEX {
        dwLength: std::mem::size_of::<MEMORYSTATUSEX>() as u32,
        ..Default::default()
    };
    if unsafe { GlobalMemoryStatusEx(&mut status) }.is_err() {
        return (0, 0);
    }
    (status.ullTotalPhys, status.ullAvailPhys)
}

pub fn info() -> Result<Value> {
    let (total, avail) = memory();
    let used_pct = if total > 0 {
        ((total - avail) as f64 / total as f64 * 100.0).round() as u32
    } else {
        0
    };

    let product = reg::get_string(VERSION_KEY, "ProductName").unwrap_or_else(|| "Windows".into());
    let display = reg::get_string(VERSION_KEY, "DisplayVersion").unwrap_or_default();
    let build = reg::get_string(VERSION_KEY, "CurrentBuild").unwrap_or_default();
    let ubr = reg::get_u32(VERSION_KEY, "UBR").unwrap_or(0);

    // ProductName still says "Windows 10" on Windows 11; the build number is the
    // only reliable discriminator.
    let build_number: u32 = build
        .split('.')
        .next()
        .and_then(|s| s.parse().ok())
        .unwrap_or(0);
    let os_name = if build_number >= 22_000 {
        product.replace("Windows 10", "Windows 11")
    } else {
        product
    };

    let cpu = reg::get_string(CPU_KEY, "ProcessorNameString")
        .map(|s| s.trim().to_string())
        .unwrap_or_else(|| "unknown".into());

    let uptime = uptime_seconds();

    Ok(json!({
        "hostname": hostname(),
        "os": {
            "name": os_name,
            "version": display,
            "build": if ubr > 0 { format!("{build}.{ubr}") } else { build },
            "arch": std::env::consts::ARCH,
        },
        "cpu": {
            "name": cpu,
            "logical_processors": logical_processors(),
        },
        "memory": {
            "total_bytes": total,
            "available_bytes": avail,
            "total_human": bytes_human(total),
            "used_percent": used_pct,
        },
        "uptime_seconds": uptime,
        "uptime_human": human_duration(uptime),
        "elevated": is_elevated(),
    }))
}

pub fn battery() -> Result<Value> {
    let mut status = SYSTEM_POWER_STATUS::default();
    unsafe { GetSystemPowerStatus(&mut status) }
        .map_err(|e| win32_err("GetSystemPowerStatus", &e))?;

    if status.BatteryFlag == 128 {
        return Ok(json!({
            "present": false,
            "ac_online": status.ACLineStatus == 1,
        }));
    }

    let percent = if status.BatteryLifePercent == 255 {
        Value::Null
    } else {
        json!(status.BatteryLifePercent)
    };

    Ok(json!({
        "present": true,
        "ac_online": status.ACLineStatus == 1,
        "percent": percent,
        "charging": status.BatteryFlag & 8 != 0,
        "low": status.BatteryFlag & 2 != 0,
        "critical": status.BatteryFlag & 4 != 0,
        "seconds_left": if status.BatteryLifeTime == u32::MAX { Value::Null } else { json!(status.BatteryLifeTime) },
    }))
}

pub fn uptime() -> Result<Value> {
    let secs = uptime_seconds();
    Ok(json!({
        "seconds": secs,
        "human": human_duration(secs),
        "booted_at": boot_time_iso(secs),
    }))
}

fn boot_time_iso(uptime_secs: u64) -> String {
    let boot = crate::util::unix_now().saturating_sub(uptime_secs);
    crate::util::unix_to_local_iso(boot)
}

pub fn lock() -> Result<Value> {
    unsafe { LockWorkStation() }.map_err(|e| win32_err("LockWorkStation", &e))?;
    Ok(json!({ "action": "lock" }))
}

/// Sign the interactive user out. Unlike `shutdown`, this leaves the machine
/// running and every other session untouched.
pub fn logoff() -> Result<Value> {
    unsafe { ExitWindowsEx(EWX_LOGOFF, reason()) }.map_err(|_| failed("ExitWindowsEx"))?;
    Ok(json!({ "action": "logoff" }))
}

/// Broadcast `WM_SETTINGCHANGE` so running applications re-read the registry.
///
/// `env set` already does this for environment variables; exposing it directly
/// is what makes an out-of-band `reg set` take effect without a re-login.
pub fn refresh() -> Result<Value> {
    let mut result = 0usize;
    let sent = unsafe {
        SendMessageTimeoutW(
            HWND_BROADCAST,
            WM_SETTINGCHANGE,
            WPARAM(0),
            LPARAM(0),
            SMTO_ABORTIFHUNG,
            2000,
            Some(&mut result),
        )
    };
    if sent.0 == 0 {
        return Err(crate::util::win32("SendMessageTimeoutW"));
    }
    Ok(json!({ "broadcast": true, "message": "WM_SETTINGCHANGE" }))
}

pub fn sleep() -> Result<Value> {
    if unsafe { SetSuspendState(false, false, false) } {
        Ok(json!({ "action": "sleep" }))
    } else {
        Err(crate::util::win32("SetSuspendState"))
    }
}

pub fn hibernate() -> Result<Value> {
    if unsafe { SetSuspendState(true, false, false) } {
        Ok(json!({ "action": "hibernate" }))
    } else {
        Err(WinError::Unsupported(
            "hibernation is disabled on this host (run `powercfg /hibernate on` as administrator)"
                .into(),
        ))
    }
}

fn reason() -> windows::Win32::System::Shutdown::SHUTDOWN_REASON {
    SHTDN_REASON_MAJOR_APPLICATION | SHTDN_REASON_MINOR_OTHER | SHTDN_REASON_FLAG_PLANNED
}

pub fn shutdown(in_secs: u64, force: bool, abort: bool) -> Result<Value> {
    if abort {
        unsafe { AbortSystemShutdownW(PCWSTR::null()) }
            .map_err(|_| crate::util::win32("AbortSystemShutdownW"))?;
        return Ok(json!({ "action": "abort" }));
    }

    if in_secs == 0 {
        let flags = if force {
            EWX_SHUTDOWN | EWX_FORCE
        } else {
            EWX_SHUTDOWN
        };
        unsafe { ExitWindowsEx(flags, reason()) }.map_err(|_| failed("ExitWindowsEx"))?;
    } else {
        unsafe {
            InitiateSystemShutdownExW(
                PCWSTR::null(),
                PCWSTR::null(),
                in_secs as u32,
                force,
                false,
                reason(),
            )
        }
        .map_err(|_| failed("InitiateSystemShutdownExW"))?;
    }

    Ok(json!({ "action": "shutdown", "in_seconds": in_secs, "force": force }))
}

pub fn restart(in_secs: u64, force: bool) -> Result<Value> {
    if in_secs == 0 {
        let flags = if force {
            EWX_REBOOT | EWX_FORCE
        } else {
            EWX_REBOOT
        };
        unsafe { ExitWindowsEx(flags, reason()) }.map_err(|_| failed("ExitWindowsEx"))?;
    } else {
        unsafe {
            InitiateSystemShutdownExW(
                PCWSTR::null(),
                PCWSTR::null(),
                in_secs as u32,
                force,
                true,
                reason(),
            )
        }
        .map_err(|_| failed("InitiateSystemShutdownExW"))?;
    }

    Ok(json!({ "action": "restart", "in_seconds": in_secs, "force": force }))
}

fn failed(api: &'static str) -> WinError {
    let code = unsafe { windows::Win32::Foundation::GetLastError().0 };
    if code == 1314 {
        WinError::AccessDenied(format!("{api} requires the shutdown privilege"))
    } else {
        WinError::Win32 { api, code }
    }
}
