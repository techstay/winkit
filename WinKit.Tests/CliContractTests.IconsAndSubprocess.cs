using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using WinKit.App;
using WinKit.Core;
using WinKit.Domains;

namespace WinKit.Tests;

internal static partial class CliContractTests
{
    private static void IconsUnsafeNameMissingBackupAndSyntheticSavedListing()
    {
        string tempLocal = CreateIsolatedTempDir("icons");
        try
        {
            var (badCode, badOut, _) = RunSubprocess(["icons", "save", @"..\..\evil", "--dry-run"], tempLocal);
            Assert.Equal(2, badCode, $"expected exit 2, got {badCode}: {badOut}");
            JsonObject badJson = JsonNode.Parse(badOut)!.AsObject();
            Assert.Equal("INVALID_INPUT", badJson["error"]!["code"]!.GetValue<string>());

            var (missCode, missOut, _) = RunSubprocess(["icons", "restore", "definitely-no-such-layout-xyz", "--dry-run"], tempLocal);
            Assert.Equal(4, missCode, $"expected exit 4, got {missCode}: {missOut}");
            JsonObject missJson = JsonNode.Parse(missOut)!.AsObject();
            Assert.Equal("NOT_FOUND", missJson["error"]!["code"]!.GetValue<string>());

            // Write one valid synthetic backup and one corrupt file into isolated LOCALAPPDATA.
            string iconsDir = Path.Combine(tempLocal, "winkit", "icons");
            Directory.CreateDirectory(iconsDir);
            var validBackup = new IconsDomain.LayoutBackup(
                IconsDomain.BackupVersion,
                "synthetic-layout",
                "2026-12-30T12:00:00",
                1798603200UL,
                new IconsDomain.DesktopGeometry(
                    [0, 0, 1920, 1080],
                    [new IconsDomain.MonitorFingerprint(@"\\.\DISPLAY1", [0, 0, 1920, 1080], 96)]),
                0,
                [1920, 1080],
                [76, 100],
                [new IconsDomain.IconItem(@"C:\Synthetic\App.lnk", "App", 20, 20)]);
            IconsDomain.WriteBackup(Path.Combine(iconsDir, "synthetic-layout.json"), validBackup);
            File.WriteAllText(Path.Combine(iconsDir, "corrupt.json"), "{ not json");

            var (savedCode, savedOut, savedErr) = RunSubprocess(["icons", "saved"], tempLocal);
            Assert.Equal(0, savedCode, $"icons saved failed: {savedErr}\n{savedOut}");
            JsonObject savedJson = JsonNode.Parse(savedOut)!.AsObject();
            Assert.Equal(2, savedJson["data"]!["count"]!.GetValue<int>());
            JsonArray backups = savedJson["data"]!["backups"]!.AsArray();
            Assert.Equal("corrupt", backups[0]!["name"]!.GetValue<string>());
            Assert.Equal(false, backups[0]!["readable"]!.GetValue<bool>());
            Assert.Equal("synthetic-layout", backups[1]!["name"]!.GetValue<string>());
            Assert.Equal(true, backups[1]!["readable"]!.GetValue<bool>());

            // Dry-run drop does not prompt or delete.
            var (dropCode, dropOut, _) = RunSubprocess(["icons", "drop", "synthetic-layout", "--dry-run"], tempLocal);
            Assert.Equal(0, dropCode);
            JsonObject dropJson = JsonNode.Parse(dropOut)!.AsObject();
            Assert.Equal(false, dropJson["data"]!["deleted"]!.GetValue<bool>());
            Assert.True(File.Exists(Path.Combine(iconsDir, "synthetic-layout.json")));
        }
        finally
        {
            Directory.Delete(tempLocal, recursive: true);
        }
    }

    private static void SubprocessExecutableMatchesEnvelopeContract()
    {
        string tempLocal = CreateIsolatedTempDir("subproc");
        try
        {
            var (code, stdout, stderr) = RunSubprocess(["tweak", "list", "--ids-only"], tempLocal);
            Assert.Equal(0, code, $"subprocess failed: {stderr}\n{stdout}");
            JsonObject obj = JsonNode.Parse(stdout)!.AsObject();
            Assert.Equal(true, obj["ok"]!.GetValue<bool>());
            Assert.Equal("tweak list", obj["command"]!.GetValue<string>());
            Assert.True(obj["data"]!.AsArray().Count >= 17);

            // Table mode produces human-readable non-JSON output without crashing.
            var (tCode, tOut, tErr) = RunSubprocess(["time", "get", "--format", "table"], tempLocal);
            Assert.Equal(0, tCode, $"table mode failed: {tErr}");
            Assert.Contains("epoch_seconds", tOut);
        }
        finally
        {
            Directory.Delete(tempLocal, recursive: true);
        }
    }
}
