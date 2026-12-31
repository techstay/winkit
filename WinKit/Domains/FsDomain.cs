using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;

internal static class FsDomain
{
    private const uint SHERB_NOCONFIRMATION = 0x0000_0001;
    private const uint SHERB_NOPROGRESSUI = 0x0000_0002;
    private const uint SHERB_NOSOUND = 0x0000_0004;

    private const uint FILE_WRITE_ATTRIBUTES = 0x0100;
    private const uint FILE_READ_ATTRIBUTES = 0x0080;
    private const uint FILE_SHARE_READ = 0x0000_0001;
    private const uint FILE_SHARE_WRITE = 0x0000_0002;
    private const uint FILE_SHARE_DELETE = 0x0000_0004;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x0200_0000;
    private static readonly nint INVALID_HANDLE_VALUE = new(-1);

    private static readonly Guid CLSID_ShellLink = new("00021401-0000-0000-C000-000000000046");
    private static readonly Guid IID_IShellLinkW = new("000214F9-0000-0000-C000-000000000046");

    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        [PreserveSig] int GetPath(nint pszFile, int cch, nint pfd, uint fFlags);
        [PreserveSig] int GetIDList(out nint ppidl);
        [PreserveSig] int SetIDList(nint pidl);
        [PreserveSig] int GetDescription(nint pszName, int cch);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        [PreserveSig] int GetWorkingDirectory(nint pszDir, int cch);
        [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        [PreserveSig] int GetArguments(nint pszArgs, int cch);
        [PreserveSig] int SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        [PreserveSig] int GetHotkey(out ushort pwHotkey);
        [PreserveSig] int SetHotkey(ushort wHotkey);
        [PreserveSig] int GetShowCmd(out int piShowCmd);
        [PreserveSig] int SetShowCmd(int iShowCmd);
        [PreserveSig] int GetIconLocation(nint pszIconPath, int cch, out int piIcon);
        [PreserveSig] int SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        [PreserveSig] int SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        [PreserveSig] int Resolve(nint hwnd, uint fFlags);
        [PreserveSig] int SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [Guid("0000010B-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersistFile
    {
        [PreserveSig] int GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        [PreserveSig] int Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        [PreserveSig] int Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        [PreserveSig] int SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        [PreserveSig] int GetCurFile(out nint ppszFileName);
    }

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(nint hwnd, string? pszRootPath, uint dwFlags);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern void GetSystemTimeAsFileTime(out ProcDomain.FileTime lpSystemTimeAsFileTime);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TzSpecificLocalTimeToSystemTime(
        in TimeDomain.TimeZoneInformation lpTimeZoneInformation,
        in TimeDomain.SystemTime lpLocalTime,
        out TimeDomain.SystemTime lpUniversalTime);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemTimeToFileTime(in TimeDomain.SystemTime lpSystemTime, out ProcDomain.FileTime lpFileTime);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool SetFileTime(
        nint hFile,
        ProcDomain.FileTime* lpCreationTime,
        ProcDomain.FileTime* lpLastAccessTime,
        ProcDomain.FileTime* lpLastWriteTime);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileTime(
        nint hFile,
        out ProcDomain.FileTime lpCreationTime,
        out ProcDomain.FileTime lpLastAccessTime,
        out ProcDomain.FileTime lpLastWriteTime);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    public static JsonNode EmptyTrash()
    {
        const uint flags = SHERB_NOCONFIRMATION | SHERB_NOPROGRESSUI | SHERB_NOSOUND;
        int hr = SHEmptyRecycleBinW(0, null, flags);
        if (hr < 0)
        {
            throw new WinException(WinUtil.Win32FromHResult("SHEmptyRecycleBinW", hr));
        }
        return new JsonObject { ["emptied"] = true };
    }

    public static List<string> ValidateTrashPaths(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
        {
            throw WinException.InvalidInput("no paths given");
        }
        var resolved = new List<string>(paths.Count);
        foreach (string p in paths)
        {
            string absolute;
            try
            {
                absolute = Path.GetFullPath(p);
            }
            catch (Exception ex)
            {
                throw WinException.Io(ex.Message);
            }
            if (!File.Exists(absolute) && !Directory.Exists(absolute))
            {
                throw WinException.NotFound(absolute);
            }
            string root = Path.GetPathRoot(absolute) ?? throw WinException.InvalidInput("cannot resolve volume");
            if (absolute.TrimEnd('\\').Equals(root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
                throw WinException.InvalidInput("refusing to trash a volume root");
            if (new DriveInfo(root).DriveType != DriveType.Fixed)
                throw WinException.Unsupported("Recycle Bin trash requires a local fixed drive");
            if (!resolved.Contains(absolute, StringComparer.OrdinalIgnoreCase)) resolved.Add(absolute);
        }
        return resolved;
    }

    public static JsonNode Trash(IReadOnlyList<string> paths)
        => RecycleOperation.Trash(ValidateTrashPaths(paths));

    internal static ProcDomain.FileTime UnixSecsToFileTime(ulong unix)
    {
        ulong ticks;
        try
        {
            ticks = checked((unix + 11_644_473_600UL) * 10_000_000UL);
        }
        catch (OverflowException)
        {
            throw WinException.InvalidInput($"timestamp out of range: {unix}");
        }

        return new ProcDomain.FileTime
        {
            dwLowDateTime = (uint)(ticks & 0xFFFF_FFFFUL),
            dwHighDateTime = (uint)(ticks >> 32),
        };
    }

    private static long DaysFromCivil(long year, int month, int day)
    {
        long y = year - (month <= 2 ? 1 : 0);
        long era = y >= 0 ? y / 400 : (y - 399) / 400;
        long yoe = y - era * 400;
        long m = month;
        long doy = (153 * (m + (m > 2 ? -3 : 9)) + 2) / 5 + day - 1;
        long doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
        return era * 146_097 + doe - 719_468;
    }

    private static bool IsLeapYear(long year)
        => (year % 4 == 0 && year % 100 != 0) || year % 400 == 0;

    private static int DaysInMonth(long year, int month) => month switch
    {
        1 or 3 or 5 or 7 or 8 or 10 or 12 => 31,
        4 or 6 or 9 or 11 => 30,
        2 => IsLeapYear(year) ? 29 : 28,
        _ => 0,
    };

    private static (string TimeNoTz, long? OffsetSecs) SplitTzOffset(string time, string raw)
    {
        if (time.EndsWith('Z') || time.EndsWith('z'))
        {
            return (time[..^1], 0L);
        }
        int pos = time.LastIndexOfAny(['+', '-']);
        if (pos >= 0)
        {
            long sign = time[pos] == '-' ? -1L : 1L;
            string off = time[(pos + 1)..];
            string hh;
            string mm;
            int colon = off.IndexOf(':');
            if (colon >= 0)
            {
                hh = off[..colon];
                mm = off[(colon + 1)..];
            }
            else if (off.Length == 4 && off.All(c => c <= 0x7F))
            {
                hh = off[..2];
                mm = off[2..];
            }
            else
            {
                throw WinException.InvalidInput($"invalid timezone offset in `{raw}`");
            }

            if (!long.TryParse(hh, NumberStyles.None, CultureInfo.InvariantCulture, out long hours) ||
                !long.TryParse(mm, NumberStyles.None, CultureInfo.InvariantCulture, out long mins))
            {
                throw WinException.InvalidInput($"invalid timezone offset in `{raw}`");
            }
            if (hours > 23 || mins > 59)
            {
                throw WinException.InvalidInput($"timezone offset out of range in `{raw}`");
            }
            return (time[..pos], sign * (hours * 3600 + mins * 60));
        }
        return (time, null);
    }

    internal static ProcDomain.FileTime ParseTime(string raw)
    {
        string text = raw.Trim();
        if (text.Equals("now", StringComparison.OrdinalIgnoreCase))
        {
            GetSystemTimeAsFileTime(out ProcDomain.FileTime ftNow);
            return ftNow;
        }

        if (text.Length > 0 && text.All(c => c is >= '0' and <= '9'))
        {
            if (!ulong.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out ulong unix))
            {
                throw WinException.InvalidInput($"`{raw}` is not a unix timestamp");
            }
            return UnixSecsToFileTime(unix);
        }

        int sep = text.IndexOfAny(['T', 't', ' ']);
        if (sep < 0)
        {
            throw WinException.InvalidInput($"cannot parse time `{raw}`");
        }
        string date = text[..sep];
        string timeRaw = text[(sep + 1)..];

        var (timeNoTz, offsetSecs) = SplitTzOffset(timeRaw, raw);

        string[] dParts = date.Split('-');
        if (dParts.Length != 3 ||
            !ushort.TryParse(dParts[0], NumberStyles.None, CultureInfo.InvariantCulture, out ushort year) ||
            !ushort.TryParse(dParts[1], NumberStyles.None, CultureInfo.InvariantCulture, out ushort month) ||
            !ushort.TryParse(dParts[2], NumberStyles.None, CultureInfo.InvariantCulture, out ushort day))
        {
            throw WinException.InvalidInput($"cannot parse time `{raw}`");
        }

        string[] tParts = timeNoTz.Split(':');
        if (tParts.Length is < 2 or > 3 ||
            !ushort.TryParse(tParts[0], NumberStyles.None, CultureInfo.InvariantCulture, out ushort hour) ||
            !ushort.TryParse(tParts[1], NumberStyles.None, CultureInfo.InvariantCulture, out ushort minute))
        {
            throw WinException.InvalidInput($"cannot parse time `{raw}`");
        }

        ushort second = 0;
        if (tParts.Length == 3)
        {
            string secPart = tParts[2];
            int dot = secPart.IndexOf('.');
            string intPart = dot >= 0 ? secPart[..dot] : secPart;
            string fracPart = dot >= 0 ? secPart[(dot + 1)..] : string.Empty;
            if (fracPart.Length > 0 && !fracPart.All(c => c is >= '0' and <= '9'))
            {
                throw WinException.InvalidInput($"cannot parse time `{raw}`");
            }
            if (!ushort.TryParse(intPart, NumberStyles.None, CultureInfo.InvariantCulture, out second))
            {
                throw WinException.InvalidInput($"cannot parse time `{raw}`");
            }
        }

        if (month == 0 || month > 12 || day == 0 || day > DaysInMonth(year, month) ||
            hour > 23 || minute > 59 || second > 59)
        {
            throw WinException.InvalidInput($"invalid date/time `{raw}`");
        }

        if (offsetSecs.HasValue)
        {
            long days = DaysFromCivil(year, month, day);
            long localSecs = days * 86_400L + hour * 3600L + minute * 60L + second;
            long utcSecs = localSecs - offsetSecs.Value;
            if (utcSecs < 0)
            {
                throw WinException.InvalidInput($"`{raw}` is before the supported epoch");
            }
            return UnixSecsToFileTime((ulong)utcSecs);
        }

        var local = new TimeDomain.SystemTime
        {
            Year = year,
            Month = month,
            Day = day,
            Hour = hour,
            Minute = minute,
            Second = second,
        };
        _ = TimeDomain.GetTimeZoneInformation(out TimeDomain.TimeZoneInformation tz);
        if (!TzSpecificLocalTimeToSystemTime(in tz, in local, out TimeDomain.SystemTime utc))
        {
            throw WinException.InvalidInput($"`{raw}` is not a valid local time");
        }
        if (!SystemTimeToFileTime(in utc, out ProcDomain.FileTime ft))
        {
            throw WinException.InvalidInput($"`{raw}` could not be converted");
        }
        return ft;
    }

    internal static ulong FileTimeToUnix(ProcDomain.FileTime ft)
    {
        ulong ticks = ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;
        ulong secs = ticks / 10_000_000UL;
        return secs >= 11_644_473_600UL ? secs - 11_644_473_600UL : 0UL;
    }

    public static unsafe JsonNode TouchTime(
        string path,
        string? created,
        string? modified,
        string? accessed,
        bool dryRun)
    {
        ProcDomain.FileTime? creation = created is not null ? ParseTime(created) : null;
        ProcDomain.FileTime? accessedFt = accessed is not null ? ParseTime(accessed) : null;
        ProcDomain.FileTime? modifiedFt = modified is not null ? ParseTime(modified) : null;
        bool toWrite = creation.HasValue || accessedFt.HasValue || modifiedFt.HasValue;

        bool exists = File.Exists(path) || Directory.Exists(path);
        if (!exists)
        {
            throw WinException.NotFound(path);
        }

        // Preview and metadata-only calls request read attributes, never write attributes.
        nint handle = CreateFileW(
            path,
            !dryRun && toWrite ? FILE_WRITE_ATTRIBUTES | FILE_READ_ATTRIBUTES : FILE_READ_ATTRIBUTES,
            FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
            0,
            OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS,
            0);

        if (handle == INVALID_HANDLE_VALUE || handle == 0)
        {
            if (File.Exists(path) || Directory.Exists(path))
            {
                throw WinException.AccessDenied(path);
            }
            throw WinException.NotFound(path);
        }

        try
        {
            if (dryRun)
            {
                if (!GetFileTime(handle, out var existingC, out var existingA, out var existingW))
                    throw new WinException(WinUtil.Win32LastError("GetFileTime"));
                return new JsonObject
                {
                    ["path"] = path,
                    ["created"] = FileTimeToUnix(creation ?? existingC),
                    ["modified"] = FileTimeToUnix(modifiedFt ?? existingW),
                    ["accessed"] = FileTimeToUnix(accessedFt ?? existingA),
                    ["current"] = new JsonObject {
                        ["created"] = FileTimeToUnix(existingC),
                        ["modified"] = FileTimeToUnix(existingW),
                        ["accessed"] = FileTimeToUnix(existingA),
                    },
                    ["applied"] = false,
                    ["dry_run"] = true,
                };
            }
            if (toWrite)
            {
                ProcDomain.FileTime cVal = creation ?? default;
                ProcDomain.FileTime aVal = accessedFt ?? default;
                ProcDomain.FileTime mVal = modifiedFt ?? default;
                bool ok = SetFileTime(
                    handle,
                    creation.HasValue ? &cVal : null,
                    accessedFt.HasValue ? &aVal : null,
                    modifiedFt.HasValue ? &mVal : null);
                if (!ok)
                {
                    throw new WinException(WinUtil.Win32LastError("SetFileTime"));
                }
            }

            if (!GetFileTime(handle, out ProcDomain.FileTime c, out ProcDomain.FileTime a, out ProcDomain.FileTime w))
            {
                throw new WinException(WinUtil.Win32LastError("GetFileTime"));
            }

            return new JsonObject
            {
                ["path"] = path,
                ["created"] = FileTimeToUnix(c),
                ["accessed"] = FileTimeToUnix(a),
                ["modified"] = FileTimeToUnix(w),
                ["applied"] = toWrite,
            };
        }
        finally
        {
            _ = CloseHandle(handle);
        }
    }

    internal static (string File, int Index) ParseIconLocation(string raw)
    {
        int comma = raw.LastIndexOf(',');
        string file = comma >= 0 ? raw[..comma] : raw;
        string indexPart = comma >= 0 ? raw[(comma + 1)..] : "0";
        if (!int.TryParse(indexPart.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int idx))
        {
            throw WinException.InvalidInput($"invalid icon index in `{raw}`");
        }
        return (file, idx);
    }

    internal static bool ValidateShortcutDestination(string link)
    {
        if (!Path.GetExtension(link).Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            throw WinException.InvalidInput("shortcut destination must end in .lnk");
        if (Directory.Exists(link))
            throw WinException.InvalidInput("shortcut destination is a directory");
        return File.Exists(link);
    }

    public static JsonNode Shortcut(
        string target,
        string link,
        string? args,
        string? workdir,
        string? icon,
        bool dryRun,
        bool overwriteAuthorized = false)
    {
        if (!File.Exists(target) && !Directory.Exists(target))
        {
            throw WinException.NotFound(target);
        }
        bool overwrites = ValidateShortcutDestination(link);
        if (Path.GetFullPath(target).Equals(Path.GetFullPath(link), StringComparison.OrdinalIgnoreCase))
            throw WinException.InvalidInput("shortcut destination equals its target");
        if (!dryRun && overwrites && !overwriteAuthorized)
            throw WinException.InvalidInput("refusing to overwrite an existing shortcut without --yes");
        (string File, int Index)? parsedIcon = icon is not null ? ParseIconLocation(icon) : null;

        if (dryRun)
        {
            return new JsonObject
            {
                ["link"] = link,
                ["target"] = target,
                ["created"] = false,
                ["overwrites"] = overwrites,
                ["args"] = args,
                ["workdir"] = workdir,
                ["icon"] = icon,
                ["dry_run"] = true,
            };
        }

        return ComHelper.RunOnSta<JsonNode>(() =>
        {
            IShellLinkW? shellLink = null;
            try
            {
                int hr = ComHelper.CoCreateInstance(
                    in CLSID_ShellLink,
                    0,
                    ComHelper.CLSCTX_ALL,
                    in IID_IShellLinkW,
                    out object? obj);
                if (hr < 0 || obj is not IShellLinkW sl)
                {
                    throw new WinException(WinUtil.Win32FromHResult("CoCreateInstance(ShellLink)", hr));
                }
                shellLink = sl;

                hr = shellLink.SetPath(target);
                if (hr < 0)
                {
                    throw new WinException(WinUtil.Win32FromHResult("IShellLink::SetPath", hr));
                }

                if (args is not null)
                {
                    hr = shellLink.SetArguments(args);
                    if (hr < 0)
                    {
                        throw new WinException(WinUtil.Win32FromHResult("IShellLink::SetArguments", hr));
                    }
                }
                if (workdir is not null)
                {
                    hr = shellLink.SetWorkingDirectory(workdir);
                    if (hr < 0)
                    {
                        throw new WinException(WinUtil.Win32FromHResult("IShellLink::SetWorkingDirectory", hr));
                    }
                }
                if (parsedIcon is { } ic)
                {
                    hr = shellLink.SetIconLocation(ic.File, ic.Index);
                    if (hr < 0)
                    {
                        throw new WinException(WinUtil.Win32FromHResult("IShellLink::SetIconLocation", hr));
                    }
                }

                if (shellLink is not IPersistFile persist)
                {
                    throw new WinException(WinUtil.Win32FromHResult("IShellLink cast to IPersistFile", unchecked((int)0x80004002)));
                }
                // Write to a fresh same-directory link, then move with the approved
                // overwrite policy. An unapproved destination created after validation
                // cannot be overwritten by the shell link Save method.
                string finalPath = Path.GetFullPath(link);
                string temporary = Path.Combine(Path.GetDirectoryName(finalPath)!, $".winkit-{Guid.NewGuid():N}.lnk");
                try
                {
                    hr = persist.Save(temporary, true);
                    if (hr < 0)
                        throw new WinException(WinUtil.Win32FromHResult("IPersistFile::Save", hr));
                    File.Move(temporary, finalPath, overwriteAuthorized);
                }
                finally
                {
                    if (File.Exists(temporary)) File.Delete(temporary);
                }

                return new JsonObject
                {
                    ["link"] = link,
                    ["target"] = target,
                    ["created"] = true,
                };
            }
            finally
            {
                ComHelper.SafeRelease(shellLink);
            }
        });
    }
}
