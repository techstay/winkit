using System.Globalization;
using System.Text.Json.Nodes;
using WinKit.Cli;
using WinKit.Core;
using WinKit.Domains;
using SortKey = WinKit.Domains.SortKey;

namespace WinKit.App;
internal static partial class CommandDispatcher
{
    private static JsonNode DispatchSys(ParsedCli cli, ExecContext ctx) => cli.Action switch
    {
        "info" => SysDomain.Info(),
        "battery" => SysDomain.Battery(),
        "uptime" => SysDomain.Uptime(),
        "lock" => Guarded(ctx, "lock", new JsonObject { ["action"] = "lock" }, SysDomain.Lock),
        "logoff" => GuardedPower(ctx, "logoff", new JsonObject { ["action"] = "logoff" }, SysDomain.Logoff),
        "refresh" => GuardedTransient(
            ctx,
            new JsonObject
            {
                ["action"] = "refresh",
                ["broadcast"] = true,
                ["message"] = "WM_SETTINGCHANGE",
            },
            () => null,
            SysDomain.Refresh),
        "sleep" => Guarded(ctx, "sleep", new JsonObject { ["action"] = "sleep" }, SysDomain.Sleep),
        "hibernate" => Guarded(ctx, "hibernate", new JsonObject { ["action"] = "hibernate" }, SysDomain.Hibernate),
        "shutdown" => DispatchSysShutdown(cli, ctx),
        "restart" => DispatchSysRestart(cli, ctx),
        _ => throw WinException.NotFound($"command `sys {cli.Action}`"),
    };

    private static JsonNode DispatchSysShutdown(ParsedCli cli, ExecContext ctx)
    {
        ulong inSecs = ParseULongOption(cli.GetOption("in_secs") ?? "0", "--in");
        bool force = cli.HasFlag("force");
        bool abort = cli.HasFlag("abort");
        if (abort && (inSecs != 0 || force))
            throw WinException.InvalidInput("--abort cannot be combined with a nonzero delay or --force");
        if (!abort) _ = SysDomain.ValidateDelay(inSecs);
        var preview = new JsonObject
        {
            ["action"] = "shutdown",
            ["in_seconds"] = inSecs,
            ["force"] = force,
            ["abort"] = abort,
        };
        return abort ? Guarded(ctx, "shutdown", preview, () => SysDomain.Shutdown(inSecs, force, abort)) : GuardedPower(ctx, "shutdown", preview, () => SysDomain.Shutdown(inSecs, force, abort));
    }

    private static JsonNode DispatchSysRestart(ParsedCli cli, ExecContext ctx)
    {
        ulong inSecs = ParseULongOption(cli.GetOption("in_secs") ?? "0", "--in");
        bool force = cli.HasFlag("force");
        _ = SysDomain.ValidateDelay(inSecs);
        var preview = new JsonObject
        {
            ["action"] = "restart",
            ["in_seconds"] = inSecs,
            ["force"] = force,
        };
        return GuardedPower(ctx, "restart", preview, () => SysDomain.Restart(inSecs, force));
    }

    internal static JsonNode GuardedPower(ExecContext ctx, string action, JsonNode preview, Func<JsonNode> op)
    {
        if (!ctx.DryRun) RequireConfirmation(ctx, action);
        else if (preview is JsonObject plan) plan["requires_confirmation"] = !ctx.AssumeYes;
        return Guarded(ctx, action, preview, op);
    }

    private static JsonNode DispatchAudio(ParsedCli cli, ExecContext ctx) => cli.Action switch
    {
        "volume" => cli.Positionals.Count == 0
            ? AudioDomain.Get()
            : DispatchAudioVolumeSet(cli.Positionals[0], ctx),
        "mute" => DispatchAudioMute(ctx, true),
        "unmute" => DispatchAudioMute(ctx, false),
        "toggle" => DispatchAudioToggle(ctx),
        "devices" => AudioDomain.Devices(),
        _ => throw WinException.NotFound($"command `audio {cli.Action}`"),
    };

    private static JsonNode DispatchTts(ParsedCli cli, ExecContext ctx)
    {
        bool mimo = cli.GetOption("engine") == "mimo";
        if (cli.Action == "voices") return mimo ? MimoTtsDomain.Voices() : TtsDomain.Voices();
        if (cli.Action != "speak") throw WinException.NotFound("tts command");

        string text;
        if (cli.HasFlag("stdin"))
        {
            if (cli.Positionals.Count != 0)
                throw WinException.InvalidInput("give TEXT or --stdin, not both");
            if (ctx.StdinIsTty)
                throw WinException.InvalidInput("--stdin requires redirected input");
            text = ctx.Stdin.ReadToEnd();
        }
        else if (cli.Positionals.Count == 1)
            text = cli.Positionals[0];
        else
            throw WinException.InvalidInput("give TEXT or --stdin");

        int rate = ParseIntArg(cli.GetOption("rate") ?? "0", "--rate");
        int volume = ParseIntArg(cli.GetOption("volume") ?? "100", "--volume");
        if (mimo) return MimoTtsDomain.Speak(text, cli.GetOption("voice"), cli.GetOption("style"), rate, volume, ctx.DryRun);
        if (cli.GetOption("style") is not null)
            throw WinException.InvalidInput("--style requires --engine mimo");
        return TtsDomain.Speak(text, cli.GetOption("voice"), rate, volume, ctx.DryRun);
    }

    private static JsonNode DispatchAudioVolumeSet(string rawLevel, ExecContext ctx)
    {
        byte target = ParseByteArg(rawLevel, "LEVEL");
        if (target > 100)
        {
            throw WinException.InvalidInput("level must be between 0 and 100");
        }
        var result = GuardedTransient(
            ctx,
            new JsonObject { ["level"] = target },
            () => AudioDomain.Get() is JsonObject obj && obj.TryGetPropertyValue("level", out JsonNode? lvl) ? lvl?.DeepClone() : null,
            () => AudioDomain.Set(target));
        return WithCurrentDetail(result, ctx.DryRun, "level");
    }

    private static JsonNode DispatchAudioMute(ExecContext ctx, bool muted)
    {
        var result = GuardedTransient(ctx, new JsonObject { ["muted"] = muted }, MutedState, () => AudioDomain.Mute(muted));
        return WithCurrentDetail(result, ctx.DryRun, "muted");
    }

    private static JsonNode WithCurrentDetail(JsonNode result, bool dryRun, string key)
    {
        // Keep the historical scalar current field for script compatibility, and offer
        // a named object alongside it to consumers that prefer a common object format.
        if (dryRun) result["current_detail"] = new JsonObject { [key] = result["current"]?.DeepClone() };
        return result;
    }

    private static JsonNode DispatchAudioToggle(ExecContext ctx)
    {
        if (!ctx.DryRun) return AudioDomain.Mute(null);
        var current = MutedState() ?? throw WinException.Unsupported("cannot query current mute state");
        return new JsonObject
        {
            ["intended"] = new JsonObject { ["toggle"] = "mute", ["muted"] = !current.GetValue<bool>() },
            ["current"] = current,
            ["current_detail"] = new JsonObject { ["muted"] = current.DeepClone() },
            ["dry_run"] = true,
        };
    }

    private static JsonNode? MutedState()
        => AudioDomain.Get() is JsonObject obj && obj.TryGetPropertyValue("muted", out JsonNode? muted)
            ? muted?.DeepClone()
            : null;
}
