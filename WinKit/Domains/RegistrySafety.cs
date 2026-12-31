using WinKit.Core;

namespace WinKit.Domains;

internal static class RegistrySafety
{
    private static readonly string[] ProtectedRegistryPrefixes =
    [
        @"hklm\sam",
        @"hklm\security",
        @"hklm\system\currentcontrolset\control\lsa",
    ];

    internal static bool IsProtectedKey(string key) => IsProtected(key, includeAncestors: false);

    // Only recursive deletion reaches protected descendants. A value write on an
    // ancestor does not, so don't require confirmation for unrelated sibling values.
    internal static bool IsProtectedSubtree(string key) => IsProtected(key, includeAncestors: true);

    private static bool IsProtected(string key, bool includeAncestors)
    {
        var (hive, sub) = RegDomain.Split(key);
        if (hive != Microsoft.Win32.RegistryHive.LocalMachine) return false;
        var parts = sub.ToLowerInvariant().Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && parts[0] == "system" && parts[1].StartsWith("controlset", StringComparison.Ordinal)
            && parts[1].Length == 13 && parts[1][10..].All(char.IsAsciiDigit))
            parts[1] = "currentcontrolset";
        string normalized = parts.Length == 0 ? "hklm" : "hklm\\" + string.Join('\\', parts);
        return ProtectedRegistryPrefixes.Any(prefix =>
            normalized == prefix || normalized.StartsWith(prefix + "\\", StringComparison.Ordinal) ||
            (includeAncestors && prefix.StartsWith(normalized + "\\", StringComparison.Ordinal)));
    }

    internal static void EnsureProtectedKeyAllowed(string key, bool assumeYes)
    {
        if (IsProtectedKey(key) && !assumeYes)
        {
            throw WinException.AccessDenied($"`{key}` is a protected system key; pass --yes to modify it");
        }
    }
}
