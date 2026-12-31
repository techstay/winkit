using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;

[StructLayout(LayoutKind.Sequential)]
internal struct WinRect
{
    public int Left;
    public int Top;
    public int Right;
    public int Bottom;
}

internal sealed record LocatedWindow(nint Hwnd, string Title, WinRect Rect, bool Cloaked, bool OnScreen)
{
    public JsonObject ToJson() => new()
    {
        ["hwnd"] = (long)Hwnd,
        ["title"] = Title,
        ["rect"] = WinDomain.RectJson(Rect),
        ["cloaked"] = Cloaked,
        ["on_screen"] = OnScreen,
    };
}

internal static class WinDomain
{
    private const int DWMWA_CLOAKED = 14;
    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_LAYERED = 0x0008_0000;
    private const uint LWA_ALPHA = 0x0000_0002;
    private const uint WM_CLOSE = 0x0010;

    private const int SW_HIDE = 0;
    private const int SW_MAXIMIZE = 3;
    private const int SW_SHOW = 5;
    private const int SW_MINIMIZE = 6;
    private const int SW_RESTORE = 9;

    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    private static readonly nint HWND_TOPMOST = new(-1);
    private static readonly nint HWND_NOTOPMOST = new(-2);

    private const uint MONITOR_DEFAULTTONEAREST = 0x0000_0002;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    private static readonly string[] HelperClasses =
    [
        "IME",
        "MSCTFIME UI",
        "GDI+ Hook Window Class",
        "tooltips_class32",
        "SysShadow",
        "TaskListThumbnailWnd",
        "Progman",
        "WorkerW",
    ];

    private sealed record WindowInfo(
        nint Hwnd,
        string Title,
        string ClassName,
        uint Pid,
        string Process,
        bool Visible,
        bool Cloaked,
        bool OnScreen,
        WinRect Rect)
    {
        public JsonObject ToJson() => new()
        {
            ["hwnd"] = (long)Hwnd,
            ["title"] = Title,
            ["class"] = ClassName,
            ["pid"] = Pid,
            ["process"] = Process,
            ["visible"] = Visible,
            ["cloaked"] = Cloaked,
            ["on_screen"] = OnScreen,
            ["rect"] = RectJson(Rect),
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public uint cbSize;
        public WinRect rcMonitor;
        public WinRect rcWork;
        public uint dwFlags;
    }

    private delegate bool EnumWindowsProc(nint hwnd, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern unsafe int GetWindowTextW(nint hWnd, char* lpString, int nMaxCount);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern unsafe int GetClassNameW(nint hWnd, char* lpClassName, int nMaxCount);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint hWnd, nint lpdwProcessId);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hWnd, out WinRect lpRect);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool BringWindowToTop(nint hWnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool fAttach);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(nint hWnd, uint msg, nuint wParam, nint lParam);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int GetWindowLongW(nint hWnd, int nIndex);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int SetWindowLongW(nint hWnd, int nIndex, int dwNewLong);

    // Window properties belong to the HWND, so ownership survives separate CLI calls
    // without keeping stale process IDs or handles in a file.
    private const string OpacityMarker = "WinKit.Opacity.AddedLayered.52ebc72";

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetPropW(nint hwnd, string name, nint value);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint GetPropW(nint hwnd, string name);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint RemovePropW(nint hwnd, string name);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint hMonitor, ref MonitorInfo lpmi);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmGetWindowAttribute(nint hwnd, int dwAttribute, out uint pvAttribute, uint cbAttribute);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool QueryFullProcessImageNameW(nint hProcess, uint dwFlags, char* lpExeName, ref uint lpdwSize);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    internal static JsonObject RectJson(WinRect rect) => new()
    {
        ["left"] = rect.Left,
        ["top"] = rect.Top,
        ["width"] = rect.Right - rect.Left,
        ["height"] = rect.Bottom - rect.Top,
    };

    private static bool IsOnScreen(WinRect rect)
        => WinUtil.RectOnScreen(rect.Left, rect.Top, rect.Right, rect.Bottom, WinUtil.VirtualScreen());

    private static bool IsCloaked(nint hwnd)
    {
        try
        {
            int hr = DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out uint cloaked, sizeof(uint));
            return hr >= 0 && cloaked != 0;
        }
        catch
        {
            return false;
        }
    }

    private static unsafe string ClassName(nint hwnd)
    {
        char* buf = stackalloc char[256];
        int len = GetClassNameW(hwnd, buf, 256);
        return len <= 0 ? string.Empty : WinUtil.FromWide(new ReadOnlySpan<char>(buf, len));
    }

    private static unsafe string ProcessName(uint pid)
    {
        if (pid == 0)
        {
            return string.Empty;
        }
        nint handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == 0)
        {
            return string.Empty;
        }
        try
        {
            char* buf = stackalloc char[1024];
            uint len = 1024;
            if (!QueryFullProcessImageNameW(handle, 0, buf, ref len))
            {
                return string.Empty;
            }
            string full = WinUtil.FromWide(new ReadOnlySpan<char>(buf, (int)len));
            int slash = full.LastIndexOf('\\');
            return slash >= 0 ? full[(slash + 1)..] : full;
        }
        finally
        {
            _ = CloseHandle(handle);
        }
    }

    private static unsafe WindowInfo Inspect(nint hwnd)
    {
        int len = GetWindowTextLengthW(hwnd);
        string title = string.Empty;
        if (len > 0)
        {
            char[] buf = new char[len + 1];
            fixed (char* p = buf)
            {
                int copied = GetWindowTextW(hwnd, p, buf.Length);
                if (copied > 0)
                {
                    title = WinUtil.FromWide(buf.AsSpan(0, copied));
                }
            }
        }

        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        _ = GetWindowRect(hwnd, out WinRect rect);

        return new WindowInfo(
            Hwnd: hwnd,
            Title: title,
            ClassName: ClassName(hwnd),
            Pid: pid,
            Process: ProcessName(pid),
            Visible: IsWindowVisible(hwnd),
            Cloaked: IsCloaked(hwnd),
            OnScreen: IsOnScreen(rect),
            Rect: rect);
    }

    private static bool IsPrimary(WindowInfo w) => w.Visible && !w.Cloaked && w.OnScreen && IsReal(w);

    private static bool IsReal(WindowInfo w)
        => !string.IsNullOrWhiteSpace(w.Title)
           && w.Rect.Right > w.Rect.Left
           && w.Rect.Bottom > w.Rect.Top
           && !HelperClasses.Contains(w.ClassName, StringComparer.Ordinal);

    private static List<WindowInfo> Collect()
    {
        var windows = new List<WindowInfo>();
        EnumWindowsProc cb = (hwnd, _) =>
        {
            if (GetWindowTextLengthW(hwnd) > 0)
            {
                windows.Add(Inspect(hwnd));
            }
            return true;
        };
        _ = EnumWindows(cb, 0);
        GC.KeepAlive(cb);
        windows.Sort((a, b) => string.Compare(a.Title.ToLowerInvariant(), b.Title.ToLowerInvariant(), StringComparison.Ordinal));
        return windows;
    }

    public static JsonNode List(string? filter, bool all)
    {
        List<WindowInfo> windows = Collect();
        if (!all)
        {
            windows.RemoveAll(w => !IsPrimary(w));
        }
        if (filter is not null)
        {
            string needle = filter.ToLowerInvariant();
            windows.RemoveAll(w =>
                !w.Title.ToLowerInvariant().Contains(needle, StringComparison.Ordinal) &&
                !w.Process.ToLowerInvariant().Contains(needle, StringComparison.Ordinal));
        }

        var arr = new JsonArray();
        foreach (WindowInfo w in windows)
        {
            arr.Add(w.ToJson());
        }

        return new JsonObject
        {
            ["count"] = windows.Count,
            ["all"] = all,
            ["windows"] = arr,
        };
    }

    private static WindowInfo Find(string pattern)
    {
        if (pattern.StartsWith("hwnd:", StringComparison.Ordinal))
        {
            string raw = pattern[5..].Trim();
            if (!long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value))
            {
                throw WinException.InvalidInput($"`{raw}` is not a window handle");
            }
            nint hwnd = unchecked((nint)value);
            if (!IsWindow(hwnd))
            {
                throw WinException.NotFound($"window with handle {value}");
            }
            return Inspect(hwnd);
        }

        List<WindowInfo> candidates = Collect()
            .Where(w => WinUtil.MatchesSelector(pattern, [w.Title, w.Process], w.Pid))
            .ToList();

        if (candidates.Count > 1)
        {
            Func<WindowInfo, bool>[] tiers = [IsPrimary, IsReal];
            foreach (var tier in tiers)
            {
                var narrowed = candidates.Where(tier).ToList();
                if (narrowed.Count > 0)
                {
                    candidates = narrowed;
                    break;
                }
            }
        }

        if (candidates.Count == 0)
        {
            throw WinException.NotFound($"window matching `{pattern}`");
        }
        if (candidates.Count == 1)
        {
            return candidates[0];
        }

        string sample = string.Join("; ", candidates.Take(5).Select(w => $"{w.Title} (pid {w.Pid})"));
        throw WinException.InvalidInput(
            $"`{pattern}` matches {candidates.Count} windows; be more specific, or use `hwnd:<n>`: {sample}");
    }

    public static LocatedWindow Locate(string pattern)
    {
        WindowInfo w = Find(pattern);
        return new LocatedWindow(w.Hwnd, w.Title, w.Rect, w.Cloaked, w.OnScreen);
    }

    public static JsonNode Focus(string pattern)
    {
        WindowInfo window = Find(pattern);
        if (IsIconic(window.Hwnd))
        {
            _ = ShowWindow(window.Hwnd, SW_RESTORE);
        }

        string? method = null;
        if (GetForegroundWindow() == window.Hwnd)
        {
            method = "already-foreground";
        }
        if (method is null && SetForegroundWindow(window.Hwnd) && GetForegroundWindow() == window.Hwnd)
        {
            method = "set-foreground";
        }
        if (method is null)
        {
            nint foreground = GetForegroundWindow();
            uint ownerTid = GetWindowThreadProcessId(foreground, 0);
            uint selfTid = GetCurrentThreadId();
            if (ownerTid != 0 && ownerTid != selfTid)
            {
                bool attached = AttachThreadInput(selfTid, ownerTid, true);
                _ = BringWindowToTop(window.Hwnd);
                bool raised = SetForegroundWindow(window.Hwnd);
                if (attached)
                {
                    _ = AttachThreadInput(selfTid, ownerTid, false);
                }
                if (raised && GetForegroundWindow() == window.Hwnd)
                {
                    method = "attach-input";
                }
            }
        }
        if (method is null)
        {
            const uint flags = SWP_NOMOVE | SWP_NOSIZE;
            _ = SetWindowPos(window.Hwnd, HWND_TOPMOST, 0, 0, 0, 0, flags);
            _ = SetWindowPos(window.Hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, flags);
            _ = SetForegroundWindow(window.Hwnd);
            if (GetForegroundWindow() == window.Hwnd)
            {
                method = "topmost-bounce";
            }
        }

        if (method is null)
        {
            throw WinException.AccessDenied(
                $"`{window.Title}` was raised but Windows kept focus elsewhere; the foreground " +
                "lock only yields to a user click or to the app that owns focus");
        }

        return new JsonObject
        {
            ["hwnd"] = (long)window.Hwnd,
            ["title"] = window.Title,
            ["focused"] = true,
            ["method"] = method,
        };
    }

    public static JsonNode Close(string pattern)
    {
        WindowInfo window = Find(pattern);
        if (!PostMessageW(window.Hwnd, WM_CLOSE, 0, 0))
        {
            throw new WinException(WinUtil.Win32LastError("PostMessageW"));
        }
        return new JsonObject
        {
            ["hwnd"] = (long)window.Hwnd,
            ["title"] = window.Title,
            ["closing"] = true,
        };
    }

    private static JsonNode ShowState(string pattern, int cmd, string label)
    {
        WindowInfo window = Find(pattern);
        _ = ShowWindow(window.Hwnd, cmd);
        return new JsonObject
        {
            ["hwnd"] = (long)window.Hwnd,
            ["title"] = window.Title,
            ["state"] = label,
        };
    }

    public static JsonNode Min(string pattern) => ShowState(pattern, SW_MINIMIZE, "minimized");
    public static JsonNode Max(string pattern) => ShowState(pattern, SW_MAXIMIZE, "maximized");
    public static JsonNode Restore(string pattern) => ShowState(pattern, SW_RESTORE, "restored");
    public static JsonNode Hide(string pattern) => ShowState(pattern, SW_HIDE, "hidden");
    public static JsonNode Show(string pattern) => ShowState(pattern, SW_SHOW, "shown");

    public static JsonNode Top(string pattern, bool off)
    {
        WindowInfo window = Find(pattern);
        if (!IsWindow(window.Hwnd))
        {
            throw WinException.NotFound($"window `{pattern}`");
        }
        nint insertAfter = off ? HWND_NOTOPMOST : HWND_TOPMOST;
        if (!SetWindowPos(window.Hwnd, insertAfter, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE))
        {
            throw new WinException(WinUtil.Win32LastError("SetWindowPos"));
        }
        return new JsonObject
        {
            ["hwnd"] = (long)window.Hwnd,
            ["title"] = window.Title,
            ["topmost"] = !off,
        };
    }

    public static JsonNode Opacity(string pattern, byte alpha)
    {
        WindowInfo window = Find(pattern);
        if (!IsWindow(window.Hwnd)) throw WinException.NotFound($"window `{pattern}`");
        int style = GetWindowLongW(window.Hwnd, GWL_EXSTYLE);
        if (style == 0 && Marshal.GetLastWin32Error() != 0)
            throw new WinException(WinUtil.Win32LastError("GetWindowLongW"));
        bool layered = (style & WS_EX_LAYERED) != 0;
        bool owned = GetPropW(window.Hwnd, OpacityMarker) != 0;
        bool added = false;
        if (!layered && alpha != 255)
        {
            if (!SetPropW(window.Hwnd, OpacityMarker, 1))
                throw new WinException(WinUtil.Win32LastError("SetPropW"));
            if (!TrySetExStyle(window.Hwnd, style | WS_EX_LAYERED, out uint error))
            {
                _ = RemovePropW(window.Hwnd, OpacityMarker);
                throw WinException.Win32("SetWindowLongW", error);
            }
            layered = true;
            owned = added = true;
        }
        if (layered && !SetLayeredWindowAttributes(window.Hwnd, 0, alpha, LWA_ALPHA))
        {
            uint error = (uint)Marshal.GetLastWin32Error();
            if (added)
            {
                // Undo only the style we added during this invocation.
                if (TrySetExStyle(window.Hwnd, style, out _)) _ = RemovePropW(window.Hwnd, OpacityMarker);
            }
            throw WinException.Win32("SetLayeredWindowAttributes", error);
        }
        if (alpha == 255 && owned)
        {
            // Never clear WS_EX_LAYERED if it belonged to the app before WinKit.
            if (layered && !TrySetExStyle(window.Hwnd,
                    GetWindowLongW(window.Hwnd, GWL_EXSTYLE) & ~WS_EX_LAYERED, out uint error))
                throw WinException.Win32("SetWindowLongW", error);
            _ = RemovePropW(window.Hwnd, OpacityMarker);
        }
        return new JsonObject
        {
            ["hwnd"] = (long)window.Hwnd,
            ["title"] = window.Title,
            ["opacity"] = alpha,
        };
    }

    private static bool TrySetExStyle(nint hwnd, int style, out uint error)
    {
        Marshal.SetLastPInvokeError(0);
        int previous = SetWindowLongW(hwnd, GWL_EXSTYLE, style);
        error = (uint)Marshal.GetLastWin32Error();
        return previous != 0 || error == 0;
    }

    private static void Reposition(nint hwnd, string title, int x, int y, int width, int height, uint flags)
    {
        if (!SetWindowPos(hwnd, 0, x, y, width, height, flags))
        {
            uint code = (uint)Marshal.GetLastWin32Error();
            if (code == 5)
            {
                throw WinException.AccessDenied(
                    $"`{title}` runs at a higher integrity level than winkit (it is probably " +
                    "elevated); start winkit elevated to reposition it");
            }
            throw WinException.Win32("SetWindowPos", code);
        }
    }

    private static WinRect CurrentRect(nint hwnd)
    {
        _ = GetWindowRect(hwnd, out WinRect rect);
        return rect;
    }

    public static JsonNode MoveTo(string pattern, int x, int y)
    {
        WindowInfo window = Find(pattern);
        Reposition(window.Hwnd, window.Title, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        WinRect actual = CurrentRect(window.Hwnd);

        return new JsonObject
        {
            ["hwnd"] = (long)window.Hwnd,
            ["title"] = window.Title,
            ["requested"] = new JsonObject { ["left"] = x, ["top"] = y },
            ["rect"] = RectJson(actual),
            ["previous"] = RectJson(window.Rect),
        };
    }

    public static JsonNode Resize(string pattern, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            throw WinException.InvalidInput("width and height must be positive");
        }
        WindowInfo window = Find(pattern);
        Reposition(window.Hwnd, window.Title, 0, 0, width, height, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
        WinRect actual = CurrentRect(window.Hwnd);

        return new JsonObject
        {
            ["hwnd"] = (long)window.Hwnd,
            ["title"] = window.Title,
            ["requested"] = new JsonObject { ["width"] = width, ["height"] = height },
            ["rect"] = RectJson(actual),
            ["previous"] = RectJson(window.Rect),
        };
    }

    public static JsonNode Center(string pattern, bool dryRun = false)
    {
        WindowInfo window = Find(pattern);
        int width = window.Rect.Right - window.Rect.Left;
        int height = window.Rect.Bottom - window.Rect.Top;

        nint monitor = MonitorFromWindow(window.Hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MonitorInfo { cbSize = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfoW(monitor, ref info))
        {
            throw new WinException(WinUtil.Win32LastError("GetMonitorInfoW"));
        }

        WinRect work = info.rcWork;
        int x = work.Left + (work.Right - work.Left - width) / 2;
        int y = work.Top + (work.Bottom - work.Top - height) / 2;
        if (dryRun)
            return new JsonObject
            {
                ["intended"] = new JsonObject { ["action"] = "center", ["left"] = x, ["top"] = y },
                ["current"] = new LocatedWindow(window.Hwnd, window.Title, window.Rect, window.Cloaked, window.OnScreen).ToJson(),
                ["work_area"] = RectJson(work),
                ["dry_run"] = true,
            };

        Reposition(window.Hwnd, window.Title, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        WinRect actual = CurrentRect(window.Hwnd);

        return new JsonObject
        {
            ["hwnd"] = (long)window.Hwnd,
            ["title"] = window.Title,
            ["requested"] = new JsonObject { ["left"] = x, ["top"] = y },
            ["rect"] = RectJson(actual),
            ["previous"] = RectJson(window.Rect),
            ["work_area"] = RectJson(work),
        };
    }
}
