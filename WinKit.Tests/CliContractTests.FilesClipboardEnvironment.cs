using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using WinKit.App;
using WinKit.Core;
using WinKit.Domains;

namespace WinKit.Tests;

internal static partial class CliContractTests
{
    private static void DryRunTrashLeavesSyntheticFileUntouched()
    {
        string tempDir = CreateIsolatedTempDir("trash");
        try
        {
            string file = Path.Combine(tempDir, "keep-me.txt");
            File.WriteAllText(file, "synthetic fixture");

            JsonObject value = RunJson(["fs", "trash", file, "--dry-run"], out int code);
            Assert.Equal(0, code);
            Assert.Equal(true, value["data"]!["dry_run"]!.GetValue<bool>());
            Assert.True(File.Exists(file), "dry-run must not trash the synthetic file");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void EmptyTrashDryRunDoesNotPromptAndNonInteractiveRefuses()
    {
        // Only invoke empty-trash with --dry-run through the CLI so a regression can never empty the recycle bin.
        JsonObject dry = RunJson(["fs", "empty-trash", "--dry-run"], out int dryCode);
        Assert.Equal(0, dryCode);
        Assert.Equal(false, dry["data"]!["emptied"]!.GetValue<bool>());
        Assert.Equal(true, dry["data"]!["dry_run"]!.GetValue<bool>());

        // Exercise the non-interactive confirmation guard with a pure fake operation instead of calling SHEmptyRecycleBinW.
        bool fakeEmptied = false;
        var nonInteractiveCtx = new ExecContext(
            DryRun: false,
            AssumeYes: false,
            TweaksPath: null,
            Stdin: new StringReader(string.Empty),
            StdinIsTty: false);
        WinException refused = Assert.Throws<WinException>(() =>
        {
            CommandDispatcher.RequireConfirmation(nonInteractiveCtx, "empty the recycle bin");
            _ = CommandDispatcher.GuardedTransient(
                nonInteractiveCtx,
                new JsonObject { ["emptied"] = true },
                () => null,
                () =>
                {
                    fakeEmptied = true;
                    return new JsonObject { ["emptied"] = true };
                });
        });
        Assert.Equal(2, refused.Error.ExitCode);
        Assert.Equal("INVALID_INPUT", refused.Error.Code);
        Assert.Contains("--yes", refused.Error.Message);
        Assert.False(fakeEmptied, "refused confirmation guard must never invoke the fake operation");
    }

    private static void FsTouchTimeDryRunAndShortcutValidationOnSyntheticFile()
    {
        string tempDir = CreateIsolatedTempDir("fs");
        try
        {
            string file = Path.Combine(tempDir, "sample.txt");
            string link = Path.Combine(tempDir, "sample.lnk");
            File.WriteAllText(file, "synthetic");

            JsonObject touch = RunJson(
                ["fs", "touch-time", file, "--modified", "2024-01-01T12:00:00Z", "--dry-run"],
                out int touchCode);
            Assert.Equal(0, touchCode);
            Assert.Equal(1_704_110_400UL, touch["data"]!["modified"]!.GetValue<ulong>());
            Assert.Equal(false, touch["data"]!["applied"]!.GetValue<bool>());
            Assert.Equal(true, touch["data"]!["dry_run"]!.GetValue<bool>());

            JsonObject badIcon = RunJson(
                ["fs", "shortcut", file, link, "--icon", "shell32.dll,notanint", "--dry-run"],
                out int iconCode);
            Assert.Equal(2, iconCode);
            Assert.Equal("INVALID_INPUT", badIcon["error"]!["code"]!.GetValue<string>());
            Assert.False(File.Exists(link));

            JsonObject okLink = RunJson(
                ["fs", "shortcut", file, link, "--icon", "shell32.dll,3", "--dry-run"],
                out int okCode);
            Assert.Equal(0, okCode);
            Assert.Equal(false, okLink["data"]!["created"]!.GetValue<bool>());
            Assert.False(File.Exists(link));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void SyntheticShortcutCreatesValidLnk()
    {
        string tempDir = CreateIsolatedTempDir("lnk");
        string target = Path.Combine(tempDir, "synthetic.txt");
        string link = Path.Combine(tempDir, "synthetic.lnk");
        try
        {
            File.WriteAllText(target, "synthetic shortcut fixture");
            JsonObject result = RunJson(["fs", "shortcut", target, link], out int code);
            Assert.Equal(0, code, result.ToJsonString());
            Assert.Equal(true, result["ok"]!.GetValue<bool>());
            Assert.True(File.Exists(link), "synthetic link should exist");
            byte[] data = File.ReadAllBytes(link);
            Assert.True(data.Length >= 76 && data[0] == 0x4c && data[1] == 0 && data[2] == 0 && data[3] == 0,
                "expected Windows Shell Link header");
            Assert.Equal("synthetic shortcut fixture", File.ReadAllText(target));
        }
        finally
        {
            if (File.Exists(link)) File.Delete(link);
            if (File.Exists(target)) File.Delete(target);
            Directory.Delete(tempDir, recursive: false);
        }
    }

    private static void ClipSetDryRunDoesNotTouchRealClipboard()
    {
        JsonObject direct = RunJson(["clip", "set", "hello世界", "--dry-run"], out int code1);
        Assert.Equal(0, code1);
        Assert.Equal(7, direct["data"]!["chars"]!.GetValue<int>());
        Assert.Equal(true, direct["data"]!["dry_run"]!.GetValue<bool>());

        JsonObject fromStdin = RunJson(["clip", "set", "--stdin", "--dry-run"], out int code2, stdinContent: "abc");
        Assert.Equal(0, code2);
        Assert.Equal(3, fromStdin["data"]!["chars"]!.GetValue<int>());

        JsonObject missing = RunJson(["clip", "set", "--dry-run"], out int code3);
        Assert.Equal(2, code3);
        Assert.Equal("INVALID_INPUT", missing["error"]!["code"]!.GetValue<string>());
    }

    private static void EnvScopeValidationAndDryRun()
    {
        JsonObject badScope = RunJson(["env", "set", "WINKIT_TEST", "1", "--scope", "process", "--dry-run"], out int c1);
        Assert.Equal(2, c1);
        Assert.Equal("INVALID_INPUT", badScope["error"]!["code"]!.GetValue<string>());

        JsonObject drySet = RunJson(["env", "set", "WINKIT_SYNTHETIC_VAR_DO_NOT_EXIST", "abc", "--scope", "user", "--dry-run"], out int c2);
        Assert.Equal(0, c2);
        Assert.Equal(true, drySet["data"]!["dry_run"]!.GetValue<bool>());
        Assert.Equal("REG_SZ", drySet["data"]!["type"]!.GetValue<string>());
    }

}
