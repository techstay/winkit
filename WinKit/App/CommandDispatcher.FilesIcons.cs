using System.Globalization;
using System.Text.Json.Nodes;
using WinKit.Cli;
using WinKit.Core;
using WinKit.Domains;
using SortKey = WinKit.Domains.SortKey;

namespace WinKit.App;
internal static partial class CommandDispatcher
{
    private static JsonNode DispatchFs(ParsedCli cli, ExecContext ctx) => cli.Action switch
    {
        "trash" => DispatchFsTrash(cli, ctx),
        "empty-trash" => DispatchFsEmptyTrash(ctx),
        "shortcut" => DispatchFsShortcut(cli, ctx),
        "touch-time" => DispatchFsTouchTime(cli, ctx),
        _ => throw WinException.NotFound($"command `fs {cli.Action}`"),
    };

    private static JsonNode DispatchFsTrash(ParsedCli cli, ExecContext ctx)
    {
        List<string> resolved = FsDomain.ValidateTrashPaths(cli.Positionals);
        if (ctx.DryRun)
        {
            var arr = new JsonArray();
            foreach (string p in resolved)
            {
                arr.Add(p);
            }
            return new JsonObject
            {
                ["trashed"] = arr,
                ["count"] = resolved.Count,
                ["dry_run"] = true,
            };
        }

        return Guarded(
            ctx,
            "fs trash",
            new JsonObject { ["count"] = resolved.Count },
            () => FsDomain.Trash(cli.Positionals));
    }

    private static JsonNode DispatchFsEmptyTrash(ExecContext ctx)
    {
        if (ctx.DryRun)
        {
            return new JsonObject { ["emptied"] = false, ["requires_confirmation"] = !ctx.AssumeYes, ["dry_run"] = true };
        }
        RequireConfirmation(ctx, "empty the recycle bin");
        return Guarded(ctx, "fs empty-trash", new JsonObject(), FsDomain.EmptyTrash);
    }

    private static JsonNode DispatchFsShortcut(ParsedCli cli, ExecContext ctx)
    {
        string target = cli.Positionals[0];
        string link = cli.Positionals[1];
        bool overwrites = FsDomain.ValidateShortcutDestination(link);
        bool overwriteAuthorized = ConfirmOverwrite(ctx, overwrites, $"overwrite shortcut {link}");
        JsonNode result = FsDomain.Shortcut(
            target,
            link,
            cli.GetOption("args"),
            cli.GetOption("workdir"),
            cli.GetOption("icon"),
            ctx.DryRun,
            overwriteAuthorized);
        if (ctx.DryRun) result["requires_confirmation"] = result["overwrites"]!.GetValue<bool>() && !ctx.AssumeYes;
        if (!ctx.DryRun)
        {
            Audit.Record("fs shortcut", new JsonObject { ["link"] = link });
        }
        return result;
    }

    private static JsonNode DispatchFsTouchTime(ParsedCli cli, ExecContext ctx)
    {
        string path = cli.Positionals[0];
        JsonNode result = FsDomain.TouchTime(
            path,
            cli.GetOption("created"),
            cli.GetOption("modified"),
            cli.GetOption("accessed"),
            ctx.DryRun);
        if (!ctx.DryRun && result is JsonObject obj && obj["applied"]?.GetValue<bool>() == true)
        {
            Audit.Record("fs touch-time", new JsonObject { ["path"] = path });
        }
        return result;
    }

    private static JsonNode DispatchIcons(ParsedCli cli, ExecContext ctx) => cli.Action switch
    {
        "list" => IconsDomain.List(),
        "saved" => IconsDomain.Saved(),
        "save" => DispatchIconsSave(cli.Positionals[0], ctx),
        "restore" => DispatchIconsRestore(cli.Positionals[0], ctx),
        "drop" => DispatchIconsDrop(cli.Positionals[0], ctx),
        _ => throw WinException.NotFound($"command `icons {cli.Action}`"),
    };

    private static JsonNode DispatchIconsSave(string name, ExecContext ctx)
    {
        bool overwriteAuthorized = ConfirmOverwrite(ctx, IconsDomain.BackupExists(name), $"overwrite icon layout backup `{name}`");
        JsonNode result = IconsDomain.Save(name, ctx.DryRun, overwriteAuthorized);
        if (ctx.DryRun) result["requires_confirmation"] = result["overwrites"]!.GetValue<bool>() && !ctx.AssumeYes;
        if (!ctx.DryRun && result is JsonObject obj)
        {
            Audit.Record("icons save", new JsonObject
            {
                ["name"] = name,
                ["items"] = obj["items"]?.DeepClone(),
            });
        }
        return result;
    }

    private static JsonNode DispatchIconsRestore(string name, ExecContext ctx)
    {
        JsonNode result = IconsDomain.Restore(name, ctx.DryRun);
        if (!ctx.DryRun && result is JsonObject obj)
        {
            int missingCount = obj["missing"] is JsonArray arr ? arr.Count : 0;
            Audit.Record("icons restore", new JsonObject
            {
                ["name"] = name,
                ["restored"] = obj["restored"]?.DeepClone(),
                ["to_move"] = obj["to_move"]?.DeepClone(),
                ["missing"] = missingCount,
            });
        }
        return result;
    }

    private static JsonNode DispatchIconsDrop(string name, ExecContext ctx)
    {
        if (!IconsDomain.BackupExists(name)) throw WinException.NotFound($"backup `{name}`");
        if (!ctx.DryRun)
        {
            RequireConfirmation(ctx, $"delete the icon layout backup `{name}`");
        }
        JsonNode result = IconsDomain.Remove(name, ctx.DryRun);
        if (ctx.DryRun) result["requires_confirmation"] = !ctx.AssumeYes;
        if (!ctx.DryRun)
        {
            Audit.Record("icons drop", new JsonObject { ["name"] = name });
        }
        return result;
    }
}
