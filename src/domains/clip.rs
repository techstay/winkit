//! Unicode text on the clipboard.
//!
//! The clipboard is a shared, single-owner resource: another process can hold
//! it for a few milliseconds, so every open is retried rather than failing on
//! the first collision.

use serde_json::{Value, json};
use windows::Win32::Foundation::{HANDLE, HGLOBAL};
use windows::Win32::System::DataExchange::{
    CloseClipboard, EmptyClipboard, GetClipboardData, OpenClipboard, SetClipboardData,
};
use windows::Win32::System::Memory::{GMEM_MOVEABLE, GlobalAlloc, GlobalLock, GlobalUnlock};

use crate::error::{Result, WinError};
use crate::util::{to_wide, win32, win32_err};

/// `CF_UNICODETEXT` from the Win32 clipboard format table.
const CF_UNICODETEXT: u32 = 13;

struct ClipboardGuard;

impl Drop for ClipboardGuard {
    fn drop(&mut self) {
        unsafe {
            let _ = CloseClipboard();
        }
    }
}

fn open() -> Result<ClipboardGuard> {
    let mut last = 0u32;
    for _ in 0..20 {
        let ok = unsafe { OpenClipboard(None) };
        if ok.is_ok() {
            return Ok(ClipboardGuard);
        }
        last = unsafe { windows::Win32::Foundation::GetLastError().0 };
        std::thread::sleep(std::time::Duration::from_millis(10));
    }
    Err(WinError::Win32 {
        api: "OpenClipboard",
        code: last,
    })
}

pub fn get() -> Result<Value> {
    let _guard = open()?;

    let handle = unsafe { GetClipboardData(CF_UNICODETEXT) };
    let Ok(handle) = handle else {
        return Ok(json!({ "text": "", "empty": true }));
    };

    let global = HGLOBAL(handle.0);
    let ptr = unsafe { GlobalLock(global) } as *const u16;
    if ptr.is_null() {
        return Ok(json!({ "text": "", "empty": true }));
    }

    let mut len = 0usize;
    unsafe {
        while *ptr.add(len) != 0 && len < 8 * 1024 * 1024 {
            len += 1;
        }
    }
    let slice = unsafe { std::slice::from_raw_parts(ptr, len) };
    let text = String::from_utf16_lossy(slice);
    unsafe {
        let _ = GlobalUnlock(global);
    }

    Ok(json!({
        "text": text,
        "empty": text.is_empty(),
        "chars": text.chars().count(),
    }))
}

pub fn set(text: &str) -> Result<Value> {
    let _guard = open()?;

    let wide = to_wide(text);
    let bytes = wide.len() * 2;

    let global =
        unsafe { GlobalAlloc(GMEM_MOVEABLE, bytes) }.map_err(|e| win32_err("GlobalAlloc", &e))?;

    let dest = unsafe { GlobalLock(global) };
    if dest.is_null() {
        return Err(win32("GlobalLock"));
    }
    unsafe {
        std::ptr::copy_nonoverlapping(wide.as_ptr() as *const u8, dest as *mut u8, bytes);
        let _ = GlobalUnlock(global);
        EmptyClipboard().map_err(|e| win32_err("EmptyClipboard", &e))?;
        SetClipboardData(CF_UNICODETEXT, Some(HANDLE(global.0)))
            .map_err(|e| win32_err("SetClipboardData", &e))?;
    }

    Ok(json!({
        "chars": text.chars().count(),
        "bytes": bytes,
    }))
}

pub fn clear() -> Result<Value> {
    let _guard = open()?;
    unsafe { EmptyClipboard() }.map_err(|e| win32_err("EmptyClipboard", &e))?;
    Ok(json!({ "cleared": true }))
}
