using System.Globalization;
using System.Text.Json.Nodes;
using WinKit.Cli;
using WinKit.Core;
using WinKit.Domains;
using SortKey = WinKit.Domains.SortKey;

namespace WinKit.App;
internal static partial class CommandDispatcher
{
    // ------------------------------------------------------------ dry-run gate

    internal static void EnsureKeyDeleteAllowed(string? name, bool assumeYes)
    {
        if (name is null && !assumeYes)
        {
            throw WinException.InvalidInput("deleting a key needs --yes; deleting a single value does not");
        }
    }

    internal static void EnsureTweaksAllowed(IReadOnlyList<TweakDef> picked, ExecContext ctx)
    {
        if (ctx.DryRun || ctx.AssumeYes) return;
        if (picked.Any(t => t.Risk.Equals("high", StringComparison.OrdinalIgnoreCase)))
            throw WinException.AccessDenied("this selection contains high-risk tweaks; pass --yes to continue");
        foreach (var set in picked.SelectMany(t => t.Set))
            RegistrySafety.EnsureProtectedKeyAllowed($"{set.Hive}\\{set.Path}", ctx.AssumeYes);
    }

    internal static JsonNode RunGuarded(
        ExecContext ctx,
        string? action,
        JsonNode change,
        Func<JsonNode?> before,
        Func<JsonNode> op)
    {
        if (ctx.DryRun)
        {
            var body = new JsonObject
            {
                ["intended"] = change.DeepClone(),
            };
            JsonNode? current = before();
            if (current is not null)
            {
                body["current"] = current.DeepClone();
            }
            body["dry_run"] = true;
            return body;
        }

        JsonNode result = op();
        if (action is not null)
        {
            Audit.Record(action, new JsonObject { ["result"] = result.DeepClone() });
        }
        return result;
    }

    internal static JsonNode Guarded(ExecContext ctx, string action, JsonNode preview, Func<JsonNode> op)
        => RunGuarded(ctx, action, preview, () => null, op);

    internal static JsonNode GuardedTransient(ExecContext ctx, JsonNode change, Func<JsonNode?> before, Func<JsonNode> op)
        => RunGuarded(ctx, null, change, before, op);

    internal static bool ConfirmOverwrite(ExecContext ctx, bool exists, string what)
    {
        if (ctx.DryRun || !exists) return false;
        RequireConfirmation(ctx, what);
        return true;
    }

    internal static void RequireConfirmation(ExecContext ctx, string what, TextWriter? promptErr = null)
    {
        if (ctx.AssumeYes)
        {
            return;
        }
        if (!ctx.StdinIsTty)
        {
            throw WinException.InvalidInput($"refusing to {what} without --yes in a non-interactive shell");
        }
        WinUtil.Confirm($"about to {what}. continue?", ctx.Stdin, promptErr);
    }

    // ------------------------------------------------------------ arg parsers

    private static byte ParseByteArg(string raw, string name)
    {
        if (!byte.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out byte val))
        {
            throw WinException.InvalidInput($"`{raw}` is not a valid {name} (expected 0-255)");
        }
        return val;
    }

    private static int ParseIntArg(string raw, string name)
    {
        if (!int.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int val))
        {
            throw WinException.InvalidInput($"`{raw}` is not a valid integer for {name}");
        }
        return val;
    }

    private static int ParseNonNegativeInt(string raw, string name)
    {
        if (!int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out int val))
        {
            throw WinException.InvalidInput($"`{raw}` is not a valid non-negative integer for {name}");
        }
        return val;
    }

    private static ulong ParseULongOption(string raw, string name)
    {
        if (!ulong.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out ulong val))
        {
            throw WinException.InvalidInput($"`{raw}` is not a valid non-negative integer for {name}");
        }
        return val;
    }
}
