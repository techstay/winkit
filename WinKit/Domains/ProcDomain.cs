using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;

internal static class ProcDomain
{
    private const uint TH32CS_SNAPPROCESS = 0x0000_0002;
    private const uint PROCESS_TERMINATE = 0x0001;
    private const uint PROCESS_SET_INFORMATION = 0x0200;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    private const uint IDLE_PRIORITY_CLASS = 0x0000_0040;
    private const uint BELOW_NORMAL_PRIORITY_CLASS = 0x0000_4000;
    private const uint NORMAL_PRIORITY_CLASS = 0x0000_0020;
    private const uint ABOVE_NORMAL_PRIORITY_CLASS = 0x0000_8000;
    private const uint HIGH_PRIORITY_CLASS = 0x0000_0080;
    private const uint REALTIME_PRIORITY_CLASS = 0x0000_0100;

    private static readonly TimeSpan CpuSampleWindow = TimeSpan.FromMilliseconds(250);

    private static readonly string[] ProtectedNames =
    [
        "system",
        "registry",
        "smss.exe",
        "csrss.exe",
        "wininit.exe",
        "winlogon.exe",
        "services.exe",
        "lsass.exe",
        "svchost.exe",
    ];

    private static readonly uint[] ProtectedPids = [0, 4];

    private sealed record ProcInfo(uint Pid, uint Ppid, string Name, uint Threads, ulong Memory, double CpuSeconds);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private unsafe struct ProcessEntry32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public nuint th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        public fixed char szExeFile[260];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint cb;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileTime
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(nint hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(nint hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("psapi.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessMemoryInfo(nint hProcess, out ProcessMemoryCounters ppsmemCounters, uint cb);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(
        nint hProcess,
        out FileTime lpCreationTime,
        out FileTime lpExitTime,
        out FileTime lpKernelTime,
        out FileTime lpUserTime);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateProcess(nint hProcess, uint uExitCode);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern uint GetPriorityClass(nint hProcess);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetPriorityClass(nint hProcess, uint dwPriorityClass);

    private static ulong FileTimeTicks(FileTime ft) => ((ulong)ft.dwHighDateTime << 32) | ft.dwLowDateTime;

    private static (ulong Memory, double CpuSeconds) Sample(nint handle)
    {
        uint cb = (uint)Marshal.SizeOf<ProcessMemoryCounters>();
        ulong memory = GetProcessMemoryInfo(handle, out ProcessMemoryCounters counters, cb)
            ? counters.WorkingSetSize
            : 0UL;

        double cpu = GetProcessTimes(handle, out _, out _, out FileTime kernel, out FileTime user)
            ? (FileTimeTicks(kernel) + FileTimeTicks(user)) / 10_000_000.0
            : 0.0;

        return (memory, cpu);
    }

    private static unsafe List<ProcInfo> Enumerate()
    {
        var list = new List<ProcInfo>();
        nint snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == 0 || snapshot == new nint(-1))
        {
            return list;
        }

        try
        {
            var entry = new ProcessEntry32W { dwSize = (uint)sizeof(ProcessEntry32W) };
            if (!Process32FirstW(snapshot, ref entry))
            {
                return list;
            }

            do
            {
                string name = WinUtil.FromWide(new ReadOnlySpan<char>(entry.szExeFile, 260));
                uint pid = entry.th32ProcessID;
                ulong memory = 0;
                double cpuSeconds = 0.0;

                nint handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (handle != 0)
                {
                    try
                    {
                        (memory, cpuSeconds) = Sample(handle);
                    }
                    finally
                    {
                        _ = CloseHandle(handle);
                    }
                }

                list.Add(new ProcInfo(pid, entry.th32ParentProcessID, name, entry.cntThreads, memory, cpuSeconds));
            }
            while (Process32NextW(snapshot, ref entry));
        }
        finally
        {
            _ = CloseHandle(snapshot);
        }

        return list;
    }

    private static Dictionary<uint, double> SampleCpuPercent()
    {
        var before = new Dictionary<uint, double>();
        foreach (ProcInfo p in Enumerate())
        {
            before[p.Pid] = p.CpuSeconds;
        }

        var sw = Stopwatch.StartNew();
        Thread.Sleep(CpuSampleWindow);
        List<ProcInfo> after = Enumerate();
        double elapsed = Math.Max(sw.Elapsed.TotalSeconds, 0.001);
        double cores = Math.Max(SysDomain.LogicalProcessors(), 1u);

        var rates = new Dictionary<uint, double>(after.Count);
        foreach (ProcInfo p in after)
        {
            double delta = before.TryGetValue(p.Pid, out double prev)
                ? Math.Max(p.CpuSeconds - prev, 0.0)
                : 0.0;
            rates[p.Pid] = delta / elapsed * 100.0 / cores;
        }
        return rates;
    }

    public static JsonNode List(string? filter, SortKey sort, int limit)
    {
        List<ProcInfo> list = Enumerate();
        if (filter is not null)
        {
            string needle = filter.ToLowerInvariant();
            list.RemoveAll(p => !p.Name.ToLowerInvariant().Contains(needle, StringComparison.Ordinal));
        }

        Dictionary<uint, double>? rates = sort == SortKey.Cpu ? SampleCpuPercent() : null;

        switch (sort)
        {
            case SortKey.Memory:
                list.Sort((a, b) => b.Memory.CompareTo(a.Memory));
                break;
            case SortKey.Cpu:
                list.Sort((a, b) =>
                {
                    double ra = rates!.TryGetValue(a.Pid, out double va) ? va : -1.0;
                    double rb = rates!.TryGetValue(b.Pid, out double vb) ? vb : -1.0;
                    return rb.CompareTo(ra);
                });
                break;
            case SortKey.Name:
                list.Sort((a, b) => string.Compare(a.Name.ToLowerInvariant(), b.Name.ToLowerInvariant(), StringComparison.Ordinal));
                break;
            case SortKey.Pid:
                list.Sort((a, b) => a.Pid.CompareTo(b.Pid));
                break;
        }

        int effectiveLimit = Math.Max(limit, 1);
        int truncated = Math.Max(0, list.Count - effectiveLimit);
        if (list.Count > effectiveLimit)
        {
            list.RemoveRange(effectiveLimit, list.Count - effectiveLimit);
        }

        var rows = new JsonArray();
        foreach (ProcInfo p in list)
        {
            JsonNode? cpuPct = rates is not null && rates.TryGetValue(p.Pid, out double rate)
                ? JsonValue.Create(Math.Round(rate * 10.0, MidpointRounding.AwayFromZero) / 10.0)
                : null;

            rows.Add(new JsonObject
            {
                ["pid"] = p.Pid,
                ["ppid"] = p.Ppid,
                ["name"] = p.Name,
                ["threads"] = p.Threads,
                ["memory_bytes"] = p.Memory,
                ["memory_human"] = WinUtil.BytesHuman(p.Memory),
                ["cpu_seconds"] = Math.Round(p.CpuSeconds * 10.0, MidpointRounding.AwayFromZero) / 10.0,
                ["cpu_percent"] = cpuPct,
            });
        }

        return new JsonObject
        {
            ["count"] = rows.Count,
            ["truncated"] = truncated,
            ["processes"] = rows,
        };
    }

    private static ProcInfo Resolve(string target)
    {
        List<ProcInfo> matches = Enumerate()
            .Where(p => WinUtil.MatchesSelector(target, [p.Name], p.Pid))
            .ToList();

        if (matches.Count == 0)
        {
            throw WinException.NotFound($"process `{target}`");
        }
        if (matches.Count > 1)
        {
            string sample = string.Join("; ", matches.Take(6).Select(p => $"{p.Name} (pid {p.Pid})"));
            throw WinException.InvalidInput(
                $"`{target}` matches {matches.Count} processes; pass `pid:<n>` or a bare pid: {sample}");
        }
        return matches[0];
    }

    private static ProcInfo ResolveForKill(string target, bool force)
    {
        ProcInfo proc = Resolve(target);
        string lowered = proc.Name.ToLowerInvariant();
        bool critical = ProtectedPids.Contains(proc.Pid) || ProtectedNames.Contains(lowered, StringComparer.Ordinal);
        if (!force && critical)
        {
            throw WinException.AccessDenied(
                $"`{proc.Name}` (pid {proc.Pid}) is a critical system process; pass --force if you really mean it");
        }
        return proc;
    }

    public static JsonNode PreviewKill(string target, bool force)
    {
        ProcInfo proc = ResolveForKill(target, force);
        return new JsonObject
        {
            ["pid"] = proc.Pid,
            ["name"] = proc.Name,
            ["memory_bytes"] = proc.Memory,
            ["threads"] = proc.Threads,
        };
    }

    public static JsonNode Kill(string target, bool force)
    {
        ProcInfo proc = ResolveForKill(target, force);
        nint handle = OpenProcess(PROCESS_TERMINATE, false, proc.Pid);
        if (handle == 0)
        {
            throw WinException.AccessDenied($"opening `{proc.Name}` (pid {proc.Pid})");
        }
        try
        {
            if (!TerminateProcess(handle, 1))
            {
                throw new WinException(WinUtil.Win32LastError("TerminateProcess"));
            }
        }
        finally
        {
            _ = CloseHandle(handle);
        }

        return new JsonObject
        {
            ["pid"] = proc.Pid,
            ["name"] = proc.Name,
            ["terminated"] = true,
        };
    }

    private static uint PriorityFlag(PriorityLevel level) => level switch
    {
        PriorityLevel.Idle => IDLE_PRIORITY_CLASS,
        PriorityLevel.BelowNormal => BELOW_NORMAL_PRIORITY_CLASS,
        PriorityLevel.Normal => NORMAL_PRIORITY_CLASS,
        PriorityLevel.AboveNormal => ABOVE_NORMAL_PRIORITY_CLASS,
        PriorityLevel.High => HIGH_PRIORITY_CLASS,
        PriorityLevel.Realtime => REALTIME_PRIORITY_CLASS,
        _ => NORMAL_PRIORITY_CLASS,
    };

    private static string PriorityName(uint value) => value switch
    {
        IDLE_PRIORITY_CLASS => "idle",
        BELOW_NORMAL_PRIORITY_CLASS => "below-normal",
        NORMAL_PRIORITY_CLASS => "normal",
        ABOVE_NORMAL_PRIORITY_CLASS => "above-normal",
        HIGH_PRIORITY_CLASS => "high",
        REALTIME_PRIORITY_CLASS => "realtime",
        _ => "unknown",
    };

    public static JsonNode Priority(string target, PriorityLevel? level)
    {
        ProcInfo proc = Resolve(target);
        uint access = level.HasValue
            ? PROCESS_QUERY_LIMITED_INFORMATION | PROCESS_SET_INFORMATION
            : PROCESS_QUERY_LIMITED_INFORMATION;

        nint handle = OpenProcess(access, false, proc.Pid);
        if (handle == 0)
        {
            throw WinException.AccessDenied($"opening `{proc.Name}` (pid {proc.Pid})");
        }

        uint previous;
        uint applied;
        try
        {
            previous = GetPriorityClass(handle);
            if (previous == 0)
            {
                throw new WinException(WinUtil.Win32LastError("GetPriorityClass"));
            }

            if (!level.HasValue)
            {
                applied = previous;
            }
            else
            {
                uint wanted = PriorityFlag(level.Value);
                if (wanted == previous)
                {
                    applied = previous;
                }
                else
                {
                    if (!SetPriorityClass(handle, wanted))
                    {
                        uint code = (uint)Marshal.GetLastWin32Error();
                        if (code == 5 || level.Value == PriorityLevel.Realtime)
                        {
                            throw WinException.AccessDenied(
                                $"changing `{proc.Name}` to {level.Value.ToCliString()} priority needs SeIncreaseBasePriority; run elevated");
                        }
                        throw WinException.Win32("SetPriorityClass", code);
                    }
                    applied = wanted;
                }
            }
        }
        finally
        {
            _ = CloseHandle(handle);
        }

        return new JsonObject
        {
            ["pid"] = proc.Pid,
            ["name"] = proc.Name,
            ["priority"] = PriorityName(applied),
            ["previous"] = PriorityName(previous),
            ["changed"] = applied != previous,
        };
    }
}
