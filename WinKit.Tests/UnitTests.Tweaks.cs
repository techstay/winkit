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
    private static void TomlParserHandlesTweaksAndEdgeCases()
    {
        string sample = """
            # Comment line
            [[tweak]]
            id = "custom-1"
            title = "Custom \"quoted\" tweak"
            tags = ["a", "b",]
            risk = "medium"

            [[tweak.set]]
            hive = "HKCU"
            path = 'Software\Test\Literal'
            name = "Flag"
            type = "dword"
            value = 0x10
            """;
        TomlTable doc = TomlParser.Parse(sample);
        var tweaks = (TomlArray)doc.Entries["tweak"];
        Assert.Equal(1, tweaks.Items.Count);
        var t = (TomlTable)tweaks.Items[0];
        Assert.Equal("Custom \"quoted\" tweak", ((TomlString)t.Entries["title"]).Value);
        var sets = (TomlArray)t.Entries["set"];
        var s = (TomlTable)sets.Items[0];
        Assert.Equal(@"Software\Test\Literal", ((TomlString)s.Entries["path"]).Value);
        Assert.Equal(16L, ((TomlInteger)s.Entries["value"]).Value);
    }

    private static void EveryEmbeddedTweakParsesAndConverts()
    {
        List<TweakDef> all = TweakEngine.Load(null);
        Assert.Equal(TweakEngine.EmbeddedCount(), all.Count);
        Assert.True(all.Count >= 17);

        string[] validRisks = ["low", "medium", "high"];
        string[] validHives = ["HKCU", "HKLM", "HKCR", "HKU", "HKCC"];
        foreach (TweakDef t in all)
        {
            Assert.True(t.Id.Length > 0);
            Assert.True(t.Set.Count > 0);
            Assert.True(validRisks.Contains(t.Risk));
            foreach (TweakSet set in t.Set)
            {
                Assert.True(validHives.Contains(set.Hive));
                Assert.True(set.Path.Length > 0 && set.Name.Length > 0);
                _ = TweakEngine.ToRegValue(set.ValueType, set.Value);
            }
        }
    }

    private static void TweakSelectAndRestoreValue()
    {
        Assert.Equal(1u, ((RegValue.Dword)TweakEngine.ToRegValue("dword", new TomlBoolean(true))).Value);
        Assert.Equal(0u, ((RegValue.Dword)TweakEngine.ToRegValue("dword", new TomlBoolean(false))).Value);
        Assert.Equal("INVALID_INPUT", Assert.Throws<WinException>(() => TweakEngine.ToRegValue("dword", new TomlInteger(-1))).Error.Code);
        Assert.Equal("INVALID_INPUT", Assert.Throws<WinException>(() => TweakEngine.ToRegValue("dword", new TomlString("1"))).Error.Code);

        List<TweakDef> all = TweakEngine.Load(null);
        Assert.Equal("INVALID_INPUT", Assert.Throws<WinException>(() => TweakEngine.Select(all, [], null)).Error.Code);
        Assert.Equal("NOT_FOUND", Assert.Throws<WinException>(() => TweakEngine.Select(all, ["no-such"], null)).Error.Code);

        string firstId = all[0].Id;
        Assert.Equal(1, TweakEngine.Select(all, [firstId, firstId], null).Count);
        List<TweakDef> privacy = TweakEngine.Select(all, [], "privacy");
        Assert.True(privacy.Count >= 2);
        List<TweakDef> dedup = TweakEngine.Select(all, [privacy[0].Id], "privacy");
        Assert.Equal(1, dedup.Count(t => t.Id == privacy[0].Id));

        var restoredBin = (RegValue.Binary)TweakEngine.RestoreValue("REG_BINARY", JsonValue.Create("DEAD"));
        Assert.Equal("DEAD", restoredBin.AsString());
        var restoredDw = (RegValue.Dword)TweakEngine.RestoreValue("REG_DWORD", JsonValue.Create(42));
        Assert.Equal(42u, restoredDw.Value);
        Assert.False(TweakEngine.SameValue(new RegValue.Sz("1"), new RegValue.Expand("1")));
        Assert.True(TweakEngine.SameValue(new RegValue.Dword(1), new RegValue.Dword(1)));
    }

}
