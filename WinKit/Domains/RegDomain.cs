using System.Globalization;
using System.Security;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using WinKit.Core;

namespace WinKit.Domains;

internal abstract record RegValue
{
    public abstract string TypeName { get; }
    public abstract JsonNode Plain();
    public abstract string AsString();

    public sealed record Sz(string Value) : RegValue
    {
        public override string TypeName => "REG_SZ";
        public override JsonNode Plain() => JsonValue.Create(Value)!;
        public override string AsString() => Value;
    }

    public sealed record Expand(string Value) : RegValue
    {
        public override string TypeName => "REG_EXPAND_SZ";
        public override JsonNode Plain() => JsonValue.Create(Value)!;
        public override string AsString() => Value;
    }

    public sealed record Multi(IReadOnlyList<string> Values) : RegValue
    {
        public override string TypeName => "REG_MULTI_SZ";

        public override JsonNode Plain()
        {
            var arr = new JsonArray();
            foreach (string s in Values)
            {
                arr.Add(s);
            }
            return arr;
        }

        public override string AsString() => string.Join(";", Values);
    }

    public sealed record Dword(uint Value) : RegValue
    {
        public override string TypeName => "REG_DWORD";
        public override JsonNode Plain() => JsonValue.Create(Value)!;
        public override string AsString() => Value.ToString(CultureInfo.InvariantCulture);
    }

    public sealed record Qword(ulong Value) : RegValue
    {
        public override string TypeName => "REG_QWORD";
        public override JsonNode Plain() => JsonValue.Create(Value)!;
        public override string AsString() => Value.ToString(CultureInfo.InvariantCulture);
    }

    public sealed record Binary(byte[] Bytes) : RegValue
    {
        public override string TypeName => "REG_BINARY";
        public override JsonNode Plain() => JsonValue.Create(Convert.ToHexString(Bytes))!;
        public override string AsString() => Convert.ToHexString(Bytes);
    }
}

internal static class RegDomain
{
    public static RegistryHive ParseHive(string root) => root.ToUpperInvariant() switch
    {
        "HKCU" or "HKEY_CURRENT_USER" => RegistryHive.CurrentUser,
        "HKLM" or "HKEY_LOCAL_MACHINE" => RegistryHive.LocalMachine,
        "HKCR" or "HKEY_CLASSES_ROOT" => RegistryHive.ClassesRoot,
        "HKU" or "HKEY_USERS" => RegistryHive.Users,
        "HKCC" or "HKEY_CURRENT_CONFIG" => RegistryHive.CurrentConfig,
        var other => throw WinException.InvalidInput(
            $"unknown hive `{other}` (use HKCU, HKLM, HKCR, HKU or HKCC)"),
    };

    public static (RegistryHive Hive, string SubKey) Split(string path)
    {
        string trimmed = path.Trim();
        if (trimmed.Length == 0)
        {
            throw WinException.InvalidInput("empty registry path");
        }
        int sep = trimmed.IndexOf('\\');
        if (sep >= 0)
        {
            return (ParseHive(trimmed[..sep]), trimmed[(sep + 1)..]);
        }
        return (ParseHive(trimmed), string.Empty);
    }

    private static RegistryKey OpenKey(string path, bool writable)
    {
        var (hive, sub) = Split(path);
        RegistryKey baseKey;
        try
        {
            baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
        }
        catch (UnauthorizedAccessException)
        {
            throw WinException.AccessDenied($"registry key `{path}`");
        }
        catch (SecurityException)
        {
            throw WinException.AccessDenied($"registry key `{path}`");
        }

        if (sub.Length == 0)
        {
            return baseKey;
        }

        try
        {
            RegistryKey? opened = baseKey.OpenSubKey(sub, writable);
            baseKey.Dispose();
            if (opened is null)
            {
                throw WinException.NotFound($"registry key `{path}`");
            }
            return opened;
        }
        catch (WinException)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            baseKey.Dispose();
            throw WinException.AccessDenied($"registry key `{path}`");
        }
        catch (SecurityException)
        {
            baseKey.Dispose();
            throw WinException.AccessDenied($"registry key `{path}`");
        }
        catch (IOException ex)
        {
            baseKey.Dispose();
            throw WinException.Io(ex.Message);
        }
    }

    private static RegistryKey CreateKey(string path)
    {
        var (hive, sub) = Split(path);
        if (sub.Length == 0)
        {
            throw WinException.InvalidInput("refusing to create a registry root hive");
        }

        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
        try
        {
            RegistryKey? created = baseKey.CreateSubKey(sub, writable: true);
            if (created is null)
            {
                throw WinException.Win32("RegCreateKeyExW", 5);
            }
            return created;
        }
        catch (UnauthorizedAccessException)
        {
            throw WinException.AccessDenied($"creating registry key `{path}`");
        }
        catch (SecurityException)
        {
            throw WinException.AccessDenied($"creating registry key `{path}`");
        }
        catch (IOException ex)
        {
            throw WinException.Io(ex.Message);
        }
    }

    /// <summary>
    /// Checks that a registry key can be opened read-only without enumerating its values or subkeys.
    /// </summary>
    public static void ProbeKey(string path)
    {
        using (OpenKey(path, writable: false))
        {
        }
    }

    public static RegValue Read(string path, string? name)
    {
        using RegistryKey key = OpenKey(path, writable: false);
        return Query(key, name);
    }

    private static RegValue Query(RegistryKey key, string? name)
    {
        string valueName = name ?? string.Empty;
        object? raw;
        RegistryValueKind kind;
        try
        {
            raw = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (raw is null)
            {
                throw WinException.NotFound($"value `{(string.IsNullOrEmpty(name) ? "(default)" : name)}`");
            }
            kind = key.GetValueKind(valueName);
        }
        catch (WinException)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            throw WinException.AccessDenied("reading registry value");
        }
        catch (SecurityException)
        {
            throw WinException.AccessDenied("reading registry value");
        }
        catch (IOException)
        {
            throw WinException.NotFound($"value `{(string.IsNullOrEmpty(name) ? "(default)" : name)}`");
        }

        return kind switch
        {
            RegistryValueKind.String => new RegValue.Sz(raw as string ?? string.Empty),
            RegistryValueKind.ExpandString => new RegValue.Expand(raw as string ?? string.Empty),
            RegistryValueKind.MultiString => new RegValue.Multi(raw as string[] ?? []),
            RegistryValueKind.DWord => new RegValue.Dword(raw is int i ? unchecked((uint)i) : Convert.ToUInt32(raw, CultureInfo.InvariantCulture)),
            RegistryValueKind.QWord => new RegValue.Qword(raw is long l ? unchecked((ulong)l) : Convert.ToUInt64(raw, CultureInfo.InvariantCulture)),
            _ => new RegValue.Binary(raw as byte[] ?? []),
        };
    }

    internal static void ValidateWritePath(string path)
    {
        var (_, sub) = Split(path);
        if (sub.Trim('\\').Length == 0)
            throw WinException.InvalidInput("refusing to create or write a registry root hive");
    }

    public static void Write(string path, string name, RegValue value)
    {
        ValidateWritePath(path);
        using RegistryKey key = CreateKey(path);
        try
        {
            switch (value)
            {
                case RegValue.Sz sz:
                    key.SetValue(name, sz.Value, RegistryValueKind.String);
                    break;
                case RegValue.Expand ex:
                    key.SetValue(name, ex.Value, RegistryValueKind.ExpandString);
                    break;
                case RegValue.Multi multi:
                    key.SetValue(name, multi.Values.ToArray(), RegistryValueKind.MultiString);
                    break;
                case RegValue.Dword dw:
                    key.SetValue(name, unchecked((int)dw.Value), RegistryValueKind.DWord);
                    break;
                case RegValue.Qword qw:
                    key.SetValue(name, unchecked((long)qw.Value), RegistryValueKind.QWord);
                    break;
                case RegValue.Binary bin:
                    key.SetValue(name, bin.Bytes, RegistryValueKind.Binary);
                    break;
            }
        }
        catch (UnauthorizedAccessException)
        {
            throw WinException.AccessDenied($"writing `{path}\\{name}`");
        }
        catch (SecurityException)
        {
            throw WinException.AccessDenied($"writing `{path}\\{name}`");
        }
        catch (IOException ex)
        {
            throw WinException.Io(ex.Message);
        }
    }

    public static void DeleteValue(string path, string name)
    {
        using RegistryKey key = OpenKey(path, writable: true);
        try
        {
            key.DeleteValue(name, throwOnMissingValue: true);
        }
        catch (ArgumentException)
        {
            throw WinException.NotFound($"value `{name}` in `{path}`");
        }
        catch (UnauthorizedAccessException)
        {
            throw WinException.AccessDenied($"deleting `{path}\\{name}`");
        }
        catch (SecurityException)
        {
            throw WinException.AccessDenied($"deleting `{path}\\{name}`");
        }
        catch (IOException ex)
        {
            throw WinException.Io(ex.Message);
        }
    }

    internal static void ValidateDeleteKeyPath(string path)
    {
        var (_, sub) = Split(path);
        if (sub.Trim('\\').Length == 0)
            throw WinException.InvalidInput("refusing to delete a registry root hive");
    }

    internal static JsonObject PreviewDelete(string path, string? name, bool recursive)
    {
        if (name is null) ValidateDeleteKeyPath(path);
        try
        {
            using var key = OpenKey(path, writable: false);
            if (name is not null)
            {
                bool exists = key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase);
                return new JsonObject { ["target_exists"] = exists, ["readable"] = true, ["would_delete"] = exists };
            }
            bool needsRecursive = key.SubKeyCount > 0 && !recursive;
            return new JsonObject { ["target_exists"] = true, ["readable"] = true,
                ["requires_recursive"] = needsRecursive, ["would_delete"] = !needsRecursive };
        }
        catch (WinException ex) when (ex.Error.Kind == WinErrorKind.NotFound)
        {
            return new JsonObject { ["target_exists"] = false, ["readable"] = true, ["would_delete"] = false };
        }
        catch (Exception ex) when ((ex is WinException we && we.Error.Kind == WinErrorKind.AccessDenied) ||
            ex is UnauthorizedAccessException or SecurityException)
        {
            return new JsonObject { ["target_exists"] = null, ["readable"] = false, ["would_delete"] = null };
        }
    }

    public static void DeleteKey(string path, bool recursive)
    {
        ValidateDeleteKeyPath(path);
        var (hive, sub) = Split(path);

        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
        try
        {
            if (recursive)
            {
                baseKey.DeleteSubKeyTree(sub, throwOnMissingSubKey: true);
            }
            else
            {
                baseKey.DeleteSubKey(sub, throwOnMissingSubKey: true);
            }
        }
        catch (ArgumentException)
        {
            throw WinException.NotFound($"registry key `{path}`");
        }
        catch (InvalidOperationException)
        {
            // Non-empty key when recursive == false; matches RegDeleteKeyW error 5.
            throw WinException.Win32("RegDeleteKeyW", 5);
        }
        catch (UnauthorizedAccessException)
        {
            throw WinException.AccessDenied($"deleting `{path}`");
        }
        catch (SecurityException)
        {
            throw WinException.AccessDenied($"deleting `{path}`");
        }
        catch (IOException ex)
        {
            throw WinException.Io(ex.Message);
        }
    }

    public static List<(string Name, RegValue Value)> ListValues(string path)
    {
        using RegistryKey key = OpenKey(path, writable: false);
        string[] names;
        try
        {
            names = key.GetValueNames();
        }
        catch (UnauthorizedAccessException)
        {
            throw WinException.AccessDenied($"registry key `{path}`");
        }
        catch (SecurityException)
        {
            throw WinException.AccessDenied($"registry key `{path}`");
        }

        var result = new List<(string, RegValue)>(names.Length);
        foreach (string name in names)
        {
            RegValue val = Query(key, name.Length == 0 ? null : name);
            result.Add((name, val));
        }
        return result;
    }

    public static List<string> ListSubkeys(string path)
    {
        using RegistryKey key = OpenKey(path, writable: false);
        try
        {
            return [.. key.GetSubKeyNames()];
        }
        catch (UnauthorizedAccessException)
        {
            throw WinException.AccessDenied($"registry key `{path}`");
        }
        catch (SecurityException)
        {
            throw WinException.AccessDenied($"registry key `{path}`");
        }
    }

    public static string? GetString(string path, string name)
    {
        try
        {
            return Read(path, name).AsString();
        }
        catch
        {
            return null;
        }
    }

    public static uint? GetUInt32(string path, string name)
    {
        try
        {
            return Read(path, name) switch
            {
                RegValue.Dword d => d.Value,
                RegValue.Qword q => unchecked((uint)q.Value),
                _ => null,
            };
        }
        catch
        {
            return null;
        }
    }

    public static RegValue ParseValue(string typeName, string raw) => typeName switch
    {
        "sz" => new RegValue.Sz(raw),
        "expand" => new RegValue.Expand(raw),
        "dword" => new RegValue.Dword(ParseUInt32(raw)),
        "qword" => new RegValue.Qword(ParseUInt64(raw)),
        "multi" => new RegValue.Multi(raw.Split(';').Select(s => s.Trim()).ToList()),
        "binary" => ParseBinary(raw),
        var other => throw WinException.InvalidInput($"unknown registry type `{other}`"),
    };

    private static RegValue.Binary ParseBinary(string raw)
    {
        var sb = new System.Text.StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            if (!char.IsWhiteSpace(c))
            {
                sb.Append(c);
            }
        }
        string cleaned = sb.ToString();
        foreach (char c in cleaned)
        {
            if (c > 0x7F)
            {
                throw WinException.InvalidInput("binary value must contain only ASCII hex digits");
            }
        }
        if (cleaned.Length % 2 != 0)
        {
            throw WinException.InvalidInput("binary value must have an even number of hex digits");
        }
        byte[] bytes = new byte[cleaned.Length / 2];
        for (int i = 0; i < cleaned.Length; i += 2)
        {
            string pair = cleaned.Substring(i, 2);
            if (!byte.TryParse(pair, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte b))
            {
                throw WinException.InvalidInput($"`{pair}` is not valid hex");
            }
            bytes[i / 2] = b;
        }
        return new RegValue.Binary(bytes);
    }

    private static uint ParseUInt32(string raw)
    {
        string t = raw.Trim();
        uint result;
        bool ok = t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? uint.TryParse(t[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out result)
            : uint.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out result);
        if (!ok)
        {
            throw WinException.InvalidInput($"`{raw}` is not a 32-bit integer");
        }
        return result;
    }

    private static ulong ParseUInt64(string raw)
    {
        string t = raw.Trim();
        ulong result;
        bool ok = t.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            ? ulong.TryParse(t[2..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out result)
            : ulong.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out result);
        if (!ok)
        {
            throw WinException.InvalidInput($"`{raw}` is not a 64-bit integer");
        }
        return result;
    }
}
