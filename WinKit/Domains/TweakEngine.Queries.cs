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
    public static JsonNode List(IReadOnlyList<TweakDef> all, string? tag, string? risk, bool idsOnly)
    {
        var filtered = all
            .Where(t => tag is null || t.Tags.Contains(tag, StringComparer.Ordinal))
            .Where(t => risk is null || t.Risk == risk)
            .ToList();

        if (idsOnly)
        {
            var ids = new JsonArray();
            foreach (TweakDef t in filtered)
            {
                ids.Add(t.Id);
            }
            return ids;
        }

        var arr = new JsonArray();
        foreach (TweakDef t in filtered)
        {
            var tagsArr = new JsonArray();
            foreach (string tg in t.Tags)
            {
                tagsArr.Add(tg);
            }
            arr.Add(new JsonObject
            {
                ["id"] = t.Id,
                ["title"] = t.Title,
                ["tags"] = tagsArr,
                ["risk"] = t.Risk,
                ["keys"] = t.Set.Count,
            });
        }

        return new JsonObject
        {
            ["count"] = filtered.Count,
            ["tweaks"] = arr,
        };
    }

    public static JsonNode Show(TweakDef tweak)
    {
        var tagsArr = new JsonArray();
        foreach (string tg in tweak.Tags)
        {
            tagsArr.Add(tg);
        }

        var setsArr = new JsonArray();
        foreach (TweakSet s in tweak.Set)
        {
            JsonNode? preview = null;
            try
            {
                preview = ToRegValue(s.ValueType, s.Value).Plain();
            }
            catch
            {
                // Leave null on unconvertible value, matching Rust.
            }
            setsArr.Add(new JsonObject
            {
                ["key"] = FullKey(s),
                ["name"] = s.Name,
                ["type"] = s.ValueType,
                ["value"] = preview,
            });
        }

        return new JsonObject
        {
            ["id"] = tweak.Id,
            ["title"] = tweak.Title,
            ["description"] = tweak.Description,
            ["tags"] = tagsArr,
            ["risk"] = tweak.Risk,
            ["requires"] = tweak.Requires,
            ["set"] = setsArr,
        };
    }

    public static JsonNode Status(TweakDef tweak)
    {
        var entries = new JsonArray();
        int matching = 0;

        foreach (TweakSet set in tweak.Set)
        {
            string key = FullKey(set);
            RegValue expected = ToRegValue(set.ValueType, set.Value);
            RegValue? current = TryReadReg(key, set.Name);
            bool isMatch = current is not null && SameValue(current, expected);
            if (isMatch)
            {
                matching++;
            }

            entries.Add(new JsonObject
            {
                ["key"] = key,
                ["name"] = set.Name,
                ["type"] = expected.TypeName,
                ["current_type"] = current?.TypeName,
                ["expected"] = expected.Plain(),
                ["current"] = current?.Plain(),
                ["matches"] = isMatch,
            });
        }

        string state = matching == tweak.Set.Count && matching > 0
            ? "applied"
            : matching == 0
                ? "not-applied"
                : "partial";

        return new JsonObject
        {
            ["id"] = tweak.Id,
            ["state"] = state,
            ["matching"] = matching,
            ["total"] = tweak.Set.Count,
            ["entries"] = entries,
        };
    }

    private static RegValue? TryReadReg(string key, string name)
    {
        try
        {
            return RegDomain.Read(key, name);
        }
        catch (WinException ex) when (ex.Error.Kind == WinErrorKind.NotFound)
        {
            return null;
        }
    }
}
