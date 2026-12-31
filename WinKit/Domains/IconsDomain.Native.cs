using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;
internal static partial class IconsDomain
{

    private const uint FWF_AUTOARRANGE = 0x0000_0001;
    private const uint FWF_SNAPTOGRID = 0x0008_0000;
    private const uint ArrangeMask = FWF_AUTOARRANGE | FWF_SNAPTOGRID;

    private const int SWC_DESKTOP = 0x0000_0008;
    private const int SWFO_NEEDDISPATCH = 0x0000_0001;
    private const uint SVGIO_ALLVIEW = 0x0000_0002;
    private const uint SVSI_POSITIONITEM = 0x0000_0080;

    private const uint SIGDN_NORMALDISPLAY = 0x0000_0000;
    private const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x8002_8000;

    private const int MDT_EFFECTIVE_DPI = 0;
    private static readonly nint DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);

    private static readonly Guid CLSID_ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    private static readonly Guid IID_IShellWindows = new("85CB6900-4D95-11CF-960C-0080C7F4EE85");
    private static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");

    private const string NoDesktopMessage =
        "Windows desktop view not found: Explorer may not be running, or this is not an interactive desktop session";

    // ------------------------------------------------------------ COM & P/Invoke

    [StructLayout(LayoutKind.Sequential)]
    private struct WinPoint
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct MonitorInfoExW
    {
        public uint cbSize;
        public WinRect rcMonitor;
        public WinRect rcWork;
        public uint dwFlags;
        public fixed char szDevice[32];
    }

    [ComImport]
    [Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellWindows
    {
        // IDispatch slots 3..6
        [PreserveSig] int GetTypeInfoCount(out uint pctinfo);
        [PreserveSig] int GetTypeInfo(uint iTInfo, uint lcid, out nint ppTInfo);
        [PreserveSig] int GetIDsOfNames(in Guid riid, nint rgszNames, uint cNames, uint lcid, nint rgDispId);
        [PreserveSig] int Invoke(int dispIdMember, in Guid riid, uint lcid, ushort wFlags, nint pDispParams, nint pVarResult, nint pExcepInfo, out uint puArgErr);

        // IShellWindows slots 7..15
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(ComVariant index, [MarshalAs(UnmanagedType.IUnknown)] out object? folder);
        [PreserveSig] int NewEnum([MarshalAs(UnmanagedType.IUnknown)] out object? ppunk);
        [PreserveSig] int Register(nint pid, int hwnd, int swClass, out int plCookie);
        [PreserveSig] int RegisterPending(int lThreadId, in ComVariant pvarloc, in ComVariant pvarlocRoot, int swClass, out int plCookie);
        [PreserveSig] int Revoke(int lCookie);
        [PreserveSig] int OnNavigate(int lCookie, in ComVariant pvarLoc);
        [PreserveSig] int OnActivated(int lCookie, short fActive);
        [PreserveSig] int FindWindowSW(
            in ComVariant pvarLoc,
            in ComVariant pvarLocRoot,
            int swClass,
            out int phwnd,
            int swfwOptions,
            [MarshalAs(UnmanagedType.IUnknown)] out object? ppdispOut);
    }

    [ComImport]
    [Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleServiceProvider
    {
        [PreserveSig]
        int QueryService(in Guid guidService, in Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object? ppvObject);
    }

    [ComImport]
    [Guid("000214E2-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellBrowser
    {
        // IOleWindow slots 3..4
        [PreserveSig] int GetWindow(out nint phwnd);
        [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool fEnterMode);
        // IShellBrowser slots 5..15
        [PreserveSig] int InsertMenusSB(nint hmenuShared, nint lpMenuWidths);
        [PreserveSig] int SetMenuSB(nint hmenuShared, nint holemenuRes, nint hwndActiveObject);
        [PreserveSig] int RemoveMenusSB(nint hmenuShared);
        [PreserveSig] int SetStatusTextSB(nint pszStatusText);
        [PreserveSig] int EnableModelessSB([MarshalAs(UnmanagedType.Bool)] bool fEnable);
        [PreserveSig] int TranslateAcceleratorSB(nint pmsg, ushort wID);
        [PreserveSig] int BrowseObject(nint pidl, uint wFlags);
        [PreserveSig] int GetViewStateStream(uint grfMode, out nint ppStrm);
        [PreserveSig] int GetControlWindow(uint id, out nint lphwnd);
        [PreserveSig] int SendControlMsg(uint id, uint uMsg, nint wParam, nint lParam, out nint pret);
        [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object? ppshv);
    }

    [ComImport]
    [Guid("000214E3-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellView
    {
        [PreserveSig] int GetWindow(out nint phwnd);
        [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool fEnterMode);
    }

    [ComImport]
    [Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView
    {
        [PreserveSig] int GetCurrentViewMode(out uint pViewMode);                         // slot 3
        [PreserveSig] int SetCurrentViewMode(uint viewMode);                              // slot 4
        [PreserveSig] int GetFolder(in Guid riid, out nint ppv);                          // slot 5
        [PreserveSig] int Item(int iItemIndex, out nint ppidl);                           // slot 6
        [PreserveSig] int ItemCount(uint uFlags, out int pcItems);                        // slot 7
        [PreserveSig] int Items(uint uFlags, in Guid riid, out nint ppv);                 // slot 8
        [PreserveSig] int GetSelectionMarkedItem(out int piItem);                         // slot 9
        [PreserveSig] int GetFocusedItem(out int piItem);                                 // slot 10
        [PreserveSig] int GetItemPosition(nint pidl, out WinPoint ppt);                   // slot 11
        [PreserveSig] int GetSpacing(ref WinPoint ppt);                                   // slot 12
        [PreserveSig] int GetDefaultSpacing(out WinPoint ppt);                            // slot 13
        [PreserveSig] int GetAutoArrange();                                               // slot 14
        [PreserveSig] int SelectItem(int iItem, uint dwFlags);                            // slot 15
        [PreserveSig] int SelectAndPositionItems(uint cidl, nint apidl, nint apt, uint dwFlags); // slot 16
    }

    [ComImport]
    [Guid("1AF3A467-214F-4298-908E-06B03E0B39F9")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFolderView2
    {
        // IFolderView base methods (slots 3..16)
        [PreserveSig] int GetCurrentViewMode(out uint pViewMode);                         // slot 3
        [PreserveSig] int SetCurrentViewMode(uint viewMode);                              // slot 4
        [PreserveSig] int GetFolder(in Guid riid, out nint ppv);                          // slot 5
        [PreserveSig] int Item(int iItemIndex, out nint ppidl);                           // slot 6
        [PreserveSig] int ItemCount(uint uFlags, out int pcItems);                        // slot 7
        [PreserveSig] int Items(uint uFlags, in Guid riid, out nint ppv);                 // slot 8
        [PreserveSig] int GetSelectionMarkedItem(out int piItem);                         // slot 9
        [PreserveSig] int GetFocusedItem(out int piItem);                                 // slot 10
        [PreserveSig] int GetItemPosition(nint pidl, out WinPoint ppt);                   // slot 11
        [PreserveSig] int GetSpacing(ref WinPoint ppt);                                   // slot 12
        [PreserveSig] int GetDefaultSpacing(out WinPoint ppt);                            // slot 13
        [PreserveSig] int GetAutoArrange();                                               // slot 14
        [PreserveSig] int SelectItem(int iItem, uint dwFlags);                            // slot 15
        [PreserveSig] int SelectAndPositionItems(uint cidl, nint apidl, nint apt, uint dwFlags); // slot 16

        // IFolderView2 methods (slots 17..25)
        [PreserveSig] int SetGroupBy(in PropertyKey key, [MarshalAs(UnmanagedType.Bool)] bool fAscending); // slot 17
        [PreserveSig] int GetGroupBy(out PropertyKey pkey, [MarshalAs(UnmanagedType.Bool)] out bool pfAscending); // slot 18
        [PreserveSig] int SetViewProperty(nint pidl, in PropertyKey propkey, in PropVariant propvar); // slot 19
        [PreserveSig] int GetViewProperty(nint pidl, in PropertyKey propkey, out PropVariant ppropvar); // slot 20
        [PreserveSig] int SetTileViewProperties(nint pidl, nint pszPropList);             // slot 21
        [PreserveSig] int SetExtendedTileViewProperties(nint pidl, nint pszPropList);     // slot 22
        [PreserveSig] int SetText(int iType, nint pwszText);                              // slot 23
        [PreserveSig] int SetCurrentFolderFlags(uint dwMask, uint dwFlags);               // slot 24
        [PreserveSig] int GetCurrentFolderFlags(out uint pdwFlags);                       // slot 25
    }

    private delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, nint lprcMonitor, nint dwData);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(nint hMonitor, ref MonitorInfoExW lpmi);

    [DllImport("shcore.dll", ExactSpelling = true)]
    private static extern int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetThreadDpiAwarenessContext(nint dpiContext);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint FindWindowExW(nint hWndParent, nint hWndChildAfter, string? lpszClass, string? lpszWindow);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint hWnd, out WinRect lpRect);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint hWnd);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetNameFromIDList(nint pidl, uint sigdnName, out nint ppszName);
}
