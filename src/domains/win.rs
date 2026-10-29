//! Top-level window enumeration and manipulation.
//!
//! Selectors are deliberately not regexes: a bare number is a PID, an exact
//! `pid:1234` is a PID, anything else is a case-insensitive substring of the
//! title or the process image name. That covers every sane agent request
//! without dragging in a regex engine.

use serde_json::{Value, json};
use windows::Win32::Foundation::{COLORREF, HWND, LPARAM, RECT, WPARAM};
use windows::Win32::Graphics::Gdi::{
    GetMonitorInfoW, MONITOR_DEFAULTTONEAREST, MONITORINFO, MonitorFromWindow,
};
use windows::Win32::System::Threading::{
    AttachThreadInput, GetCurrentThreadId, OpenProcess, PROCESS_NAME_WIN32,
    PROCESS_QUERY_LIMITED_INFORMATION, QueryFullProcessImageNameW,
};
use windows::Win32::UI::WindowsAndMessaging::{
    BringWindowToTop, EnumWindows, GWL_EXSTYLE, GetClassNameW, GetForegroundWindow, GetWindowLongW,
    GetWindowRect, GetWindowTextLengthW, GetWindowTextW, GetWindowThreadProcessId, HWND_NOTOPMOST,
    HWND_TOPMOST, IsWindow, IsWindowVisible, LWA_ALPHA, PostMessageW, SW_HIDE, SW_MAXIMIZE,
    SW_MINIMIZE, SW_RESTORE, SW_SHOW, SWP_NOACTIVATE, SWP_NOMOVE, SWP_NOSIZE, SWP_NOZORDER,
    SetForegroundWindow, SetLayeredWindowAttributes, SetWindowLongW, SetWindowPos, ShowWindow,
    WM_CLOSE, WS_EX_LAYERED,
};
use windows::core::{BOOL, PWSTR};

use crate::error::{Result, WinError};
use crate::util::{from_wide, matches_selector, win32_err};

#[derive(Clone)]
struct Window {
    hwnd: HWND,
    title: String,
    class: String,
    pid: u32,
    process: String,
    visible: bool,
    cloaked: bool,
    on_screen: bool,
    rect: RECT,
}

fn rect_json(rect: &RECT) -> Value {
    json!({
        "left": rect.left,
        "top": rect.top,
        "width": rect.right - rect.left,
        "height": rect.bottom - rect.top,
    })
}

impl Window {
    fn to_json(&self) -> Value {
        json!({
            "hwnd": self.hwnd.0 as isize,
            "title": self.title,
            "class": self.class,
            "pid": self.pid,
            "process": self.process,
            "visible": self.visible,
            "cloaked": self.cloaked,
            "on_screen": self.on_screen,
            "rect": rect_json(&self.rect),
        })
    }
}

/// Does this window overlap any monitor?
///
/// The other half of "visible". Applications park helper frames outside the
/// virtual desktop — VS Code keeps a 157x25 singleton window at (-16000,
/// -16000), and so do Terminal and the UWP shells. `IsWindowVisible` says yes
/// for all of them and DWM does not cloak them, so neither check catches them,
/// yet they are not on screen by any definition a user would accept.
///
/// Rectangle arithmetic against the virtual desktop, rather than
/// `MonitorFromWindow`: a window parked on a second panel at a negative origin
/// still overlaps it, and this is the version that can be unit-tested.
fn is_on_screen(rect: &RECT) -> bool {
    crate::util::rect_on_screen(
        rect.left,
        rect.top,
        rect.right,
        rect.bottom,
        crate::util::virtual_screen(),
    )
}

/// Is DWM hiding this window from the user?
///
/// Windows parks windows that belong to another virtual desktop — and every UWP
/// window that has been suspended — at (-16000, -16000) and asks the compositor
/// to cloak them. `IsWindowVisible` still returns true for those, so it cannot
/// stand in for this check: without it `win list` reports windows nobody can
/// see, and a screenshot of one of them "succeeds" with a blank 157x25 PNG.
fn is_cloaked(hwnd: HWND) -> bool {
    use windows::Win32::Graphics::Dwm::{DWMWA_CLOAKED, DwmGetWindowAttribute};

    let mut cloaked = 0u32;
    let hr = unsafe {
        DwmGetWindowAttribute(
            hwnd,
            DWMWA_CLOAKED,
            &mut cloaked as *mut u32 as *mut core::ffi::c_void,
            std::mem::size_of::<u32>() as u32,
        )
    };
    // A failure means DWM is not compositing (session 0, no composition), which
    // is not the same as "cloaked" — treat it as visible rather than hiding
    // every window on the machine.
    hr.is_ok() && cloaked != 0
}

/// Window classes that exist to serve another window and can never be what a
/// user means by a name. Titles are not enough to spot these: the IME frames
/// carry real titles like "Default IME", the class name is the honest signal.
const HELPER_CLASSES: &[&str] = &[
    "IME",
    "MSCTFIME UI",
    "GDI+ Hook Window Class",
    "tooltips_class32",
    "SysShadow",
    "TaskListThumbnailWnd",
    // The desktop itself. `Progman` owns the wallpaper and the icon layer, and
    // `WorkerW` hosts the composition surface behind it; neither is a window a
    // user would ever address by name.
    "Progman",
    "WorkerW",
];

fn class_name(hwnd: HWND) -> String {
    let mut buf = [0u16; 256];
    let len = unsafe { GetClassNameW(hwnd, &mut buf) };
    if len <= 0 {
        String::new()
    } else {
        from_wide(&buf[..len as usize])
    }
}

fn process_name(pid: u32) -> String {
    if pid == 0 {
        return String::new();
    }
    let Ok(handle) = (unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid) }) else {
        return String::new();
    };
    let mut buf = [0u16; 1024];
    let mut len = buf.len() as u32;
    let ok = unsafe {
        QueryFullProcessImageNameW(
            handle,
            PROCESS_NAME_WIN32,
            PWSTR(buf.as_mut_ptr()),
            &mut len,
        )
    };
    unsafe {
        let _ = windows::Win32::Foundation::CloseHandle(handle);
    }
    if ok.is_err() {
        return String::new();
    }
    let full = from_wide(&buf[..len as usize]);
    full.rsplit('\\').next().unwrap_or(&full).to_string()
}

/// Read everything we know about one handle. Empty titles are kept because an
/// explicitly requested handle must resolve even when the window is anonymous.
fn inspect(hwnd: HWND) -> Window {
    let len = unsafe { GetWindowTextLengthW(hwnd) };
    let title = if len <= 0 {
        String::new()
    } else {
        let mut buf = vec![0u16; (len + 1) as usize];
        let copied = unsafe { GetWindowTextW(hwnd, &mut buf) };
        if copied <= 0 {
            String::new()
        } else {
            from_wide(&buf[..copied as usize])
        }
    };

    let mut pid = 0u32;
    unsafe { GetWindowThreadProcessId(hwnd, Some(&mut pid)) };

    let mut rect = RECT::default();
    let _ = unsafe { GetWindowRect(hwnd, &mut rect) };

    Window {
        hwnd,
        title,
        class: class_name(hwnd),
        pid,
        process: process_name(pid),
        visible: unsafe { IsWindowVisible(hwnd) }.as_bool(),
        cloaked: is_cloaked(hwnd),
        on_screen: is_on_screen(&rect),
        rect,
    }
}

/// A window a human would recognise: on screen, named, and with real area.
/// Everything else `EnumWindows` returns is an implementation detail (IME frames,
/// hidden message-only windows, 1x1 GDI helpers, singleton frames parked at
/// -16000).
fn is_primary(w: &Window) -> bool {
    w.visible && !w.cloaked && w.on_screen && is_real(w)
}

/// A real window may still be hidden — that is the whole point of
/// `win hide` followed by `win show`, so visibility must not decide identity.
fn is_real(w: &Window) -> bool {
    !w.title.trim().is_empty()
        && w.rect.right > w.rect.left
        && w.rect.bottom > w.rect.top
        && !HELPER_CLASSES.contains(&w.class.as_str())
}

unsafe extern "system" fn enum_callback(hwnd: HWND, lparam: LPARAM) -> BOOL {
    let out = unsafe { &mut *(lparam.0 as *mut Vec<Window>) };
    // Anonymous windows are never addressable by the selector language, so
    // they would only add noise.
    if unsafe { GetWindowTextLengthW(hwnd) } > 0 {
        out.push(inspect(hwnd));
    }
    BOOL(1)
}

fn collect() -> Vec<Window> {
    let mut windows: Vec<Window> = Vec::new();
    unsafe {
        let _ = EnumWindows(
            Some(enum_callback),
            LPARAM(&mut windows as *mut Vec<Window> as isize),
        );
    }
    windows.sort_by_key(|a| a.title.to_lowercase());
    windows
}

pub fn list(filter: Option<&str>, all: bool) -> Result<Value> {
    let mut windows = collect();
    if !all {
        windows.retain(is_primary);
    }
    if let Some(f) = filter {
        let needle = f.to_lowercase();
        windows.retain(|w| {
            w.title.to_lowercase().contains(&needle) || w.process.to_lowercase().contains(&needle)
        });
    }

    Ok(json!({
        "count": windows.len(),
        "all": all,
        "windows": windows.iter().map(|w| w.to_json()).collect::<Vec<_>>(),
    }))
}

/// Resolve a selector to exactly one window.
///
/// Resolution order: an explicit `hwnd:` is exact; otherwise title/process/PID
/// matching runs, and if that is ambiguous the candidate set is ranked before
/// giving up. Ambiguity that survives ranking is an error rather than a guess —
/// closing the wrong window is worse than a retry.
fn find(pattern: &str) -> Result<Window> {
    if let Some(raw) = pattern.strip_prefix("hwnd:") {
        let value: isize = raw
            .trim()
            .parse()
            .map_err(|_| WinError::InvalidInput(format!("`{raw}` is not a window handle")))?;
        let hwnd = HWND(value as usize as *mut core::ffi::c_void);
        if !unsafe { IsWindow(Some(hwnd)) }.as_bool() {
            return Err(WinError::NotFound(format!("window with handle {value}")));
        }
        return Ok(inspect(hwnd));
    }

    let mut candidates: Vec<Window> = collect()
        .into_iter()
        .filter(|w| matches_selector(pattern, [w.title.as_str(), w.process.as_str()], w.pid))
        .collect();

    if candidates.len() > 1 {
        // Best on-screen named window wins; failing that the best hidden one,
        // so a window hidden by `win hide` stays addressable by name.
        for tier in [is_primary as fn(&Window) -> bool, is_real] {
            let narrowed: Vec<Window> = candidates.iter().filter(|w| tier(w)).cloned().collect();
            if !narrowed.is_empty() {
                candidates = narrowed;
                break;
            }
        }
    }

    match candidates.len() {
        0 => Err(WinError::NotFound(format!("window matching `{pattern}`"))),
        // Exactly one match, guaranteed by the length test above.
        1 => Ok(candidates.remove(0)),
        _ => {
            let sample = candidates
                .iter()
                .take(5)
                .map(|w| format!("{} (pid {})", w.title, w.pid))
                .collect::<Vec<_>>()
                .join("; ");
            Err(WinError::InvalidInput(format!(
                "`{pattern}` matches {} windows; be more specific, or use `hwnd:<n>`: {sample}",
                candidates.len()
            )))
        }
    }
}

/// Bring a window to the foreground.
///
/// Windows refuses a bare `SetForegroundWindow` from a process that does not own
/// the foreground, which is the normal situation for an agent. Three escalating
/// strategies are tried because none of them works everywhere: the direct call,
/// joining the foreground thread's input queue, and a topmost bounce. Every
/// attempt is verified against `GetForegroundWindow` instead of trusting the
/// boolean, and the reported strategy tells the caller what actually happened.
pub fn focus(pattern: &str) -> Result<Value> {
    let window = find(pattern)?;
    unsafe {
        let _ = ShowWindow(window.hwnd, SW_RESTORE);

        let mut method = None;
        if GetForegroundWindow() == window.hwnd {
            method = Some("already-foreground");
        }
        if method.is_none()
            && SetForegroundWindow(window.hwnd).as_bool()
            && GetForegroundWindow() == window.hwnd
        {
            method = Some("set-foreground");
        }
        if method.is_none() {
            let foreground = GetForegroundWindow();
            let owner_tid = GetWindowThreadProcessId(foreground, None);
            let self_tid = GetCurrentThreadId();
            if owner_tid != 0 && owner_tid != self_tid {
                // Sharing an input queue makes us a legitimate foreground
                // candidate for the duration of the call.
                let _ = AttachThreadInput(self_tid, owner_tid, true);
                let _ = BringWindowToTop(window.hwnd);
                let raised = SetForegroundWindow(window.hwnd).as_bool();
                let _ = AttachThreadInput(self_tid, owner_tid, false);
                if raised && GetForegroundWindow() == window.hwnd {
                    method = Some("attach-input");
                }
            }
        }
        if method.is_none() {
            // A brief topmost round-trip promotes the window to the top of the
            // z-order, which also makes it eligible for foreground activation.
            let flags = SWP_NOMOVE | SWP_NOSIZE;
            let _ = SetWindowPos(window.hwnd, Some(HWND_TOPMOST), 0, 0, 0, 0, flags);
            let _ = SetWindowPos(window.hwnd, Some(HWND_NOTOPMOST), 0, 0, 0, 0, flags);
            let _ = SetForegroundWindow(window.hwnd);
            if GetForegroundWindow() == window.hwnd {
                method = Some("topmost-bounce");
            }
        }

        match method {
            Some(method) => Ok(json!({
                "hwnd": window.hwnd.0 as isize,
                "title": window.title,
                "focused": true,
                "method": method,
            })),
            None => Err(WinError::AccessDenied(format!(
                "`{}` was raised but Windows kept focus elsewhere; the foreground \
                 lock only yields to a user click or to the app that owns focus",
                window.title
            ))),
        }
    }
}

pub fn close(pattern: &str) -> Result<Value> {
    let window = find(pattern)?;
    unsafe { PostMessageW(Some(window.hwnd), WM_CLOSE, WPARAM(0), LPARAM(0)) }
        .map_err(|e| win32_err("PostMessageW", &e))?;
    Ok(json!({ "hwnd": window.hwnd.0 as isize, "title": window.title, "closing": true }))
}

pub fn show_state(
    pattern: &str,
    cmd: windows::Win32::UI::WindowsAndMessaging::SHOW_WINDOW_CMD,
    label: &str,
) -> Result<Value> {
    let window = find(pattern)?;
    unsafe {
        let _ = ShowWindow(window.hwnd, cmd);
    }
    Ok(json!({ "hwnd": window.hwnd.0 as isize, "title": window.title, "state": label }))
}

pub fn min(pattern: &str) -> Result<Value> {
    show_state(pattern, SW_MINIMIZE, "minimized")
}

pub fn max(pattern: &str) -> Result<Value> {
    show_state(pattern, SW_MAXIMIZE, "maximized")
}

pub fn restore(pattern: &str) -> Result<Value> {
    show_state(pattern, SW_RESTORE, "restored")
}

pub fn hide(pattern: &str) -> Result<Value> {
    show_state(pattern, SW_HIDE, "hidden")
}

pub fn show(pattern: &str) -> Result<Value> {
    show_state(pattern, SW_SHOW, "shown")
}

pub fn top(pattern: &str, off: bool) -> Result<Value> {
    let window = find(pattern)?;
    if !unsafe { IsWindow(Some(window.hwnd)) }.as_bool() {
        return Err(WinError::NotFound(format!("window `{pattern}`")));
    }
    let insert_after = if off { HWND_NOTOPMOST } else { HWND_TOPMOST };
    unsafe {
        SetWindowPos(
            window.hwnd,
            Some(insert_after),
            0,
            0,
            0,
            0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE,
        )
    }
    .map_err(|e| win32_err("SetWindowPos", &e))?;

    Ok(json!({ "hwnd": window.hwnd.0 as isize, "title": window.title, "topmost": !off }))
}

pub fn opacity(pattern: &str, alpha: u8) -> Result<Value> {
    let window = find(pattern)?;

    unsafe {
        let style = GetWindowLongW(window.hwnd, GWL_EXSTYLE);
        let layered = WS_EX_LAYERED.0 as i32;
        if style & layered == 0 {
            SetWindowLongW(window.hwnd, GWL_EXSTYLE, style | layered);
        }
        SetLayeredWindowAttributes(window.hwnd, COLORREF(0), alpha, LWA_ALPHA)
    }
    .map_err(|e| win32_err("SetLayeredWindowAttributes", &e))?;

    Ok(json!({
        "hwnd": window.hwnd.0 as isize,
        "title": window.title,
        "opacity": alpha,
    }))
}

/// A resolved window, for domains that need the raw handle (screenshots).
pub struct Located {
    pub hwnd: HWND,
    pub title: String,
    pub rect: RECT,
    /// True when the compositor is not showing this window: it belongs to
    /// another virtual desktop, or it is a suspended UWP frame parked off-screen.
    pub cloaked: bool,
    /// False when the window's rectangle misses every monitor — a helper frame
    /// rather than something the user can see.
    pub on_screen: bool,
}

impl Located {
    pub fn to_json(&self) -> Value {
        json!({
            "hwnd": self.hwnd.0 as isize,
            "title": self.title,
            "rect": rect_json(&self.rect),
            "cloaked": self.cloaked,
            "on_screen": self.on_screen,
        })
    }
}

pub fn locate(pattern: &str) -> Result<Located> {
    let window = find(pattern)?;
    Ok(Located {
        hwnd: window.hwnd,
        title: window.title,
        rect: window.rect,
        cloaked: window.cloaked,
        on_screen: window.on_screen,
    })
}

fn size_of(rect: &RECT) -> (i32, i32) {
    (rect.right - rect.left, rect.bottom - rect.top)
}

/// `SetWindowPos` reports error 5 when the target belongs to a process at a
/// higher integrity level — UIPI refusing the call, not a missing privilege.
/// Naming that case saves the caller from a pointless retry with `--force`.
fn reposition(
    hwnd: HWND,
    title: &str,
    x: i32,
    y: i32,
    width: i32,
    height: i32,
    flags: windows::Win32::UI::WindowsAndMessaging::SET_WINDOW_POS_FLAGS,
) -> Result<()> {
    unsafe { SetWindowPos(hwnd, None, x, y, width, height, flags) }.map_err(|_| {
        let code = unsafe { windows::Win32::Foundation::GetLastError().0 };
        if code == 5 {
            WinError::AccessDenied(format!(
                "`{title}` runs at a higher integrity level than winkit (it is probably \
                 elevated); start winkit elevated to reposition it"
            ))
        } else {
            WinError::Win32 {
                api: "SetWindowPos",
                code,
            }
        }
    })
}

/// Read the geometry back from the window instead of trusting the request.
///
/// `SetWindowPos` succeeds on a maximised or DPI-virtualised window without
/// landing where it was asked to, so reporting the computed rectangle would
/// describe a window that never existed. The caller is told what actually
/// happened and what was asked for.
fn current_rect(hwnd: HWND) -> RECT {
    let mut rect = RECT::default();
    let _ = unsafe { GetWindowRect(hwnd, &mut rect) };
    rect
}

/// Move without resizing and without touching the z-order: an agent that
/// parks a window out of the way should not also steal focus or jump in front.
pub fn move_to(pattern: &str, x: i32, y: i32) -> Result<Value> {
    let window = find(pattern)?;

    reposition(
        window.hwnd,
        &window.title,
        x,
        y,
        0,
        0,
        SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE,
    )?;

    let actual = current_rect(window.hwnd);
    Ok(json!({
        "hwnd": window.hwnd.0 as isize,
        "title": window.title,
        "requested": { "left": x, "top": y },
        "rect": rect_json(&actual),
        "previous": rect_json(&window.rect),
    }))
}

pub fn resize(pattern: &str, width: i32, height: i32) -> Result<Value> {
    if width <= 0 || height <= 0 {
        return Err(WinError::InvalidInput(
            "width and height must be positive".into(),
        ));
    }

    let window = find(pattern)?;
    reposition(
        window.hwnd,
        &window.title,
        0,
        0,
        width,
        height,
        SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE,
    )?;

    let actual = current_rect(window.hwnd);
    Ok(json!({
        "hwnd": window.hwnd.0 as isize,
        "title": window.title,
        "requested": { "width": width, "height": height },
        "rect": rect_json(&actual),
        "previous": rect_json(&window.rect),
    }))
}

/// Centre on the *work area* of the monitor the window is already on, so a
/// window never lands underneath the taskbar or on a different display.
pub fn center(pattern: &str) -> Result<Value> {
    let window = find(pattern)?;
    let (width, height) = size_of(&window.rect);

    let monitor = unsafe { MonitorFromWindow(window.hwnd, MONITOR_DEFAULTTONEAREST) };
    let mut info = MONITORINFO {
        cbSize: std::mem::size_of::<MONITORINFO>() as u32,
        ..Default::default()
    };
    if !unsafe { GetMonitorInfoW(monitor, &mut info) }.as_bool() {
        return Err(crate::util::win32("GetMonitorInfoW"));
    }

    let work = info.rcWork;
    let x = work.left + (work.right - work.left - width) / 2;
    let y = work.top + (work.bottom - work.top - height) / 2;

    reposition(
        window.hwnd,
        &window.title,
        x,
        y,
        0,
        0,
        SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE,
    )?;

    let actual = current_rect(window.hwnd);
    Ok(json!({
        "hwnd": window.hwnd.0 as isize,
        "title": window.title,
        "requested": { "left": x, "top": y },
        "rect": rect_json(&actual),
        "previous": rect_json(&window.rect),
        "work_area": rect_json(&work),
    }))
}
