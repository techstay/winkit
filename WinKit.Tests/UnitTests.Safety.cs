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
    private static void ProtectedRegistryAliasesAndAuditPrivacy()
    {
        Assert.True(RegistrySafety.IsProtectedKey(@"HKEY_LOCAL_MACHINE\SAM\Domains"));
        Assert.True(RegistrySafety.IsProtectedKey(@"HKLM\\SECURITY\Policy"));
        Assert.True(RegistrySafety.IsProtectedKey(@"HKLM\SYSTEM\ControlSet001\Control\Lsa\Policy"));
        Assert.True(RegistrySafety.IsProtectedSubtree(@"HKLM\SYSTEM\ControlSet001\Control"));
        Assert.True(RegistrySafety.IsProtectedSubtree(@"HKLM\SYSTEM"));
        Assert.False(RegistrySafety.IsProtectedKey(@"HKLM\SYSTEM\ControlSet001\Control"));
        Assert.Equal(2, Assert.Throws<WinException>(() => RegDomain.ValidateDeleteKeyPath(@"HKLM\\")).Error.ExitCode);
        Assert.False(RegistrySafety.IsProtectedKey(@"HKLM\SYSTEM\ControlSet001\Control\Lsa2"));
        var detail = CommandDispatcher.RegistrySetAuditDetail("HKCU\\Synthetic", "token", "REG_SZ");
        Assert.Equal("REG_SZ", detail["type"]!.GetValue<string>());
        Assert.False(detail.ContainsKey("value"));
    }

    private static void DestructivePowerRequiresConfirmation()
    {
        var ctx = new ExecContext(false, false, null, new StringReader(""), false);
        bool called = false;
        JsonNode Op() { called = true; return new JsonObject(); }
        Assert.Equal(2, Assert.Throws<WinException>(() =>
            CommandDispatcher.GuardedPower(ctx, "restart", new JsonObject(), Op)).Error.ExitCode);
        Assert.False(called);
        Assert.Throws<WinException>(() => CommandDispatcher.ConfirmOverwrite(ctx, true, "synthetic overwrite"));
        Assert.False(CommandDispatcher.ConfirmOverwrite(ctx, false, "new synthetic output"));
        Assert.False(CommandDispatcher.ConfirmOverwrite(ctx with { DryRun = true }, true, "synthetic overwrite"));
        Assert.True(CommandDispatcher.ConfirmOverwrite(ctx with { AssumeYes = true }, true, "synthetic overwrite"));
        var preview = CommandDispatcher.GuardedPower(ctx with { DryRun = true }, "restart", new JsonObject(), Op);
        Assert.True(preview["dry_run"]!.GetValue<bool>());
        Assert.False(called);
    }

    private static void RecycleSinkRejectsPermanentDeletion()
    {
        var rejected = new RecycleProgressSink();
        Assert.True(rejected.PreDeleteItem(0, 0) < 0);
        Assert.True(rejected.Failed);
        var recycled = new RecycleProgressSink();
        Assert.Equal(0, recycled.PreDeleteItem(RecycleProgressSink.RecycleIfPossible, 0));
        Assert.Equal(0, recycled.PostDeleteItem(RecycleProgressSink.RecycleIfPossible, 0, 0, 1));
        Assert.Equal(1, recycled.Recycled);
        Assert.False(recycled.Failed);
        Assert.True(recycled.PostDeleteItem(0, 0, 0, 0) < 0);
        Assert.True(recycled.Failed);
    }

}
