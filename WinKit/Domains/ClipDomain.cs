using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;

/// <summary>
/// Unicode clipboard access executed on an STA thread with retry on transient contention.
/// </summary>
internal static class ClipDomain
{
    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;
    private const int MaxUtf16Units = 8 * 1024 * 1024;

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(nint hWndNewOwner);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint GetClipboardData(uint uFormat);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint SetClipboardData(uint uFormat, nint hMem);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint GlobalFree(nint hMem);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint GlobalLock(nint hMem);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(nint hMem);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nuint GlobalSize(nint hMem);

    private static void OpenWithRetry()
    {
        uint last = 0;
        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (OpenClipboard(0))
            {
                return;
            }
            last = (uint)Marshal.GetLastWin32Error();
            Thread.Sleep(10);
        }
        throw WinException.Win32("OpenClipboard", last);
    }

    /// <summary>
    /// Checks clipboard availability by opening and immediately closing it without reading its data.
    /// </summary>
    public static void Probe()
    {
        _ = ComHelper.RunOnSta<bool>(() =>
        {
            OpenWithRetry();
            try
            {
                return true;
            }
            finally
            {
                _ = CloseClipboard();
            }
        });
    }

    public static JsonNode Get() => ComHelper.RunOnSta<JsonNode>(() =>
    {
        OpenWithRetry();
        try
        {
            nint handle = GetClipboardData(CF_UNICODETEXT);
            if (handle == 0)
            {
                return new JsonObject
                {
                    ["text"] = string.Empty,
                    ["empty"] = true,
                };
            }

            nuint sizeBytes = GlobalSize(handle);
            int maxUnits = (int)Math.Min(sizeBytes / 2, (nuint)MaxUtf16Units);
            nint ptr = GlobalLock(handle);
            if (ptr == 0)
            {
                return new JsonObject
                {
                    ["text"] = string.Empty,
                    ["empty"] = true,
                };
            }

            string text;
            try
            {
                unsafe
                {
                    char* chars = (char*)ptr;
                    int len = 0;
                    while (len < maxUnits && chars[len] != '\0')
                    {
                        len++;
                    }
                    text = new string(chars, 0, len);
                }
            }
            finally
            {
                _ = GlobalUnlock(handle);
            }

            return new JsonObject
            {
                ["text"] = text,
                ["empty"] = text.Length == 0,
                ["chars"] = WinUtil.RuneCount(text),
            };
        }
        finally
        {
            _ = CloseClipboard();
        }
    });

    public static JsonNode Set(string text) => ComHelper.RunOnSta<JsonNode>(() =>
    {
        OpenWithRetry();
        try
        {
            int byteCount = (text.Length + 1) * 2;
            nint global = GlobalAlloc(GMEM_MOVEABLE, (nuint)byteCount);
            if (global == 0)
            {
                throw new WinException(WinUtil.Win32LastError("GlobalAlloc"));
            }

            bool owned = true;
            try
            {
                nint dest = GlobalLock(global);
                if (dest == 0)
                {
                    throw new WinException(WinUtil.Win32LastError("GlobalLock"));
                }
                try
                {
                    unsafe
                    {
                        fixed (char* src = text)
                        {
                            Buffer.MemoryCopy(src, (void*)dest, byteCount, text.Length * 2L);
                        }
                        ((char*)dest)[text.Length] = '\0';
                    }
                }
                finally
                {
                    _ = GlobalUnlock(global);
                }

                if (!EmptyClipboard())
                {
                    throw new WinException(WinUtil.Win32LastError("EmptyClipboard"));
                }

                if (SetClipboardData(CF_UNICODETEXT, global) == 0)
                {
                    throw new WinException(WinUtil.Win32LastError("SetClipboardData"));
                }

                // Ownership transferred to Windows.
                owned = false;
            }
            finally
            {
                if (owned)
                {
                    _ = GlobalFree(global);
                }
            }

            return new JsonObject
            {
                ["chars"] = WinUtil.RuneCount(text),
                ["bytes"] = byteCount,
            };
        }
        finally
        {
            _ = CloseClipboard();
        }
    });

    public static JsonNode Clear() => ComHelper.RunOnSta<JsonNode>(() =>
    {
        OpenWithRetry();
        try
        {
            if (!EmptyClipboard())
            {
                throw new WinException(WinUtil.Win32LastError("EmptyClipboard"));
            }
            return new JsonObject { ["cleared"] = true };
        }
        finally
        {
            _ = CloseClipboard();
        }
    });
}
