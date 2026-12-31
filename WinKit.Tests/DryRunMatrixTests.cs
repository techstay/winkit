using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using WinKit.Core;
using WinKit.Domains;

namespace WinKit.Tests;

/// <summary>
/// Every mutation-capable command is routed through dry-run; machine-dependent
/// read-only target resolution may fail closed on a host without the capability.
/// All files and windows created here are private synthetic fixtures.
/// </summary>
internal static class DryRunMatrixTests
{
    public static IReadOnlyList<(string Name, Action Test)> All() => [
        (nameof(Power), Power),
        (nameof(Audio), Audio),
        (nameof(Display), Display),
        (nameof(Windows), Windows),
        (nameof(Processes), Processes),
        (nameof(Clipboard), Clipboard),
        (nameof(RegistryAndEnvironment), RegistryAndEnvironment),
        (nameof(Files), Files),
        (nameof(Icons), Icons),
        (nameof(Tweaks), Tweaks),
        (nameof(Speech), Speech),
        (nameof(InvalidPreviews), InvalidPreviews),
    ];

    private static JsonObject Run(string[] args, out int code)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        code = Program.Run([.. args, "--dry-run", "--json"], output, error, new StringReader("synthetic input"),
            stdoutTty: false, stderrTty: false, stdinTty: false);
        var result = JsonNode.Parse(output.ToString())!.AsObject();
        Assert.True(result["meta"]!["dry_run"]!.GetValue<bool>(), string.Join(" ", args));
        return result;
    }

    private static JsonObject Success(params string[] args)
    {
        var result = Run(args, out int code);
        Assert.Equal(0, code, result.ToJsonString());
        var data = result["data"]!.AsObject();
        Assert.True(data["dry_run"]!.GetValue<bool>(), string.Join(" ", args));
        return data;
    }

    private static void Fail(string[] args, int expected)
    {
        var result = Run(args, out int code);
        Assert.Equal(expected, code, result.ToJsonString());
        Assert.False(result["ok"]!.GetValue<bool>());
    }

    private static void Isolated(Action<string, string> action)
    {
        string root = Path.Combine(Path.GetTempPath(), "winkit-dryrun-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string local = Path.Combine(root, "localappdata");
        string? previous = Environment.GetEnvironmentVariable("LOCALAPPDATA");
        try
        {
            Environment.SetEnvironmentVariable("LOCALAPPDATA", local);
            action(root, local);
            Assert.False(File.Exists(Path.Combine(local, "winkit", "audit.jsonl")), "dry-run wrote audit");
        }
        finally
        {
            Environment.SetEnvironmentVariable("LOCALAPPDATA", previous);
            Directory.Delete(root, true);
        }
    }

    private static void Power() => Isolated((_, local) =>
    {
        foreach (string action in new[] {"lock","logoff","refresh","sleep","hibernate","shutdown","restart"})
            Success("sys", action, "--yes");
        Assert.True(Success("sys","shutdown")["intended"]!["requires_confirmation"]!.GetValue<bool>());
        Assert.False(Success("sys","restart","--yes")["intended"]!["requires_confirmation"]!.GetValue<bool>());
        Assert.True(Success("sys","logoff")["intended"]!["requires_confirmation"]!.GetValue<bool>());
        Success("sys", "shutdown", "--abort");
        Assert.False(Directory.Exists(local), "preview created state directory");
    });

    private static void Audio() => Isolated((_, _) =>
    {
        JsonNode? before = null;
        int expected = 0;
        try { before = AudioDomain.Get(); }
        catch (WinException ex) { expected = ex.Error.ExitCode; }
        foreach (string[] command in new string[][] { ["audio","volume","17"], ["audio","mute"], ["audio","unmute"], ["audio","toggle"] })
        {
            if (expected == 0)
            {
                var data = Success(command);
                Assert.NotNull(data["current_detail"]);
            }
            else Fail(command, expected);
        }
        if (before is not null)
        {
            JsonNode after = AudioDomain.Get();
            Assert.Equal(before["level"]!.ToJsonString(), after["level"]!.ToJsonString());
            Assert.Equal(before["muted"]!.GetValue<bool>(), after["muted"]!.GetValue<bool>());
        }
    });

    private static void Display() => Isolated((root, _) =>
    {
        Success("display","off"); Success("display","on");
        JsonNode? before = null;
        int expected = 0;
        try { before = DisplayDomain.Brightness(null, null); }
        catch (WinException ex) { expected = ex.Error.ExitCode; }
        var brightnessPreview = Run(["display","brightness","19"], out int brightnessCode);
        if (brightnessCode == 0)
        {
            Assert.True(brightnessPreview["data"]!["dry_run"]!.GetValue<bool>());
            if (before is not null)
            {
                // DDC/CI availability can vary between queries; no write is used.
                try
                {
                    var index = int.Parse(before["index"]!.ToJsonString(), System.Globalization.CultureInfo.InvariantCulture);
                    JsonNode after = DisplayDomain.Brightness(null, index);
                    Assert.Equal(before["raw"]!.ToJsonString(), after["raw"]!.ToJsonString());
                }
                catch (WinException ex) when (ex.Error.Kind is WinErrorKind.Unsupported or WinErrorKind.AccessDenied) { }
            }
        }
        else Assert.True(brightnessCode == expected || brightnessCode == 5, brightnessPreview.ToJsonString());

        string path = Path.Combine(root, "nonexistent-parent", "screen.png");
        JsonObject preview = Success("display","screenshot",path);
        Assert.False(preview["capture_performed"]!.GetValue<bool>());
        Assert.Null(preview["blank"]);
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
        int x = preview["origin"]!["left"]!.GetValue<int>(), y = preview["origin"]!["top"]!.GetValue<int>();
        var region = Success("display","screenshot",path,"--region",$"{x},{y},16,16");
        Assert.Equal(16, region["width"]!.GetValue<int>());
        Assert.Equal(16, region["height"]!.GetValue<int>());
        Assert.False(region["capture_performed"]!.GetValue<bool>());
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
        string existing = Path.Combine(root, "sentinel.png");
        File.WriteAllText(existing, "synthetic sentinel");
        var overwrite = Success("display","screenshot",existing);
        Assert.True(overwrite["overwrites"]!.GetValue<bool>());
        Assert.True(overwrite["requires_confirmation"]!.GetValue<bool>());
        Assert.Equal("synthetic sentinel", File.ReadAllText(existing));
    });

    private static void Windows() => Isolated((_, _) =>
    {
        nint hwnd = CreateWindowExW(0, "STATIC", "WinKit synthetic dry-run fixture", 0x80000000, 10,10,160,120,0,0,0,0);
        Assert.True(hwnd != 0, "could not create hidden synthetic window");
        try
        {
            string target = $"hwnd:{hwnd.ToInt64()}";
            var old = WinDomain.Locate(target);
            int style = GetWindowLongW(hwnd, -16), exStyle = GetWindowLongW(hwnd, -20);
            foreach (string action in new[] {"focus","close","min","max","restore","hide","show","top","center"})
                Success("win", action, target);
            Success("win","opacity",target,"105");
            Success("win","move",target,"20","30");
            Success("win","resize",target,"220","240");
            var shot = Success("display","screenshot","--window",target);
            Assert.False(shot["capture_performed"]!.GetValue<bool>());
            Assert.Equal(160, shot["width"]!.GetValue<int>());
            Assert.Equal(120, shot["height"]!.GetValue<int>());
            Assert.Equal(old.Rect, WinDomain.Locate(target).Rect);
            Assert.Equal(style, GetWindowLongW(hwnd, -16)); Assert.Equal(exStyle, GetWindowLongW(hwnd, -20));
        }
        finally { _ = DestroyWindow(hwnd); }
    });

    private static void Processes() => Isolated((_, _) =>
    {
        string target = $"pid:{Environment.ProcessId}";
        using var process = Process.GetCurrentProcess();
        var old = process.PriorityClass;
        Success("proc","kill",target);
        Success("proc","priority",target,"below-normal");
        process.Refresh(); Assert.Equal(old, process.PriorityClass);
        Fail(["proc","priority","definitely-no-process-winkit-matrix-" + Guid.NewGuid().ToString("N"),"normal"],4);
    });

    private static void Clipboard() => Isolated((_, _) =>
    {
        Success("clip","set","synthetic content"); Success("clip","clear");
        // No clipboard contents are sampled by these tests.
    });

    private static void RegistryAndEnvironment() => Isolated((_, _) =>
    {
        string id = "winkit-preview-" + Guid.NewGuid().ToString("N");
        string key = @"HKCU\Software\" + id;
        Success("reg","set",key,"Flag","1","--type","dword");
        Assert.False(Success("reg","del",key,"Flag")["target_exists"]!.GetValue<bool>());
        Assert.False(Success("reg","del",key,"--recursive")["would_delete"]!.GetValue<bool>());
        Assert.Throws<WinException>(() => RegDomain.ProbeKey(key));
        Success("env","set",id,"value","--scope","user");
        Fail(["env","del",id,"--scope","user"],4);
        Assert.Throws<WinException>(() => RegDomain.Read(@"HKCU\Environment", id));
    });

    private static void Files() => Isolated((root, _) =>
    {
        string file = Path.Combine(root, "sample.txt"), link = Path.Combine(root, "sample.lnk");
        File.WriteAllText(file, "fixture");
        DateTime previous = File.GetLastWriteTimeUtc(file);
        Success("fs","trash",file);
        Success("fs","empty-trash");
        Success("fs","shortcut",file,link);
        Assert.False(File.Exists(link));
        Success("fs","touch-time",file,"--modified","2020-01-01T00:00:00Z");
        Assert.Equal(previous, File.GetLastWriteTimeUtc(file));
        Assert.Equal("fixture", File.ReadAllText(file));
    });

    private static void Icons() => Isolated((root, local) =>
    {
        string name = "dryrun-never-created";
        var result = Run(["icons","save",name], out int code);
        if (code == 0) Assert.True(result["data"]!["dry_run"]!.GetValue<bool>());
        else Assert.True(code is 1 or 3 or 4 or 5, "expected safe unavailable-desktop error");
        Fail(["icons","restore",name],4);
        Fail(["icons","drop",name],4);
        Assert.False(Directory.Exists(local), "icon preview created a state directory");
        // A drop of an existing fixture must leave it intact.
        string icons = Path.Combine(local, "winkit", "icons");
        Directory.CreateDirectory(icons);
        string file = Path.Combine(icons, name + ".json");
        File.WriteAllText(file, "synthetic backup fixture");
        Success("icons","drop",name,"--yes");
        Assert.Equal("synthetic backup fixture", File.ReadAllText(file));
    });

    private static void Tweaks() => Isolated((root, local) =>
    {
        string defs = Path.Combine(root, "defs"); Directory.CreateDirectory(defs);
        string id = "dryrun-fixture", path = "Software\\winkit-dryrun-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(Path.Combine(defs,"test.toml"), $"""
            [[tweak]]
            id = "{id}"
            title = "Synthetic dry-run"
            risk = "low"
            [[tweak.set]]
            hive = "HKCU"
            path = '{path}'
            name = "Flag"
            type = "dword"
            value = 1
            """);
        Success("tweak","apply",id,"--tweaks-path",defs);
        Assert.False(Directory.Exists(local));
        Assert.Throws<WinException>(() => RegDomain.ProbeKey("HKCU\\" + path));
        var state = Path.Combine(local, "winkit", "state.json");
        Directory.CreateDirectory(Path.GetDirectoryName(state)!);
        var record = new JsonObject { ["at"]="test", ["entries"] = new JsonArray(new JsonObject {
            ["hive"]="HKCU",["path"]=path,["name"]="Flag",["existed"]=false}) };
        string original = new JsonObject { ["applied"] = new JsonObject { [id] = record } }.ToJsonString();
        File.WriteAllText(state, original);
        Assert.False(Success("tweak","revert",id,"--tweaks-path",defs,"--yes")["requires_yes"]!.GetValue<bool>());
        Assert.True(Success("tweak","revert",id,"--yes","--tweaks-path",defs)["dry_run"]!.GetValue<bool>());
        Assert.Equal(original, File.ReadAllText(state));
        Assert.False(File.Exists(state+".lock"));
    });

    private static void Speech() => Isolated((_, local) =>
    {
        Success("tts","speak","synthetic text","--engine","mimo");
        int expected = 0;
        try { TtsDomain.Voices(); }
        catch (WinException ex) { expected = ex.Error.ExitCode; }
        if (expected == 0) Success("tts","speak","synthetic text","--engine","system");
        else Fail(["tts","speak","synthetic text","--engine","system"],expected);
        Assert.False(Directory.Exists(local));
    });

    private static void InvalidPreviews() => Isolated((_, _) =>
    {
        Fail(["sys","restart","--in","4294967296"],2);
        Fail(["sys","shutdown","--abort","--force"],2);
        Fail(["sys","shutdown","--abort","--in","1"],2);
        Fail(["reg","set","HKCU","Probe","1"],2);
        Fail(["reg","del","HKCU"],2);
        Fail(["reg","del","HKCU\\\\","--recursive"],2);
        Fail(["display","screenshot","--region","0,0,2147483647,2147483647"],2);
    });

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateWindowExW(uint exStyle, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetWindowLongW(nint hwnd, int index);
}
