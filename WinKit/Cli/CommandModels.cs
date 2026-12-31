namespace WinKit.Cli;

public enum OutputFormat
{
    Auto,
    Json,
    Table,
}

public enum RegValueTypeArg
{
    Sz,
    Expand,
    Dword,
    Qword,
    Multi,
    Binary,
}

public static class RegValueTypeArgExtensions
{
    public static string ToCliString(this RegValueTypeArg kind) => kind switch
    {
        RegValueTypeArg.Sz => "sz",
        RegValueTypeArg.Expand => "expand",
        RegValueTypeArg.Dword => "dword",
        RegValueTypeArg.Qword => "qword",
        RegValueTypeArg.Multi => "multi",
        RegValueTypeArg.Binary => "binary",
        _ => "sz",
    };
}

internal sealed record ParsedCli(
    bool Json,
    OutputFormat Format,
    bool DryRun,
    bool AssumeYes,
    bool Quiet,
    string? TweaksPath,
    string Domain,
    string? Action,
    IReadOnlyDictionary<string, string?> Options,
    IReadOnlyDictionary<string, bool> Flags,
    IReadOnlyList<string> Positionals)
{
    public string Label => Action is null ? Domain : $"{Domain} {Action}";

    public bool HasFlag(string name) => Flags.TryGetValue(name, out bool v) && v;

    public string? GetOption(string name) => Options.TryGetValue(name, out string? v) ? v : null;
}

internal sealed record ArgDef(
    string Id,
    string? Long = null,
    char? Short = null,
    bool Positional = false,
    bool IsFlag = false,
    bool Required = false,
    bool Multiple = false,
    bool Global = false,
    string? ValueName = null,
    string? DefaultValue = null,
    string[]? PossibleValues = null,
    string? ConflictsWith = null,
    string? Help = null);

internal sealed record CommandDef(
    string Name,
    string About,
    IReadOnlyList<ArgDef> Arguments,
    IReadOnlyList<CommandDef> Subcommands,
    string? LongAbout = null,
    string? AfterHelp = null,
    bool AllowNegativeNumbers = false);
