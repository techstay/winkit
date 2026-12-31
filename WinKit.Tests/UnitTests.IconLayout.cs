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
    private static void IconsNameValidationAndFingerprintDiffs()
    {
        Assert.Equal("work", IconsDomain.ValidatedName("work"));
        Assert.Equal("work-2", IconsDomain.ValidatedName("  work-2  "));
        Assert.Equal("桌面备份", IconsDomain.ValidatedName("桌面备份"));

        foreach (string bad in new[] { "", "   ", "..", ".hidden", "trailing.", @"..\..\evil", "a/b", "a:b", "con", "con.extra", "LPT1", "lpt1.bak", new string('x', 65) })
        {
            Assert.Equal("INVALID_INPUT", Assert.Throws<WinException>(() => IconsDomain.ValidatedName(bad)).Error.Code);
        }

        var saved = new IconsDomain.DesktopGeometry(
            [0, 0, 1920, 1080],
            [new IconsDomain.MonitorFingerprint(@"\\.\DISPLAY1", [0, 0, 1920, 1080], 96)]);
        Assert.Equal(0, IconsDomain.GeometryDifferences(saved, saved).Count);

        var resChanged = new IconsDomain.DesktopGeometry(
            [0, 0, 2560, 1440],
            [new IconsDomain.MonitorFingerprint(@"\\.\DISPLAY1", [0, 0, 2560, 1440], 96)]);
        string diffText = string.Join("; ", IconsDomain.GeometryDifferences(saved, resChanged));
        Assert.Contains("virtual desktop", diffText);
        Assert.Contains("2560x1440", diffText);

        var dpiChanged = new IconsDomain.DesktopGeometry(
            [0, 0, 1920, 1080],
            [new IconsDomain.MonitorFingerprint(@"\\.\DISPLAY1", [0, 0, 1920, 1080], 144)]);
        Assert.Contains("scale 100% -> 150%", string.Join("; ", IconsDomain.GeometryDifferences(saved, dpiChanged)));

        var monAdded = new IconsDomain.DesktopGeometry(
            [0, 0, 1920, 1080],
            [
                new IconsDomain.MonitorFingerprint(@"\\.\DISPLAY1", [0, 0, 1920, 1080], 96),
                new IconsDomain.MonitorFingerprint(@"\\.\DISPLAY2", [1920, 0, 3840, 1080], 96),
            ]);
        Assert.Contains("monitor count 1 -> 2", string.Join("; ", IconsDomain.GeometryDifferences(saved, monAdded)));
    }

    private static void IconsOutOfBoundsAndRestorePlan()
    {
        IconsDomain.IconItem[] items =
        [
            new("a", "a", 0, 0),
            new("b", "b", 5000, 10),
            new("c", "c", 10, -400),
        ];
        List<string> stray = IconsDomain.OutOfBounds(items, [1920, 1080], [76, 100]);
        Assert.Equal(2, stray.Count);
        Assert.Equal(0, IconsDomain.OutOfBounds([new("d", "d", -76, 1080)], [1920, 1080], [76, 100]).Count);

        IconsDomain.IconItem[] current =
        [
            new(@"C:\a.lnk", "a", 0, 0),
            new(@"C:\b.lnk", "b", 10, 10),
            new(@"C:\c.lnk", "c", 20, 20),
        ];
        IconsDomain.IconItem[] saved =
        [
            new(@"C:\a.lnk", "a", 0, 0),
            new(@"C:\b.lnk", "b", 30, 40),
            new(@"C:\gone.lnk", "gone", 1, 1),
        ];
        IconsDomain.RestorePlan plan = IconsDomain.BuildPlan(current, saved);
        Assert.Equal(1, plan.Unchanged);
        Assert.Equal(1, plan.Moves.Count);
        Assert.Equal(@"C:\b.lnk", plan.Moves[0].Id);
        Assert.Equal(1, plan.Missing.Count);
        Assert.Equal(@"C:\gone.lnk", plan.Missing[0]);

        // Unambiguous vs ambiguous case-insensitive match
        IconsDomain.RestorePlan singleCi = IconsDomain.BuildPlan([new(@"C:\Desktop\A.lnk", "A", 0, 0)], [new(@"C:\Desktop\a.lnk", "a", 5, 5)]);
        Assert.Equal(1, singleCi.Moves.Count);
        Assert.Equal(@"C:\Desktop\A.lnk", singleCi.Moves[0].Id);

        IconsDomain.RestorePlan ambigCi = IconsDomain.BuildPlan(
            [new(@"C:\Desktop\A.lnk", "A", 0, 0), new(@"C:\Desktop\a.lnk", "a", 0, 0)],
            [new(@"C:\Desktop\A.LNK", "A", 5, 5)]);
        Assert.Equal(0, ambigCi.Moves.Count);
        Assert.Equal(1, ambigCi.Missing.Count);
    }

    private static void IconsPruneSafetySnapshotsUsesSyntheticDir()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"winkit-prune-test-{Environment.ProcessId}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            for (int i = 0; i < 13; i++)
            {
                File.WriteAllText(Path.Combine(tempDir, $"auto-prerestore-{1700000000 + i}-100.json"), "{}");
            }
            File.WriteAllText(Path.Combine(tempDir, "user-backup.json"), "{}");

            IconsDomain.PruneSafetySnapshots(tempDir);
            string[] autoFiles = Directory.GetFiles(tempDir, "auto-prerestore-*.json");
            Assert.Equal(10, autoFiles.Length);
            Assert.True(File.Exists(Path.Combine(tempDir, "user-backup.json")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

}
