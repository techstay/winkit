using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;

internal sealed record TweakSet(
    string Hive,
    string Path,
    string Name,
    string ValueType,
    TomlValue Value);

internal sealed record TweakDef(
    string Id,
    string Title,
    string Description,
    List<string> Tags,
    string Risk,
    string Requires,
    List<TweakSet> Set);

internal static partial class TweakEngine
{
    private static readonly (string Name, string ResourceName)[] Embedded =
    [
        ("explorer", "WinKit.Tweaks.explorer.toml"),
        ("input", "WinKit.Tweaks.input.toml"),
        ("privacy", "WinKit.Tweaks.privacy.toml"),
        ("taskbar", "WinKit.Tweaks.taskbar.toml"),
    ];

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static string FullKey(TweakSet set) => $"{set.Hive}\\{set.Path}";

    internal static RegValue ToRegValue(string ty, TomlValue value) => ty switch
    {
        "dword" => value switch
        {
            TomlInteger i when i.Value >= 0 && i.Value <= uint.MaxValue => new RegValue.Dword((uint)i.Value),
            TomlInteger i => throw WinException.InvalidInput($"dword tweak value out of range: {i.Value}"),
            TomlBoolean b => new RegValue.Dword(b.Value ? 1u : 0u),
            _ => throw WinException.InvalidInput($"dword tweak value must be an integer or boolean, got {value}"),
        },
        "qword" => value switch
        {
            TomlInteger i when i.Value >= 0 => new RegValue.Qword((ulong)i.Value),
            TomlInteger i => throw WinException.InvalidInput($"qword tweak value out of range: {i.Value}"),
            _ => throw WinException.InvalidInput($"qword tweak value must be an integer, got {value}"),
        },
        "sz" => new RegValue.Sz(ScalarString(value)),
        "expand" => new RegValue.Expand(ScalarString(value)),
        "multi" => value switch
        {
            TomlArray arr => ParseMultiArray(arr),
            _ => throw WinException.InvalidInput($"multi tweak value must be an array, got {value}"),
        },
        _ => throw WinException.InvalidInput($"unknown tweak value type `{ty}`"),
    };

    private static RegValue.Multi ParseMultiArray(TomlArray arr)
    {
        var items = new List<string>(arr.Items.Count);
        foreach (TomlValue item in arr.Items)
        {
            if (item is not TomlString s)
            {
                throw WinException.InvalidInput($"multi tweak array elements must be strings, got {item}");
            }
            items.Add(s.Value);
        }
        return new RegValue.Multi(items);
    }

    private static string ScalarString(TomlValue value) => value switch
    {
        TomlString s => s.Value,
        TomlInteger i => i.Value.ToString(CultureInfo.InvariantCulture),
        TomlBoolean b => b.Value ? "true" : "false",
        _ => throw WinException.InvalidInput($"expected a scalar tweak value, got {value}"),
    };

    internal static bool SameValue(RegValue current, RegValue expected)
        => current.TypeName == expected.TypeName && JsonNode.DeepEquals(current.Plain(), expected.Plain());

    private static List<TweakDef> ParseTweakFile(string source, string origin)
    {
        TomlTable doc;
        try
        {
            doc = TomlParser.Parse(source);
        }
        catch (WinException ex)
        {
            throw WinException.Io($"{origin}: {ex.Error.Message}");
        }

        if (!doc.Entries.TryGetValue("tweak", out TomlValue? rawTweaks))
        {
            return [];
        }
        if (rawTweaks is not TomlArray tweakArr)
        {
            throw WinException.Io($"{origin}: expected `[[tweak]]` array of tables");
        }

        var list = new List<TweakDef>(tweakArr.Items.Count);
        foreach (TomlValue item in tweakArr.Items)
        {
            if (item is not TomlTable tbl)
            {
                throw WinException.Io($"{origin}: `tweak` entry must be a table");
            }
            string id = RequireString(tbl, "id", origin);
            string title = RequireString(tbl, "title", origin);
            string description = OptionalString(tbl, "description", string.Empty, origin);
            string risk = OptionalString(tbl, "risk", "low", origin).ToLowerInvariant();
            if (risk is not ("low" or "medium" or "high"))
                throw WinException.InvalidInput($"{origin}: tweak risk must be low, medium or high");
            string requires = OptionalString(tbl, "requires", string.Empty, origin);
            List<string> tags = OptionalStringArray(tbl, "tags", origin);
            List<TweakSet> sets = ParseSets(tbl, origin);

            list.Add(new TweakDef(id, title, description, tags, risk, requires, sets));
        }
        return list;
    }

    private static string RequireString(TomlTable tbl, string key, string origin)
    {
        if (!tbl.Entries.TryGetValue(key, out TomlValue? v) || v is not TomlString s)
        {
            throw WinException.Io($"{origin}: missing or non-string field `{key}`");
        }
        return s.Value;
    }

    private static string OptionalString(TomlTable tbl, string key, string fallback, string origin)
    {
        if (!tbl.Entries.TryGetValue(key, out TomlValue? v))
        {
            return fallback;
        }
        if (v is not TomlString s)
        {
            throw WinException.Io($"{origin}: field `{key}` must be a string");
        }
        return s.Value;
    }

    private static List<string> OptionalStringArray(TomlTable tbl, string key, string origin)
    {
        if (!tbl.Entries.TryGetValue(key, out TomlValue? v))
        {
            return [];
        }
        if (v is not TomlArray arr)
        {
            throw WinException.Io($"{origin}: field `{key}` must be an array");
        }
        var outList = new List<string>(arr.Items.Count);
        foreach (TomlValue item in arr.Items)
        {
            if (item is not TomlString s)
            {
                throw WinException.Io($"{origin}: `{key}` elements must be strings");
            }
            outList.Add(s.Value);
        }
        return outList;
    }

    private static List<TweakSet> ParseSets(TomlTable tbl, string origin)
    {
        if (!tbl.Entries.TryGetValue("set", out TomlValue? rawSets))
        {
            return [];
        }
        if (rawSets is not TomlArray arr)
        {
            throw WinException.Io($"{origin}: `set` must be an array of tables");
        }

        var sets = new List<TweakSet>(arr.Items.Count);
        foreach (TomlValue item in arr.Items)
        {
            if (item is not TomlTable st)
            {
                throw WinException.Io($"{origin}: `set` entry must be a table");
            }
            string hive = RequireString(st, "hive", origin);
            string path = RequireString(st, "path", origin);
            string name = RequireString(st, "name", origin);
            string valueType = OptionalString(st, "type", "dword", origin);
            if (!st.Entries.TryGetValue("value", out TomlValue? val))
            {
                throw WinException.Io($"{origin}: missing `value` in `[[tweak.set]]`");
            }
            sets.Add(new TweakSet(hive, path, name, valueType, val));
        }
        return sets;
    }

    private static string ReadEmbeddedResource(string resourceName)
    {
        Assembly asm = typeof(TweakEngine).Assembly;
        using Stream? stream = asm.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            throw WinException.Io($"missing embedded resource `{resourceName}`");
        }
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    public static List<TweakDef> Load(string? extraDir)
    {
        // SortedDictionary matches Rust's BTreeMap ordering by id.
        var byId = new SortedDictionary<string, TweakDef>(StringComparer.Ordinal);

        foreach (var (name, resource) in Embedded)
        {
            string source = ReadEmbeddedResource(resource);
            foreach (TweakDef t in ParseTweakFile(source, $"embedded tweaks/{name}.toml"))
            {
                byId[t.Id] = t;
            }
        }

        if (extraDir is not null)
        {
            if (!Directory.Exists(extraDir))
            {
                throw WinException.NotFound($"tweaks directory {extraDir}");
            }

            string[] files;
            try
            {
                files = Directory.GetFiles(extraDir, "*.toml");
            }
            catch (Exception ex)
            {
                throw WinException.Io(ex.Message);
            }
            Array.Sort(files, StringComparer.Ordinal);

            foreach (string file in files)
            {
                string text;
                try
                {
                    text = File.ReadAllText(file, Encoding.UTF8);
                }
                catch (Exception ex)
                {
                    throw WinException.Io(ex.Message);
                }
                foreach (TweakDef t in ParseTweakFile(text, file))
                {
                    if (!byId.TryAdd(t.Id, t))
                        throw WinException.InvalidInput($"duplicate tweak id: {t.Id}");
                }
            }
        }

        return [.. byId.Values];
    }

    public static List<TweakDef> Select(IReadOnlyList<TweakDef> all, IReadOnlyList<string> ids, string? tag)
    {
        if (ids.Count == 0 && tag is null)
        {
            throw WinException.InvalidInput("give at least one tweak id, or use --tag");
        }

        var picked = new List<TweakDef>();
        foreach (string id in ids)
        {
            TweakDef? found = all.FirstOrDefault(t => t.Id == id);
            if (found is null)
            {
                throw WinException.NotFound($"tweak `{id}`");
            }
            if (!picked.Any(p => p.Id == found.Id))
            {
                picked.Add(found);
            }
        }

        if (tag is not null)
        {
            foreach (TweakDef t in all)
            {
                if (t.Tags.Contains(tag, StringComparer.Ordinal) && !picked.Any(p => p.Id == t.Id))
                {
                    picked.Add(t);
                }
            }
        }

        if (picked.Count == 0)
        {
            throw WinException.NotFound($"no tweaks tagged `{tag ?? string.Empty}`");
        }

        return picked;
    }

    public static int EmbeddedCount()
    {
        int total = 0;
        foreach (var (name, resource) in Embedded)
        {
            try
            {
                string src = ReadEmbeddedResource(resource);
                total += ParseTweakFile(src, name).Count;
            }
            catch
            {
                // Keep doctor resilient even if a resource fails.
            }
        }
        return total;
    }
}
