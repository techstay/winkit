namespace WinKit.Cli;

/// <summary>
/// Single source of truth for CLI parsing, --help rendering, and `winkit schema`.
/// Preserves the public two-level WinKit command tree.
/// </summary>
internal static class CommandTree
{
    public const string AppVersion = "0.2.0";

    public static readonly IReadOnlyList<ArgDef> GlobalArgs =
    [
        new("json", Long: "json", IsFlag: true, Global: true,
            Help: "Emit a JSON envelope (default when stdout is not a terminal)"),
        new("format", Long: "format", Global: true, ValueName: "FORMAT", DefaultValue: "auto",
            PossibleValues: ["auto", "json", "table"],
            Help: "Force an output format instead of inferring it from the terminal"),
        new("dry_run", Long: "dry-run", IsFlag: true, Global: true,
            Help: "Show what would change without writing anything"),
        new("assume_yes", Long: "yes", Short: 'y', IsFlag: true, Global: true,
            Help: "Skip confirmation for destructive operations"),
        new("quiet", Long: "quiet", Short: 'q', IsFlag: true, Global: true,
            Help: "Suppress informational notes on stderr"),
        new("tweaks_path", Long: "tweaks-path", Global: true, ValueName: "DIR",
            Help: "Load additional tweak definitions from a directory"),
    ];

    public static readonly CommandDef Root = new(
        Name: "winkit",
        About: "Windows system toolkit for humans and AI agents",
        LongAbout: "A single-binary toolbox for the Windows operations agents keep needing: " +
                   "windows, processes, registry, audio, clipboard, power, tweaks.\n\n" +
                   "Output is a table for humans and a JSON envelope for programs. " +
                   "Run `winkit schema` for the full machine-readable contract.",
        AfterHelp: "Exit codes: 0 ok · 1 failure · 2 bad input · 3 access denied · 4 not found · 5 unsupported",
        Arguments: GlobalArgs,
        Subcommands:
        [
            BuildSys(),
            BuildAudio(),
            BuildTts(),
            BuildDisplay(),
            BuildWin(),
            BuildProc(),
            BuildClip(),
            BuildReg(),
            BuildFs(),
            BuildIcons(),
            BuildEnv(),
            BuildTime(),
            BuildTweak(),
            new CommandDef(
                Name: "doctor",
                About: "Report platform, privileges and capability availability",
                Arguments: [],
                Subcommands: []),
            new CommandDef(
                Name: "schema",
                About: "Dump the machine-readable command contract",
                Arguments:
                [
                    new("path", Positional: true, Multiple: true, ValueName: "PATH",
                        Help: "Narrow to one command path, e.g. `audio volume`"),
                ],
                Subcommands: []),
        ]);

    private static CommandDef BuildSys() => new(
        Name: "sys",
        About: "System information, session and power control",
        Arguments: [],
        Subcommands:
        [
            new("info", "OS build, CPU, memory, hostname and uptime", [], []),
            new("battery", "Battery charge and AC state", [], []),
            new("uptime", "Time since last boot", [], []),
            new("lock", "Lock the current session", [], []),
            new("logoff", "Sign the current user out", [], []),
            new("refresh", "Broadcast a settings change so running applications re-read the registry", [], []),
            new("sleep", "Suspend to RAM", [], []),
            new("hibernate", "Hibernate to disk", [], []),
            new("shutdown", "Shut down the machine",
                [
                    new("in_secs", Long: "in", ValueName: "SECONDS", DefaultValue: "0",
                        Help: "Delay in seconds before shutting down"),
                    new("force", Long: "force", IsFlag: true, Help: "Force close of hung applications"),
                    new("abort", Long: "abort", IsFlag: true, Help: "Cancel a pending shutdown instead"),
                ], []),
            new("restart", "Restart the machine",
                [
                    new("in_secs", Long: "in", ValueName: "SECONDS", DefaultValue: "0",
                        Help: "Delay in seconds before restarting"),
                    new("force", Long: "force", IsFlag: true, Help: "Force close of hung applications"),
                ], []),
        ]);

    private static CommandDef BuildAudio() => new(
        Name: "audio",
        About: "Master output volume and devices",
        Arguments: [],
        Subcommands:
        [
            new("volume", "Read the master volume, or set it when LEVEL is given",
                [
                    new("level", Positional: true, ValueName: "LEVEL",
                        Help: "Target level 0-100. Omit to read."),
                ], []),
            new("mute", "Mute the default output", [], []),
            new("unmute", "Unmute the default output", [], []),
            new("toggle", "Flip the mute state", [], []),
            new("devices", "List active render devices", [], []),
        ]);

    private static CommandDef BuildTts() => new(
        Name: "tts",
        About: "Windows system and Xiaomi MiMo text-to-speech",
        Arguments: [],
        Subcommands:
        [
            new("voices", "List voices for the selected TTS engine", [new("engine", Long: "engine", ValueName: "ENGINE", DefaultValue: "system", PossibleValues: ["system", "mimo"], Help: "Speech engine: system (offline) or mimo (online)")], []),
            new("speak", "Speak plain text through the default audio device",
                [
                    new("text", Positional: true, ValueName: "TEXT", Help: "Text to speak"),
                    new("stdin", Long: "stdin", IsFlag: true, Help: "Read text from redirected stdin instead"),
                    new("engine", Long: "engine", ValueName: "ENGINE", DefaultValue: "system", PossibleValues: ["system", "mimo"], Help: "Speech engine: system (offline) or mimo (online)"),
                    new("voice", Long: "voice", ValueName: "VOICE", Help: "Engine voice name or ID"),
                    new("style", Long: "style", ValueName: "STYLE", Help: "MiMo-only natural-language speaking style"),
                    new("rate", Long: "rate", ValueName: "RATE", DefaultValue: "0", Help: "Speaking rate -10 to 10"),
                    new("volume", Long: "volume", ValueName: "VOLUME", DefaultValue: "100", Help: "Speech volume 0 to 100 (not system volume)"),
                ], []),
        ]);

    private static CommandDef BuildDisplay() => new(
        Name: "display",
        About: "Monitor power and brightness",
        Arguments: [],
        Subcommands:
        [
            new("off", "Power off all monitors", [], []),
            new("on", "Power the monitors back on", [], []),
            new("brightness", "Read brightness, or set it when LEVEL is given (DDC/CI panels only)",
                [
                    new("level", Positional: true, ValueName: "LEVEL",
                        Help: "Target level 0-100. Omit to read."),
                    new("monitor", Long: "monitor", ValueName: "INDEX",
                        Help: "Panel to act on, as reported by `display list`"),
                ], []),
            new("list", "Enumerate monitors", [], []),
            new("screenshot", "Capture the screen, a region, or a single window as a PNG",
                [
                    new("path", Positional: true, ValueName: "PATH",
                        Help: "Output file. Defaults to a timestamped file under %TEMP%\\winkit."),
                    new("region", Long: "region", ValueName: "X,Y,W,H", ConflictsWith: "window",
                        Help: "Region to capture, as `X,Y,WIDTH,HEIGHT` in virtual-screen pixels"),
                    new("window", Long: "window", ValueName: "TARGET", ConflictsWith: "region",
                        Help: "Capture one window instead of the desktop"),
                ], []),
        ]);

    private static CommandDef BuildWin() => new(
        Name: "win",
        About: "Top-level window control",
        Arguments: [],
        Subcommands:
        [
            new("list", "List top-level windows",
                [
                    new("filter", Long: "filter", ValueName: "TEXT",
                        Help: "Filter by title or process name substring"),
                    new("all", Long: "all", IsFlag: true,
                        Help: "Include hidden and helper windows, not just on-screen ones"),
                ], []),
            new("focus", "Bring a window to the foreground",
                [new("target", Positional: true, Required: true, ValueName: "TARGET")], []),
            new("close", "Ask a window to close gracefully",
                [new("target", Positional: true, Required: true, ValueName: "TARGET")], []),
            new("min", "Minimize a window",
                [new("target", Positional: true, Required: true, ValueName: "TARGET")], []),
            new("max", "Maximize a window",
                [new("target", Positional: true, Required: true, ValueName: "TARGET")], []),
            new("restore", "Restore a window to its normal state",
                [new("target", Positional: true, Required: true, ValueName: "TARGET")], []),
            new("hide", "Hide a window",
                [new("target", Positional: true, Required: true, ValueName: "TARGET")], []),
            new("show", "Show a previously hidden window",
                [new("target", Positional: true, Required: true, ValueName: "TARGET")], []),
            new("top", "Toggle always-on-top, or disable it with --off",
                [
                    new("target", Positional: true, Required: true, ValueName: "TARGET"),
                    new("off", Long: "off", IsFlag: true, Help: "Remove the topmost flag instead of setting it"),
                ], []),
            new("opacity", "Set window opacity (0 transparent - 255 opaque)",
                [
                    new("target", Positional: true, Required: true, ValueName: "TARGET"),
                    new("value", Positional: true, Required: true, ValueName: "VALUE"),
                ], []),
            new("move", "Move a window so its top-left corner lands on X,Y",
                [
                    new("target", Positional: true, Required: true, ValueName: "TARGET"),
                    new("x", Positional: true, Required: true, ValueName: "X"),
                    new("y", Positional: true, Required: true, ValueName: "Y"),
                ], [], AllowNegativeNumbers: true),
            new("resize", "Resize a window",
                [
                    new("target", Positional: true, Required: true, ValueName: "TARGET"),
                    new("width", Positional: true, Required: true, ValueName: "WIDTH"),
                    new("height", Positional: true, Required: true, ValueName: "HEIGHT"),
                ], []),
            new("center", "Centre a window on the monitor it currently occupies",
                [new("target", Positional: true, Required: true, ValueName: "TARGET")], []),
        ]);

    private static CommandDef BuildProc() => new(
        Name: "proc",
        About: "Process listing and termination",
        Arguments: [],
        Subcommands:
        [
            new("list", "List processes",
                [
                    new("filter", Long: "filter", ValueName: "TEXT", Help: "Filter by process name substring"),
                    new("sort", Long: "sort", ValueName: "SORT", DefaultValue: "memory",
                        PossibleValues: ["memory", "cpu", "name", "pid"], Help: "Sort order"),
                    new("limit", Long: "limit", ValueName: "LIMIT", DefaultValue: "25", Help: "Maximum rows to return"),
                ], []),
            new("kill", "Terminate a process by PID or name",
                [
                    new("target", Positional: true, Required: true, ValueName: "TARGET"),
                    new("force", Long: "force", IsFlag: true, Help: "Allow terminating critical system processes"),
                ], []),
            new("priority", "Read a process priority class, or set it when LEVEL is given",
                [
                    new("target", Positional: true, Required: true, ValueName: "TARGET"),
                    new("level", Positional: true, ValueName: "LEVEL",
                        PossibleValues: ["idle", "below-normal", "normal", "above-normal", "high", "realtime"],
                        Help: "New priority class. Omit to read the current one."),
                ], []),
        ]);

    private static CommandDef BuildClip() => new(
        Name: "clip",
        About: "Clipboard text",
        Arguments: [],
        Subcommands:
        [
            new("get", "Print clipboard text", [], []),
            new("set", "Write text to the clipboard",
                [
                    new("text", Positional: true, ValueName: "TEXT", Help: "Text to write"),
                    new("stdin", Long: "stdin", IsFlag: true, Help: "Read the text from stdin instead"),
                ], []),
            new("clear", "Empty the clipboard", [], []),
        ]);

    private static CommandDef BuildReg() => new(
        Name: "reg",
        About: "Registry read and write",
        Arguments: [],
        Subcommands:
        [
            new("get", "Read a value, or the default value when NAME is omitted",
                [
                    new("key", Positional: true, Required: true, ValueName: "KEY",
                        Help: "Key path, e.g. HKCU\\Software\\Microsoft\\Windows\\CurrentVersion"),
                    new("name", Positional: true, ValueName: "NAME", Help: "Value name"),
                ], []),
            new("set", "Write a value",
                [
                    new("key", Positional: true, Required: true, ValueName: "KEY"),
                    new("name", Positional: true, Required: true, ValueName: "NAME"),
                    new("value", Positional: true, Required: true, ValueName: "VALUE"),
                    new("value_type", Long: "type", ValueName: "VALUE_TYPE", DefaultValue: "sz",
                        PossibleValues: ["sz", "expand", "dword", "qword", "multi", "binary"],
                        Help: "Registry value type"),
                ], []),
            new("del", "Delete a value, or a key when NAME is omitted",
                [
                    new("key", Positional: true, Required: true, ValueName: "KEY"),
                    new("name", Positional: true, ValueName: "NAME"),
                    new("recursive", Long: "recursive", IsFlag: true,
                        Help: "Delete the whole subtree (requires NAME to be omitted)"),
                ], []),
            new("list", "Inspect a key",
                [
                    new("key", Positional: true, Required: true, ValueName: "KEY"),
                    new("values", Long: "values", IsFlag: true,
                        Help: "Include values (default when neither flag is given)"),
                    new("keys", Long: "keys", IsFlag: true, Help: "Include subkeys"),
                ], []),
        ]);

    private static CommandDef BuildFs() => new(
        Name: "fs",
        About: "Files, recycle bin and shell links",
        Arguments: [],
        Subcommands:
        [
            new("trash", "Move paths to the recycle bin",
                [new("paths", Positional: true, Required: true, Multiple: true, ValueName: "PATHS")], []),
            new("empty-trash", "Empty the recycle bin on all drives", [], []),
            new("shortcut", "Create a .lnk shortcut",
                [
                    new("target", Positional: true, Required: true, ValueName: "TARGET",
                        Help: "Existing file or folder the shortcut points at"),
                    new("link", Positional: true, Required: true, ValueName: "LINK",
                        Help: "Shortcut file to create"),
                    new("args", Long: "args", ValueName: "ARGS",
                        Help: "Command line arguments baked into the shortcut"),
                    new("workdir", Long: "workdir", ValueName: "WORKDIR",
                        Help: "Working directory for the shortcut"),
                    new("icon", Long: "icon", ValueName: "ICON",
                        Help: "Icon location, e.g. `shell32.dll,3`"),
                ], []),
            new("touch-time", "Read or set file timestamps",
                [
                    new("path", Positional: true, Required: true, ValueName: "PATH"),
                    new("created", Long: "created", ValueName: "TIME",
                        Help: "Creation time: `now`, unix seconds, RFC 3339, or local `YYYY-MM-DDTHH:MM:SS`"),
                    new("modified", Long: "modified", ValueName: "TIME", Help: "Last write time"),
                    new("accessed", Long: "accessed", ValueName: "TIME", Help: "Last access time"),
                ], []),
        ]);

    private static CommandDef BuildIcons() => new(
        Name: "icons",
        About: "Desktop icon positions: read, back up and restore",
        Arguments: [],
        Subcommands:
        [
            new("list", "Where every desktop icon is right now", [], []),
            new("saved", "Backups stored under %LOCALAPPDATA%\\winkit\\icons", [], []),
            new("save", "Back the current layout up under NAME",
                [
                    new("name", Positional: true, Required: true, ValueName: "NAME",
                        Help: "Backup name; becomes `<NAME>.json` in the state directory"),
                ], []),
            new("restore", "Put a saved layout back, refusing to run on a mismatched desktop",
                [
                    new("name", Positional: true, Required: true, ValueName: "NAME",
                        Help: "Backup name, as reported by `icons saved`"),
                ], []),
            new("drop", "Delete one backup",
                [
                    new("name", Positional: true, Required: true, ValueName: "NAME", Help: "Backup name"),
                ], []),
        ]);

    private static CommandDef BuildEnv() => new(
        Name: "env",
        About: "Environment variables",
        Arguments: [],
        Subcommands:
        [
            new("list", "List variables in a scope",
                [
                    new("scope", Long: "scope", ValueName: "SCOPE", DefaultValue: "process",
                        PossibleValues: ["process", "user", "machine"]),
                ], []),
            new("get", "Read one variable",
                [
                    new("name", Positional: true, Required: true, ValueName: "NAME"),
                    new("scope", Long: "scope", ValueName: "SCOPE", DefaultValue: "process",
                        PossibleValues: ["process", "user", "machine"]),
                ], []),
            new("set", "Persist a variable and broadcast the change",
                [
                    new("name", Positional: true, Required: true, ValueName: "NAME"),
                    new("value", Positional: true, Required: true, ValueName: "VALUE"),
                    new("scope", Long: "scope", ValueName: "SCOPE", DefaultValue: "user",
                        PossibleValues: ["process", "user", "machine"]),
                ], []),
            new("del", "Remove a persisted variable",
                [
                    new("name", Positional: true, Required: true, ValueName: "NAME"),
                    new("scope", Long: "scope", ValueName: "SCOPE", DefaultValue: "user",
                        PossibleValues: ["process", "user", "machine"]),
                ], []),
        ]);

    private static CommandDef BuildTime() => new(
        Name: "time",
        About: "Time, date and timezone",
        Arguments: [],
        Subcommands:
        [
            new("get", "Local time, UTC time and epoch", [], []),
            new("tz", "Current timezone and daylight configuration", [], []),
        ]);

    private static CommandDef BuildTweak() => new(
        Name: "tweak",
        About: "Curated registry tweaks (privacy, explorer, taskbar, input)",
        Arguments: [],
        Subcommands:
        [
            new("list", "List available tweaks",
                [
                    new("tag", Long: "tag", ValueName: "TAG", Help: "Filter by tag"),
                    new("risk", Long: "risk", ValueName: "RISK", Help: "Filter by risk level (low, medium, high)"),
                    new("ids_only", Long: "ids-only", IsFlag: true, Help: "Return only the ids, as a flat array"),
                ], []),
            new("show", "Show the full definition of one tweak",
                [new("id", Positional: true, Required: true, ValueName: "ID")], []),
            new("status", "Report whether tweaks are currently applied",
                [
                    new("ids", Positional: true, Multiple: true, ValueName: "IDS",
                        Help: "Tweak ids; omit to use --tag"),
                    new("tag", Long: "tag", ValueName: "TAG", Help: "Select by tag instead"),
                ], []),
            new("apply", "Apply tweaks, saving the previous values first",
                [
                    new("ids", Positional: true, Multiple: true, ValueName: "IDS"),
                    new("tag", Long: "tag", ValueName: "TAG"),
                ], []),
            new("revert", "Restore the values saved by a previous apply",
                [
                    new("ids", Positional: true, Multiple: true, ValueName: "IDS"),
                    new("tag", Long: "tag", ValueName: "TAG"),
                ], []),
        ]);
}
