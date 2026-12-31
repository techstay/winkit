using System.Globalization;
using System.Text.Json.Nodes;
using WinKit.Cli;
using WinKit.Core;
using WinKit.Domains;
using SortKey = WinKit.Domains.SortKey;

namespace WinKit.App;

internal sealed record ExecContext(
    bool DryRun,
    bool AssumeYes,
    string? TweaksPath,
    TextReader Stdin,
    bool StdinIsTty);

internal static partial class CommandDispatcher
{
    public static JsonNode Dispatch(ParsedCli cli, ExecContext ctx) => cli.Domain switch
    {
        "sys" => DispatchSys(cli, ctx),
        "audio" => DispatchAudio(cli, ctx),
        "tts" => DispatchTts(cli, ctx),
        "display" => DispatchDisplay(cli, ctx),
        "win" => DispatchWin(cli, ctx),
        "proc" => DispatchProc(cli, ctx),
        "clip" => DispatchClip(cli, ctx),
        "reg" => DispatchReg(cli, ctx),
        "fs" => DispatchFs(cli, ctx),
        "icons" => DispatchIcons(cli, ctx),
        "env" => DispatchEnv(cli, ctx),
        "time" => DispatchTime(cli),
        "tweak" => DispatchTweak(cli, ctx),
        "doctor" => Doctor(),
        "schema" => SchemaExporter.Dump(cli.Positionals),
        _ => throw WinException.NotFound($"command `{cli.Domain}`"),
    };
}
