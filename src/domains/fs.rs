//! File and shell operations: recycle bin, timestamps, shortcuts.

use serde_json::{Value, json};
use windows::Win32::Foundation::{FILETIME, HWND};
use windows::Win32::Storage::FileSystem::{
    CreateFileW, FILE_FLAGS_AND_ATTRIBUTES, FILE_SHARE_DELETE, FILE_SHARE_READ, FILE_SHARE_WRITE,
    FILE_WRITE_ATTRIBUTES, GetFileTime, OPEN_EXISTING, SetFileTime,
};
use windows::Win32::System::Com::{
    CLSCTX_ALL, COINIT_APARTMENTTHREADED, CoCreateInstance, CoInitializeEx, CoUninitialize,
    IPersistFile,
};
use windows::Win32::System::Time::{
    GetTimeZoneInformation, SystemTimeToFileTime, TIME_ZONE_INFORMATION,
    TzSpecificLocalTimeToSystemTime,
};
use windows::Win32::UI::Shell::{
    FO_DELETE, FOF_ALLOWUNDO, FOF_NOCONFIRMATION, FOF_NOERRORUI, FOF_SILENT, IShellLinkW,
    SHERB_NOCONFIRMATION, SHERB_NOPROGRESSUI, SHERB_NOSOUND, SHEmptyRecycleBinW, SHFILEOPSTRUCTW,
    SHFileOperationW, ShellLink,
};
use windows::core::{HSTRING, Interface, PCWSTR};

use crate::error::{Result, WinError};
use crate::util::{to_wide, win32_err};

pub fn empty_trash() -> Result<Value> {
    let flags = SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND;
    unsafe { SHEmptyRecycleBinW(None, PCWSTR::null(), flags) }
        .map_err(|e| win32_err("SHEmptyRecycleBinW", &e))?;
    Ok(json!({ "emptied": true }))
}

/// Move paths to the recycle bin. One shell operation for the whole batch so
/// the user sees a single undo unit.
pub fn trash(paths: &[std::path::PathBuf]) -> Result<Value> {
    if paths.is_empty() {
        return Err(WinError::InvalidInput("no paths given".into()));
    }

    let mut from: Vec<u16> = Vec::new();
    for path in paths {
        let absolute = std::path::absolute(path).map_err(|e| WinError::Io(e.to_string()))?;
        if !absolute.exists() {
            return Err(WinError::NotFound(absolute.display().to_string()));
        }
        from.extend(absolute.to_string_lossy().encode_utf16());
        from.push(0);
    }
    from.push(0);

    let flags = (FOF_ALLOWUNDO.0 | FOF_NOCONFIRMATION.0 | FOF_SILENT.0 | FOF_NOERRORUI.0) as u16;

    let mut op = SHFILEOPSTRUCTW {
        hwnd: HWND::default(),
        wFunc: FO_DELETE,
        pFrom: PCWSTR(from.as_ptr()),
        pTo: PCWSTR::null(),
        fFlags: flags,
        ..Default::default()
    };

    let rc = unsafe { SHFileOperationW(&mut op) };
    if rc != 0 {
        return Err(WinError::InvalidInput(format!(
            "shell file operation failed with code {rc}"
        )));
    }
    if op.fAnyOperationsAborted.as_bool() {
        return Err(WinError::Cancelled);
    }

    Ok(json!({
        "trashed": paths
            .iter()
            .map(|p| p.display().to_string())
            .collect::<Vec<_>>(),
        "count": paths.len(),
        "recoverable": true,
    }))
}

fn parse_time(raw: &str) -> Result<FILETIME> {
    let text = raw.trim();

    if text.eq_ignore_ascii_case("now") {
        let ft = unsafe { windows::Win32::System::SystemInformation::GetSystemTimeAsFileTime() };
        return Ok(ft);
    }

    if text.chars().all(|c| c.is_ascii_digit()) {
        let unix: u64 = text
            .parse()
            .map_err(|_| WinError::InvalidInput(format!("`{raw}` is not a unix timestamp")))?;
        // 11644473600 = seconds between 1601-01-01 and 1970-01-01.
        let ticks = (unix + 11_644_473_600).saturating_mul(10_000_000);
        return Ok(FILETIME {
            dwLowDateTime: (ticks & 0xFFFF_FFFF) as u32,
            dwHighDateTime: (ticks >> 32) as u32,
        });
    }

    // Accept `YYYY-MM-DDTHH:MM:SS` and the space-separated variant, interpreted
    // as local time because that is what a caller means by "when I wrote it".
    let normalized = text.replace('T', " ");
    let (date, time) = normalized
        .split_once(' ')
        .ok_or_else(|| WinError::InvalidInput(format!("cannot parse time `{raw}`")))?;

    let mut d = date.split('-');
    let mut t = time.split(':');
    let year: u16 = next_num(&mut d, raw)?;
    let month: u16 = next_num(&mut d, raw)?;
    let day: u16 = next_num(&mut d, raw)?;
    let hour: u16 = next_num(&mut t, raw)?;
    let minute: u16 = next_num(&mut t, raw)?;
    let second: u16 = t
        .next()
        .map(|s| {
            s.split('.')
                .next()
                .unwrap_or("0")
                .parse::<u16>()
                .unwrap_or(0)
        })
        .unwrap_or(0);

    let local = windows::Win32::Foundation::SYSTEMTIME {
        wYear: year,
        wMonth: month,
        wDay: day,
        wHour: hour,
        wMinute: minute,
        wSecond: second,
        ..Default::default()
    };

    let mut tz = TIME_ZONE_INFORMATION::default();
    unsafe { GetTimeZoneInformation(&mut tz) };

    let mut utc = windows::Win32::Foundation::SYSTEMTIME::default();
    unsafe { TzSpecificLocalTimeToSystemTime(Some(&tz), &local, &mut utc) }
        .map_err(|_| WinError::InvalidInput(format!("`{raw}` is not a valid local time")))?;

    let mut ft = FILETIME::default();
    unsafe { SystemTimeToFileTime(&utc, &mut ft) }
        .map_err(|_| WinError::InvalidInput(format!("`{raw}` could not be converted")))?;
    Ok(ft)
}

fn next_num<'a>(iter: &mut impl Iterator<Item = &'a str>, raw: &str) -> Result<u16> {
    iter.next()
        .and_then(|s| s.parse::<u16>().ok())
        .ok_or_else(|| WinError::InvalidInput(format!("cannot parse time `{raw}`")))
}

pub fn touch_time(
    path: &std::path::Path,
    created: Option<&str>,
    modified: Option<&str>,
    accessed: Option<&str>,
) -> Result<Value> {
    let wide = to_wide(&path.to_string_lossy());
    let handle = unsafe {
        CreateFileW(
            PCWSTR(wide.as_ptr()),
            FILE_WRITE_ATTRIBUTES.0,
            FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            None,
            OPEN_EXISTING,
            FILE_FLAGS_AND_ATTRIBUTES(0),
            None,
        )
    }
    .map_err(|_| {
        if path.exists() {
            WinError::AccessDenied(path.display().to_string())
        } else {
            WinError::NotFound(path.display().to_string())
        }
    })?;

    // Parse every timestamp up front: a malformed argument must never leave the
    // file with a half-applied set of timestamps.
    let creation = created.map(parse_time).transpose()?;
    let accessed_ft = accessed.map(parse_time).transpose()?;
    let modified_ft = modified.map(parse_time).transpose()?;
    let to_write = creation.is_some() || accessed_ft.is_some() || modified_ft.is_some();

    let written = if to_write {
        unsafe {
            SetFileTime(
                handle,
                creation.as_ref().map(|f| f as *const FILETIME),
                accessed_ft.as_ref().map(|f| f as *const FILETIME),
                modified_ft.as_ref().map(|f| f as *const FILETIME),
            )
        }
        .map_err(|e| win32_err("SetFileTime", &e))
    } else {
        Ok(())
    };

    // Read back through the same handle so a read and a write report an
    // identical shape: three unix timestamps plus a flag saying what we did.
    let mut c = FILETIME::default();
    let mut a = FILETIME::default();
    let mut w = FILETIME::default();
    let read = unsafe { GetFileTime(handle, Some(&mut c), Some(&mut a), Some(&mut w)) };
    unsafe {
        let _ = windows::Win32::Foundation::CloseHandle(handle);
    }

    written?;
    read.map_err(|e| win32_err("GetFileTime", &e))?;

    Ok(json!({
        "path": path.display().to_string(),
        "created": filetime_to_unix(c),
        "accessed": filetime_to_unix(a),
        "modified": filetime_to_unix(w),
        "applied": to_write,
    }))
}

fn filetime_to_unix(ft: FILETIME) -> u64 {
    let ticks = ((ft.dwHighDateTime as u64) << 32) | ft.dwLowDateTime as u64;
    ticks / 10_000_000 - 11_644_473_600
}

pub fn shortcut(
    target: &std::path::Path,
    link: &std::path::Path,
    args: Option<&str>,
    workdir: Option<&std::path::Path>,
    icon: Option<&str>,
) -> Result<Value> {
    if !target.exists() {
        return Err(WinError::NotFound(target.display().to_string()));
    }

    unsafe {
        let _ = CoInitializeEx(None, COINIT_APARTMENTTHREADED);
    }

    let build = || -> Result<()> {
        let shell_link: IShellLinkW = unsafe { CoCreateInstance(&ShellLink, None, CLSCTX_ALL) }
            .map_err(|e| win32_err("CoCreateInstance(ShellLink)", &e))?;

        let target_w = HSTRING::from(target.to_string_lossy().to_string());
        unsafe { shell_link.SetPath(&target_w) }
            .map_err(|e| win32_err("IShellLink::SetPath", &e))?;

        if let Some(a) = args {
            let args_w = HSTRING::from(a);
            unsafe { shell_link.SetArguments(&args_w) }
                .map_err(|e| win32_err("IShellLink::SetArguments", &e))?;
        }
        if let Some(dir) = workdir {
            let dir_w = HSTRING::from(dir.to_string_lossy().to_string());
            unsafe { shell_link.SetWorkingDirectory(&dir_w) }
                .map_err(|e| win32_err("IShellLink::SetWorkingDirectory", &e))?;
        }
        if let Some(ic) = icon {
            let (file, index) = ic.rsplit_once(',').unwrap_or((ic, "0"));
            let icon_w = HSTRING::from(file);
            let idx = index.trim().parse::<i32>().unwrap_or(0);
            unsafe { shell_link.SetIconLocation(&icon_w, idx) }
                .map_err(|e| win32_err("IShellLink::SetIconLocation", &e))?;
        }

        let persist: IPersistFile = shell_link
            .cast()
            .map_err(|e| win32_err("IShellLink cast to IPersistFile", &e))?;
        let link_w = HSTRING::from(link.to_string_lossy().to_string());
        unsafe { persist.Save(&link_w, true) }.map_err(|e| win32_err("IPersistFile::Save", &e))?;
        Ok(())
    };

    let outcome = build();
    unsafe { CoUninitialize() };
    outcome?;

    Ok(json!({
        "link": link.display().to_string(),
        "target": target.display().to_string(),
        "created": true,
    }))
}
