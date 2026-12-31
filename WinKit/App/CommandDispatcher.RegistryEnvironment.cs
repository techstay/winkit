using System.Globalization;
using System.Text.Json.Nodes;
using WinKit.Cli;
using WinKit.Core;
using WinKit.Domains;
using SortKey = WinKit.Domains.SortKey;

namespace WinKit.App;
internal static partial class CommandDispatcher
{
    private static JsonNode DispatchReg(ParsedCli cli, ExecContext ctx) => cli.Action switch
    {
        "get" => DispatchRegGet(cli),
        "set" => DispatchRegSet(cli, ctx),
        "del" => DispatchRegDel(cli, ctx),
        "list" => DispatchRegList(cli),
        _ => throw WinException.NotFound($"command `reg {cli.Action}`"),
    };

    private static JsonNode DispatchRegGet(ParsedCli cli)
    {
        string key = cli.Positionals[0];
        string? name = cli.Positionals.Count > 1 ? cli.Positionals[1] : null;
        RegValue value = RegDomain.Read(key, name);
        return new JsonObject
        {
            ["key"] = key,
            ["name"] = name ?? string.Empty,
            ["type"] = value.TypeName,
            ["value"] = value.Plain(),
        };
    }

    private static JsonNode DispatchRegSet(ParsedCli cli, ExecContext ctx)
    {
        string key = cli.Positionals[0];
        string name = cli.Positionals[1];
        string rawValue = cli.Positionals[2];
        string typeName = cli.GetOption("value_type") ?? "sz";

        RegDomain.ValidateWritePath(key);
        RegValue parsed = RegDomain.ParseValue(typeName, rawValue);
        JsonNode? previous = null;
        try
        {
            previous = RegDomain.Read(key, name).Plain();
        }
        catch
        {
            // Missing previous value is normal.
        }

        if (ctx.DryRun)
        {
            return new JsonObject
            {
                ["key"] = key,
                ["name"] = name,
                ["type"] = parsed.TypeName,
                ["value"] = parsed.Plain(),
                ["previous"] = previous,
                ["protected"] = RegistrySafety.IsProtectedKey(key),
                ["requires_yes"] = !ctx.AssumeYes && RegistrySafety.IsProtectedKey(key),
                ["permissions_checked"] = false,
                ["dry_run"] = true,
            };
        }

        RegistrySafety.EnsureProtectedKeyAllowed(key, ctx.AssumeYes);

        RegDomain.Write(key, name, parsed);
        Audit.Record("reg set", RegistrySetAuditDetail(key, name, parsed.TypeName));

        return new JsonObject
        {
            ["key"] = key,
            ["name"] = name,
            ["type"] = parsed.TypeName,
            ["value"] = parsed.Plain(),
            ["previous"] = previous,
            ["applied"] = true,
        };
    }

    internal static JsonObject RegistrySetAuditDetail(string key, string name, string type)
        => new() { ["key"] = key, ["name"] = name, ["type"] = type };

    private static JsonNode DispatchRegDel(ParsedCli cli, ExecContext ctx)
    {
        string key = cli.Positionals[0];
        string? name = cli.Positionals.Count > 1 ? cli.Positionals[1] : null;
        bool recursive = cli.HasFlag("recursive");
        if (name is null) RegDomain.ValidateDeleteKeyPath(key);

        if (name is not null && recursive)
        {
            throw WinException.InvalidInput("--recursive applies to deleting a whole key, not a single value");
        }

        if (ctx.DryRun)
        {
            JsonObject state = RegDomain.PreviewDelete(key, name, recursive);
            state["key"] = key;
            state["name"] = name;
            state["recursive"] = recursive;
            bool protectedTarget = recursive ? RegistrySafety.IsProtectedSubtree(key) : RegistrySafety.IsProtectedKey(key);
            state["protected"] = protectedTarget;
            state["requires_yes"] = !ctx.AssumeYes && (name is null || protectedTarget);
            state["permissions_checked"] = false;
            state["dry_run"] = true;
            return state;
        }

        if (recursive && RegistrySafety.IsProtectedSubtree(key) && !ctx.AssumeYes)
            throw WinException.AccessDenied("recursive deletion includes a protected system key; pass --yes");
        RegistrySafety.EnsureProtectedKeyAllowed(key, ctx.AssumeYes);

        JsonNode? previous = null;
        if (name is not null)
        {
            try
            {
                previous = RegDomain.Read(key, name).Plain();
            }
            catch
            {
                // Ignore read miss before delete.
            }
            RegDomain.DeleteValue(key, name);
        }
        else
        {
            EnsureKeyDeleteAllowed(name, ctx.AssumeYes);
            RegDomain.DeleteKey(key, recursive);
        }

        Audit.Record("reg del", new JsonObject { ["key"] = key, ["name"] = name });
        return new JsonObject
        {
            ["key"] = key,
            ["name"] = name,
            ["deleted"] = true,
            ["previous"] = previous,
        };
    }

    private static JsonNode DispatchRegList(ParsedCli cli)
    {
        string key = cli.Positionals[0];
        bool valuesFlag = cli.HasFlag("values");
        bool keysFlag = cli.HasFlag("keys");
        bool wantValues = valuesFlag || !keysFlag;
        bool wantKeys = keysFlag || !valuesFlag;

        var payload = new JsonObject { ["key"] = key };
        if (wantValues)
        {
            var items = new JsonArray();
            foreach (var (name, val) in RegDomain.ListValues(key))
            {
                items.Add(new JsonObject
                {
                    ["name"] = name.Length == 0 ? "(default)" : name,
                    ["type"] = val.TypeName,
                    ["value"] = val.Plain(),
                });
            }
            payload["values"] = items;
        }
        if (wantKeys)
        {
            var subkeys = new JsonArray();
            foreach (string sk in RegDomain.ListSubkeys(key))
            {
                subkeys.Add(sk);
            }
            payload["keys"] = subkeys;
        }
        return payload;
    }

    private static JsonNode DispatchEnv(ParsedCli cli, ExecContext ctx)
    {
        EnvScope scope = (cli.GetOption("scope") ?? "process") switch
        {
            "user" => EnvScope.User,
            "machine" => EnvScope.Machine,
            _ => EnvScope.Process,
        };

        return cli.Action switch
        {
            "list" => EnvDomain.List(scope),
            "get" => EnvDomain.Get(cli.Positionals[0], scope),
            "set" => DispatchEnvSet(cli.Positionals[0], cli.Positionals[1], scope, ctx),
            "del" => DispatchEnvDel(cli.Positionals[0], scope, ctx),
            _ => throw WinException.NotFound($"command `env {cli.Action}`"),
        };
    }

    private static JsonNode DispatchEnvSet(string name, string value, EnvScope scope, ExecContext ctx)
    {
        JsonNode result = EnvDomain.Set(name, value, scope, ctx.DryRun);
        if (!ctx.DryRun)
        {
            Audit.Record("env set", new JsonObject { ["name"] = name, ["scope"] = scope.ToCliString() });
        }
        return result;
    }

    private static JsonNode DispatchEnvDel(string name, EnvScope scope, ExecContext ctx)
    {
        JsonNode result = EnvDomain.Del(name, scope, ctx.DryRun);
        if (!ctx.DryRun)
        {
            Audit.Record("env del", new JsonObject { ["name"] = name, ["scope"] = scope.ToCliString() });
        }
        return result;
    }
}
