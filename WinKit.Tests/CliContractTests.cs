using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using WinKit.App;
using WinKit.Core;
using WinKit.Domains;

namespace WinKit.Tests;

/// <summary>
/// Contract tests targeting the actual CLI entry point (both in-process and compiled winkit.exe).
/// Strictly read-only, synthetic-fixture, and --dry-run only: never modifies real system state
/// and never inspects personal user content.
/// </summary>
internal static partial class CliContractTests
{
    public static IReadOnlyList<(string Name, Action Test)> All() =>
    [
        (nameof(SchemaIsJsonAndSelfDescribing), SchemaIsJsonAndSelfDescribing),
        (nameof(TtsCliSchemaAndValidation), TtsCliSchemaAndValidation),
        (nameof(ShortcutOverwriteAndStdinSafety), ShortcutOverwriteAndStdinSafety),
        (nameof(ProtectedAndRemovedTweakSnapshots), ProtectedAndRemovedTweakSnapshots),
        (nameof(SchemaExposesContractVersionAndIconsDomain), SchemaExposesContractVersionAndIconsDomain),
        (nameof(SchemaUnknownPathReturnsNotFound), SchemaUnknownPathReturnsNotFound),
        (nameof(TimeCommandsCarryEnvelope), TimeCommandsCarryEnvelope),
        (nameof(HelpAndVersionExitCodes), HelpAndVersionExitCodes),
        (nameof(MissingTargetWindowReturnsNotFoundExit4), MissingTargetWindowReturnsNotFoundExit4),
        (nameof(MissingTargetProcessReturnsNotFoundExit4), MissingTargetProcessReturnsNotFoundExit4),
        (nameof(CriticalProcessRefusedWithoutForce), CriticalProcessRefusedWithoutForce),
        (nameof(DryRunReportsItselfAndDoesNotWriteRegistry), DryRunReportsItselfAndDoesNotWriteRegistry),
        (nameof(ProtectedRegistryKeyRefusedWithoutYes), ProtectedRegistryKeyRefusedWithoutYes),
        (nameof(RegDeleteWholeKeyRefusedWithoutYes), RegDeleteWholeKeyRefusedWithoutYes),
        (nameof(DryRunValidatesWindowTarget), DryRunValidatesWindowTarget),
        (nameof(DryRunShutdownCarriesIntent), DryRunShutdownCarriesIntent),
        (nameof(DryRunSysRefreshCarriesIntentAndDoesNotBroadcast), DryRunSysRefreshCarriesIntentAndDoesNotBroadcast),
        (nameof(DryRunTrashLeavesSyntheticFileUntouched), DryRunTrashLeavesSyntheticFileUntouched),
        (nameof(EmptyTrashDryRunDoesNotPromptAndNonInteractiveRefuses), EmptyTrashDryRunDoesNotPromptAndNonInteractiveRefuses),
        (nameof(FsTouchTimeDryRunAndShortcutValidationOnSyntheticFile), FsTouchTimeDryRunAndShortcutValidationOnSyntheticFile),
        (nameof(SyntheticShortcutCreatesValidLnk), SyntheticShortcutCreatesValidLnk),
        (nameof(ClipSetDryRunDoesNotTouchRealClipboard), ClipSetDryRunDoesNotTouchRealClipboard),
        (nameof(EnvScopeValidationAndDryRun), EnvScopeValidationAndDryRun),
        (nameof(TweaksCustomFixtureHighRiskGateAndDryRunRevert), TweaksCustomFixtureHighRiskGateAndDryRunRevert),
        (nameof(IconsUnsafeNameMissingBackupAndSyntheticSavedListing), IconsUnsafeNameMissingBackupAndSyntheticSavedListing),
        (nameof(SubprocessExecutableMatchesEnvelopeContract), SubprocessExecutableMatchesEnvelopeContract),
    ];

    private static (int ExitCode, string Stdout, string Stderr) RunInProcess(
        string[] args,
        string? stdinContent = null,
        bool stdoutTty = false,
        bool stdinTty = false)
    {
        var outSw = new StringWriter();
        var errSw = new StringWriter();
        var inSr = new StringReader(stdinContent ?? string.Empty);
        int code = Program.Run(args, outSw, errSw, inSr, stdoutTty, false, stdinTty);
        return (code, outSw.ToString(), errSw.ToString());
    }

    private static JsonObject RunJson(string[] args, out int exitCode, string? stdinContent = null)
    {
        var (code, stdout, stderr) = RunInProcess(args, stdinContent);
        exitCode = code;
        JsonNode? node = JsonNode.Parse(stdout);
        Assert.NotNull(node, $"expected JSON stdout for [{string.Join(' ', args)}], stderr: {stderr}, stdout: {stdout}");
        return node!.AsObject();
    }

    private static (int ExitCode, string Stdout, string Stderr) RunSubprocess(string[] args, string tempLocalAppData)
    {
        string exePath = Path.Combine(AppContext.BaseDirectory, "winkit.exe");
        string dllPath = Path.Combine(AppContext.BaseDirectory, "winkit.dll");

        var psi = new ProcessStartInfo
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.Environment["LOCALAPPDATA"] = tempLocalAppData;

        if (File.Exists(exePath))
        {
            psi.FileName = exePath;
            foreach (string a in args)
            {
                psi.ArgumentList.Add(a);
            }
        }
        else
        {
            psi.FileName = "dotnet";
            psi.ArgumentList.Add(dllPath);
            foreach (string a in args)
            {
                psi.ArgumentList.Add(a);
            }
        }

        using Process proc = Process.Start(psi) ?? throw new InvalidOperationException("failed to start winkit CLI");
        proc.StandardInput.Close();
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(15_000);
        return (proc.ExitCode, stdout, stderr);
    }

    private static string CreateIsolatedTempDir(string tag)
    {
        string dir = Path.Combine(Path.GetTempPath(), $"winkit-ct-{tag}-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

}
