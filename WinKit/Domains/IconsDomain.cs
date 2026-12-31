using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;

/// <summary>
/// Desktop icon layout via documented Explorer Shell COM (IShellWindows -> IShellBrowser ->
/// IShellView -> IFolderView / IFolderView2). Performs zero process injection and verifies
/// physical-pixel desktop geometry before moving any icon.
/// </summary>
internal static partial class IconsDomain
{
    // ------------------------------------------------------------ commands

    public static JsonNode List() => ComHelper.RunOnSta<JsonNode>(() =>
    {
        using DesktopSession session = DesktopSession.Open();
        var items = new JsonArray();
        foreach (LiveEntry e in session.Entries)
        {
            items.Add(e.Item.ToJson());
        }
        return new JsonObject
        {
            ["count"] = session.Entries.Count,
            ["state"] = session.StateJson(),
            ["items"] = items,
        };
    });

    public static JsonNode Saved()
    {
        string dir = BackupDir();
        if (!Directory.Exists(dir))
        {
            return new JsonObject
            {
                ["count"] = 0,
                ["backups"] = new JsonArray(),
            };
        }

        string[] files;
        try
        {
            files = Directory.GetFiles(dir, "*.json");
        }
        catch (Exception ex)
        {
            throw WinException.Io(ex.Message);
        }

        var rows = new List<(string Name, JsonObject Obj)>();
        foreach (string path in files)
        {
            try
            {
                LayoutBackup backup = ReadBackup(path);
                rows.Add((backup.Name, new JsonObject
                {
                    ["name"] = backup.Name,
                    ["path"] = path,
                    ["readable"] = true,
                    ["created"] = backup.Created,
                    ["created_unix"] = backup.CreatedUnix,
                    ["items"] = backup.Items.Count,
                    ["geometry"] = backup.Geometry.ToJson(),
                }));
            }
            catch
            {
                string stem = Path.GetFileNameWithoutExtension(path);
                rows.Add((stem, new JsonObject
                {
                    ["name"] = stem,
                    ["path"] = path,
                    ["readable"] = false,
                }));
            }
        }

        rows.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.Ordinal));
        var arr = new JsonArray();
        foreach (var (_, obj) in rows)
        {
            arr.Add(obj);
        }

        return new JsonObject
        {
            ["count"] = arr.Count,
            ["backups"] = arr,
        };
    }

    public static JsonNode Save(string rawName, bool dryRun, bool overwriteAuthorized = false)
    {
        string name = ValidatedName(rawName);
        string path = BackupPath(name);
        bool overwrites = File.Exists(path);
        if (!dryRun && overwrites && !overwriteAuthorized)
            throw WinException.InvalidInput("refusing to overwrite an existing icon backup without --yes");

        return ComHelper.RunOnSta<JsonNode>(() =>
        {
            using DesktopSession session = DesktopSession.Open();
            session.EnsureIconsVisible();
            session.EnsureNotEmpty();

            var backup = new LayoutBackup(
                BackupVersion,
                name,
                WinUtil.NowLocalIso(),
                WinUtil.UnixNow(),
                session.Geometry,
                session.Flags,
                session.ListViewSize,
                session.Spacing,
                session.Entries.Select(e => e.Item).ToList());

            if (dryRun)
            {
                return new JsonObject
                {
                    ["name"] = name,
                    ["path"] = path,
                    ["items"] = backup.Items.Count,
                    ["geometry"] = backup.Geometry.ToJson(),
                    ["overwrites"] = overwrites,
                    ["dry_run"] = true,
                };
            }

            WriteBackup(path, backup, overwriteAuthorized);
            return new JsonObject
            {
                ["name"] = name,
                ["path"] = path,
                ["items"] = backup.Items.Count,
                ["created"] = backup.Created,
                ["geometry"] = backup.Geometry.ToJson(),
                ["saved"] = true,
            };
        });
    }

    public static JsonNode Restore(string rawName, bool dryRun)
    {
        string name = ValidatedName(rawName);
        string path = BackupPath(name);
        LayoutBackup backup = ReadBackup(path);

        return ComHelper.RunOnSta<JsonNode>(() =>
        {
            using DesktopSession session = DesktopSession.Open();
            RestorePlan plan = CheckAndPlan(session, backup, name);
            JsonObject body = PlanBody(name, path, backup, plan);

            if (dryRun)
            {
                body["dry_run"] = true;
                return body;
            }
            if (plan.Moves.Count == 0)
            {
                body["restored"] = 0;
                body["verified"] = true;
                return body;
            }

            string safetyName = WriteSafetySnapshot(session);
            int restored = ApplyMoves(session, plan, safetyName);

            body["restored"] = restored;
            body["verified"] = true;
            body["safety_snapshot"] = safetyName;
            body["safety_path"] = BackupPath(safetyName);
            return body;
        });
    }

    private static RestorePlan CheckAndPlan(DesktopSession session, LayoutBackup backup, string name)
    {
        session.EnsureIconsVisible();

        List<string> differences = GeometryDifferences(backup.Geometry, session.Geometry);
        if (differences.Count > 0)
        {
            throw WinException.Unsupported(
                $"display configuration does not match backup `{name}`; aborted: {string.Join("; ", differences)}");
        }

        List<string> stray = OutOfBounds(backup.Items, session.ListViewSize, session.Spacing);
        if (stray.Count > 0)
        {
            throw WinException.InvalidInput(
                $"backup `{name}` contains coordinates outside the current desktop; aborted: {string.Join("; ", stray)}");
        }

        List<IconItem> current = session.Entries.Select(e => e.Item).ToList();
        RestorePlan planned = BuildPlan(current, backup.Items);
        if (planned.Moves.Count == 0 && planned.Unchanged == 0)
        {
            throw WinException.NotFound($"none of the icons in backup `{name}` exist on the current desktop");
        }
        return planned;
    }

    private static JsonObject PlanBody(string name, string path, LayoutBackup backup, RestorePlan plan)
    {
        var missingArr = new JsonArray();
        foreach (string m in plan.Missing)
        {
            missingArr.Add(m);
        }

        var changesArr = new JsonArray();
        foreach (IconMove mv in plan.Moves)
        {
            changesArr.Add(new JsonObject
            {
                ["id"] = mv.Id,
                ["name"] = mv.Name,
                ["from"] = IntArray(mv.From),
                ["to"] = IntArray(mv.To),
            });
        }

        return new JsonObject
        {
            ["name"] = name,
            ["path"] = path,
            ["backup_created"] = backup.Created,
            ["total"] = backup.Items.Count,
            ["to_move"] = plan.Moves.Count,
            ["unchanged"] = plan.Unchanged,
            ["missing"] = missingArr,
            ["changes"] = changesArr,
        };
    }

    private static string WriteSafetySnapshot(DesktopSession session)
    {
        string name = $"auto-prerestore-{WinUtil.UnixNow()}-{Environment.ProcessId}";
        string path = BackupPath(name);
        var backup = new LayoutBackup(
            BackupVersion,
            name,
            WinUtil.NowLocalIso(),
            WinUtil.UnixNow(),
            session.Geometry,
            session.Flags,
            session.ListViewSize,
            session.Spacing,
            session.Entries.Select(e => e.Item).ToList());
        WriteBackup(path, backup);
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            PruneSafetySnapshots(dir);
        }
        return name;
    }

    private static int ApplyMoves(DesktopSession session, RestorePlan plan, string safetyName)
    {
        uint original = session.Flags & ArrangeMask;
        int hr = session.View2.SetCurrentFolderFlags(ArrangeMask, 0);
        if (hr < 0)
        {
            throw new WinException(WinUtil.Win32FromHResult("IFolderView2::SetCurrentFolderFlags(clear)", hr));
        }

        if ((ReadFlags(session.View2) & ArrangeMask) != 0)
        {
            _ = session.View2.SetCurrentFolderFlags(ArrangeMask, original);
            throw WinException.Unsupported(
                "failed to temporarily disable auto-arrange / snap-to-grid; desktop left unchanged");
        }

        Exception? moveError = null;
        try
        {
            var targets = plan.Moves.Select(m => (m.Id, m.To)).ToList();
            session.MoveTo(targets);
        }
        catch (Exception ex)
        {
            moveError = ex;
        }

        int restoreHr = session.View2.SetCurrentFolderFlags(ArrangeMask, original);
        if (moveError is not null)
        {
            throw moveError;
        }
        if (restoreHr < 0)
        {
            throw new WinException(WinUtil.Win32FromHResult("IFolderView2::SetCurrentFolderFlags(restore)", restoreHr));
        }

        Dictionary<string, int[]> landed = session.ReadPositions();
        var unverified = new List<string>();
        foreach (IconMove m in plan.Moves)
        {
            if (!landed.TryGetValue(m.Id, out int[]? pos) || pos[0] != m.To[0] || pos[1] != m.To[1])
            {
                unverified.Add(m.Name);
            }
        }
        if (unverified.Count > 0)
        {
            throw WinException.Unsupported(
                $"{unverified.Count} icon(s) did not land at their target positions: {string.Join(", ", unverified)}; " +
                $"run `winkit icons restore {safetyName}` to revert");
        }

        uint flagsNow = ReadFlags(session.View2) & ArrangeMask;
        if (flagsNow != original)
        {
            throw WinException.Unsupported(
                $"icon positions restored, but view flags could not be restored (0x{flagsNow:x} != 0x{original:x})");
        }

        return plan.Moves.Count;
    }

    public static JsonNode Remove(string rawName, bool dryRun)
    {
        string name = ValidatedName(rawName);
        string path = BackupPath(name);
        if (!File.Exists(path))
        {
            throw WinException.NotFound($"backup `{name}`");
        }
        if (dryRun)
        {
            return new JsonObject
            {
                ["name"] = name,
                ["path"] = path,
                ["deleted"] = false,
                ["dry_run"] = true,
            };
        }
        try
        {
            File.Delete(path);
        }
        catch (Exception ex)
        {
            throw WinException.Io(ex.Message);
        }
        return new JsonObject
        {
            ["name"] = name,
            ["path"] = path,
            ["deleted"] = true,
        };
    }
}
