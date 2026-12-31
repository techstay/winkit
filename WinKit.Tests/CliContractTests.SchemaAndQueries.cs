using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using WinKit.App;
using WinKit.Core;
using WinKit.Domains;

namespace WinKit.Tests;

internal static partial class CliContractTests
{
    private static void SchemaIsJsonAndSelfDescribing()
    {
        JsonObject value = RunJson(["schema"], out int code);
        Assert.Equal(0, code);
        Assert.Equal(true, value["ok"]!.GetValue<bool>());
        Assert.Equal("schema", value["command"]!.GetValue<string>());
        JsonArray subs = value["data"]!["subcommands"]!.AsArray();
        Assert.Equal(15, subs.Count, $"expected 15 root commands, got {subs.Count}");

        int totalActions = 0;
        foreach (JsonNode? sub in subs)
        {
            string name = sub!["name"]!.GetValue<string>();
            JsonObject domainSchema = RunJson(["schema", name], out int domCode);
            Assert.Equal(0, domCode);
            totalActions += domainSchema["data"]!["subcommands"]!.AsArray().Count;
        }
        Assert.Equal(65, totalActions, $"expected 65 total actions across all domains, got {totalActions}");
    }

    private static void SchemaExposesContractVersionAndIconsDomain()
    {
        JsonObject root = RunJson(["schema"], out int code1);
        Assert.Equal(0, code1);
        Assert.Equal(1u, root["data"]!["contract_version"]!.GetValue<uint>());

        JsonObject icons = RunJson(["schema", "icons"], out int code2);
        Assert.Equal(0, code2);
        Assert.Equal(true, icons["ok"]!.GetValue<bool>());
        List<string> actions = icons["data"]!["subcommands"]!.AsArray()
            .Select(n => n!["name"]!.GetValue<string>())
            .ToList();
        foreach (string expected in new[] { "list", "saved", "save", "restore", "drop" })
        {
            Assert.True(actions.Contains(expected), $"missing `{expected}` in schema icons");
        }
    }

    private static void SchemaUnknownPathReturnsNotFound()
    {
        JsonObject value = RunJson(["schema", "no-such-domain"], out int code);
        Assert.Equal(4, code);
        Assert.Equal(false, value["ok"]!.GetValue<bool>());
        Assert.Equal("NOT_FOUND", value["error"]!["code"]!.GetValue<string>());
    }

    private static void TimeCommandsCarryEnvelope()
    {
        foreach (string[] cmd in new[] { new[] { "time", "get" }, new[] { "time", "tz" } })
        {
            JsonObject value = RunJson(cmd, out int code);
            Assert.Equal(0, code);
            Assert.Equal(true, value["ok"]!.GetValue<bool>());
            Assert.Equal(string.Join(' ', cmd), value["command"]!.GetValue<string>());
            Assert.NotNull(value["meta"]!["duration_ms"]);
            Assert.NotNull(value["meta"]!["elevated"]);
        }
    }

    private static void HelpAndVersionExitCodes()
    {
        var (helpCode, helpOut, _) = RunInProcess(["--help"]);
        Assert.Equal(0, helpCode);
        Assert.Contains("Usage: winkit", helpOut);

        var (verCode, verOut, _) = RunInProcess(["--version"]);
        Assert.Equal(0, verCode);
        Assert.Contains("winkit 0.2.0", verOut);

        var (emptyCode, _, emptyErr) = RunInProcess([]);
        Assert.Equal(2, emptyCode);
        Assert.Contains("Usage: winkit", emptyErr);
    }

    private static void MissingTargetWindowReturnsNotFoundExit4()
    {
        // Use hwnd:1 with --dry-run so no live desktop windows are enumerated or focused even on regression.
        JsonObject value = RunJson(["win", "focus", "hwnd:1", "--dry-run"], out int code);
        Assert.Equal(4, code);
        Assert.Equal(false, value["ok"]!.GetValue<bool>());
        Assert.Equal("NOT_FOUND", value["error"]!["code"]!.GetValue<string>());
        Assert.Equal(false, value["error"]!["retryable"]!.GetValue<bool>());
        Assert.NotNull(value["error"]!["hint"]);
        Assert.False(value.ContainsKey("data"));
    }

    private static void MissingTargetProcessReturnsNotFoundExit4()
    {
        JsonObject value = RunJson(["proc", "kill", "definitely-no-such-process-xyz-98765", "--dry-run"], out int code);
        Assert.Equal(4, code);
        Assert.Equal(false, value["ok"]!.GetValue<bool>());
        Assert.Equal("NOT_FOUND", value["error"]!["code"]!.GetValue<string>());
    }

    private static void CriticalProcessRefusedWithoutForce()
    {
        JsonObject value = RunJson(["proc", "kill", "pid:0", "--dry-run"], out int code);
        Assert.Equal(3, code);
        Assert.Equal(false, value["ok"]!.GetValue<bool>());
        Assert.Equal("ACCESS_DENIED", value["error"]!["code"]!.GetValue<string>());
        Assert.Contains("critical", value["error"]!["message"]!.GetValue<string>());
    }

}
