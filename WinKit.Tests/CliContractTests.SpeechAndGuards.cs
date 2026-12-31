using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using WinKit.App;
using WinKit.Core;
using WinKit.Domains;

namespace WinKit.Tests;

internal static partial class CliContractTests
{
    private static void TtsCliSchemaAndValidation()
    {
        JsonObject schema = RunJson(["schema", "tts", "speak"], out int code);
        Assert.Equal(0, code);
        Assert.Contains("stdin", schema.ToJsonString());
        Assert.Contains("voice", schema.ToJsonString());
        Assert.Contains("rate", schema.ToJsonString());
        Assert.Contains("volume", schema.ToJsonString());
        Assert.Contains("engine", schema.ToJsonString());
        var voices = RunJson(["tts", "voices", "--engine", "mimo"], out int voicesCode);
        Assert.Equal(0, voicesCode);
        Assert.Equal(9, voices["data"]!["count"]!.GetValue<int>());
        var mimo = RunJson(["tts", "speak", "test", "--engine", "mimo", "--voice", "茉莉", "--dry-run"], out int mimoCode);
        Assert.Equal(0, mimoCode);
        Assert.Equal("mimo", mimo["data"]!["intended"]!["engine"]!.GetValue<string>());
        var (helpCode, stdout, _) = RunInProcess(["tts", "speak", "--help"]);
        Assert.Equal(0, helpCode);
        Assert.Contains("Speak plain text", stdout);
        foreach (string[] args in new string[][] {
            ["tts", "speak", "hello", "--rate", "-11"],
            ["tts", "speak", "hello", "--volume", "101"],
            ["tts", "speak", " "],
            ["tts", "speak", "hello", "--voice", ""],
            ["tts", "speak", "hello", "--stdin"],
            ["tts", "speak", "hello", "--style", "natural", "--dry-run"],
            ["tts", "speak"],
            ["tts", "speak", "--stdin"]
        })
        {
            var err = RunJson(args, out int errorCode);
            Assert.Equal(2, errorCode);
            Assert.False(err["ok"]!.GetValue<bool>());
        }
    }

    private static void ShortcutOverwriteAndStdinSafety()
    {
        string dir = CreateIsolatedTempDir("shortcut-overwrite");
        string target = Path.Combine(dir, "source.txt"), link = Path.Combine(dir, "existing.lnk");
        try
        {
            File.WriteAllText(target, "test");
            File.WriteAllText(link, "do not overwrite");
            var preview = RunJson(["fs", "shortcut", target, link, "--args", "sample", "--dry-run"], out int code);
            Assert.Equal(0, code);
            Assert.True(preview["data"]!["overwrites"]!.GetValue<bool>());
            Assert.Equal("sample", preview["data"]!["args"]!.GetValue<string>());
            RunJson(["fs", "shortcut", target, link], out int refused);
            Assert.Equal(2, refused);
            Assert.Equal("do not overwrite", File.ReadAllText(link));
            RunJson(["fs", "shortcut", target, target, "--dry-run"], out int rejected);
            Assert.Equal(2, rejected);
            RunJson(["clip", "set", "literal", "--stdin", "--dry-run"], out int conflict, "stdin");
            Assert.Equal(2, conflict);
            var (tty, _, _) = RunInProcess(["clip", "set", "--stdin", "--dry-run"], stdinTty: true);
            Assert.Equal(2, tty);
        }
        finally
        {
            if (File.Exists(link)) File.Delete(link);
            if (File.Exists(target)) File.Delete(target);
            Directory.Delete(dir, recursive: false);
        }
    }

    private static void ProtectedAndRemovedTweakSnapshots()
    {
        string dir = CreateIsolatedTempDir("protected-snapshot");
        string local = Path.Combine(dir, "appdata"), tweaks = Path.Combine(dir, "tweaks");
        Directory.CreateDirectory(Path.Combine(local, "winkit"));
        Directory.CreateDirectory(tweaks);
        try
        {
            File.WriteAllText(Path.Combine(tweaks, "custom.toml"), """
                [[tweak]]
                id = "synthetic-protected"
                title = "Protected regression"
                risk = "low"
                [[tweak.set]]
                hive = "HKEY_LOCAL_MACHINE"
                path = 'SYSTEM\CurrentControlSet\Control\Lsa'
                name = "WinkitSyntheticNeverWrite"
                type = "dword"
                value = 1
                """);
            var refused = RunSubprocess(["tweak", "apply", "synthetic-protected", "--tweaks-path", tweaks, "--json"], local);
            Assert.Equal(3, refused.ExitCode);
            string state = Path.Combine(local, "winkit", "state.json");
            File.WriteAllText(state, """
                {"applied":{"removed-tweak":{"at":"test","entries":[{"hive":"HKLM","path":"SYSTEM\\CurrentControlSet\\Control\\Lsa","name":"WinkitSyntheticNeverWrite","existed":false}]}}}
                """);
            var dry = RunSubprocess(["tweak", "revert", "removed-tweak", "--dry-run", "--json"], local);
            Assert.Equal(0, dry.ExitCode, dry.Stdout);
            var actual = RunSubprocess(["tweak", "revert", "removed-tweak", "--json"], local);
            Assert.Equal(3, actual.ExitCode);
            // A definition that now says low risk must not defeat the saved target guard.
            string prior = File.ReadAllText(state);
            File.WriteAllText(state, prior.Replace("removed-tweak", "synthetic-protected"));
            var saved = RunSubprocess(["tweak", "revert", "synthetic-protected", "--tweaks-path", tweaks, "--json"], local);
            Assert.Equal(3, saved.ExitCode);
            File.WriteAllText(state, "{broken json");
            var bad = RunSubprocess(["tweak", "revert", "synthetic-protected", "--tweaks-path", tweaks, "--dry-run", "--json"], local);
            Assert.Equal(1, bad.ExitCode);
            Assert.Equal("{broken json", File.ReadAllText(state));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

}
