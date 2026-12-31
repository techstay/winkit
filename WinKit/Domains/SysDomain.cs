using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;

internal static class SysDomain
{
    private const string VersionKey = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion";
    private const string CpuKey = @"HKLM\HARDWARE\DESCRIPTION\System\CentralProcessor\0";

    private const uint EWX_LOGOFF = 0x0000_0000;
    private const uint EWX_SHUTDOWN = 0x0000_0001;
    private const uint EWX_REBOOT = 0x0000_0002;
    private const uint EWX_FORCE = 0x0000_0004;

    private const uint SHTDN_REASON_MAJOR_APPLICATION = 0x0004_0000;
    private const uint SHTDN_REASON_MINOR_OTHER = 0x0000_0000;
    private const uint SHTDN_REASON_FLAG_PLANNED = 0x8000_0000;

    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x0000_0002;

    private const uint WM_SETTINGCHANGE = 0x001A;
    private const uint SMTO_ABORTIFHUNG = 0x0002;
    private static readonly nint HWND_BROADCAST = new(0xFFFF);

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LuidAndAttributes
    {
        public Luid Luid;
        public uint Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TokenPrivileges
    {
        public uint PrivilegeCount;
        public LuidAndAttributes Privileges;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LockWorkStation();

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ExitWindowsEx(uint uFlags, uint dwReason);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint SendMessageTimeoutW(
        nint hWnd,
        uint msg,
        nuint wParam,
        nint lParam,
        uint fuFlags,
        uint uTimeout,
        out nuint lpdwResult);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetCurrentProcess();

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(nint processHandle, uint desiredAccess, out nint tokenHandle);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? lpSystemName, string lpName, out Luid lpLuid);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        nint tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        in TokenPrivileges newState,
        uint bufferLength,
        nint previousState,
        nint returnLength);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("powrprof.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool SetSuspendState(
        [MarshalAs(UnmanagedType.U1)] bool bHibernate,
        [MarshalAs(UnmanagedType.U1)] bool bForce,
        [MarshalAs(UnmanagedType.U1)] bool bWakeupEventsDisabled);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AbortSystemShutdownW(string? lpMachineName);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool InitiateSystemShutdownExW(
        string? lpMachineName,
        string? lpMessage,
        uint dwTimeout,
        [MarshalAs(UnmanagedType.Bool)] bool bForceAppsClosed,
        [MarshalAs(UnmanagedType.Bool)] bool bRebootAfterShutdown,
        uint dwReason);

    public static string Hostname()
    {
        try
        {
            string name = Environment.MachineName;
            return string.IsNullOrEmpty(name) ? "unknown" : name;
        }
        catch
        {
            return "unknown";
        }
    }

    public static uint LogicalProcessors() => (uint)Math.Max(Environment.ProcessorCount, 1);

    public static ulong UptimeSeconds() => (ulong)Math.Max(0L, Environment.TickCount64) / 1000UL;

    private static (ulong Total, ulong Avail) Memory()
    {
        var status = new MemoryStatusEx
        {
            dwLength = (uint)Marshal.SizeOf<MemoryStatusEx>(),
        };
        if (!GlobalMemoryStatusEx(ref status))
        {
            return (0, 0);
        }
        return (status.ullTotalPhys, status.ullAvailPhys);
    }

    public static JsonNode Info()
    {
        var (total, avail) = Memory();
        uint usedPct = total > 0
            ? (uint)Math.Round((double)(total >= avail ? total - avail : 0) / total * 100.0, MidpointRounding.AwayFromZero)
            : 0u;

        string product = RegDomain.GetString(VersionKey, "ProductName") ?? "Windows";
        string display = RegDomain.GetString(VersionKey, "DisplayVersion") ?? string.Empty;
        string build = RegDomain.GetString(VersionKey, "CurrentBuild") ?? string.Empty;
        uint ubr = RegDomain.GetUInt32(VersionKey, "UBR") ?? 0;

        string firstPart = build.Split('.')[0];
        _ = uint.TryParse(firstPart, NumberStyles.None, CultureInfo.InvariantCulture, out uint buildNumber);
        string osName = buildNumber >= 22_000
            ? product.Replace("Windows 10", "Windows 11", StringComparison.Ordinal)
            : product;

        string cpu = RegDomain.GetString(CpuKey, "ProcessorNameString")?.Trim() ?? "unknown";
        ulong uptime = UptimeSeconds();

        return new JsonObject
        {
            ["hostname"] = Hostname(),
            ["os"] = new JsonObject
            {
                ["name"] = osName,
                ["version"] = display,
                ["build"] = ubr > 0 ? $"{build}.{ubr}" : build,
                ["arch"] = WinUtil.ArchString(),
            },
            ["cpu"] = new JsonObject
            {
                ["name"] = cpu,
                ["logical_processors"] = LogicalProcessors(),
            },
            ["memory"] = new JsonObject
            {
                ["total_bytes"] = total,
                ["available_bytes"] = avail,
                ["total_human"] = WinUtil.BytesHuman(total),
                ["used_percent"] = usedPct,
            },
            ["uptime_seconds"] = uptime,
            ["uptime_human"] = WinUtil.HumanDuration(uptime),
            ["elevated"] = WinUtil.IsElevated(),
        };
    }

    public static JsonNode Battery()
    {
        if (!GetSystemPowerStatus(out SystemPowerStatus status))
        {
            throw new WinException(WinUtil.Win32LastError("GetSystemPowerStatus"));
        }

        JsonNode? acOnline = status.ACLineStatus switch
        {
            0 => JsonValue.Create(false),
            1 => JsonValue.Create(true),
            _ => null,
        };

        if (status.BatteryFlag == 255)
        {
            return new JsonObject
            {
                ["present"] = null,
                ["ac_online"] = acOnline,
            };
        }
        if ((status.BatteryFlag & 128) != 0)
        {
            return new JsonObject
            {
                ["present"] = false,
                ["ac_online"] = acOnline,
            };
        }

        JsonNode? percent = status.BatteryLifePercent == 255
            ? null
            : JsonValue.Create(status.BatteryLifePercent);

        JsonNode? secondsLeft = status.BatteryLifeTime == uint.MaxValue
            ? null
            : JsonValue.Create(status.BatteryLifeTime);

        return new JsonObject
        {
            ["present"] = true,
            ["ac_online"] = acOnline,
            ["percent"] = percent,
            ["charging"] = (status.BatteryFlag & 8) != 0,
            ["low"] = (status.BatteryFlag & 2) != 0,
            ["critical"] = (status.BatteryFlag & 4) != 0,
            ["seconds_left"] = secondsLeft,
        };
    }

    public static JsonNode Uptime()
    {
        ulong secs = UptimeSeconds();
        ulong now = WinUtil.UnixNow();
        ulong boot = now >= secs ? now - secs : 0;
        return new JsonObject
        {
            ["seconds"] = secs,
            ["human"] = WinUtil.HumanDuration(secs),
            ["booted_at"] = WinUtil.UnixToLocalIso(boot),
        };
    }

    public static JsonNode Lock()
    {
        if (!LockWorkStation())
        {
            throw new WinException(WinUtil.Win32LastError("LockWorkStation"));
        }
        return new JsonObject { ["action"] = "lock" };
    }

    public static JsonNode Logoff()
    {
        if (!ExitWindowsEx(EWX_LOGOFF, ShutdownReason()))
        {
            throw Failed("ExitWindowsEx");
        }
        return new JsonObject { ["action"] = "logoff" };
    }

    public static JsonNode Refresh()
    {
        nint sent = SendMessageTimeoutW(
            HWND_BROADCAST,
            WM_SETTINGCHANGE,
            0,
            0,
            SMTO_ABORTIFHUNG,
            2000,
            out _);
        if (sent == 0)
        {
            throw new WinException(WinUtil.Win32LastError("SendMessageTimeoutW"));
        }
        return new JsonObject
        {
            ["broadcast"] = true,
            ["message"] = "WM_SETTINGCHANGE",
        };
    }

    private static void EnableShutdownPrivilege()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out nint token))
        {
            return;
        }
        try
        {
            if (LookupPrivilegeValueW(null, "SeShutdownPrivilege", out Luid luid))
            {
                var priv = new TokenPrivileges
                {
                    PrivilegeCount = 1,
                    Privileges = new LuidAndAttributes
                    {
                        Luid = luid,
                        Attributes = SE_PRIVILEGE_ENABLED,
                    },
                };
                _ = AdjustTokenPrivileges(token, false, in priv, 0, 0, 0);
            }
        }
        finally
        {
            _ = CloseHandle(token);
        }
    }

    internal static uint ValidateDelay(ulong inSecs)
    {
        if (inSecs > uint.MaxValue)
        {
            throw WinException.InvalidInput($"delay {inSecs} seconds exceeds the maximum ({uint.MaxValue})");
        }
        return (uint)inSecs;
    }

    public static JsonNode Sleep()
    {
        EnableShutdownPrivilege();
        if (SetSuspendState(false, false, false))
        {
            return new JsonObject { ["action"] = "sleep" };
        }
        throw new WinException(WinUtil.Win32LastError("SetSuspendState"));
    }

    public static JsonNode Hibernate()
    {
        EnableShutdownPrivilege();
        if (SetSuspendState(true, false, false))
        {
            return new JsonObject { ["action"] = "hibernate" };
        }
        throw WinException.Unsupported(
            "hibernation is disabled on this host (run `powercfg /hibernate on` as administrator)");
    }

    private static uint ShutdownReason()
        => SHTDN_REASON_MAJOR_APPLICATION | SHTDN_REASON_MINOR_OTHER | SHTDN_REASON_FLAG_PLANNED;

    public static JsonNode Shutdown(ulong inSecs, bool force, bool abort)
    {
        EnableShutdownPrivilege();
        if (abort)
        {
            if (!AbortSystemShutdownW(null))
            {
                throw new WinException(WinUtil.Win32LastError("AbortSystemShutdownW"));
            }
            return new JsonObject { ["action"] = "abort" };
        }

        uint timeout = ValidateDelay(inSecs);
        if (timeout == 0)
        {
            uint flags = force ? (EWX_SHUTDOWN | EWX_FORCE) : EWX_SHUTDOWN;
            if (!ExitWindowsEx(flags, ShutdownReason()))
            {
                throw Failed("ExitWindowsEx");
            }
        }
        else
        {
            if (!InitiateSystemShutdownExW(null, null, timeout, force, false, ShutdownReason()))
            {
                throw Failed("InitiateSystemShutdownExW");
            }
        }

        return new JsonObject
        {
            ["action"] = "shutdown",
            ["in_seconds"] = inSecs,
            ["force"] = force,
        };
    }

    public static JsonNode Restart(ulong inSecs, bool force)
    {
        EnableShutdownPrivilege();
        uint timeout = ValidateDelay(inSecs);
        if (timeout == 0)
        {
            uint flags = force ? (EWX_REBOOT | EWX_FORCE) : EWX_REBOOT;
            if (!ExitWindowsEx(flags, ShutdownReason()))
            {
                throw Failed("ExitWindowsEx");
            }
        }
        else
        {
            if (!InitiateSystemShutdownExW(null, null, timeout, force, true, ShutdownReason()))
            {
                throw Failed("InitiateSystemShutdownExW");
            }
        }

        return new JsonObject
        {
            ["action"] = "restart",
            ["in_seconds"] = inSecs,
            ["force"] = force,
        };
    }

    private static WinException Failed(string api)
    {
        uint code = (uint)Marshal.GetLastWin32Error();
        return code == 1314
            ? WinException.AccessDenied($"{api} requires the shutdown privilege")
            : WinException.Win32(api, code);
    }
}
