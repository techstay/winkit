using System.Globalization;
using System.Text.Json.Nodes;
using WinKit.Cli;
using WinKit.Core;
using WinKit.Domains;
using SortKey = WinKit.Domains.SortKey;

namespace WinKit.App;
internal static partial class CommandDispatcher
{
    private static JsonNode DispatchDisplay(ParsedCli cli, ExecContext ctx) => cli.Action switch
    {
        "off" => GuardedTransient(ctx, new JsonObject { ["monitors"] = "off" }, () => null, DisplayDomain.Off),
        "on" => GuardedTransient(ctx, new JsonObject { ["monitors"] = "on" }, () => null, DisplayDomain.On),
        "brightness" => DispatchDisplayBrightness(cli, ctx),
        "list" => DisplayDomain.List(),
        "screenshot" => DispatchScreenshot(cli, ctx),
        _ => throw WinException.NotFound($"command `display {cli.Action}`"),
    };

    private static JsonNode DispatchScreenshot(ParsedCli cli, ExecContext ctx)
    {
        string path = DisplayDomain.ResolveScreenshotTarget(cli.Positionals.Count > 0 ? cli.Positionals[0] : null);
        bool exists = File.Exists(path);
        bool overwriteAuthorized = ConfirmOverwrite(ctx, exists, $"overwrite screenshot {path}");
        var result = DisplayDomain.Screenshot(path, cli.GetOption("region"), cli.GetOption("window"), ctx.DryRun, overwriteAuthorized);
        if (ctx.DryRun) result["requires_confirmation"] = result["overwrites"]!.GetValue<bool>() && !ctx.AssumeYes;
        return result;
    }

    private static JsonNode DispatchDisplayBrightness(ParsedCli cli, ExecContext ctx)
    {
        int? monitor = cli.GetOption("monitor") is string mStr ? ParseNonNegativeInt(mStr, "--monitor") : null;
        if (cli.Positionals.Count == 0)
        {
            return DisplayDomain.Brightness(null, monitor);
        }
        byte target = ParseByteArg(cli.Positionals[0], "LEVEL");
        if (target > 100)
        {
            throw WinException.InvalidInput("brightness must be between 0 and 100");
        }
        return GuardedTransient(
            ctx,
            new JsonObject { ["level"] = target, ["monitor"] = monitor },
            () => DisplayDomain.Brightness(null, monitor),
            () => DisplayDomain.Brightness(target, monitor));
    }

    private static JsonNode DispatchWin(ParsedCli cli, ExecContext ctx) => cli.Action switch
    {
        "list" => WinDomain.List(cli.GetOption("filter"), cli.HasFlag("all")),
        "focus" => GuardedTransient(ctx, new JsonObject { ["action"] = "focus" }, () => PeekWindow(cli.Positionals[0]), () => WinDomain.Focus(cli.Positionals[0])),
        "close" => GuardedTransient(ctx, new JsonObject { ["action"] = "close" }, () => PeekWindow(cli.Positionals[0]), () => WinDomain.Close(cli.Positionals[0])),
        "min" => GuardedTransient(ctx, new JsonObject { ["state"] = "minimized" }, () => PeekWindow(cli.Positionals[0]), () => WinDomain.Min(cli.Positionals[0])),
        "max" => GuardedTransient(ctx, new JsonObject { ["state"] = "maximized" }, () => PeekWindow(cli.Positionals[0]), () => WinDomain.Max(cli.Positionals[0])),
        "restore" => GuardedTransient(ctx, new JsonObject { ["state"] = "restored" }, () => PeekWindow(cli.Positionals[0]), () => WinDomain.Restore(cli.Positionals[0])),
        "hide" => GuardedTransient(ctx, new JsonObject { ["visible"] = false }, () => PeekWindow(cli.Positionals[0]), () => WinDomain.Hide(cli.Positionals[0])),
        "show" => GuardedTransient(ctx, new JsonObject { ["visible"] = true }, () => PeekWindow(cli.Positionals[0]), () => WinDomain.Show(cli.Positionals[0])),
        "top" => DispatchWinTop(cli, ctx),
        "opacity" => DispatchWinOpacity(cli, ctx),
        "move" => DispatchWinMove(cli, ctx),
        "resize" => DispatchWinResize(cli, ctx),
        "center" => WinDomain.Center(cli.Positionals[0], ctx.DryRun),
        _ => throw WinException.NotFound($"command `win {cli.Action}`"),
    };

    private static JsonNode DispatchWinTop(ParsedCli cli, ExecContext ctx)
    {
        string target = cli.Positionals[0];
        bool off = cli.HasFlag("off");
        return GuardedTransient(ctx, new JsonObject { ["topmost"] = !off }, () => PeekWindow(target), () => WinDomain.Top(target, off));
    }

    private static JsonNode DispatchWinOpacity(ParsedCli cli, ExecContext ctx)
    {
        string target = cli.Positionals[0];
        byte value = ParseByteArg(cli.Positionals[1], "VALUE");
        return GuardedTransient(ctx, new JsonObject { ["opacity"] = value }, () => PeekWindow(target), () => WinDomain.Opacity(target, value));
    }

    private static JsonNode DispatchWinMove(ParsedCli cli, ExecContext ctx)
    {
        string target = cli.Positionals[0];
        int x = ParseIntArg(cli.Positionals[1], "X");
        int y = ParseIntArg(cli.Positionals[2], "Y");
        return GuardedTransient(ctx, new JsonObject { ["left"] = x, ["top"] = y }, () => PeekWindow(target), () => WinDomain.MoveTo(target, x, y));
    }

    private static JsonNode DispatchWinResize(ParsedCli cli, ExecContext ctx)
    {
        string target = cli.Positionals[0];
        int width = ParseIntArg(cli.Positionals[1], "WIDTH");
        int height = ParseIntArg(cli.Positionals[2], "HEIGHT");
        if (width <= 0 || height <= 0)
        {
            throw WinException.InvalidInput("width and height must be positive");
        }
        return GuardedTransient(ctx, new JsonObject { ["width"] = width, ["height"] = height }, () => PeekWindow(target), () => WinDomain.Resize(target, width, height));
    }

    private static JsonNode PeekWindow(string target) => WinDomain.Locate(target).ToJson();
}
