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
    private static void ErrorExitCodeIsDerivedFromJsonCode()
    {
        (WinError Err, string Code, int Exit)[] cases =
        [
            (WinError.InvalidInput("x"), "INVALID_INPUT", 2),
            (WinError.AccessDenied("x"), "ACCESS_DENIED", 3),
            (WinError.NotFound("x"), "NOT_FOUND", 4),
            (WinError.Unsupported("x"), "UNSUPPORTED", 5),
            (WinError.Cancelled(), "CANCELLED", 130),
            (WinError.Io("x"), "IO_ERROR", 1),
        ];
        foreach (var (err, code, exit) in cases)
        {
            Assert.Equal(code, err.Code);
            Assert.Equal(exit, err.ExitCode);
        }
    }

    private static void Win32CodesAreClassifiedByMeaning()
    {
        var notFound = WinError.Win32("a", 2);
        Assert.Equal("NOT_FOUND", notFound.Code);
        Assert.False(notFound.Retryable);
        Assert.Equal(4, notFound.ExitCode);

        var pathMissing = WinError.Win32("a", 3);
        Assert.Equal("NOT_FOUND", pathMissing.Code);
        Assert.NotNull(pathMissing.Hint);
        Assert.Equal(4, pathMissing.ExitCode);

        var denied = WinError.Win32("a", 5);
        Assert.Equal("ACCESS_DENIED", denied.Code);
        Assert.False(denied.Retryable);
        Assert.Equal(3, denied.ExitCode);

        var other = WinError.Win32("a", 87);
        Assert.Equal("WIN32_ERROR", other.Code);
        Assert.True(other.Retryable);
        Assert.Equal(1, other.ExitCode);
    }

    private static void NonTransientFailuresAreNotRetryable()
    {
        Assert.False(WinError.NotFound("x").Retryable);
        Assert.False(WinError.AccessDenied("x").Retryable);
        Assert.False(WinError.InvalidInput("x").Retryable);
        Assert.False(WinError.Cancelled().Retryable);
        Assert.True(WinError.Io("x").Retryable);
    }

    private static void HintsAreAbsentRatherThanEmpty()
    {
        Assert.Null(WinError.Cancelled().Hint);
        Assert.False(WinError.Cancelled().ToBodyJson().ContainsKey("hint"));
        Assert.NotNull(WinError.NotFound("x").Hint);
        Assert.True(WinError.NotFound("x").ToBodyJson().ContainsKey("hint"));
    }

    private static void FacilityWin32HResultsUnwrap()
    {
        Assert.Equal(2u, WinUtil.UnpackHresult(0x8007_0002u));
        Assert.Equal(3u, WinUtil.UnpackHresult(0x8007_0003u));
        Assert.Equal(5u, WinUtil.UnpackHresult(0x8007_0005u));
        Assert.Equal(0x8004_0154u, WinUtil.UnpackHresult(0x8004_0154u));
        Assert.Equal(87u, WinUtil.UnpackHresult(87u));
    }

    private static void SelectorAcceptsPidFormsAndSubstrings()
    {
        Assert.True(WinUtil.MatchesSelector("1234", ["x"], 1234));
        Assert.True(WinUtil.MatchesSelector("pid:1234", ["x"], 1234));
        Assert.False(WinUtil.MatchesSelector("pid:1234", ["x"], 5678));
        Assert.False(WinUtil.MatchesSelector("pid:abc", ["x"], 1234));
        Assert.False(WinUtil.MatchesSelector("", ["chrome.exe"], 1234));
        Assert.False(WinUtil.MatchesSelector("   ", ["chrome.exe"], 1234));
        Assert.True(WinUtil.MatchesSelector("CHROME", ["Google Chrome"], 1));
        Assert.True(WinUtil.MatchesSelector("2024", ["Report Q4 2024"], 1));
    }

    private static void DurationsAndByteUnitsFormat()
    {
        Assert.Equal("00:00:00", WinUtil.HumanDuration(0));
        Assert.Equal("01:01:01", WinUtil.HumanDuration(3661));
        Assert.Equal("1d 00:01:01", WinUtil.HumanDuration(86_400 + 61));

        Assert.Equal("0 B", WinUtil.BytesHuman(0));
        Assert.Equal("1023 B", WinUtil.BytesHuman(1023));
        Assert.Equal("1.0 KiB", WinUtil.BytesHuman(1024));
        Assert.Equal("1.0 MiB", WinUtil.BytesHuman(1024 * 1024));
        Assert.Equal("unix:18446744073709551615", WinUtil.UnixToLocalIso(ulong.MaxValue));
    }

    private static void RectOnScreenHandlesMultiMonitorAndNegativeOrigin()
    {
        var screen = (0, 0, 3840, 1380);
        Assert.True(WinUtil.RectOnScreen(100, 100, 900, 700, screen));
        Assert.True(WinUtil.RectOnScreen(-7, -7, 1933, 1053, screen));
        Assert.True(WinUtil.RectOnScreen(-1920, 0, 100, 1080, screen));
        Assert.False(WinUtil.RectOnScreen(-1920, 0, 0, 1080, screen));
        Assert.False(WinUtil.RectOnScreen(-16000, -16000, -15843, -15975, screen));
        Assert.False(WinUtil.RectOnScreen(5000, 0, 6000, 900, screen));

        var negScreen = (-1920, 0, 5760, 1080);
        Assert.True(WinUtil.RectOnScreen(-1920, 0, 0, 1080, negScreen));
        Assert.False(WinUtil.RectOnScreen(-9000, 0, -8000, 500, negScreen));
        Assert.True(WinUtil.RectOnScreen(0, 0, 100, 100, (0, 0, 0, 0)));
    }

    private static void ProtectedKeysMatchOnPathBoundary()
    {
        Assert.True(RegistrySafety.IsProtectedKey(@"HKLM\SAM"));
        Assert.True(RegistrySafety.IsProtectedKey(@"hklm\sam"));
        Assert.True(RegistrySafety.IsProtectedKey(@"HKLM\SAM\SAM\Domains\Account"));
        Assert.True(RegistrySafety.IsProtectedKey(@"HKLM\SAM\"));
        Assert.True(RegistrySafety.IsProtectedKey(@"  HKLM\SECURITY\Policy  "));
        Assert.True(RegistrySafety.IsProtectedKey(@"HKLM\System\CurrentControlSet\Control\Lsa\FipsAlgorithmPolicy"));

        Assert.False(RegistrySafety.IsProtectedKey(@"HKLM\Sample"));
        Assert.False(RegistrySafety.IsProtectedKey(@"HKLM\SecurityCenter"));
        Assert.False(RegistrySafety.IsProtectedKey(@"HKLM\System\CurrentControlSet\Control\Lsa2"));
        Assert.False(RegistrySafety.IsProtectedKey(@"HKCU\Software\Microsoft\Windows\CurrentVersion"));
    }

    private static void DisplayWidthCountsCjkAsDoubleWidth()
    {
        Assert.Equal(3, OutputRenderer.DisplayWidth("abc"));
        Assert.Equal(4, OutputRenderer.DisplayWidth("桌面"));
        Assert.Equal("桌面  ", OutputRenderer.PadDisplay("桌面", 6));
    }

    private static void OutputRendererEmitsExactEnvelope()
    {
        var outSw = new StringWriter();
        var errSw = new StringWriter();
        var meta = new Meta(12, false, true, false);
        OutputRenderer.EmitOk("time get", new JsonObject { ["x"] = 1 }, meta, true, outSw, errSw, false);
        JsonObject okObj = JsonNode.Parse(outSw.ToString())!.AsObject();
        Assert.Equal(true, okObj["ok"]!.GetValue<bool>());
        Assert.Equal("time get", okObj["command"]!.GetValue<string>());
        Assert.Equal(12L, okObj["meta"]!["duration_ms"]!.GetValue<long>());
        Assert.Equal(true, okObj["meta"]!["dry_run"]!.GetValue<bool>());

        var errOut = new StringWriter();
        OutputRenderer.EmitErr("win focus", WinError.NotFound("w"), meta, true, errOut, errSw, false);
        JsonObject failObj = JsonNode.Parse(errOut.ToString())!.AsObject();
        Assert.Equal(false, failObj["ok"]!.GetValue<bool>());
        Assert.False(failObj.ContainsKey("data"));
        Assert.Equal("NOT_FOUND", failObj["error"]!["code"]!.GetValue<string>());
    }

}
