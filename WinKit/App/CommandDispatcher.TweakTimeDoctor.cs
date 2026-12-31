using System.Globalization;
using System.Text.Json.Nodes;
using WinKit.Cli;
using WinKit.Core;
using WinKit.Domains;
using SortKey = WinKit.Domains.SortKey;

namespace WinKit.App;
internal static partial class CommandDispatcher
{
    private static JsonNode DispatchTime(ParsedCli cli) => cli.Action switch
    {
        "get" => TimeDomain.Get(),
        "tz" => TimeDomain.Tz(),
        _ => throw WinException.NotFound($"command `time {cli.Action}`"),
    };

    private static JsonNode DispatchTweak(ParsedCli cli, ExecContext ctx)
    {
        List<TweakDef> all = TweakEngine.Load(ctx.TweaksPath);
        return cli.Action switch
        {
            "list" => TweakEngine.List(all, cli.GetOption("tag"), cli.GetOption("risk"), cli.HasFlag("ids_only")),
            "show" => TweakEngine.Show(
                all.FirstOrDefault(t => t.Id == cli.Positionals[0])
                ?? throw WinException.NotFound($"tweak `{cli.Positionals[0]}`")),
            "status" => DispatchTweakStatus(all, cli),
            "apply" => DispatchTweakApply(all, cli, ctx),
            "revert" => TweakEngine.RevertSelected(all, cli.Positionals, cli.GetOption("tag"), ctx.DryRun, ctx.AssumeYes),
            _ => throw WinException.NotFound($"command `tweak {cli.Action}`"),
        };
    }

    private static JsonNode DispatchTweakStatus(IReadOnlyList<TweakDef> all, ParsedCli cli)
    {
        List<TweakDef> picked = TweakEngine.Select(all, cli.Positionals, cli.GetOption("tag"));
        var rows = new JsonArray();
        foreach (TweakDef item in picked)
        {
            rows.Add(TweakEngine.Status(item));
        }
        return new JsonObject
        {
            ["count"] = rows.Count,
            ["tweaks"] = rows,
        };
    }

    private static JsonNode DispatchTweakApply(IReadOnlyList<TweakDef> all, ParsedCli cli, ExecContext ctx)
    {
        List<TweakDef> picked = TweakEngine.Select(all, cli.Positionals, cli.GetOption("tag"));
        EnsureTweaksAllowed(picked, ctx);
        return TweakEngine.Apply(picked, ctx.DryRun, ctx.AssumeYes);
    }

    private static JsonNode Doctor()
    {
        bool registryOk = TryProbe(() => RegDomain.ProbeKey(@"HKCU\Environment"));
        bool audioOk = TryProbe(() => AudioDomain.Get());
        bool clipboardOk = TryProbe(ClipDomain.Probe);
        JsonNode monitorCount = JsonValue.Create(0)!;
        try
        {
            if (DisplayDomain.List() is JsonObject dl && dl.TryGetPropertyValue("count", out JsonNode? cnt) && cnt is not null)
            {
                monitorCount = cnt.DeepClone();
            }
        }
        catch
        {
            monitorCount = JsonValue.Create(0)!;
        }
        bool brightnessOk = TryProbe(() => DisplayDomain.Brightness(null, null));

        return new JsonObject
        {
            ["platform"] = new JsonObject
            {
                ["os"] = "windows",
                ["arch"] = WinUtil.ArchString(),
                ["version"] = CommandTree.AppVersion,
            },
            ["elevated"] = WinUtil.IsElevated(),
            ["state_dir"] = Audit.StateDir(),
            ["tweaks_embedded"] = TweakEngine.EmbeddedCount(),
            ["capabilities"] = new JsonObject
            {
                ["registry"] = registryOk,
                ["audio"] = audioOk,
                ["clipboard"] = clipboardOk,
                ["monitors"] = monitorCount,
                ["brightness"] = brightnessOk,
            },
        };
    }

    private static bool TryProbe(Action probe)
    {
        try
        {
            probe();
            return true;
        }
        catch
        {
            return false;
        }
    }
}
