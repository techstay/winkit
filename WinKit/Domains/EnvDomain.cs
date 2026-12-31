using System.Collections;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;

internal static class EnvDomain
{
    private const string UserKey = @"HKCU\Environment";
    private const string MachineKey = @"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\Environment";

    private static string KeyFor(EnvScope scope) => scope switch
    {
        EnvScope.Process => throw WinException.InvalidInput(
            "the process scope has no persistent storage; use `list` or `get`"),
        EnvScope.User => UserKey,
        EnvScope.Machine => MachineKey,
        _ => throw WinException.InvalidInput("unknown scope"),
    };

    public static JsonNode List(EnvScope scope)
    {
        List<(string Name, string Value)> items;
        if (scope == EnvScope.Process)
        {
            items = [];
            foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                string k = entry.Key?.ToString() ?? string.Empty;
                string v = entry.Value?.ToString() ?? string.Empty;
                items.Add((k, v));
            }
        }
        else
        {
            string key = KeyFor(scope);
            items = RegDomain.ListValues(key)
                .Where(pair => pair.Name.Length > 0)
                .Select(pair => (pair.Name, pair.Value.AsString()))
                .ToList();
        }

        items.Sort((a, b) => string.Compare(a.Name.ToLowerInvariant(), b.Name.ToLowerInvariant(), StringComparison.Ordinal));

        var arr = new JsonArray();
        foreach (var (name, value) in items)
        {
            arr.Add(new JsonObject
            {
                ["name"] = name,
                ["value"] = value,
            });
        }

        return new JsonObject
        {
            ["scope"] = scope.ToCliString(),
            ["count"] = items.Count,
            ["variables"] = arr,
        };
    }

    public static JsonNode Get(string name, EnvScope scope)
    {
        string value;
        if (scope == EnvScope.Process)
        {
            string? found = Environment.GetEnvironmentVariable(name);
            if (found is null)
            {
                throw WinException.NotFound($"variable `{name}`");
            }
            value = found;
        }
        else
        {
            try
            {
                value = RegDomain.Read(KeyFor(scope), name).AsString();
            }
            catch (WinException ex) when (ex.Error.Kind == WinErrorKind.NotFound)
            {
                throw WinException.NotFound($"variable `{name}` in {scope.ToCliString()} scope");
            }
        }

        return new JsonObject
        {
            ["scope"] = scope.ToCliString(),
            ["name"] = name,
            ["value"] = value,
        };
    }

    public static JsonNode Set(string name, string value, EnvScope scope, bool dryRun)
    {
        if (name.Length == 0 || name.Contains('='))
        {
            throw WinException.InvalidInput("variable names cannot be empty or contain `=`");
        }

        string key = KeyFor(scope);
        RegValue? existing = null;
        try
        {
            existing = RegDomain.Read(key, name);
        }
        catch
        {
            // Missing variable is normal when creating a new one.
        }

        RegValue toWrite = existing is RegValue.Expand
            ? new RegValue.Expand(value)
            : new RegValue.Sz(value);
        string? previous = existing?.AsString();

        if (dryRun)
        {
            return new JsonObject
            {
                ["scope"] = scope.ToCliString(),
                ["name"] = name,
                ["type"] = toWrite.TypeName,
                ["value"] = value,
                ["previous"] = previous,
                ["applied"] = false,
                ["dry_run"] = true,
            };
        }

        RegDomain.Write(key, name, toWrite);
        WinUtil.BroadcastSettingChange("Environment");

        return new JsonObject
        {
            ["scope"] = scope.ToCliString(),
            ["name"] = name,
            ["type"] = toWrite.TypeName,
            ["value"] = value,
            ["previous"] = previous,
            ["applied"] = true,
            ["note"] = "already-running processes keep their old copy until restarted",
        };
    }

    public static JsonNode Del(string name, EnvScope scope, bool dryRun)
    {
        string key = KeyFor(scope);
        string previous = RegDomain.Read(key, name).AsString();

        if (dryRun)
        {
            return new JsonObject
            {
                ["scope"] = scope.ToCliString(),
                ["name"] = name,
                ["previous"] = previous,
                ["applied"] = false,
                ["dry_run"] = true,
            };
        }

        RegDomain.DeleteValue(key, name);
        WinUtil.BroadcastSettingChange("Environment");

        return new JsonObject
        {
            ["scope"] = scope.ToCliString(),
            ["name"] = name,
            ["previous"] = previous,
            ["applied"] = true,
        };
    }
}
