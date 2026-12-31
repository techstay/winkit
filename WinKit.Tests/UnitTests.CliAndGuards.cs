using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using WinKit.App;
using WinKit.Cli;
using WinKit.Core;
using WinKit.Domains;
using WinKit.Output;

namespace WinKit.Tests;

internal static partial class UnitTests
{
    private static void CliParserHandlesGlobalFlagsAndNegativeCoords()
    {
        CliParseResult r1 = CliParser.Parse(["win", "move", "hwnd:123", "-1920", "-50", "--dry-run", "--json"]);
        Assert.Equal(CliParseOutcome.Ok, r1.Outcome);
        Assert.Equal("win move", r1.Cli!.Label);
        Assert.Equal("-1920", r1.Cli.Positionals[1]);
        Assert.Equal("-50", r1.Cli.Positionals[2]);
        Assert.True(r1.Cli.DryRun);
        Assert.True(r1.Cli.Json);

        CliParseResult r2 = CliParser.Parse(["--format=table", "-yq", "sys", "info"]);
        Assert.Equal(CliParseOutcome.Ok, r2.Outcome);
        Assert.Equal(OutputFormat.Table, r2.Cli!.Format);
        Assert.True(r2.Cli.AssumeYes);
        Assert.True(r2.Cli.Quiet);

        CliParseResult conflict = CliParser.Parse(["display", "screenshot", "--region", "0,0,10,10", "--window", "foo"]);
        Assert.Equal(CliParseOutcome.Error, conflict.Outcome);

        CliParseResult ver = CliParser.Parse(["--version"]);
        Assert.Equal(CliParseOutcome.Version, ver.Outcome);
        Assert.Equal("winkit 0.2.0", ver.Text);
    }

    private static void CommandTreeHasExact15RootCommandsAnd65Actions()
    {
        IReadOnlyList<CommandDef> roots = CommandTree.Root.Subcommands;
        Assert.Equal(15, roots.Count);

        var expectedCounts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["sys"] = 10,
            ["audio"] = 5,
            ["tts"] = 2,
            ["display"] = 5,
            ["win"] = 13,
            ["proc"] = 3,
            ["clip"] = 3,
            ["reg"] = 4,
            ["fs"] = 4,
            ["icons"] = 5,
            ["env"] = 4,
            ["time"] = 2,
            ["tweak"] = 5,
            ["doctor"] = 0,
            ["schema"] = 0,
        };

        int totalActions = 0;
        foreach (CommandDef cmd in roots)
        {
            Assert.True(expectedCounts.TryGetValue(cmd.Name, out int expected), $"unexpected root command `{cmd.Name}`");
            Assert.Equal(expected, cmd.Subcommands.Count, $"wrong action count for `{cmd.Name}`");
            totalActions += cmd.Subcommands.Count;
        }
        Assert.Equal(65, totalActions);
    }

    private static void SchemaMatchesClapFlagsAndOmitsInheritedGlobals()
    {
        JsonObject root = SchemaExporter.Dump([]).AsObject();
        Assert.Equal(1u, root["contract_version"]!.GetValue<uint>());
        JsonArray rootArgs = root["arguments"]!.AsArray();
        JsonObject? jsonFlag = rootArgs
            .Select(n => n!.AsObject())
            .FirstOrDefault(a => a["name"]!.GetValue<string>() == "--json");
        Assert.NotNull(jsonFlag);
        Assert.Equal("JSON", jsonFlag!["value_name"]!.GetValue<string>());
        JsonArray jsonPossible = jsonFlag["possible_values"]!.AsArray();
        Assert.Equal(2, jsonPossible.Count);
        Assert.Equal("true", jsonPossible[0]!.GetValue<string>());
        Assert.Equal("false", jsonPossible[1]!.GetValue<string>());

        JsonObject? formatOpt = rootArgs
            .Select(n => n!.AsObject())
            .FirstOrDefault(a => a["name"]!.GetValue<string>() == "--format");
        Assert.NotNull(formatOpt);
        Assert.False(formatOpt!["possible_values"]!.AsArray().Select(n => n!.GetValue<string>()).Contains("true"));

        // Nested domain schema has no inherited global arguments.
        JsonObject sysDomain = SchemaExporter.Dump(["sys"]).AsObject();
        Assert.Equal(0, sysDomain["arguments"]!.AsArray().Count);

        // Action with no arguments of its own emits an empty argument list.
        JsonObject timeGet = SchemaExporter.Dump(["time", "get"]).AsObject();
        Assert.Equal(0, timeGet["arguments"]!.AsArray().Count);

        // Action with flags emits Clap-style flag annotations and omits inherited global flags.
        JsonObject shutdown = SchemaExporter.Dump(["sys", "shutdown"]).AsObject();
        List<JsonObject> shutdownArgs = shutdown["arguments"]!.AsArray().Select(n => n!.AsObject()).ToList();
        string[] globalNames = ["--json", "--format", "--dry-run", "--yes", "--quiet", "--tweaks-path"];
        foreach (string g in globalNames)
        {
            Assert.False(shutdownArgs.Any(a => a["name"]!.GetValue<string>() == g), $"nested schema must not inherit `{g}`");
        }
        JsonObject? forceFlag = shutdownArgs.FirstOrDefault(a => a["name"]!.GetValue<string>() == "--force");
        Assert.NotNull(forceFlag);
        Assert.Equal("FORCE", forceFlag!["value_name"]!.GetValue<string>());
        JsonArray forcePossible = forceFlag["possible_values"]!.AsArray();
        Assert.Equal(2, forcePossible.Count);
        Assert.Equal("true", forcePossible[0]!.GetValue<string>());
        Assert.Equal("false", forcePossible[1]!.GetValue<string>());

        // RegDomain.ProbeKey rejects invalid hives before touching the OS registry.
        Assert.Equal("INVALID_INPUT", Assert.Throws<WinException>(() => RegDomain.ProbeKey(@"HKXX\Nope")).Error.Code);
    }

    private static void SafetyGuardsBlockDestructiveFakeOperations()
    {
        // Dry-run gate never executes the wrapped operation.
        bool ran = false;
        var dryCtx = new ExecContext(DryRun: true, AssumeYes: false, TweaksPath: null, Stdin: new StringReader(string.Empty), StdinIsTty: false);
        JsonNode dryResult = CommandDispatcher.RunGuarded(
            dryCtx,
            action: null,
            change: new JsonObject { ["action"] = "fake" },
            before: () => new JsonObject { ["state"] = "before" },
            op: () =>
            {
                ran = true;
                return new JsonObject { ["applied"] = true };
            });
        Assert.False(ran, "dry-run must never invoke the mutating callback");
        Assert.Equal(true, dryResult["dry_run"]!.GetValue<bool>());
        Assert.Equal("fake", dryResult["intended"]!["action"]!.GetValue<string>());
        Assert.Equal("before", dryResult["current"]!["state"]!.GetValue<string>());

        // Non-interactive confirmation refuses without --yes and never executes fake op.
        var nonTtyNoYes = new ExecContext(DryRun: false, AssumeYes: false, TweaksPath: null, Stdin: new StringReader(string.Empty), StdinIsTty: false);
        WinException refuseEx = Assert.Throws<WinException>(() =>
        {
            CommandDispatcher.RequireConfirmation(nonTtyNoYes, "run fake destructive action");
            ran = true;
        });
        Assert.Equal("INVALID_INPUT", refuseEx.Error.Code);
        Assert.Contains("--yes", refuseEx.Error.Message);
        Assert.False(ran);

        // Interactive confirmation cancels on "n" and accepts on "y" using synthetic streams.
        var ttyDecline = new ExecContext(DryRun: false, AssumeYes: false, TweaksPath: null, Stdin: new StringReader("n\n"), StdinIsTty: true);
        var promptErr = new StringWriter();
        WinException cancelEx = Assert.Throws<WinException>(() =>
        {
            CommandDispatcher.RequireConfirmation(ttyDecline, "run fake destructive action", promptErr);
            ran = true;
        });
        Assert.Equal("CANCELLED", cancelEx.Error.Code);
        Assert.Equal(130, cancelEx.Error.ExitCode);
        Assert.False(ran);

        var ttyAccept = new ExecContext(DryRun: false, AssumeYes: false, TweaksPath: null, Stdin: new StringReader("y\n"), StdinIsTty: true);
        CommandDispatcher.RequireConfirmation(ttyAccept, "run fake destructive action", promptErr);

        // Protected registry key, whole-key delete, and high-risk tweak guards.
        Assert.Equal("ACCESS_DENIED", Assert.Throws<WinException>(() => RegistrySafety.EnsureProtectedKeyAllowed(@"HKLM\SAM", false)).Error.Code);
        RegistrySafety.EnsureProtectedKeyAllowed(@"HKLM\SAM", true);
        RegistrySafety.EnsureProtectedKeyAllowed(@"HKLM\Sample", false);

        Assert.Equal("INVALID_INPUT", Assert.Throws<WinException>(() => CommandDispatcher.EnsureKeyDeleteAllowed(null, false)).Error.Code);
        CommandDispatcher.EnsureKeyDeleteAllowed("ValueName", false);
        CommandDispatcher.EnsureKeyDeleteAllowed(null, true);

        var highRisk = new TweakDef("fake-high", "Fake", "Desc", ["test"], "high", "user", []);
        Assert.Equal("ACCESS_DENIED", Assert.Throws<WinException>(() => CommandDispatcher.EnsureTweaksAllowed([highRisk], nonTtyNoYes)).Error.Code);
        CommandDispatcher.EnsureTweaksAllowed([highRisk], dryCtx);
        var yesCtx = new ExecContext(DryRun: false, AssumeYes: true, TweaksPath: null, Stdin: new StringReader(string.Empty), StdinIsTty: false);
        CommandDispatcher.EnsureTweaksAllowed([highRisk], yesCtx);
    }
}
