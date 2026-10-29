//! Small Win32 helpers shared by every domain.

use crate::error::{Result, WinError};

/// UTF-16, NUL terminated. The Win32 calling convention for string parameters.
pub fn to_wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

/// Trim at the first NUL and decode lossily: window titles are arbitrary data.
pub fn from_wide(buf: &[u16]) -> String {
    let end = buf.iter().position(|&c| c == 0).unwrap_or(buf.len());
    String::from_utf16_lossy(&buf[..end])
}

/// Capture `GetLastError` immediately after a failed call.
pub fn win32(api: &'static str) -> WinError {
    let code = unpack_hresult(unsafe { windows::Win32::Foundation::GetLastError().0 });
    WinError::Win32 { api, code }
}

/// Convert a `windows::core::Error` into a `WinError`, unwrapping
/// `FACILITY_WIN32` HRESULTs (`0x8007xxxx`) back to their Win32 error code so
/// `WinError::code` can classify `NOT_FOUND` (2, 3) and `ACCESS_DENIED` (5).
pub fn win32_err(api: &'static str, err: &windows::core::Error) -> WinError {
    WinError::Win32 {
        api,
        code: unpack_hresult(err.code().0 as u32),
    }
}

fn unpack_hresult(hr: u32) -> u32 {
    if (hr & 0xFFFF_0000) == 0x8007_0000 && (hr & 0xFFFF) != 0 {
        hr & 0xFFFF
    } else if hr != 0 {
        hr
    } else {
        unsafe { windows::Win32::Foundation::GetLastError().0 }
    }
}

pub fn now_local_iso() -> String {
    use windows::Win32::System::SystemInformation::GetLocalTime;
    let st = unsafe { GetLocalTime() };
    format!(
        "{:04}-{:02}-{:02}T{:02}:{:02}:{:02}",
        st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond
    )
}

/// Seconds since the Unix epoch, as reported by the system clock.
pub fn unix_now() -> u64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(0)
}

/// Render a unix timestamp as local ISO 8601, using the machine's own timezone
/// rules rather than an offset guessed from the current instant.
pub fn unix_to_local_iso(secs: u64) -> String {
    use windows::Win32::Foundation::{FILETIME, SYSTEMTIME};
    use windows::Win32::System::Time::{FileTimeToSystemTime, SystemTimeToTzSpecificLocalTime};

    let ticks = (secs + 11_644_473_600) * 10_000_000;
    let filetime = FILETIME {
        dwLowDateTime: ticks as u32,
        dwHighDateTime: (ticks >> 32) as u32,
    };

    let mut utc = SYSTEMTIME::default();
    if unsafe { FileTimeToSystemTime(&filetime, &mut utc) }.is_err() {
        return format!("unix:{secs}");
    }

    let mut local = SYSTEMTIME::default();
    let result = unsafe { SystemTimeToTzSpecificLocalTime(None, &utc, &mut local) };
    if result.is_err() {
        return format!("unix:{secs}");
    }

    format!(
        "{:04}-{:02}-{:02}T{:02}:{:02}:{:02}",
        local.wYear, local.wMonth, local.wDay, local.wHour, local.wMinute, local.wSecond
    )
}

/// True when the current process holds an elevated token.
pub fn is_elevated() -> bool {
    use windows::Win32::Security::{
        CheckTokenMembership, CreateWellKnownSid, PSID, WinBuiltinAdministratorsSid,
    };
    use windows::core::BOOL;

    // SECURITY_MAX_SID_SIZE is 68 bytes; the administrator SID is well under it.
    let mut sid = [0u8; 68];
    let mut sid_len = sid.len() as u32;

    unsafe {
        let created = CreateWellKnownSid(
            WinBuiltinAdministratorsSid,
            None,
            Some(PSID(sid.as_mut_ptr().cast())),
            &mut sid_len,
        );
        if created.is_err() {
            return false;
        }
        let mut is_member = BOOL(0);
        let checked = CheckTokenMembership(None, PSID(sid.as_mut_ptr().cast()), &mut is_member);
        checked.is_ok() && is_member.as_bool()
    }
}

/// Render seconds as `3d 04:12:07`.
pub fn human_duration(total_secs: u64) -> String {
    let days = total_secs / 86_400;
    let rem = total_secs % 86_400;
    let (h, m, s) = (rem / 3600, (rem % 3600) / 60, rem % 60);
    if days > 0 {
        format!("{days}d {h:02}:{m:02}:{s:02}")
    } else {
        format!("{h:02}:{m:02}:{s:02}")
    }
}

pub fn bytes_human(n: u64) -> String {
    const UNITS: [&str; 6] = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];
    let mut v = n as f64;
    let mut i = 0;
    while v >= 1024.0 && i < UNITS.len() - 1 {
        v /= 1024.0;
        i += 1;
    }
    if i == 0 {
        format!("{n} B")
    } else {
        format!("{v:.1} {}", UNITS[i])
    }
}

/// Match helper shared by window and process selectors.
///
/// Accepts `pid:1234`, a bare PID, or a case-insensitive substring of the
/// title / process name. Deliberately not a regex engine: one less dependency
/// and one less way for a caller to wedge the tool.
pub fn matches_selector<'a>(
    pattern: &str,
    labels: impl IntoIterator<Item = &'a str>,
    pid: u32,
) -> bool {
    let p = pattern.trim();
    if let Some(rest) = p.strip_prefix("pid:") {
        return rest
            .trim()
            .parse::<u32>()
            .map(|x| x == pid)
            .unwrap_or(false);
    }
    if !p.is_empty() && p.chars().all(|c| c.is_ascii_digit()) {
        if let Ok(x) = p.parse::<u32>() {
            if x == pid {
                return true;
            }
        }
    }
    let needle = p.to_lowercase();
    labels
        .into_iter()
        .any(|l| l.to_lowercase().contains(&needle))
}

/// Bounding box of the virtual desktop, as `(x, y, width, height)`.
///
/// The origin goes negative as soon as a panel sits left of or above the
/// primary one, which is why every coordinate in this tool is signed.
pub fn virtual_screen() -> (i32, i32, i32, i32) {
    use windows::Win32::UI::WindowsAndMessaging::{
        GetSystemMetrics, SM_CXVIRTUALSCREEN, SM_CYVIRTUALSCREEN, SM_XVIRTUALSCREEN,
        SM_YVIRTUALSCREEN,
    };

    unsafe {
        (
            GetSystemMetrics(SM_XVIRTUALSCREEN),
            GetSystemMetrics(SM_YVIRTUALSCREEN),
            GetSystemMetrics(SM_CXVIRTUALSCREEN),
            GetSystemMetrics(SM_CYVIRTUALSCREEN),
        )
    }
}

/// Does a rectangle overlap the virtual desktop?
///
/// Whitespace is not a place. Applications park helper frames far outside every
/// monitor — VS Code keeps a 157x25 singleton window at (-16000, -16000) — and
/// `IsWindowVisible` reports true for them, so visibility alone cannot answer
/// "is this on screen". Rectangle arithmetic can, and unlike `MonitorFromWindow`
/// it is a pure function that can be tested.
pub fn rect_on_screen(
    left: i32,
    top: i32,
    right: i32,
    bottom: i32,
    screen: (i32, i32, i32, i32),
) -> bool {
    let (sx, sy, sw, sh) = screen;
    if sw <= 0 || sh <= 0 {
        // No display reported (session 0, headless): do not hide everything.
        return true;
    }
    right > sx && left < sx + sw && bottom > sy && top < sy + sh
}

/// Broadcast `WM_SETTINGCHANGE` so running applications re-read the registry.
///
/// `env set` needs it for the environment block, and a batch of registry tweaks
/// needs it too: writing `HideFileExt` is invisible until Explorer is told the
/// settings changed. One implementation, because a second copy would drift in
/// its timeout or its `lparam` and nobody would notice which one was right.
pub fn broadcast_setting_change(lparam: Option<&str>) {
    use windows::Win32::Foundation::{LPARAM, WPARAM};
    use windows::Win32::UI::WindowsAndMessaging::{
        HWND_BROADCAST, SMTO_ABORTIFHUNG, SendMessageTimeoutW, WM_SETTINGCHANGE,
    };

    let wide = lparam.map(to_wide);
    let payload = wide
        .as_ref()
        .map(|w| LPARAM(w.as_ptr() as isize))
        .unwrap_or(LPARAM(0));

    let mut result = 0usize;
    unsafe {
        let _ = SendMessageTimeoutW(
            HWND_BROADCAST,
            WM_SETTINGCHANGE,
            WPARAM(0),
            payload,
            SMTO_ABORTIFHUNG,
            1000,
            Some(&mut result),
        );
    }
}

/// Ask a human a yes/no question on the terminal. Agents should pass `--yes`
/// instead; this exists so a person at a keyboard is not forced to.
#[allow(clippy::print_stderr)] // the prompt must reach the terminal, and must block
pub fn confirm(prompt: &str) -> Result<()> {
    use std::io::{BufRead, Write};

    eprint!("{prompt} [y/N] ");
    let _ = std::io::stderr().flush();

    let mut line = String::new();
    std::io::stdin()
        .lock()
        .read_line(&mut line)
        .map_err(|e| WinError::Io(e.to_string()))?;

    let answer = line.trim();
    if answer.eq_ignore_ascii_case("y") || answer.eq_ignore_ascii_case("yes") {
        Ok(())
    } else {
        Err(WinError::Cancelled)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn wide_round_trip_stops_at_nul() {
        let wide = to_wide("chrome.exe");
        assert_eq!(from_wide(&wide), "chrome.exe");
        // Trailing garbage after the terminator must be ignored.
        let mut buf = wide.clone();
        buf.extend_from_slice(&[0x41, 0x42, 0]);
        assert_eq!(from_wide(&buf), "chrome.exe");
    }

    #[test]
    fn selector_accepts_pid_forms() {
        assert!(matches_selector("1234", ["x"], 1234));
        assert!(matches_selector("pid:1234", ["x"], 1234));
        assert!(!matches_selector("pid:1234", ["x"], 5678));
        // A non-numeric remainder is not a pid, and must not panic.
        assert!(!matches_selector("pid:abc", ["x"], 1234));
    }

    #[test]
    fn selector_falls_back_to_substring() {
        assert!(matches_selector("CHROME", ["Google Chrome"], 1));
        assert!(matches_selector("chrome", ["chrome.exe"], 1));
        assert!(!matches_selector("firefox", ["chrome.exe"], 1));
    }

    #[test]
    fn bare_number_also_matches_titles() {
        // A pid-shaped selector that misses the pid still gets a substring try,
        // which is what keeps `win close 2024` working on a "Q4 2024" title.
        assert!(matches_selector("2024", ["Report Q4 2024"], 1));
    }

    #[test]
    fn durations_render_with_days_only_when_present() {
        assert_eq!(human_duration(0), "00:00:00");
        assert_eq!(human_duration(3661), "01:01:01");
        assert_eq!(human_duration(86_400 + 61), "1d 00:01:01");
    }

    #[test]
    fn byte_units_switch_at_1024() {
        assert_eq!(bytes_human(0), "0 B");
        assert_eq!(bytes_human(1023), "1023 B");
        assert_eq!(bytes_human(1024), "1.0 KiB");
        assert_eq!(bytes_human(1024 * 1024), "1.0 MiB");
    }

    #[test]
    fn on_screen_means_overlapping_a_monitor() {
        let screen = (0, 0, 3840, 1380);
        assert!(rect_on_screen(100, 100, 900, 700, screen));
        assert!(rect_on_screen(-7, -7, 1933, 1053, screen)); // border overhang
        assert!(rect_on_screen(-1920, 0, 100, 1080, screen)); // mostly off-panel, still visible
        // With no second panel, a window ending exactly at the origin shares no
        // pixel with the desktop.
        assert!(!rect_on_screen(-1920, 0, 0, 1080, screen));

        // Parked far off the virtual desktop: the VS Code singleton frame.
        assert!(!rect_on_screen(-16000, -16000, -15843, -15975, screen));
        assert!(!rect_on_screen(5000, 0, 6000, 900, screen));
    }

    #[test]
    fn a_negative_origin_screen_is_still_a_screen() {
        // A panel to the left of the primary makes the origin negative.
        let screen = (-1920, 0, 5760, 1080);
        assert!(rect_on_screen(-1920, 0, 0, 1080, screen));
        assert!(rect_on_screen(0, 0, 1920, 1080, screen));
        assert!(!rect_on_screen(-9000, 0, -8000, 500, screen));
    }

    #[test]
    fn no_reported_display_hides_nothing() {
        // Better to list every window than to blacklist the machine.
        assert!(rect_on_screen(0, 0, 100, 100, (0, 0, 0, 0)));
    }

    #[test]
    fn facility_win32_hresults_unwrap_to_win32_codes() {
        assert_eq!(unpack_hresult(0x8007_0002), 2);
        assert_eq!(unpack_hresult(0x8007_0003), 3);
        assert_eq!(unpack_hresult(0x8007_0005), 5);
        assert_eq!(unpack_hresult(0x8004_0154), 0x8004_0154);
        assert_eq!(unpack_hresult(87), 87);
    }
}
