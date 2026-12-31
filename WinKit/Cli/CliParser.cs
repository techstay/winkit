using System.Text;

namespace WinKit.Cli;

internal enum CliParseOutcome
{
    Ok,
    Help,
    Version,
    NoArgsHelp,
    Error,
}

internal sealed record CliParseResult(
    CliParseOutcome Outcome,
    ParsedCli? Cli = null,
    string? Text = null);

internal static class CliParser
{
    public static CliParseResult Parse(string[] args)
    {
        if (args.Length == 0)
        {
            return new CliParseResult(CliParseOutcome.NoArgsHelp, Text: RenderHelp([CommandTree.Root]));
        }

        var path = new List<CommandDef> { CommandTree.Root };
        var options = new Dictionary<string, string?>(StringComparer.Ordinal);
        var flags = new Dictionary<string, bool>(StringComparer.Ordinal);
        var positionals = new List<string>();
        bool endOfOptions = false;

        int i = 0;
        while (i < args.Length)
        {
            string token = args[i];

            if (!endOfOptions && token == "--")
            {
                endOfOptions = true;
                i++;
                continue;
            }

            CommandDef current = path[^1];

            if (!endOfOptions && (token == "-h" || token == "--help"))
            {
                return new CliParseResult(CliParseOutcome.Help, Text: RenderHelp(path));
            }

            if (!endOfOptions && (token == "-V" || token == "--version"))
            {
                return new CliParseResult(CliParseOutcome.Version, Text: $"winkit {CommandTree.AppVersion}");
            }

            bool looksLikeNegativeNumber = current.AllowNegativeNumbers && IsNegativeNumber(token);

            if (!endOfOptions && !looksLikeNegativeNumber && token.StartsWith("--", StringComparison.Ordinal))
            {
                string optName = token[2..];
                string? inlineVal = null;
                int eq = optName.IndexOf('=');
                if (eq >= 0)
                {
                    inlineVal = optName[(eq + 1)..];
                    optName = optName[..eq];
                }

                ArgDef? def = FindLongArg(current, optName);
                if (def is null)
                {
                    return ParseError($"unexpected argument '--{optName}' found", path);
                }

                if (def.IsFlag)
                {
                    if (inlineVal is not null)
                    {
                        return ParseError($"unexpected value '{inlineVal}' for '--{optName}' found; no more were expected", path);
                    }
                    flags[def.Id] = true;
                    i++;
                }
                else
                {
                    string val;
                    if (inlineVal is not null)
                    {
                        val = inlineVal;
                        i++;
                    }
                    else
                    {
                        if (i + 1 >= args.Length)
                        {
                            return ParseError($"a value is required for '--{optName} <{def.ValueName ?? "VALUE"}>' but none was supplied", path);
                        }
                        val = args[i + 1];
                        i += 2;
                    }

                    if (!ValidatePossibleValue(def, val, out string? badValErr))
                    {
                        return ParseError(badValErr!, path);
                    }
                    options[def.Id] = val;
                }
                continue;
            }

            if (!endOfOptions && !looksLikeNegativeNumber && token.Length >= 2 && token[0] == '-')
            {
                // Support combined short flags like -yq or single short flag -y.
                for (int cIdx = 1; cIdx < token.Length; cIdx++)
                {
                    char ch = token[cIdx];
                    if (ch == 'h')
                    {
                        return new CliParseResult(CliParseOutcome.Help, Text: RenderHelp(path));
                    }
                    if (ch == 'V')
                    {
                        return new CliParseResult(CliParseOutcome.Version, Text: $"winkit {CommandTree.AppVersion}");
                    }
                    ArgDef? def = FindShortArg(current, ch);
                    if (def is null)
                    {
                        return ParseError($"unexpected argument '-{ch}' found", path);
                    }
                    if (def.IsFlag)
                    {
                        flags[def.Id] = true;
                    }
                    else
                    {
                        string val;
                        if (cIdx + 1 < token.Length)
                        {
                            val = token[(cIdx + 1)..];
                            cIdx = token.Length;
                        }
                        else if (i + 1 < args.Length)
                        {
                            val = args[i + 1];
                            i++;
                        }
                        else
                        {
                            return ParseError($"a value is required for '-{ch}' but none was supplied", path);
                        }
                        if (!ValidatePossibleValue(def, val, out string? badValErr))
                        {
                            return ParseError(badValErr!, path);
                        }
                        options[def.Id] = val;
                    }
                }
                i++;
                continue;
            }

            // Subcommand resolution while the current command expects a subcommand.
            if (current.Subcommands.Count > 0)
            {
                CommandDef? sub = current.Subcommands.FirstOrDefault(s => s.Name.Equals(token, StringComparison.Ordinal));
                if (sub is null)
                {
                    return ParseError($"unrecognized subcommand '{token}'", path);
                }
                path.Add(sub);
                i++;
                continue;
            }

            positionals.Add(token);
            i++;
        }

        CommandDef leaf = path[^1];
        if (leaf.Subcommands.Count > 0)
        {
            return new CliParseResult(CliParseOutcome.NoArgsHelp, Text: RenderHelp(path));
        }

        // Check option conflicts.
        foreach (ArgDef arg in leaf.Arguments)
        {
            if (arg.ConflictsWith is not null &&
                IsPresent(arg, options, flags) &&
                leaf.Arguments.FirstOrDefault(a => a.Id == arg.ConflictsWith) is { } other &&
                IsPresent(other, options, flags))
            {
                string aName = arg.Long is not null ? $"--{arg.Long}" : arg.Id;
                string bName = other.Long is not null ? $"--{other.Long}" : other.Id;
                return ParseError($"the argument '{aName}' cannot be used with '{bName}'", path);
            }
        }

        // Validate positional argument count & possible values.
        var posDefs = leaf.Arguments.Where(a => a.Positional).ToList();
        bool hasMultiple = posDefs.Any(a => a.Multiple);
        int requiredPos = posDefs.Count(a => a.Required);

        if (positionals.Count < requiredPos)
        {
            var missing = posDefs.Skip(positionals.Count).Where(a => a.Required)
                .Select(a => $"<{a.ValueName ?? a.Id.ToUpperInvariant()}>");
            return ParseError($"the following required arguments were not provided: {string.Join(", ", missing)}", path);
        }

        if (!hasMultiple && positionals.Count > posDefs.Count)
        {
            return ParseError($"unexpected argument '{positionals[posDefs.Count]}' found", path);
        }

        for (int p = 0; p < positionals.Count && p < posDefs.Count; p++)
        {
            ArgDef pDef = posDefs[p];
            if (!ValidatePossibleValue(pDef, positionals[p], out string? badValErr))
            {
                return ParseError(badValErr!, path);
            }
            if (pDef.Multiple)
            {
                break;
            }
        }

        // Apply defaults for non-positional options.
        foreach (ArgDef arg in CommandTree.GlobalArgs.Concat(leaf.Arguments))
        {
            if (!arg.Positional && !arg.IsFlag && arg.DefaultValue is not null && !options.ContainsKey(arg.Id))
            {
                options[arg.Id] = arg.DefaultValue;
            }
        }

        OutputFormat format = options.GetValueOrDefault("format") switch
        {
            "json" => OutputFormat.Json,
            "table" => OutputFormat.Table,
            _ => OutputFormat.Auto,
        };

        string domain = path[1].Name;
        string? action = path.Count >= 3 ? path[2].Name : null;

        var parsed = new ParsedCli(
            Json: flags.GetValueOrDefault("json"),
            Format: format,
            DryRun: flags.GetValueOrDefault("dry_run"),
            AssumeYes: flags.GetValueOrDefault("assume_yes"),
            Quiet: flags.GetValueOrDefault("quiet"),
            TweaksPath: options.GetValueOrDefault("tweaks_path"),
            Domain: domain,
            Action: action,
            Options: options,
            Flags: flags,
            Positionals: positionals);

        return new CliParseResult(CliParseOutcome.Ok, Cli: parsed);
    }

    private static bool IsPresent(ArgDef arg, Dictionary<string, string?> options, Dictionary<string, bool> flags)
        => arg.IsFlag ? flags.GetValueOrDefault(arg.Id) : options.ContainsKey(arg.Id);

    private static bool IsNegativeNumber(string token)
        => token.Length >= 2 && token[0] == '-' && token[1] is >= '0' and <= '9';

    private static ArgDef? FindLongArg(CommandDef current, string name)
        => current.Arguments.FirstOrDefault(a => a.Long == name)
           ?? CommandTree.GlobalArgs.FirstOrDefault(a => a.Long == name);

    private static ArgDef? FindShortArg(CommandDef current, char ch)
        => current.Arguments.FirstOrDefault(a => a.Short == ch)
           ?? CommandTree.GlobalArgs.FirstOrDefault(a => a.Short == ch);

    private static bool ValidatePossibleValue(ArgDef def, string val, out string? error)
    {
        if (def.PossibleValues is { Length: > 0 } allowed && !allowed.Contains(val, StringComparer.Ordinal))
        {
            string label = def.Long is not null ? $"--{def.Long}" : $"<{def.ValueName ?? def.Id}>";
            error = $"invalid value '{val}' for '{label}'\n  [possible values: {string.Join(", ", allowed)}]";
            return false;
        }
        error = null;
        return true;
    }

    private static CliParseResult ParseError(string message, List<CommandDef> path)
    {
        string usage = RenderUsageLine(path);
        return new CliParseResult(
            CliParseOutcome.Error,
            Text: $"error: {message}\n\n{usage}\n\nFor more information, try '--help'.");
    }

    internal static string RenderUsageLine(IReadOnlyList<CommandDef> path)
    {
        CommandDef cmd = path[^1];
        var parts = new List<string>(path.Select(c => c.Name)) { "[OPTIONS]" };
        if (cmd.Subcommands.Count > 0)
        {
            parts.Add("<COMMAND>");
        }
        foreach (ArgDef pos in cmd.Arguments.Where(a => a.Positional))
        {
            string name = pos.ValueName ?? pos.Id.ToUpperInvariant();
            string suffix = pos.Multiple ? "..." : string.Empty;
            parts.Add(pos.Required ? $"<{name}>{suffix}" : $"[{name}]{suffix}");
        }
        return $"Usage: {string.Join(' ', parts)}";
    }

    internal static string RenderHelp(IReadOnlyList<CommandDef> path)
    {
        CommandDef cmd = path[^1];
        var sb = new StringBuilder();
        sb.AppendLine(cmd.LongAbout ?? cmd.About);
        sb.AppendLine();
        sb.AppendLine(RenderUsageLine(path));

        if (cmd.Subcommands.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Commands:");
            int width = cmd.Subcommands.Max(s => s.Name.Length) + 2;
            foreach (CommandDef sub in cmd.Subcommands)
            {
                sb.Append("  ").Append(sub.Name.PadRight(width)).AppendLine(sub.About);
            }
        }

        var posArgs = cmd.Arguments.Where(a => a.Positional).ToList();
        if (posArgs.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Arguments:");
            var labels = posArgs.Select(a =>
            {
                string n = a.ValueName ?? a.Id.ToUpperInvariant();
                string suf = a.Multiple ? "..." : string.Empty;
                return a.Required ? $"<{n}>{suf}" : $"[{n}]{suf}";
            }).ToList();
            int width = labels.Max(l => l.Length) + 2;
            for (int idx = 0; idx < posArgs.Count; idx++)
            {
                sb.Append("  ").Append(labels[idx].PadRight(width)).AppendLine(posArgs[idx].Help ?? string.Empty);
            }
        }

        var optArgs = cmd.Arguments.Where(a => !a.Positional).ToList();
        if (path.Count > 1)
        {
            optArgs.AddRange(CommandTree.GlobalArgs);
        }

        sb.AppendLine();
        sb.AppendLine("Options:");
        var optEntries = new List<(string Label, string Desc)>();
        foreach (ArgDef opt in optArgs)
        {
            string shortPart = opt.Short is char sc ? $"-{sc}, " : "    ";
            string valPart = opt.IsFlag ? string.Empty : $" <{opt.ValueName ?? opt.Id.ToUpperInvariant()}>";
            string label = $"{shortPart}--{opt.Long}{valPart}";
            string desc = opt.Help ?? string.Empty;
            if (opt.PossibleValues is { Length: > 0 })
            {
                desc = string.IsNullOrEmpty(desc)
                    ? $"[possible values: {string.Join(", ", opt.PossibleValues)}]"
                    : $"{desc} [possible values: {string.Join(", ", opt.PossibleValues)}]";
            }
            if (opt.DefaultValue is not null)
            {
                desc = string.IsNullOrEmpty(desc)
                    ? $"[default: {opt.DefaultValue}]"
                    : $"{desc} [default: {opt.DefaultValue}]";
            }
            optEntries.Add((label, desc));
        }
        optEntries.Add(("-h, --help", "Print help"));
        optEntries.Add(("-V, --version", "Print version"));

        int optWidth = optEntries.Max(e => e.Label.Length) + 2;
        foreach (var (label, desc) in optEntries)
        {
            sb.Append("  ").Append(label.PadRight(optWidth)).AppendLine(desc);
        }

        if (!string.IsNullOrEmpty(cmd.AfterHelp))
        {
            sb.AppendLine();
            sb.AppendLine(cmd.AfterHelp);
        }

        return sb.ToString().TrimEnd();
    }
}
