using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using WinKit.App;
using WinKit.Core;
using WinKit.Domains;

namespace WinKit.Tests;

internal static partial class CliContractTests
{
    private static void DryRunReportsItselfAndDoesNotWriteRegistry()
    {
        string syntheticKey = $@"HKCU\Software\winkit-dotnet-selftest-{Environment.ProcessId}-{Guid.NewGuid():N}";
        JsonObject value = RunJson(
            ["reg", "set", syntheticKey, "Probe", "1", "--type", "dword", "--dry-run"],
            out int code);
        Assert.Equal(0, code);
        Assert.Equal(true, value["ok"]!.GetValue<bool>());
        Assert.Equal(true, value["meta"]!["dry_run"]!.GetValue<bool>());
        Assert.Equal(true, value["data"]!["dry_run"]!.GetValue<bool>());
        Assert.Equal(false, value["data"]!["protected"]!.GetValue<bool>());

        JsonObject readBack = RunJson(["reg", "get", syntheticKey, "Probe"], out int readCode);
        Assert.Equal(4, readCode);
        Assert.Equal("NOT_FOUND", readBack["error"]!["code"]!.GetValue<string>());
    }

    private static void ProtectedRegistryKeyRefusedWithoutYes()
    {
        // CLI call stays strictly --dry-run so a regression can never write to the real registry.
        JsonObject dry = RunJson(["reg", "set", @"HKLM\SAM", "Probe", "1", "--type", "dword", "--dry-run"], out int dryCode);
        Assert.Equal(0, dryCode);
        Assert.Equal(true, dry["data"]!["dry_run"]!.GetValue<bool>());
        Assert.Equal(true, dry["data"]!["protected"]!.GetValue<bool>());

        // Exercise the refusal guard directly against a fake operation (no registry I/O).
        bool fakeWrote = false;
        WinException ex = Assert.Throws<WinException>(() =>
        {
            RegistrySafety.EnsureProtectedKeyAllowed(@"HKLM\SAM", assumeYes: false);
            fakeWrote = true;
        });
        Assert.Equal("ACCESS_DENIED", ex.Error.Code);
        Assert.Equal(3, ex.Error.ExitCode);
        Assert.Contains("protected", ex.Error.Message);
        Assert.False(fakeWrote);
    }

    private static void RegDeleteWholeKeyRefusedWithoutYes()
    {
        string syntheticKey = $@"HKCU\Software\winkit-dotnet-nonexistent-{Guid.NewGuid():N}";
        JsonObject dryDel = RunJson(["reg", "del", syntheticKey, "--dry-run"], out int dryCode);
        Assert.Equal(0, dryCode);
        Assert.Equal(true, dryDel["data"]!["dry_run"]!.GetValue<bool>());

        // Exercise the whole-key confirmation guard with a fake operation (no registry I/O).
        bool fakeDeleted = false;
        WinException ex = Assert.Throws<WinException>(() =>
        {
            CommandDispatcher.EnsureKeyDeleteAllowed(name: null, assumeYes: false);
            fakeDeleted = true;
        });
        Assert.Equal("INVALID_INPUT", ex.Error.Code);
        Assert.Equal(2, ex.Error.ExitCode);
        Assert.False(fakeDeleted);

        JsonObject badRec = RunJson(["reg", "del", syntheticKey, "Val", "--recursive", "--dry-run"], out int recCode);
        Assert.Equal(2, recCode);
        Assert.Equal("INVALID_INPUT", badRec["error"]!["code"]!.GetValue<string>());
    }

    private static void DryRunValidatesWindowTarget()
    {
        JsonObject value = RunJson(["win", "opacity", "hwnd:1", "128", "--dry-run"], out int code);
        Assert.Equal(4, code);
        Assert.Equal("NOT_FOUND", value["error"]!["code"]!.GetValue<string>());
    }

    private static void DryRunShutdownCarriesIntent()
    {
        JsonObject value = RunJson(["sys", "shutdown", "--in", "60", "--dry-run"], out int code);
        Assert.Equal(0, code);
        Assert.Equal(true, value["ok"]!.GetValue<bool>());
        Assert.Equal(true, value["data"]!["dry_run"]!.GetValue<bool>());
        Assert.Equal("shutdown", value["data"]!["intended"]!["action"]!.GetValue<string>());
        Assert.Equal(60UL, value["data"]!["intended"]!["in_seconds"]!.GetValue<ulong>());
    }

    private static void DryRunSysRefreshCarriesIntentAndDoesNotBroadcast()
    {
        JsonObject value = RunJson(["sys", "refresh", "--dry-run"], out int code);
        Assert.Equal(0, code);
        Assert.Equal(true, value["ok"]!.GetValue<bool>());
        Assert.Equal("sys refresh", value["command"]!.GetValue<string>());
        Assert.Equal(true, value["meta"]!["dry_run"]!.GetValue<bool>());
        Assert.Equal(true, value["data"]!["dry_run"]!.GetValue<bool>());
        Assert.Equal("refresh", value["data"]!["intended"]!["action"]!.GetValue<string>());
        Assert.Equal(true, value["data"]!["intended"]!["broadcast"]!.GetValue<bool>());
        Assert.Equal("WM_SETTINGCHANGE", value["data"]!["intended"]!["message"]!.GetValue<string>());
    }

}
