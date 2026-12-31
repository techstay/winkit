using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Domains;
internal static partial class IconsDomain
{
    private const int MaxSafetySnapshots = 10;

    private static readonly string[] ReservedNames =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];

    private static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // ------------------------------------------------------------ files & validation

    internal static string BackupDir()
    {
        string? dir = Audit.StateDir();
        if (dir is null)
        {
            throw WinException.Io("LOCALAPPDATA is not set");
        }
        return Path.Combine(dir, "icons");
    }

    private static string BackupPath(string name) => Path.Combine(BackupDir(), $"{name}.json");

    internal static bool BackupExists(string rawName) => File.Exists(BackupPath(ValidatedName(rawName)));

    internal static string ValidatedName(string raw)
    {
        string name = raw.Trim();
        if (name.Length == 0)
        {
            throw WinException.InvalidInput("backup name cannot be empty");
        }
        if (WinUtil.RuneCount(name) > 64)
        {
            throw WinException.InvalidInput("backup name must be at most 64 characters");
        }
        if (name.StartsWith('.'))
        {
            throw WinException.InvalidInput("backup name cannot start with `.`");
        }
        if (name.EndsWith('.'))
        {
            throw WinException.InvalidInput("backup name cannot end with `.`");
        }
        if (name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0)
        {
            throw WinException.InvalidInput("backup name cannot contain any of \\ / : * ? \" < > |");
        }
        if (name.Any(char.IsControl))
        {
            throw WinException.InvalidInput("backup name cannot contain control characters");
        }

        int dot = name.IndexOf('.');
        string stem = (dot >= 0 ? name[..dot] : name).TrimEnd();
        if (ReservedNames.Any(r => stem.Equals(r, StringComparison.OrdinalIgnoreCase)))
        {
            throw WinException.InvalidInput(
                $"`{name}` is a reserved Windows device name and cannot be used as a backup name");
        }
        return name;
    }

    internal static void WriteBackup(string path, LayoutBackup backup, bool overwrite = false)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }
        string text = backup.ToJson().ToJsonString(PrettyJson);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(Encoding.UTF8.GetBytes(text));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite);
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

    internal static LayoutBackup ReadBackup(string path)
    {
        if (!File.Exists(path))
        {
            throw WinException.NotFound($"backup file {path}");
        }

        string text;
        try
        {
            text = File.ReadAllText(path, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            throw WinException.Io(ex.Message);
        }

        JsonObject root;
        try
        {
            root = JsonNode.Parse(text)?.AsObject()
                   ?? throw new JsonException("root is not an object");
        }
        catch (Exception ex)
        {
            throw WinException.InvalidInput($"failed to parse backup file: {ex.Message}");
        }

        try
        {
            uint version = root["version"]!.GetValue<uint>();
            if (version != BackupVersion)
            {
                throw WinException.InvalidInput(
                    $"backup version {version} is not supported (expected {BackupVersion})");
            }

            string name = root["name"]!.GetValue<string>();
            string created = root["created"]!.GetValue<string>();
            ulong createdUnix = root["created_unix"]!.GetValue<ulong>();
            uint folderFlags = root["folder_flags"]!.GetValue<uint>();
            int[] listview = ReadIntArray(root["listview"], 2);
            int[] spacing = ReadIntArray(root["spacing"], 2);

            JsonObject geomObj = root["geometry"]!.AsObject();
            int[] vscreen = ReadIntArray(geomObj["virtual_screen"], 4);
            var monitors = new List<MonitorFingerprint>();
            foreach (JsonNode? mNode in geomObj["monitors"]!.AsArray())
            {
                JsonObject mObj = mNode!.AsObject();
                monitors.Add(new MonitorFingerprint(
                    mObj["device"]!.GetValue<string>(),
                    ReadIntArray(mObj["rect"], 4),
                    mObj["dpi"]!.GetValue<uint>()));
            }

            var items = new List<IconItem>();
            foreach (JsonNode? iNode in root["items"]!.AsArray())
            {
                JsonObject iObj = iNode!.AsObject();
                items.Add(new IconItem(
                    iObj["id"]!.GetValue<string>(),
                    iObj["name"]!.GetValue<string>(),
                    iObj["x"]!.GetValue<int>(),
                    iObj["y"]!.GetValue<int>()));
            }

            if (items.Count == 0)
            {
                throw WinException.InvalidInput("backup file contains no icons");
            }

            return new LayoutBackup(
                version,
                name,
                created,
                createdUnix,
                new DesktopGeometry(vscreen, monitors),
                folderFlags,
                listview,
                spacing,
                items);
        }
        catch (WinException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw WinException.InvalidInput($"failed to parse backup file: {ex.Message}");
        }
    }

    private static int[] ReadIntArray(JsonNode? node, int expectedLen)
    {
        if (node is not JsonArray arr || arr.Count != expectedLen)
        {
            throw new JsonException($"expected integer array of length {expectedLen}");
        }
        int[] values = new int[expectedLen];
        for (int i = 0; i < expectedLen; i++)
        {
            values[i] = arr[i]!.GetValue<int>();
        }
        return values;
    }

    internal static void PruneSafetySnapshots(string dir)
    {
        string[] files;
        try
        {
            files = Directory.GetFiles(dir, "auto-prerestore-*.json");
        }
        catch
        {
            return;
        }

        if (files.Length <= MaxSafetySnapshots)
        {
            return;
        }

        Array.Sort(files, (a, b) => string.Compare(Path.GetFileName(b), Path.GetFileName(a), StringComparison.Ordinal));
        foreach (string stale in files.Skip(MaxSafetySnapshots))
        {
            try
            {
                File.Delete(stale);
            }
            catch
            {
                // Best-effort pruning.
            }
        }
    }
}
