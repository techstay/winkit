//! Monitor power and brightness.
//!
//! Brightness goes through DDC/CI via dxva2, which only works on panels that
//! implement it — internal laptop displays usually do, most external desktop
//! monitors do not. That failure is reported as `UNSUPPORTED`, not as a crash.

use serde_json::{Value, json};
use windows::Win32::Devices::Display::{
    DestroyPhysicalMonitor, GetMonitorBrightness, GetNumberOfPhysicalMonitorsFromHMONITOR,
    GetPhysicalMonitorsFromHMONITOR, PHYSICAL_MONITOR, SetMonitorBrightness,
};
use windows::Win32::Foundation::{HANDLE, LPARAM, RECT, WPARAM};
use windows::Win32::Graphics::Gdi::{
    BI_RGB, BITMAPINFO, BITMAPINFOHEADER, BitBlt, CreateCompatibleBitmap, CreateCompatibleDC,
    CreateDCW, DIB_RGB_COLORS, DeleteDC, DeleteObject, EnumDisplayMonitors, GetDIBits, GetWindowDC,
    HDC, HGDIOBJ, HMONITOR, SRCCOPY, SelectObject,
};
use windows::Win32::UI::WindowsAndMessaging::{
    HWND_BROADCAST, SMTO_ABORTIFHUNG, SendMessageTimeoutW, WM_SYSCOMMAND,
};
use windows::core::{BOOL, PCWSTR, w};

use crate::domains::win;
use crate::error::{Result, WinError};
use crate::util::{from_wide, virtual_screen};

/// `SC_MONITORPOWER` from `winuser.h`; the enum in the bindings is not exposed.
const SC_MONITORPOWER: usize = 0xF170;
const MONITOR_OFF: isize = 2;
const MONITOR_ON: isize = -1;

unsafe extern "system" fn monitor_callback(
    monitor: HMONITOR,
    _hdc: HDC,
    _rect: *mut RECT,
    lparam: LPARAM,
) -> BOOL {
    let out = unsafe { &mut *(lparam.0 as *mut Vec<HMONITOR>) };
    out.push(monitor);
    BOOL(1)
}

fn monitors() -> Vec<HMONITOR> {
    let mut out: Vec<HMONITOR> = Vec::new();
    unsafe {
        let _ = EnumDisplayMonitors(
            None,
            None,
            Some(monitor_callback),
            LPARAM(&mut out as *mut Vec<HMONITOR> as isize),
        );
    }
    out
}

fn physical(monitor: HMONITOR) -> Vec<PHYSICAL_MONITOR> {
    // Ask for the exact count first: dxva2 rejects an array that does not match
    // the number of physical monitors attached to the HMONITOR.
    let mut count: u32 = 0;
    if unsafe { GetNumberOfPhysicalMonitorsFromHMONITOR(monitor, &mut count) }.is_err()
        || count == 0
    {
        return Vec::new();
    }

    let mut buffer: Vec<PHYSICAL_MONITOR> = vec![unsafe { std::mem::zeroed() }; count as usize];
    if unsafe { GetPhysicalMonitorsFromHMONITOR(monitor, &mut buffer) }.is_err() {
        return Vec::new();
    }
    buffer
}

pub fn off() -> Result<Value> {
    broadcast_power(MONITOR_OFF);
    Ok(json!({ "monitors": "off" }))
}

/// Waking the panels is the same broadcast with -1. Input devices also wake a
/// dark screen, so this is only needed when something wants them on *now*
/// without synthesising a keystroke.
pub fn on() -> Result<Value> {
    broadcast_power(MONITOR_ON);
    Ok(json!({ "monitors": "on" }))
}

fn broadcast_power(state: isize) {
    let mut result = 0usize;
    unsafe {
        let _ = SendMessageTimeoutW(
            HWND_BROADCAST,
            WM_SYSCOMMAND,
            WPARAM(SC_MONITORPOWER),
            LPARAM(state),
            SMTO_ABORTIFHUNG,
            1000,
            Some(&mut result),
        );
    }
}

/// Enumerate every physical panel exactly once, handing out the flat index that
/// `list` reports and `--monitor` accepts.
///
/// Both commands go through this one walk on purpose: two independent
/// enumerations drifted apart in practice (one reported a panel as
/// uncontrollable while the other happily read it), and a caller cannot be
/// expected to reconcile that. The callback returns false to stop early.
fn each_panel<F>(mut visit: F)
where
    F: FnMut(usize, usize, &str, HANDLE) -> bool,
{
    let mut flat = 0usize;
    for (hmonitor, monitor) in monitors().iter().enumerate() {
        for physical in physical(*monitor) {
            let handle = physical.hPhysicalMonitor;
            // PHYSICAL_MONITOR is a packed struct: copy the name out instead of
            // taking a reference to an unaligned field.
            let raw_name: [u16; 128] = unsafe {
                std::ptr::read_unaligned(std::ptr::addr_of!(physical.szPhysicalMonitorDescription))
            };
            let description = from_wide(&raw_name);

            let keep_going = visit(flat, hmonitor, &description, HANDLE(handle.0));

            unsafe {
                let _ = DestroyPhysicalMonitor(HANDLE(handle.0));
            }
            flat += 1;
            if !keep_going {
                return;
            }
        }
    }
}

fn probe(handle: HANDLE) -> Option<(u32, u32, u32)> {
    let mut min = 0u32;
    let mut current = 0u32;
    let mut max = 0u32;
    let readable = unsafe { GetMonitorBrightness(handle, &mut min, &mut current, &mut max) } != 0;
    readable.then_some((min, current, max))
}

/// DDC/CI exposes an arbitrary min/max range; users think in percent.
fn as_percent(min: u32, current: u32, max: u32) -> u32 {
    if max <= min {
        return 0;
    }
    ((current.saturating_sub(min)) as f64 / (max - min) as f64 * 100.0).round() as u32
}

pub fn list() -> Result<Value> {
    let mut items = Vec::new();
    let mut hmonitors = 0usize;

    each_panel(|index, hmonitor, description, handle| {
        hmonitors = hmonitors.max(hmonitor + 1);
        let reading = probe(handle);
        items.push(json!({
            "index": index,
            "hmonitor": hmonitor,
            "description": description,
            "brightness_controllable": reading.is_some(),
            "brightness": reading.map(|(min, current, max)| as_percent(min, current, max)),
            "brightness_range": reading.map(|(min, _, max)| json!({ "min": min, "max": max })),
        }));
        true
    });

    Ok(json!({
        "count": items.len(),
        "hmonitors": hmonitors,
        "monitors": items,
    }))
}

pub fn brightness(level: Option<u8>, only: Option<usize>) -> Result<Value> {
    if let Some(target) = level {
        if target > 100 {
            return Err(WinError::InvalidInput(
                "brightness must be between 0 and 100".into(),
            ));
        }
    }

    let mut outcome: Option<Result<Value>> = None;

    each_panel(|index, _hmonitor, _description, handle| {
        if only.is_some_and(|want| want != index) {
            return true;
        }
        let Some((min, current, max)) = probe(handle) else {
            // A panel with no DDC/CI backing: not an error, just not this one.
            return true;
        };

        outcome = Some(match level {
            None => Ok(json!({
                "index": index,
                "brightness": as_percent(min, current, max),
                "raw": current,
                "range": { "min": min, "max": max },
            })),
            Some(target) => {
                let scaled = min + ((max - min) as f64 * target as f64 / 100.0).round() as u32;
                if unsafe { SetMonitorBrightness(handle, scaled) } == 0 {
                    Err(crate::util::win32("SetMonitorBrightness"))
                } else {
                    Ok(json!({
                        "index": index,
                        "brightness": target,
                        "raw": scaled,
                        "previous_raw": current,
                        "range": { "min": min, "max": max },
                    }))
                }
            }
        });
        false
    });

    outcome.unwrap_or_else(|| {
        Err(WinError::Unsupported(match only {
            Some(index) => format!("monitor {index} does not expose DDC/CI brightness control"),
            None => "no attached monitor exposes DDC/CI brightness control".into(),
        }))
    })
}

// ---------------------------------------------------------------- screenshot

/// Parse `X,Y,WIDTH,HEIGHT`, with signed coordinates because a region on a
/// panel left of the primary starts at a negative X.
fn parse_region(raw: &str) -> Result<(i32, i32, i32, i32)> {
    let parts = raw
        .split(',')
        .map(|p| p.trim().parse::<i32>())
        .collect::<std::result::Result<Vec<i32>, _>>()
        .map_err(|_| WinError::InvalidInput(format!("`{raw}` is not X,Y,WIDTH,HEIGHT")))?;

    match parts.as_slice() {
        [x, y, w, h] if *w > 0 && *h > 0 => Ok((*x, *y, *w, *h)),
        [_, _, _, _] => Err(WinError::InvalidInput(
            "region width and height must be positive".into(),
        )),
        _ => Err(WinError::InvalidInput(format!(
            "`{raw}` needs exactly four numbers: X,Y,WIDTH,HEIGHT"
        ))),
    }
}

/// Blit `source` into an off-screen bitmap and read it back as RGBA.
///
/// `GetDIBits` is asked for a 32-bit top-down DIB, so the byte order matches
/// PNG's row order and only the channel order needs fixing afterwards.
fn grab(source: HDC, x: i32, y: i32, width: i32, height: i32) -> Result<(u32, u32, Vec<u8>)> {
    if width <= 0 || height <= 0 {
        return Err(WinError::InvalidInput(
            "nothing to capture: the requested area is empty".into(),
        ));
    }

    unsafe {
        let mem = CreateCompatibleDC(Some(source));
        if mem.is_invalid() {
            return Err(crate::util::win32("CreateCompatibleDC"));
        }

        let bitmap = CreateCompatibleBitmap(source, width, height);
        if bitmap.is_invalid() {
            let _ = DeleteDC(mem);
            return Err(crate::util::win32("CreateCompatibleBitmap"));
        }

        let previous = SelectObject(mem, HGDIOBJ(bitmap.0));
        let blitted = BitBlt(mem, 0, 0, width, height, Some(source), x, y, SRCCOPY);

        let mut info = BITMAPINFO::default();
        info.bmiHeader.biSize = std::mem::size_of::<BITMAPINFOHEADER>() as u32;
        info.bmiHeader.biWidth = width;
        // Negative height asks for a top-down DIB, which is PNG's row order.
        info.bmiHeader.biHeight = -height;
        info.bmiHeader.biPlanes = 1;
        info.bmiHeader.biBitCount = 32;
        info.bmiHeader.biCompression = BI_RGB.0;

        let mut pixels = vec![0u8; (width as usize) * (height as usize) * 4];
        let lines = GetDIBits(
            mem,
            bitmap,
            0,
            height as u32,
            Some(pixels.as_mut_ptr().cast()),
            &mut info,
            DIB_RGB_COLORS,
        );

        let _ = SelectObject(mem, previous);
        let _ = DeleteObject(HGDIOBJ(bitmap.0));
        let _ = DeleteDC(mem);

        blitted.map_err(|_| crate::util::win32("BitBlt"))?;
        if lines == 0 {
            return Err(crate::util::win32("GetDIBits"));
        }

        // GDI returns BGRA with a meaningless alpha byte; PNG wants RGBA.
        for pixel in pixels.chunks_exact_mut(4) {
            pixel.swap(0, 2);
            pixel[3] = 255;
        }

        Ok((width as u32, height as u32, pixels))
    }
}

fn write_png(path: &std::path::Path, width: u32, height: u32, rgba: &[u8]) -> Result<()> {
    let file = std::fs::File::create(path)?;
    let mut encoder = png::Encoder::new(std::io::BufWriter::new(file), width, height);
    encoder.set_color(png::ColorType::Rgba);
    encoder.set_depth(png::BitDepth::Eight);

    let mut writer = encoder
        .write_header()
        .map_err(|e| WinError::Io(format!("png header: {e}")))?;
    writer
        .write_image_data(rgba)
        .map_err(|e| WinError::Io(format!("png data: {e}")))?;
    Ok(())
}

/// Every pixel is pure black. Reported rather than rejected, because a black
/// window is a legitimate capture; the caller decides whether it is evidence.
fn is_blank(rgba: &[u8]) -> bool {
    rgba.chunks_exact(4)
        .all(|p| p[0] == 0 && p[1] == 0 && p[2] == 0)
}

fn default_shot_path() -> std::path::PathBuf {
    // Seconds alone collide when an agent fires twice in a row, so the pid is
    // part of the name as well.
    let name = format!(
        "shot-{}-{}.png",
        crate::util::unix_now(),
        std::process::id()
    );
    std::env::temp_dir().join("winkit").join(name)
}

/// Capture the desktop, a region of it, or one window.
///
/// The desktop path uses the `DISPLAY` device DC rather than `GetDC(NULL)`:
/// only the former has the whole virtual desktop as its coordinate space, so
/// panels at negative coordinates need no special casing.
pub fn screenshot(
    path: Option<&std::path::Path>,
    region: Option<&str>,
    window: Option<&str>,
    dry_run: bool,
) -> Result<Value> {
    let (width, height, pixels, source, origin) = if let Some(target) = window {
        let located = win::locate(target)?;
        if located.cloaked {
            return Err(WinError::Unsupported(format!(
                "`{}` is cloaked by the compositor: it belongs to another virtual \
                 desktop, or it is a suspended UWP frame parked off-screen. Switch \
                 to that desktop (or use `display screenshot` for the whole screen)",
                located.title
            )));
        }

        let rect = located.rect;
        let (w, h) = (rect.right - rect.left, rect.bottom - rect.top);
        if !located.on_screen {
            return Err(WinError::Unsupported(format!(
                "`{}` is parked off the virtual desktop at ({}, {}); it is a hidden \
                 helper frame, not a window a user can see. `win list` shows the ones \
                 that are actually on screen",
                located.title, rect.left, rect.top
            )));
        }
        // A window this small is an implementation detail — a hidden host frame
        // or a 1x1 helper. Capturing it would "succeed" with an empty picture.
        if w < 16 || h < 16 {
            return Err(WinError::Unsupported(format!(
                "`{}` reports a degenerate size of {w}x{h}; it is not a capturable \
                 window. Use `win list` to see windows with real area",
                located.title
            )));
        }

        let dc = unsafe { GetWindowDC(Some(located.hwnd)) };
        if dc.is_invalid() {
            return Err(crate::util::win32("GetWindowDC"));
        }
        let captured = grab(dc, 0, 0, w, h);
        unsafe {
            let _ = windows::Win32::Graphics::Gdi::ReleaseDC(Some(located.hwnd), dc);
        }

        let (w, h, pixels) = captured?;
        (
            w,
            h,
            pixels,
            format!("window:{}", located.title),
            json!({ "left": rect.left, "top": rect.top }),
        )
    } else {
        let (vx, vy, vw, vh) = virtual_screen();
        let dc = unsafe { CreateDCW(w!("DISPLAY"), PCWSTR::null(), PCWSTR::null(), None) };
        if dc.is_invalid() {
            return Err(crate::util::win32("CreateDCW"));
        }

        let captured = match region {
            Some(raw) => {
                let (x, y, w, h) = parse_region(raw)?;
                grab(dc, x - vx, y - vy, w, h)
            }
            None => grab(dc, 0, 0, vw, vh),
        };
        unsafe {
            let _ = DeleteDC(dc);
        }

        let (w, h, pixels) = captured?;
        (
            w,
            h,
            pixels,
            "desktop".to_string(),
            json!({ "left": vx, "top": vy }),
        )
    };

    let target = path
        .map(|p| p.to_path_buf())
        .unwrap_or_else(default_shot_path);
    let blank = is_blank(&pixels);

    // The capture itself is memory-only, so a preview can still report the real
    // dimensions; only the file write is suppressed.
    if dry_run {
        return Ok(json!({
            "path": target.display().to_string(),
            "width": width,
            "height": height,
            "source": source,
            "origin": origin,
            "blank": blank,
            "dry_run": true,
        }));
    }

    if let Some(parent) = target.parent() {
        if !parent.as_os_str().is_empty() {
            std::fs::create_dir_all(parent)?;
        }
    }
    write_png(&target, width, height, &pixels)?;

    let bytes = std::fs::metadata(&target).map(|m| m.len()).unwrap_or(0);

    Ok(json!({
        "path": target.display().to_string(),
        "width": width,
        "height": height,
        "bytes": bytes,
        "bytes_human": crate::util::bytes_human(bytes),
        "source": source,
        "origin": origin,
        // Informational, not an error: a full-screen terminal is genuinely
        // black. But a GPU-composited window also blits as black through a
        // window DC, and a caller needs to be able to tell those apart.
        "blank": blank,
    }))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn region_parses_four_signed_numbers() {
        assert_eq!(
            parse_region("100,100,400,300").unwrap(),
            (100, 100, 400, 300)
        );
        // Negative origins are normal on a multi-monitor desktop.
        assert_eq!(
            parse_region("-1920,0,1920,1080").unwrap(),
            (-1920, 0, 1920, 1080)
        );
        assert_eq!(parse_region(" 1 , 2 , 3 , 4 ").unwrap(), (1, 2, 3, 4));
    }

    #[test]
    fn region_rejects_degenerate_and_malformed_input() {
        for bad in ["1,2,0,300", "1,2,300,0", "1,2,3", "a,b,c,d", ""] {
            assert_eq!(
                parse_region(bad).unwrap_err().code(),
                "INVALID_INPUT",
                "accepted `{bad}`"
            );
        }
    }

    #[test]
    fn blank_means_every_pixel_is_black() {
        assert!(is_blank(&[0, 0, 0, 255, 0, 0, 0, 255]));
        assert!(!is_blank(&[0, 0, 0, 255, 1, 0, 0, 255]));
    }

    #[test]
    fn as_percent_maps_the_ddc_range() {
        assert_eq!(as_percent(0, 50, 100), 50);
        assert_eq!(as_percent(0, 100, 100), 100);
        // A panel that reports a broken range must not divide by zero.
        assert_eq!(as_percent(50, 50, 50), 0);
        assert_eq!(as_percent(10, 15, 110), 5);
    }
}
