using System.Globalization;
using System.Runtime.InteropServices;

namespace WinKit.Core;

internal static class WinUtil
{
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private static readonly nint HWND_BROADCAST = new(0xFFFF);
    private const int WinBuiltinAdministratorsSid = 26;

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetLastError();

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool CreateWellKnownSid(
        int wellKnownSidType,
        nint domainSid,
        byte* pSid,
        ref uint cbSid);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool CheckTokenMembership(
        nint tokenHandle,
        byte* sidToCheck,
        [MarshalAs(UnmanagedType.Bool)] out bool isMember);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SendMessageTimeoutW(
        nint hWnd,
        uint msg,
        nuint wParam,
        string? lParam,
        uint fuFlags,
        uint uTimeout,
        out nuint lpdwResult);

    public static uint UnpackHresult(uint hr)
    {
        if ((hr & 0xFFFF_0000u) == 0x8007_0000u && (hr & 0xFFFFu) != 0)
        {
            return hr & 0xFFFFu;
        }
        if (hr != 0)
        {
            return hr;
        }
        return (uint)Marshal.GetLastWin32Error();
    }

    public static WinError Win32LastError(string api)
    {
        var last = (uint)Marshal.GetLastWin32Error();
        if (last == 0)
        {
            last = GetLastError();
        }
        return WinError.Win32(api, UnpackHresult(last));
    }

    public static WinError Win32FromHResult(string api, int hr)
        => WinError.Win32(api, UnpackHresult(unchecked((uint)hr)));

    public static string FromWide(ReadOnlySpan<char> buf)
    {
        int end = buf.IndexOf('\0');
        return end >= 0 ? new string(buf[..end]) : new string(buf);
    }

    public static int RuneCount(string text)
    {
        int count = 0;
        foreach (var _ in text.EnumerateRunes())
        {
            count++;
        }
        return count;
    }

    public static string ArchString() => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => "x86_64",
        Architecture.X86 => "x86",
        Architecture.Arm64 => "aarch64",
        Architecture.Arm => "arm",
        var other => other.ToString().ToLowerInvariant(),
    };

    public static string NowLocalIso()
        => DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

    public static ulong UnixNow()
    {
        long secs = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return secs < 0 ? 0UL : (ulong)secs;
    }

    public static string UnixToLocalIso(ulong secs)
    {
        // Reject timestamps outside DateTimeOffset / Win32 FILETIME representable range.
        if (secs > 253_402_300_799UL)
        {
            return $"unix:{secs}";
        }
        try
        {
            var local = DateTimeOffset.FromUnixTimeSeconds((long)secs).ToLocalTime();
            return local.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        }
        catch
        {
            return $"unix:{secs}";
        }
    }

    public static unsafe bool IsElevated()
    {
        byte* sid = stackalloc byte[68];
        uint sidLen = 68;
        if (!CreateWellKnownSid(WinBuiltinAdministratorsSid, 0, sid, ref sidLen))
        {
            return false;
        }
        return CheckTokenMembership(0, sid, out bool isMember) && isMember;
    }

    public static string HumanDuration(ulong totalSecs)
    {
        ulong days = totalSecs / 86_400;
        ulong rem = totalSecs % 86_400;
        ulong h = rem / 3600;
        ulong m = (rem % 3600) / 60;
        ulong s = rem % 60;
        return days > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{days}d {h:D2}:{m:D2}:{s:D2}")
            : string.Create(CultureInfo.InvariantCulture, $"{h:D2}:{m:D2}:{s:D2}");
    }

    public static string BytesHuman(ulong n)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB", "PiB"];
        double v = n;
        int i = 0;
        while (v >= 1024.0 && i < units.Length - 1)
        {
            v /= 1024.0;
            i++;
        }
        return i == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{n} B")
            : string.Create(CultureInfo.InvariantCulture, $"{v:F1} {units[i]}");
    }

    public static bool MatchesSelector(string pattern, IEnumerable<string> labels, uint pid)
    {
        string p = pattern.Trim();
        if (p.Length == 0)
        {
            return false;
        }
        if (p.StartsWith("pid:", StringComparison.Ordinal))
        {
            string rest = p[4..].Trim();
            return uint.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out uint x) && x == pid;
        }
        bool allAsciiDigit = true;
        foreach (char c in p)
        {
            if (c is < '0' or > '9')
            {
                allAsciiDigit = false;
                break;
            }
        }
        if (allAsciiDigit && uint.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out uint bare) && bare == pid)
        {
            return true;
        }

        string needle = p.ToLowerInvariant();
        foreach (string label in labels)
        {
            if (label.ToLowerInvariant().Contains(needle, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    public static (int X, int Y, int Width, int Height) VirtualScreen()
        => (
            GetSystemMetrics(SM_XVIRTUALSCREEN),
            GetSystemMetrics(SM_YVIRTUALSCREEN),
            GetSystemMetrics(SM_CXVIRTUALSCREEN),
            GetSystemMetrics(SM_CYVIRTUALSCREEN)
        );

    public static bool RectOnScreen(int left, int top, int right, int bottom, (int X, int Y, int Width, int Height) screen)
    {
        var (sx, sy, sw, sh) = screen;
        if (sw <= 0 || sh <= 0)
        {
            return true;
        }
        return right > sx && left < sx + sw && bottom > sy && top < sy + sh;
    }

    public static void BroadcastSettingChange(string? lparam)
    {
        _ = SendMessageTimeoutW(
            HWND_BROADCAST,
            WM_SETTINGCHANGE,
            0,
            lparam,
            SMTO_ABORTIFHUNG,
            1000,
            out _);
    }

    public static void Confirm(string prompt, TextReader? input = null, TextWriter? err = null)
    {
        TextWriter errWriter = err ?? Console.Error;
        TextReader inReader = input ?? Console.In;
        errWriter.Write($"{prompt} [y/N] ");
        errWriter.Flush();
        string? line;
        try
        {
            line = inReader.ReadLine();
        }
        catch (IOException ex)
        {
            throw WinException.Io(ex.Message);
        }

        string answer = (line ?? string.Empty).Trim();
        if (!answer.Equals("y", StringComparison.OrdinalIgnoreCase) &&
            !answer.Equals("yes", StringComparison.OrdinalIgnoreCase))
        {
            throw WinException.Cancelled();
        }
    }
}
