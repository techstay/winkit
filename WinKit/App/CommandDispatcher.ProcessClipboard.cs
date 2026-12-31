using System.Globalization;
using System.Text.Json.Nodes;
using WinKit.Cli;
using WinKit.Core;
using WinKit.Domains;
using SortKey = WinKit.Domains.SortKey;

namespace WinKit.App;
internal static partial class CommandDispatcher
{
    private static JsonNode DispatchProc(ParsedCli cli, ExecContext ctx) => cli.Action switch
    {
        "list" => DispatchProcList(cli),
        "kill" => DispatchProcKill(cli, ctx),
        "priority" => DispatchProcPriority(cli, ctx),
        _ => throw WinException.NotFound($"command `proc {cli.Action}`"),
    };

    private static JsonNode DispatchProcList(ParsedCli cli)
    {
        SortKey sort = (cli.GetOption("sort") ?? "memory") switch
        {
            "cpu" => SortKey.Cpu,
            "name" => SortKey.Name,
            "pid" => SortKey.Pid,
            _ => SortKey.Memory,
        };
        int limit = ParseNonNegativeInt(cli.GetOption("limit") ?? "25", "--limit");
        return ProcDomain.List(cli.GetOption("filter"), sort, limit);
    }

    private static JsonNode DispatchProcKill(ParsedCli cli, ExecContext ctx)
    {
        string target = cli.Positionals[0];
        bool force = cli.HasFlag("force");
        return RunGuarded(
            ctx,
            "proc kill",
            new JsonObject { ["target"] = target, ["force"] = force },
            () => ProcDomain.PreviewKill(target, force),
            () => ProcDomain.Kill(target, force));
    }

    private static JsonNode DispatchProcPriority(ParsedCli cli, ExecContext ctx)
    {
        string target = cli.Positionals[0];
        if (cli.Positionals.Count < 2)
        {
            return ProcDomain.Priority(target, null);
        }
        if (!PriorityLevelExtensions.TryParse(cli.Positionals[1], out PriorityLevel level))
        {
            throw WinException.InvalidInput($"unknown priority `{cli.Positionals[1]}`");
        }
        return RunGuarded(
            ctx,
            "proc priority",
            new JsonObject { ["target"] = target, ["priority"] = level.ToCliString() },
            () => ProcDomain.Priority(target, null),
            () => ProcDomain.Priority(target, level));
    }

    private static JsonNode DispatchClip(ParsedCli cli, ExecContext ctx) => cli.Action switch
    {
        "get" => ClipDomain.Get(),
        "set" => DispatchClipSet(cli, ctx),
        "clear" => Guarded(ctx, "clip clear", new JsonObject { ["cleared"] = true }, ClipDomain.Clear),
        _ => throw WinException.NotFound($"command `clip {cli.Action}`"),
    };

    private static JsonNode DispatchClipSet(ParsedCli cli, ExecContext ctx)
    {
        string payload;
        if (cli.HasFlag("stdin"))
        {
            if (cli.Positionals.Count != 0)
                throw WinException.InvalidInput("give TEXT or --stdin, not both");
            if (ctx.StdinIsTty)
                throw WinException.InvalidInput("--stdin requires redirected input");
            try
            {
                payload = ctx.Stdin.ReadToEnd();
            }
            catch (IOException ex)
            {
                throw WinException.Io(ex.Message);
            }
        }
        else if (cli.Positionals.Count > 0)
        {
            payload = cli.Positionals[0];
        }
        else
        {
            throw WinException.InvalidInput("give text or pass --stdin");
        }

        if (ctx.DryRun)
        {
            return new JsonObject
            {
                ["chars"] = WinUtil.RuneCount(payload),
                ["dry_run"] = true,
            };
        }

        JsonNode result = ClipDomain.Set(payload);
        // Log only length, never clipboard content.
        JsonNode? chars = result is JsonObject obj && obj.TryGetPropertyValue("chars", out JsonNode? c) ? c?.DeepClone() : null;
        Audit.Record("clip set", new JsonObject { ["chars"] = chars });
        return result;
    }
}
