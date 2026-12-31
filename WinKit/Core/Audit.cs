using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WinKit.Core;

/// <summary>
/// Append-only audit log matching Rust's %LOCALAPPDATA%\winkit\audit.jsonl contract.
/// </summary>
internal static class Audit
{
    private const long MaxAuditBytes = 4L * 1024 * 1024;

    private static readonly JsonSerializerOptions CompactJson = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string? StateDir()
    {
        string? baseDir = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        if (string.IsNullOrEmpty(baseDir))
        {
            return null;
        }
        return Path.Combine(baseDir, "winkit");
    }

    public static string? EnsureStateDir()
    {
        string? dir = StateDir();
        if (dir is null)
        {
            return null;
        }
        try
        {
            Directory.CreateDirectory(dir);
        }
        catch
        {
            // Match Rust: swallow directory creation failure during best-effort audit.
        }
        return dir;
    }

    private static void Rotate(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < MaxAuditBytes)
            {
                return;
            }
            string rotated = Path.Combine(Path.GetDirectoryName(path)!, "audit.jsonl.1");
            if (File.Exists(rotated))
            {
                File.Delete(rotated);
            }
            File.Move(path, rotated);
        }
        catch
        {
            // Best-effort rotation; never fail the primary command.
        }
    }

    public static void Record(string command, JsonNode? detail)
    {
        string? dir = EnsureStateDir();
        if (dir is null)
        {
            return;
        }

        string path = Path.Combine(dir, "audit.jsonl");
        Rotate(path);

        var entry = new JsonObject
        {
            ["ts"] = WinUtil.NowLocalIso(),
            ["pid"] = Environment.ProcessId,
            ["command"] = command,
            ["detail"] = detail?.DeepClone(),
        };

        try
        {
            string line = entry.ToJsonString(CompactJson);
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.WriteLine(line);
        }
        catch
        {
            // Audit logging is best-effort and must not fail the operation.
        }
    }
}
