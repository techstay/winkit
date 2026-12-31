using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;
internal static partial class TweakEngine
{
    public static JsonNode Apply(IReadOnlyList<TweakDef> tweaks, bool dryRun, bool assumeYes = false)
    {
        foreach (var set in tweaks.SelectMany(t => t.Set)) RegDomain.ValidateWritePath(FullKey(set));
        bool requiresYes = !assumeYes && (tweaks.Any(t => t.Risk.Equals("high", StringComparison.OrdinalIgnoreCase)) ||
            tweaks.SelectMany(t => t.Set).Any(set => RegistrySafety.IsProtectedKey(FullKey(set))));
        if (!dryRun)
        {
            if (!assumeYes && tweaks.Any(t => t.Risk.Equals("high", StringComparison.OrdinalIgnoreCase)))
                throw WinException.AccessDenied("high-risk tweak; pass --yes to continue");
            foreach (var set in tweaks.SelectMany(t => t.Set))
                RegistrySafety.EnsureProtectedKeyAllowed(FullKey(set), assumeYes);
        }
        using var stateLock = dryRun ? null : LockState();
        StateStore state = LoadState();
        var appliedIds = new List<string>();
        var changes = new JsonArray();
        int keysChanged = 0;
        bool dirty = false;

        try
        {
            foreach (TweakDef tweak in tweaks)
            {
                List<SnapshotEntry> snapshots = state.Applied.TryGetValue(tweak.Id, out AppliedRecord? existingRec)
                    ? existingRec.Entries.Select(e => e.Clone()).ToList()
                    : [];

                foreach (TweakSet set in tweak.Set)
                {
                    string key = FullKey(set);
                    RegValue expected = ToRegValue(set.ValueType, set.Value);
                    RegValue? previous = TryReadReg(key, set.Name);

                    var (newHive, newSub) = RegDomain.Split(key);
                    bool alreadySaved = snapshots.Any(s =>
                    {
                        var (oldHive, oldSub) = RegDomain.Split($"{s.Hive}\\{s.Path}");
                        return oldHive == newHive &&
                            string.Join('\\', oldSub.Split('\\', StringSplitOptions.RemoveEmptyEntries)).Equals(
                                string.Join('\\', newSub.Split('\\', StringSplitOptions.RemoveEmptyEntries)), StringComparison.OrdinalIgnoreCase) &&
                            s.Name.Equals(set.Name, StringComparison.OrdinalIgnoreCase);
                    });
                    if (!alreadySaved)
                    {
                        snapshots.Add(new SnapshotEntry
                        {
                            Hive = set.Hive,
                            Path = set.Path,
                            Name = set.Name,
                            Existed = previous is not null,
                            PrevType = previous?.TypeName,
                            PrevValue = previous?.Plain(),
                        });
                    }

                    bool unchanged = previous is not null && SameValue(previous, expected);
                    if (!unchanged)
                    {
                        keysChanged++;
                    }

                    changes.Add(new JsonObject
                    {
                        ["tweak"] = tweak.Id,
                        ["key"] = key,
                        ["name"] = set.Name,
                        ["from"] = previous?.Plain(),
                        ["to"] = expected.Plain(),
                        ["changed"] = !unchanged,
                    });

                    if (!dryRun && !unchanged)
                    {
                        state.Applied[tweak.Id] = new AppliedRecord
                        {
                            At = WinUtil.NowLocalIso(),
                            Entries = snapshots.Select(e => e.Clone()).ToList(),
                        };
                        // Persist the previous state before attempting the registry write.
                        // A failure to save the snapshot must prevent the modification.
                        SaveState(state);
                        dirty = true;
                        RegDomain.Write(key, set.Name, expected);
                    }
                }

                if (!dryRun)
                {
                    if (!state.Applied.ContainsKey(tweak.Id))
                    {
                        state.Applied[tweak.Id] = new AppliedRecord
                        {
                            At = WinUtil.NowLocalIso(),
                            Entries = snapshots,
                        };
                        dirty = true;
                    }
                    appliedIds.Add(tweak.Id);
                }
            }
        }
        catch
        {
            if (!dryRun && dirty)
            {
                try
                {
                    SaveState(state);
                }
                catch
                {
                    // Best-effort snapshot persistence on partial failure.
                }
                WinUtil.BroadcastSettingChange(null);
            }
            throw;
        }

        if (!dryRun)
        {
            if (dirty)
            {
                SaveState(state);
            }
            var auditIds = new JsonArray();
            foreach (string id in appliedIds)
            {
                auditIds.Add(id);
            }
            Audit.Record("tweak apply", new JsonObject { ["ids"] = auditIds, ["keys"] = changes.Count });
            WinUtil.BroadcastSettingChange(null);
        }

        var appliedArr = new JsonArray();
        foreach (string id in appliedIds)
        {
            appliedArr.Add(id);
        }

        return new JsonObject
        {
            ["dry_run"] = dryRun,
            ["applied"] = appliedArr,
            ["keys_total"] = changes.Count,
            ["keys_changed"] = keysChanged,
            ["changes"] = changes,
            ["broadcast"] = !dryRun,
            ["requires_yes"] = dryRun && requiresYes,
            ["note"] = dryRun ? null : "run `winkit tweak revert <id>` to undo",
        };
    }

    public static JsonNode RevertSelected(IReadOnlyList<TweakDef> definitions, IReadOnlyList<string> ids, string? tag, bool dryRun, bool assumeYes)
    {
        using var stateLock = dryRun ? null : LockState();
        StateStore state = LoadState();
        var candidates = definitions.ToList();
        foreach (string id in ids)
            if (!candidates.Any(t => t.Id == id) && state.Applied.ContainsKey(id))
                candidates.Add(new TweakDef(id, id, "Saved snapshot of removed definition", [], "high", "", []));
        var tweaks = Select(candidates, ids, tag);
        foreach (var tweak in tweaks)
            if (state.Applied.TryGetValue(tweak.Id, out var savedRecord))
                foreach (var entry in savedRecord.Entries)
                    RegDomain.ValidateWritePath($"{entry.Hive}\\{entry.Path}");
        bool requiresYes = !assumeYes && tweaks.Any(t =>
            state.Applied.TryGetValue(t.Id, out var rec) &&
            (t.Risk.Equals("high", StringComparison.OrdinalIgnoreCase) ||
                rec.Entries.Any(e => RegistrySafety.IsProtectedKey($"{e.Hive}\\{e.Path}"))));
        // The actual revert targets are the saved entries, not current definitions.
        if (!dryRun)
        {
            foreach (var tweak in tweaks)
            {
                if (!state.Applied.TryGetValue(tweak.Id, out var record)) continue;
                if (!assumeYes && tweak.Risk.Equals("high", StringComparison.OrdinalIgnoreCase))
                    throw WinException.AccessDenied("high-risk or removed tweak; pass --yes to revert");
                foreach (var entry in record.Entries)
                    RegistrySafety.EnsureProtectedKeyAllowed($"{entry.Hive}\\{entry.Path}", assumeYes);
            }
        }
        var reverted = new List<string>();
        var skipped = new JsonArray();
        var changes = new JsonArray();
        bool dirty = false;

        foreach (TweakDef tweak in tweaks)
        {
            if (!state.Applied.TryGetValue(tweak.Id, out AppliedRecord? rec))
            {
                skipped.Add(new JsonObject { ["id"] = tweak.Id, ["reason"] = "no snapshot recorded" });
                continue;
            }

            List<SnapshotEntry> saved = rec.Entries.Select(e => e.Clone()).ToList();
            for (int idx = 0; idx < saved.Count; idx++)
            {
                SnapshotEntry snapshot = saved[idx];
                string key = $"{snapshot.Hive}\\{snapshot.Path}";
                try
                {
                    if (snapshot.Existed)
                    {
                        string typeName = snapshot.PrevType ?? "REG_SZ";
                        RegValue value = RestoreValue(typeName, snapshot.PrevValue);
                        changes.Add(new JsonObject
                        {
                            ["tweak"] = tweak.Id,
                            ["key"] = key,
                            ["name"] = snapshot.Name,
                            ["restore"] = value.Plain(),
                        });
                        if (!dryRun)
                        {
                            RegDomain.Write(key, snapshot.Name, value);
                        }
                    }
                    else
                    {
                        changes.Add(new JsonObject
                        {
                            ["tweak"] = tweak.Id,
                            ["key"] = key,
                            ["name"] = snapshot.Name,
                            ["restore"] = null,
                            ["deleted"] = true,
                        });
                        if (!dryRun)
                        {
                            try
                            {
                                RegDomain.DeleteValue(key, snapshot.Name);
                            }
                            catch (WinException ex) when (ex.Error.Kind == WinErrorKind.NotFound)
                            {
                                // Other errors must preserve the snapshot.
                            }
                        }
                    }
                }
                catch
                {
                    if (!dryRun && dirty)
                    {
                        if (state.Applied.TryGetValue(tweak.Id, out AppliedRecord? cur))
                        {
                            cur.Entries = saved.Skip(idx).ToList();
                        }
                        try
                        {
                            SaveState(state);
                        }
                        catch
                        {
                            // Best-effort persistence on partial revert.
                        }
                        WinUtil.BroadcastSettingChange(null);
                    }
                    throw;
                }

                if (!dryRun)
                {
                    dirty = true;
                }
            }

            if (!dryRun)
            {
                state.Applied.Remove(tweak.Id);
                dirty = true;
                reverted.Add(tweak.Id);
            }
        }

        if (!dryRun)
        {
            if (dirty)
            {
                SaveState(state);
            }
            var auditIds = new JsonArray();
            foreach (string id in reverted)
            {
                auditIds.Add(id);
            }
            Audit.Record("tweak revert", new JsonObject { ["ids"] = auditIds });
            WinUtil.BroadcastSettingChange(null);
        }

        var revertedArr = new JsonArray();
        foreach (string id in reverted)
        {
            revertedArr.Add(id);
        }

        return new JsonObject
        {
            ["dry_run"] = dryRun,
            ["requires_yes"] = dryRun && requiresYes,
            ["reverted"] = revertedArr,
            ["skipped"] = skipped,
            ["changes"] = changes,
        };
    }
}
