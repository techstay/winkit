using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;
internal static partial class IconsDomain
{
    internal const uint BackupVersion = 1;
    // ------------------------------------------------------------ models

    internal sealed record MonitorFingerprint(string Device, int[] Rect, uint Dpi)
    {
        public bool SameAs(MonitorFingerprint other)
            => Device == other.Device && Dpi == other.Dpi && Rect.SequenceEqual(other.Rect);

        public JsonObject ToJson() => new()
        {
            ["device"] = Device,
            ["rect"] = IntArray(Rect),
            ["dpi"] = Dpi,
        };
    }

    internal sealed record DesktopGeometry(int[] VirtualScreen, List<MonitorFingerprint> Monitors)
    {
        public JsonObject ToJson()
        {
            var mons = new JsonArray();
            foreach (MonitorFingerprint m in Monitors)
            {
                mons.Add(m.ToJson());
            }
            return new JsonObject
            {
                ["virtual_screen"] = IntArray(VirtualScreen),
                ["monitors"] = mons,
            };
        }
    }

    internal sealed record IconItem(string Id, string Name, int X, int Y)
    {
        public JsonObject ToJson() => new()
        {
            ["id"] = Id,
            ["name"] = Name,
            ["x"] = X,
            ["y"] = Y,
        };
    }

    internal sealed record LayoutBackup(
        uint Version,
        string Name,
        string Created,
        ulong CreatedUnix,
        DesktopGeometry Geometry,
        uint FolderFlags,
        int[] ListView,
        int[] Spacing,
        List<IconItem> Items)
    {
        public JsonObject ToJson()
        {
            var itemsArr = new JsonArray();
            foreach (IconItem item in Items)
            {
                itemsArr.Add(item.ToJson());
            }
            return new JsonObject
            {
                ["version"] = Version,
                ["name"] = Name,
                ["created"] = Created,
                ["created_unix"] = CreatedUnix,
                ["geometry"] = Geometry.ToJson(),
                ["folder_flags"] = FolderFlags,
                ["listview"] = IntArray(ListView),
                ["spacing"] = IntArray(Spacing),
                ["items"] = itemsArr,
            };
        }
    }

    internal sealed record IconMove(string Id, string Name, int[] From, int[] To);

    internal sealed class RestorePlan
    {
        public List<IconMove> Moves { get; } = [];
        public int Unchanged { get; set; }
        public List<string> Missing { get; } = [];
    }

    private static JsonArray IntArray(int[] values)
    {
        var arr = new JsonArray();
        foreach (int v in values)
        {
            arr.Add(v);
        }
        return arr;
    }

    // ------------------------------------------------------------ pure checks

    private static string RectText(int[] rect)
        => $"{rect[2] - rect[0]}x{rect[3] - rect[1]} @({rect[0]}, {rect[1]})";

    private static uint DpiPercent(uint dpi) => dpi == 0 ? 0u : dpi * 100u / 96u;

    internal static List<string> GeometryDifferences(DesktopGeometry saved, DesktopGeometry current)
    {
        var outList = new List<string>();
        if (!saved.VirtualScreen.SequenceEqual(current.VirtualScreen))
        {
            outList.Add($"virtual desktop {RectText(saved.VirtualScreen)} -> {RectText(current.VirtualScreen)}");
        }
        if (saved.Monitors.Count != current.Monitors.Count)
        {
            outList.Add($"monitor count {saved.Monitors.Count} -> {current.Monitors.Count}");
        }

        int shared = Math.Min(saved.Monitors.Count, current.Monitors.Count);
        for (int i = 0; i < shared; i++)
        {
            MonitorFingerprint was = saved.Monitors[i];
            MonitorFingerprint now = current.Monitors[i];
            string label = was.Device.Length == 0 ? $"monitor #{i}" : $"monitor #{i} ({was.Device})";
            if (!was.Rect.SequenceEqual(now.Rect))
            {
                outList.Add($"{label} bounds {RectText(was.Rect)} -> {RectText(now.Rect)}");
            }
            if (was.Dpi != now.Dpi)
            {
                outList.Add($"{label} scale {DpiPercent(was.Dpi)}% -> {DpiPercent(now.Dpi)}%");
            }
        }
        return outList;
    }

    internal static List<string> OutOfBounds(IReadOnlyList<IconItem> items, int[] listview, int[] spacing)
    {
        int cellX = Math.Max(spacing[0], 1);
        int cellY = Math.Max(spacing[1], 1);
        var stray = new List<string>();
        foreach (IconItem item in items)
        {
            if (item.X < -cellX || item.X > listview[0] || item.Y < -cellY || item.Y > listview[1])
            {
                stray.Add($"{item.Name} target ({item.X}, {item.Y}) lies outside icon layer {listview[0]}x{listview[1]}");
            }
        }
        return stray;
    }

    internal static RestorePlan BuildPlan(IReadOnlyList<IconItem> current, IReadOnlyList<IconItem> saved)
    {
        var exact = new Dictionary<string, int>(current.Count, StringComparer.Ordinal);
        for (int i = 0; i < current.Count; i++)
        {
            exact[current[i].Id] = i;
        }

        var plan = new RestorePlan();
        foreach (IconItem want in saved)
        {
            int foundIndex = -1;
            if (exact.TryGetValue(want.Id, out int idx))
            {
                foundIndex = idx;
            }
            else
            {
                string wantedLower = want.Id.ToLowerInvariant();
                int matchCount = 0;
                int candidateIdx = -1;
                for (int i = 0; i < current.Count; i++)
                {
                    if (current[i].Id.ToLowerInvariant() == wantedLower)
                    {
                        matchCount++;
                        candidateIdx = i;
                        if (matchCount > 1)
                        {
                            break;
                        }
                    }
                }
                if (matchCount == 1)
                {
                    foundIndex = candidateIdx;
                }
            }

            if (foundIndex < 0)
            {
                plan.Missing.Add(want.Id);
                continue;
            }

            IconItem have = current[foundIndex];
            if (have.X == want.X && have.Y == want.Y)
            {
                plan.Unchanged++;
                continue;
            }

            plan.Moves.Add(new IconMove(have.Id, have.Name, [have.X, have.Y], [want.X, want.Y]));
        }

        return plan;
    }
}
