namespace WinKit.Domains;

public enum SortKey
{
    Memory,
    Cpu,
    Name,
    Pid,
}

public enum PriorityLevel
{
    Idle,
    BelowNormal,
    Normal,
    AboveNormal,
    High,
    Realtime,
}

public static class PriorityLevelExtensions
{
    public static string ToCliString(this PriorityLevel level) => level switch
    {
        PriorityLevel.Idle => "idle",
        PriorityLevel.BelowNormal => "below-normal",
        PriorityLevel.Normal => "normal",
        PriorityLevel.AboveNormal => "above-normal",
        PriorityLevel.High => "high",
        PriorityLevel.Realtime => "realtime",
        _ => "normal",
    };

    public static bool TryParse(string raw, out PriorityLevel level)
    {
        switch (raw.ToLowerInvariant())
        {
            case "idle": level = PriorityLevel.Idle; return true;
            case "below-normal": level = PriorityLevel.BelowNormal; return true;
            case "normal": level = PriorityLevel.Normal; return true;
            case "above-normal": level = PriorityLevel.AboveNormal; return true;
            case "high": level = PriorityLevel.High; return true;
            case "realtime": level = PriorityLevel.Realtime; return true;
            default: level = default; return false;
        }
    }
}

public enum EnvScope
{
    Process,
    User,
    Machine,
}

public static class EnvScopeExtensions
{
    public static string ToCliString(this EnvScope scope) => scope switch
    {
        EnvScope.Process => "process",
        EnvScope.User => "user",
        EnvScope.Machine => "machine",
        _ => "process",
    };
}
