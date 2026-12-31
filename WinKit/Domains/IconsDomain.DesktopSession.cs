using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;
internal static partial class IconsDomain
{
    // ------------------------------------------------------------ live session

    private sealed class LiveEntry(IconItem item, nint pidl)
    {
        public IconItem Item { get; } = item;
        public nint Pidl { get; } = pidl;
    }

    private sealed class DesktopSession : IDisposable
    {
        public IFolderView View { get; }
        public IFolderView2 View2 { get; }
        public nint ListViewHwnd { get; }
        public List<LiveEntry> Entries { get; }
        public DesktopGeometry Geometry { get; }
        public uint Flags { get; }
        public int[] ListViewSize { get; }
        public int[] Spacing { get; }
        public bool IconsVisible { get; }

        private readonly object _shellViewOwner;

        private DesktopSession(
            object shellViewOwner,
            IFolderView view,
            IFolderView2 view2,
            nint listViewHwnd,
            List<LiveEntry> entries,
            DesktopGeometry geometry,
            uint flags,
            int[] listViewSize,
            int[] spacing,
            bool iconsVisible)
        {
            _shellViewOwner = shellViewOwner;
            View = view;
            View2 = view2;
            ListViewHwnd = listViewHwnd;
            Entries = entries;
            Geometry = geometry;
            Flags = flags;
            ListViewSize = listViewSize;
            Spacing = spacing;
            IconsVisible = iconsVisible;
        }

        public static DesktopSession Open()
        {
            IShellWindows? shellWindows = null;
            object? dispatch = null;
            IShellBrowser? browser = null;
            object? shellViewObj = null;

            try
            {
                int hr = ComHelper.CoCreateInstance(
                    in CLSID_ShellWindows,
                    0,
                    ComHelper.CLSCTX_ALL,
                    in IID_IShellWindows,
                    out object? swObj);
                if (hr < 0 || swObj is not IShellWindows sw)
                {
                    throw new WinException(WinUtil.Win32FromHResult("CoCreateInstance(ShellWindows)", hr));
                }
                shellWindows = sw;

                var location = ComVariant.FromInt32(0);
                var root = ComVariant.FromInt32(0);
                hr = shellWindows.FindWindowSW(in location, in root, SWC_DESKTOP, out _, SWFO_NEEDDISPATCH, out dispatch);
                if (hr < 0 || dispatch is null)
                {
                    throw WinException.Unsupported(NoDesktopMessage);
                }

                if (dispatch is not IOleServiceProvider provider)
                {
                    throw new WinException(WinUtil.Win32FromHResult("IDispatch cast to IServiceProvider", unchecked((int)0x80004002)));
                }

                hr = provider.QueryService(in SID_STopLevelBrowser, in IID_IShellBrowser, out object? browserObj);
                if (hr < 0 || browserObj is not IShellBrowser sb)
                {
                    throw WinException.Unsupported(NoDesktopMessage);
                }
                browser = sb;

                hr = browser.QueryActiveShellView(out shellViewObj);
                if (hr < 0 || shellViewObj is null)
                {
                    throw WinException.Unsupported(NoDesktopMessage);
                }

                if (shellViewObj is not IShellView shellView)
                {
                    throw WinException.Unsupported(NoDesktopMessage);
                }
                if (shellViewObj is not IFolderView view)
                {
                    throw new WinException(WinUtil.Win32FromHResult("IShellView cast to IFolderView", unchecked((int)0x80004002)));
                }
                if (shellViewObj is not IFolderView2 view2)
                {
                    throw WinException.Unsupported(
                        "current desktop view does not support IFolderView2; cannot safely restore icon positions");
                }

                hr = shellView.GetWindow(out nint defView);
                if (hr < 0 || defView == 0)
                {
                    throw new WinException(WinUtil.Win32FromHResult("IShellView::GetWindow", hr));
                }

                nint listView = FindWindowExW(defView, 0, "SysListView32", null);
                if (listView == 0)
                {
                    throw WinException.Unsupported("desktop icon layer (SysListView32) not found");
                }

                bool visible = IsWindowVisible(listView);
                var (lvSize, spacing) = ReadMetrics(view, listView);
                DesktopGeometry geometry = ReadGeometry();
                uint flags = ReadFlags(view2);
                List<LiveEntry> entries = ReadItems(view);

                object owner = shellViewObj;
                shellViewObj = null; // Ownership transferred to DesktopSession.
                return new DesktopSession(owner, view, view2, listView, entries, geometry, flags, lvSize, spacing, visible);
            }
            finally
            {
                ComHelper.SafeRelease(shellViewObj);
                ComHelper.SafeRelease(browser);
                ComHelper.SafeRelease(dispatch);
                ComHelper.SafeRelease(shellWindows);
            }
        }

        public void EnsureIconsVisible()
        {
            if (!IconsVisible)
            {
                throw WinException.Unsupported(
                    "desktop icons are currently hidden (View -> Show desktop icons is unchecked); aborted");
            }
        }

        public void EnsureNotEmpty()
        {
            if (Entries.Count == 0)
            {
                throw WinException.Unsupported(
                    "no readable icons on the desktop; verify icons were not deleted or hidden");
            }
        }

        public JsonObject StateJson() => new()
        {
            ["icons_visible"] = IconsVisible,
            ["geometry"] = Geometry.ToJson(),
            ["folder_flags"] = Flags,
            ["auto_arrange"] = (Flags & FWF_AUTOARRANGE) != 0,
            ["snap_to_grid"] = (Flags & FWF_SNAPTOGRID) != 0,
            ["listview"] = IntArray(ListViewSize),
            ["spacing"] = IntArray(Spacing),
        };

        public Dictionary<string, int[]> ReadPositions()
        {
            var map = new Dictionary<string, int[]>(Entries.Count, StringComparer.Ordinal);
            foreach (LiveEntry entry in Entries)
            {
                int hr = View.GetItemPosition(entry.Pidl, out WinPoint pt);
                if (hr < 0)
                {
                    throw new WinException(WinUtil.Win32FromHResult("IFolderView::GetItemPosition", hr));
                }
                map[entry.Item.Id] = [pt.X, pt.Y];
            }
            return map;
        }

        public unsafe void MoveTo(List<(string Id, int[] To)> targets)
        {
            var pidls = new List<nint>(targets.Count);
            var points = new List<WinPoint>(targets.Count);
            foreach (var (id, to) in targets)
            {
                LiveEntry? entry = Entries.FirstOrDefault(e => e.Item.Id == id);
                if (entry is null)
                {
                    continue;
                }
                pidls.Add(entry.Pidl);
                points.Add(new WinPoint { X = to[0], Y = to[1] });
            }
            if (pidls.Count == 0)
            {
                return;
            }

            nint[] pidlArr = [.. pidls];
            WinPoint[] pointArr = [.. points];
            fixed (nint* pPidls = pidlArr)
            fixed (WinPoint* pPoints = pointArr)
            {
                int hr = View.SelectAndPositionItems((uint)pidlArr.Length, (nint)pPidls, (nint)pPoints, SVSI_POSITIONITEM);
                if (hr < 0)
                {
                    throw new WinException(WinUtil.Win32FromHResult("IFolderView::SelectAndPositionItems", hr));
                }
            }
        }

        public void Dispose()
        {
            foreach (LiveEntry entry in Entries)
            {
                if (entry.Pidl != 0)
                {
                    Marshal.FreeCoTaskMem(entry.Pidl);
                }
            }
            Entries.Clear();
            ComHelper.SafeRelease(_shellViewOwner);
        }
    }

    private static string NameFromPidl(nint pidl, uint sigdn)
    {
        int hr = SHGetNameFromIDList(pidl, sigdn, out nint ptr);
        if (hr < 0 || ptr == 0)
        {
            return string.Empty;
        }
        try
        {
            return Marshal.PtrToStringUni(ptr) ?? string.Empty;
        }
        finally
        {
            Marshal.FreeCoTaskMem(ptr);
        }
    }

    private static List<LiveEntry> ReadItems(IFolderView view)
    {
        int hr = view.ItemCount(SVGIO_ALLVIEW, out int count);
        if (hr < 0)
        {
            throw new WinException(WinUtil.Win32FromHResult("IFolderView::ItemCount", hr));
        }
        if (count < 0)
        {
            throw WinException.Unsupported("desktop view returned a negative icon count");
        }

        var entries = new List<LiveEntry>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            for (int i = 0; i < count; i++)
            {
                if (view.Item(i, out nint pidl) < 0 || pidl == 0)
                {
                    continue;
                }

                string id = NameFromPidl(pidl, SIGDN_DESKTOPABSOLUTEPARSING);
                string name = NameFromPidl(pidl, SIGDN_NORMALDISPLAY);
                if (view.GetItemPosition(pidl, out WinPoint pt) < 0 || id.Length == 0)
                {
                    Marshal.FreeCoTaskMem(pidl);
                    continue;
                }
                if (!seen.Add(id))
                {
                    Marshal.FreeCoTaskMem(pidl);
                    throw WinException.Unsupported(
                        $"desktop returned duplicate icon id `{id}`; aborted to avoid a corrupt backup");
                }
                entries.Add(new LiveEntry(new IconItem(id, name, pt.X, pt.Y), pidl));
            }
            return entries;
        }
        catch
        {
            foreach (LiveEntry e in entries)
            {
                if (e.Pidl != 0)
                {
                    Marshal.FreeCoTaskMem(e.Pidl);
                }
            }
            throw;
        }
    }

    private static T WithPhysicalPixels<T>(Func<T> action)
    {
        nint previous = 0;
        bool switched = false;
        try
        {
            previous = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
            switched = previous != 0;
        }
        catch
        {
            // Fallback gracefully on builds lacking SetThreadDpiAwarenessContext.
        }

        try
        {
            return action();
        }
        finally
        {
            if (switched)
            {
                try
                {
                    _ = SetThreadDpiAwarenessContext(previous);
                }
                catch
                {
                    // Best-effort restore.
                }
            }
        }
    }

    private static unsafe DesktopGeometry ReadGeometry() => WithPhysicalPixels(() =>
    {
        var (vx, vy, vw, vh) = WinUtil.VirtualScreen();
        var handles = new List<nint>();
        MonitorEnumProc cb = (mon, _, _, _) =>
        {
            handles.Add(mon);
            return true;
        };
        _ = EnumDisplayMonitors(0, 0, cb, 0);
        GC.KeepAlive(cb);

        var monitors = new List<MonitorFingerprint>(handles.Count);
        foreach (nint handle in handles)
        {
            var info = new MonitorInfoExW { cbSize = (uint)sizeof(MonitorInfoExW) };
            if (!GetMonitorInfoW(handle, ref info))
            {
                throw WinException.Unsupported(
                    "failed to read monitor info; aborted (display configuration changing?)");
            }

            uint dpi = 0;
            try
            {
                if (GetDpiForMonitor(handle, MDT_EFFECTIVE_DPI, out uint dpiX, out _) >= 0)
                {
                    dpi = dpiX;
                }
            }
            catch
            {
                dpi = 0;
            }

            string device = WinUtil.FromWide(new ReadOnlySpan<char>(info.szDevice, 32));
            monitors.Add(new MonitorFingerprint(
                device,
                [info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom],
                dpi));
        }

        monitors.Sort((a, b) =>
        {
            for (int i = 0; i < 4; i++)
            {
                int cmp = a.Rect[i].CompareTo(b.Rect[i]);
                if (cmp != 0)
                {
                    return cmp;
                }
            }
            return 0;
        });

        return new DesktopGeometry([vx, vy, vw, vh], monitors);
    });

    private static (int[] ListViewSize, int[] Spacing) ReadMetrics(IFolderView view, nint listView) =>
        WithPhysicalPixels(() =>
        {
            if (!GetClientRect(listView, out WinRect rect))
            {
                throw new WinException(WinUtil.Win32LastError("GetClientRect(icon layer)"));
            }
            WinPoint spacing = default;
            int hr = view.GetSpacing(ref spacing);
            if (hr < 0)
            {
                throw new WinException(WinUtil.Win32FromHResult("IFolderView::GetSpacing", hr));
            }
            return (
                new[] { rect.Right - rect.Left, rect.Bottom - rect.Top },
                new[] { spacing.X, spacing.Y });
        });

    private static uint ReadFlags(IFolderView2 view2)
    {
        int hr = view2.GetCurrentFolderFlags(out uint flags);
        if (hr < 0)
        {
            throw new WinException(WinUtil.Win32FromHResult("IFolderView2::GetCurrentFolderFlags", hr));
        }
        return flags;
    }
}
