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
    // ---------------------------------------------------------------- snapshot

    private sealed class SnapshotEntry
    {
        public string Hive { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public bool Existed { get; set; }
        public string? PrevType { get; set; }
        public JsonNode? PrevValue { get; set; }

        public SnapshotEntry Clone() => new()
        {
            Hive = Hive,
            Path = Path,
            Name = Name,
            Existed = Existed,
            PrevType = PrevType,
            PrevValue = PrevValue?.DeepClone(),
        };
    }

    private sealed class AppliedRecord
    {
        public string At { get; set; } = string.Empty;
        public List<SnapshotEntry> Entries { get; set; } = [];
    }

    private sealed class StateStore
    {
        public SortedDictionary<string, AppliedRecord> Applied { get; } = new(StringComparer.Ordinal);
    }

    private static string StatePath(bool create = false)
    {
        string? dir = create ? Audit.EnsureStateDir() : Audit.StateDir();
        if (dir is null)
        {
            throw WinException.Io("LOCALAPPDATA is not set");
        }
        return Path.Combine(dir, "state.json");
    }

    private static StateStore LoadState()
    {
        var store = new StateStore();
        string path = StatePath();
        try
        {
            string text = File.ReadAllText(path, Encoding.UTF8);
            if (JsonNode.Parse(text) is not JsonObject root ||
                root["applied"] is not JsonObject appliedObj)
            {
                throw WinException.Io("invalid tweak snapshot structure; refusing to overwrite it");
            }

            foreach (var (id, recNode) in appliedObj)
            {
                if (recNode is not JsonObject recObj || recObj["entries"] is not JsonArray)
                    throw WinException.Io("invalid tweak snapshot record");
                var rec = new AppliedRecord
                {
                    At = recObj["at"]?.GetValue<string>() ?? string.Empty,
                };
                if (recObj["entries"] is JsonArray entriesArr)
                {
                    foreach (JsonNode? eNode in entriesArr)
                    {
                        if (eNode is not JsonObject eObj || eObj["hive"] is null ||
                            eObj["path"] is null || eObj["name"] is null || eObj["existed"] is null)
                            throw WinException.Io("invalid tweak snapshot entry");
                        rec.Entries.Add(new SnapshotEntry
                        {
                            Hive = eObj["hive"]?.GetValue<string>() ?? string.Empty,
                            Path = eObj["path"]?.GetValue<string>() ?? string.Empty,
                            Name = eObj["name"]?.GetValue<string>() ?? string.Empty,
                            Existed = eObj["existed"]?.GetValue<bool>() ?? false,
                            PrevType = eObj["prev_type"]?.GetValue<string>(),
                            PrevValue = eObj["prev_value"]?.DeepClone(),
                        });
                    }
                }
                store.Applied[id] = rec;
            }
        }
        catch (FileNotFoundException) { return store; }
        catch (DirectoryNotFoundException) { return store; }
        catch (WinException) { throw; }
        catch
        {
            throw WinException.Io("could not read tweak snapshot; refusing to overwrite it");
        }

        return store;
    }

    private static void SaveState(StateStore state)
    {
        string path = StatePath(create: true);
        var appliedObj = new JsonObject();
        foreach (var (id, rec) in state.Applied)
        {
            var entriesArr = new JsonArray();
            foreach (SnapshotEntry e in rec.Entries)
            {
                var entryObj = new JsonObject
                {
                    ["hive"] = e.Hive,
                    ["path"] = e.Path,
                    ["name"] = e.Name,
                    ["existed"] = e.Existed,
                };
                if (e.PrevType is not null)
                {
                    entryObj["prev_type"] = e.PrevType;
                }
                if (e.PrevValue is not null)
                {
                    entryObj["prev_value"] = e.PrevValue.DeepClone();
                }
                entriesArr.Add(entryObj);
            }
            appliedObj[id] = new JsonObject
            {
                ["at"] = rec.At,
                ["entries"] = entriesArr,
            };
        }

        var root = new JsonObject { ["applied"] = appliedObj };
        string json = root.ToJsonString(PrettyJson);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] bytes = Encoding.UTF8.GetBytes(json);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex)
        {
            throw WinException.Io(ex.Message);
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private static FileStream LockState()
    {
        string path = StatePath(create: true);
        try { return new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw WinException.Io("tweak state is locked or not writable"); }
        catch (UnauthorizedAccessException) { throw WinException.AccessDenied("tweak state is not writable"); }
    }

    internal static RegValue RestoreValue(string typeName, JsonNode? value)
    {
        if (value is null)
        {
            return new RegValue.Sz(string.Empty);
        }

        return typeName switch
        {
            "REG_SZ" => new RegValue.Sz(value is JsonValue v1 && v1.TryGetValue(out string? s1) ? s1 : string.Empty),
            "REG_EXPAND_SZ" => new RegValue.Expand(value is JsonValue v2 && v2.TryGetValue(out string? s2) ? s2 : string.Empty),
            "REG_DWORD" => RestoreDword(value),
            "REG_QWORD" => RestoreQword(value),
            "REG_MULTI_SZ" => RestoreMulti(value),
            "REG_BINARY" => RestoreBinary(value),
            _ => throw WinException.Unsupported($"cannot restore value type `{typeName}`"),
        };
    }

    private static bool TryExtractUInt64(JsonNode value, out ulong result)
    {
        if (value is JsonValue jv)
        {
            if (jv.TryGetValue(out ulong u64)) { result = u64; return true; }
            if (jv.TryGetValue(out uint u32)) { result = u32; return true; }
            if (jv.TryGetValue(out long i64) && i64 >= 0) { result = (ulong)i64; return true; }
            if (jv.TryGetValue(out int i32) && i32 >= 0) { result = (ulong)i32; return true; }
            if (jv.TryGetValue(out JsonElement el) && el.ValueKind == JsonValueKind.Number && el.TryGetUInt64(out ulong parsed))
            {
                result = parsed;
                return true;
            }
        }
        result = 0;
        return false;
    }

    private static RegValue.Dword RestoreDword(JsonNode value)
    {
        if (TryExtractUInt64(value, out ulong raw))
        {
            if (raw > uint.MaxValue)
            {
                throw WinException.InvalidInput($"REG_DWORD snapshot value out of range: {raw}");
            }
            return new RegValue.Dword((uint)raw);
        }
        throw WinException.InvalidInput($"corrupt REG_DWORD snapshot value: {value.ToJsonString()}");
    }

    private static RegValue.Qword RestoreQword(JsonNode value)
    {
        if (TryExtractUInt64(value, out ulong raw))
        {
            return new RegValue.Qword(raw);
        }
        throw WinException.InvalidInput($"corrupt REG_QWORD snapshot value: {value.ToJsonString()}");
    }

    private static RegValue.Multi RestoreMulti(JsonNode value)
    {
        if (value is not JsonArray arr)
        {
            throw WinException.InvalidInput($"corrupt REG_MULTI_SZ snapshot value: {value.ToJsonString()}");
        }
        var items = new List<string>(arr.Count);
        foreach (JsonNode? item in arr)
        {
            if (item is not JsonValue jv || !jv.TryGetValue(out string? s))
            {
                throw WinException.InvalidInput($"corrupt REG_MULTI_SZ snapshot element: {item?.ToJsonString() ?? "null"}");
            }
            items.Add(s);
        }
        return new RegValue.Multi(items);
    }

    private static RegValue RestoreBinary(JsonNode value)
    {
        if (value is not JsonValue jv || !jv.TryGetValue(out string? hex))
        {
            throw WinException.InvalidInput($"corrupt REG_BINARY snapshot value: {value.ToJsonString()}");
        }
        return RegDomain.ParseValue("binary", hex);
    }
}
