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
    public static IReadOnlyList<(string Name, Action Test)> All() =>
    [
        (nameof(ErrorExitCodeIsDerivedFromJsonCode), ErrorExitCodeIsDerivedFromJsonCode),
        (nameof(Win32CodesAreClassifiedByMeaning), Win32CodesAreClassifiedByMeaning),
        (nameof(NonTransientFailuresAreNotRetryable), NonTransientFailuresAreNotRetryable),
        (nameof(HintsAreAbsentRatherThanEmpty), HintsAreAbsentRatherThanEmpty),
        (nameof(FacilityWin32HResultsUnwrap), FacilityWin32HResultsUnwrap),
        (nameof(SelectorAcceptsPidFormsAndSubstrings), SelectorAcceptsPidFormsAndSubstrings),
        (nameof(DurationsAndByteUnitsFormat), DurationsAndByteUnitsFormat),
        (nameof(RectOnScreenHandlesMultiMonitorAndNegativeOrigin), RectOnScreenHandlesMultiMonitorAndNegativeOrigin),
        (nameof(ProtectedKeysMatchOnPathBoundary), ProtectedKeysMatchOnPathBoundary),
        (nameof(DisplayWidthCountsCjkAsDoubleWidth), DisplayWidthCountsCjkAsDoubleWidth),
        (nameof(OutputRendererEmitsExactEnvelope), OutputRendererEmitsExactEnvelope),
        (nameof(RegParseValueAndSplitRoundTrip), RegParseValueAndSplitRoundTrip),
        (nameof(FsParseTimeAndIconLocation), FsParseTimeAndIconLocation),
        (nameof(DisplayRegionPixelLimitBlankAndPercent), DisplayRegionPixelLimitBlankAndPercent),
        (nameof(PngEncoderProducesValidRgbaPng), PngEncoderProducesValidRgbaPng),
        (nameof(TomlParserHandlesTweaksAndEdgeCases), TomlParserHandlesTweaksAndEdgeCases),
        (nameof(EveryEmbeddedTweakParsesAndConverts), EveryEmbeddedTweakParsesAndConverts),
        (nameof(TweakSelectAndRestoreValue), TweakSelectAndRestoreValue),
        (nameof(IconsNameValidationAndFingerprintDiffs), IconsNameValidationAndFingerprintDiffs),
        (nameof(IconsOutOfBoundsAndRestorePlan), IconsOutOfBoundsAndRestorePlan),
        (nameof(IconsPruneSafetySnapshotsUsesSyntheticDir), IconsPruneSafetySnapshotsUsesSyntheticDir),
        (nameof(CliParserHandlesGlobalFlagsAndNegativeCoords), CliParserHandlesGlobalFlagsAndNegativeCoords),
        (nameof(CommandTreeHasExact15RootCommandsAnd65Actions), CommandTreeHasExact15RootCommandsAnd65Actions),
        (nameof(SchemaMatchesClapFlagsAndOmitsInheritedGlobals), SchemaMatchesClapFlagsAndOmitsInheritedGlobals),
        (nameof(SafetyGuardsBlockDestructiveFakeOperations), SafetyGuardsBlockDestructiveFakeOperations),
        (nameof(TtsVoiceSelectionAndValidation), TtsVoiceSelectionAndValidation),
        (nameof(TtsDryRunDoesNotSpeak), TtsDryRunDoesNotSpeak),
        (nameof(ProtectedRegistryAliasesAndAuditPrivacy), ProtectedRegistryAliasesAndAuditPrivacy),
        (nameof(DestructivePowerRequiresConfirmation), DestructivePowerRequiresConfirmation),
        (nameof(RecycleSinkRejectsPermanentDeletion), RecycleSinkRejectsPermanentDeletion),
        (nameof(MimoDryRunAndPayload), MimoDryRunAndPayload),
        (nameof(MimoWaveValidationAndVolume), MimoWaveValidationAndVolume),
    ];

}
