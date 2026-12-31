using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Output;

internal readonly record struct Meta(long DurationMs, bool Elevated, bool DryRun, bool Quiet);

internal static class OutputRenderer
{
    private static readonly JsonSerializerOptions CompactJson = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static bool StdoutIsTty() => !Console.IsOutputRedirected;

    public static bool StderrIsTty() => !Console.IsErrorRedirected;

    private static string Colorize(string s, string code, bool enabled)
        => enabled ? $"\x1b[{code}m{s}\x1b[0m" : s;

    public static void EmitOk(
        string command,
        JsonNode? data,
        Meta meta,
        bool json,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        bool? stdoutTtyOverride = null)
    {
        TextWriter outWriter = stdout ?? Console.Out;
        TextWriter errWriter = stderr ?? Console.Error;

        if (json)
        {
            var body = new JsonObject
            {
                ["ok"] = true,
                ["command"] = command,
                ["data"] = data?.DeepClone(),
                ["meta"] = new JsonObject
                {
                    ["duration_ms"] = meta.DurationMs,
                    ["elevated"] = meta.Elevated,
                    ["dry_run"] = meta.DryRun,
                },
            };
            outWriter.WriteLine(body.ToJsonString(CompactJson));
            outWriter.Flush();
            return;
        }

        bool tty = stdoutTtyOverride ?? StdoutIsTty();
        if (meta.DryRun && !meta.Quiet)
        {
            errWriter.WriteLine(Colorize("dry run: no changes were written", "33", tty));
            errWriter.Flush();
        }
        PrintHuman(data, tty, outWriter);
        outWriter.Flush();
    }

    public static void EmitErr(
        string command,
        WinError err,
        Meta meta,
        bool json,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        bool? stderrTtyOverride = null)
    {
        TextWriter outWriter = stdout ?? Console.Out;
        TextWriter errWriter = stderr ?? Console.Error;

        if (json)
        {
            var body = new JsonObject
            {
                ["ok"] = false,
                ["command"] = command,
                ["error"] = err.ToBodyJson(),
                ["meta"] = new JsonObject
                {
                    ["duration_ms"] = meta.DurationMs,
                    ["elevated"] = meta.Elevated,
                    ["dry_run"] = meta.DryRun,
                },
            };
            outWriter.WriteLine(body.ToJsonString(CompactJson));
            outWriter.Flush();
            return;
        }

        bool tty = stderrTtyOverride ?? StderrIsTty();
        errWriter.WriteLine($"{Colorize("error:", "31;1", tty)} {err.Message}");
        errWriter.WriteLine($"{Colorize("code: ", "2", tty)} {err.Code}");
        if (err.Hint is not null)
        {
            errWriter.WriteLine($"{Colorize("hint: ", "2", tty)} {err.Hint}");
        }
        errWriter.Flush();
    }

    private static bool IsScalar(JsonNode? node) => node is null or JsonValue;

    internal static string ScalarText(JsonNode? node)
    {
        if (node is null)
        {
            return "-";
        }
        if (node is JsonValue val)
        {
            if (val.TryGetValue(out bool b))
            {
                return b ? "true" : "false";
            }
            if (val.TryGetValue(out string? s))
            {
                return s;
            }
            return val.ToJsonString(CompactJson);
        }
        if (node is JsonObject obj)
        {
            return string.Join(" ", obj.Select(kv => $"{kv.Key}={ScalarText(kv.Value)}"));
        }
        if (node is JsonArray arr)
        {
            return string.Join(", ", arr.Select(ScalarText));
        }
        return node.ToJsonString(CompactJson);
    }

    internal static void PrintHuman(JsonNode? value, bool tty, TextWriter output)
    {
        switch (value)
        {
            case null:
                output.WriteLine(Colorize("ok", "2", tty));
                break;
            case JsonArray arr when arr.Count == 0:
                output.WriteLine(Colorize("(nothing to show)", "2", tty));
                break;
            case JsonArray arr when arr.All(i => i is JsonObject):
                PrintTable(arr, 0, tty, output);
                break;
            case JsonArray arr:
                foreach (JsonNode? item in arr)
                {
                    output.WriteLine(ScalarText(item));
                }
                break;
            case JsonObject map when map.All(kv => IsScalar(kv.Value)):
                PrintPairs(map, 0, tty, output);
                break;
            case JsonObject map:
                PrintNested(map, 0, tty, output);
                break;
            default:
                output.WriteLine(ScalarText(value));
                break;
        }
    }

    private static void PrintPairs(JsonObject map, int indent, bool tty, TextWriter output)
    {
        int width = map.Count == 0 ? 0 : map.Max(kv => WinUtil.RuneCount(kv.Key));
        string pad = new(' ', indent);
        foreach (var (k, v) in map)
        {
            string paddedKey = k.PadRight(width);
            output.WriteLine($"{pad}{Colorize(paddedKey, "2", tty)}  {ScalarText(v)}");
        }
    }

    private static void PrintNested(JsonObject map, int indent, bool tty, TextWriter output)
    {
        string pad = new(' ', indent);
        foreach (var (k, v) in map)
        {
            if (v is JsonObject inner && inner.All(kv => IsScalar(kv.Value)))
            {
                output.WriteLine($"{pad}{Colorize(k, "1", tty)}");
                PrintPairs(inner, indent + 2, tty, output);
            }
            else if (v is JsonArray items && items.Count > 0 && items.All(i => i is JsonObject))
            {
                output.WriteLine($"{pad}{Colorize(k, "1", tty)}");
                PrintTable(items, indent + 2, tty, output);
            }
            else if (v is JsonArray empty && empty.Count == 0)
            {
                output.WriteLine($"{pad}{Colorize($"{k}:", "2", tty)}  {Colorize("(none)", "2", tty)}");
            }
            else
            {
                string rendered = v is JsonArray a
                    ? string.Join(", ", a.Select(ScalarText))
                    : ScalarText(v);
                output.WriteLine($"{pad}{Colorize($"{k}:", "2", tty)}  {rendered}");
            }
        }
    }

    private static bool IsWideRune(Rune r)
    {
        int u = r.Value;
        return u is (>= 0x1100 and <= 0x115F)
            or (>= 0x2E80 and <= 0x303E)
            or (>= 0x3040 and <= 0xA4CF)
            or (>= 0xAC00 and <= 0xD7A3)
            or (>= 0xF900 and <= 0xFAFF)
            or (>= 0xFE10 and <= 0xFE19)
            or (>= 0xFE30 and <= 0xFE6F)
            or (>= 0xFF01 and <= 0xFF60)
            or (>= 0xFFE0 and <= 0xFFE6)
            or (>= 0x20000 and <= 0x2FFFD)
            or (>= 0x30000 and <= 0x3FFFD);
    }

    internal static int DisplayWidth(string s)
    {
        int total = 0;
        foreach (Rune r in s.EnumerateRunes())
        {
            total += IsWideRune(r) ? 2 : 1;
        }
        return total;
    }

    internal static string PadDisplay(string s, int target)
    {
        int width = DisplayWidth(s);
        return width >= target ? s : s + new string(' ', target - width);
    }

    private static void PrintTable(JsonArray rows, int indent, bool tty, TextWriter output)
    {
        if (rows.Count == 0)
        {
            return;
        }

        string pad = new(' ', indent);
        var cols = new List<string>();
        foreach (JsonNode? row in rows)
        {
            if (row is JsonObject map)
            {
                foreach (var (key, _) in map)
                {
                    if (!cols.Contains(key, StringComparer.Ordinal))
                    {
                        cols.Add(key);
                    }
                }
            }
        }

        static string Cell(JsonNode? row, string col)
            => row is JsonObject obj && obj.TryGetPropertyValue(col, out JsonNode? val)
                ? ScalarText(val)
                : string.Empty;

        int[] widths = cols.Select(DisplayWidth).ToArray();
        for (int i = 0; i < cols.Count; i++)
        {
            foreach (JsonNode? row in rows)
            {
                widths[i] = Math.Max(widths[i], DisplayWidth(Cell(row, cols[i])));
            }
        }

        int total = widths.Sum() + 2 * Math.Max(0, cols.Count - 1);
        if (total > 130 || cols.Count > 8)
        {
            foreach (JsonNode? row in rows)
            {
                if (row is JsonObject map)
                {
                    PrintPairs(map, indent, tty, output);
                    output.WriteLine();
                }
            }
            return;
        }

        string header = string.Join("  ", cols.Select((c, i) => PadDisplay(c, widths[i]))).TrimEnd();
        output.WriteLine($"{pad}{Colorize(header, "1", tty)}");

        foreach (JsonNode? row in rows)
        {
            string line = string.Join("  ", cols.Select((c, i) => PadDisplay(Cell(row, c), widths[i]))).TrimEnd();
            output.WriteLine($"{pad}{line}");
        }
    }
}
