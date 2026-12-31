using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using WinKit.App;
using WinKit.Core;
using WinKit.Domains;

namespace WinKit.Tests;

internal static partial class CliContractTests
{
    private static void TweaksCustomFixtureHighRiskGateAndDryRunRevert()
    {
        string tempDir = CreateIsolatedTempDir("tweaks");
        try
        {
            string tweaksDir = Path.Combine(tempDir, "custom-tweaks");
            string localAppData = Path.Combine(tempDir, "localappdata");
            Directory.CreateDirectory(tweaksDir);
            Directory.CreateDirectory(Path.Combine(localAppData, "winkit"));

            File.WriteAllText(Path.Combine(tweaksDir, "synthetic.toml"), """
                [[tweak]]
                id = "synthetic-high-risk"
                title = "Synthetic high risk test"
                description = "Synthetic fixture only."
                tags = ["synthetic"]
                risk = "high"
                requires = "user"

                [[tweak.set]]
                hive = "HKCU"
                path = 'Software\winkit-synthetic-never-written'
                name = "Flag"
                type = "dword"
                value = 1
                """);

            // High-risk without --yes is refused via pure guard (never calls non-dry-run tweak apply against real registry).
            List<TweakDef> loaded = TweakEngine.Load(tweaksDir);
            List<TweakDef> picked = TweakEngine.Select(loaded, ["synthetic-high-risk"], null);
            var nonYesCtx = new ExecContext(
                DryRun: false,
                AssumeYes: false,
                TweaksPath: tweaksDir,
                Stdin: new StringReader(string.Empty),
                StdinIsTty: false);
            bool fakeApplied = false;
            WinException refused = Assert.Throws<WinException>(() =>
            {
                CommandDispatcher.EnsureTweaksAllowed(picked, nonYesCtx);
                fakeApplied = true;
            });
            Assert.Equal(3, refused.Error.ExitCode);
            Assert.Equal("ACCESS_DENIED", refused.Error.Code);
            Assert.False(fakeApplied);

            // Dry-run succeeds even without --yes and writes nothing.
            JsonObject dryApply = RunJson(["tweak", "apply", "synthetic-high-risk", "--tweaks-path", tweaksDir, "--dry-run"], out int dryCode);
            Assert.Equal(0, dryCode);
            Assert.Equal(true, dryApply["data"]!["dry_run"]!.GetValue<bool>());
            Assert.Equal(1, dryApply["data"]!["keys_total"]!.GetValue<int>());

            // Synthetic state.json revert dry-run via isolated subprocess LOCALAPPDATA.
            File.WriteAllText(Path.Combine(localAppData, "winkit", "state.json"), """
                {
                  "applied": {
                    "synthetic-high-risk": {
                      "at": "2026-12-30T12:00:00",
                      "entries": [
                        {
                          "hive": "HKCU",
                          "path": "Software\\winkit-synthetic-never-written",
                          "name": "Flag",
                          "existed": true,
                          "prev_type": "REG_DWORD",
                          "prev_value": 0
                        }
                      ]
                    }
                  }
                }
                """);

            var (revCode, revOut, revErr) = RunSubprocess(
                ["tweak", "revert", "synthetic-high-risk", "--tweaks-path", tweaksDir, "--dry-run"],
                localAppData);
            Assert.Equal(0, revCode, $"revert dry-run failed: {revErr}\n{revOut}");
            JsonObject revObj = JsonNode.Parse(revOut)!.AsObject();
            Assert.Equal(true, revObj["ok"]!.GetValue<bool>());
            Assert.Equal(true, revObj["data"]!["dry_run"]!.GetValue<bool>());
            Assert.Equal(1, revObj["data"]!["changes"]!.AsArray().Count);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

}
