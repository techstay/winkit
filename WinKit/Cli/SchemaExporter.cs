using System.Text.Json.Nodes;
using WinKit.Core;

namespace WinKit.Cli;

/// <summary>
/// Machine-readable command contract generated directly from <see cref="CommandTree"/>.
/// Preserves the JSON schema shape and CONTRACT_VERSION = 1.
/// </summary>
internal static class SchemaExporter
{
    public const uint ContractVersion = 1;

    public static JsonNode Dump(IReadOnlyList<string> path)
    {
        CommandDef current = CommandTree.Root;

        foreach (string segment in path)
        {
            CommandDef? next = current.Subcommands.FirstOrDefault(c => c.Name == segment);
            if (next is null)
            {
                throw WinException.NotFound($"command `{segment}`");
            }
            current = next;
        }

        JsonObject described = Describe(current);
        if (path.Count == 0)
        {
            described["contract_version"] = ContractVersion;
        }
        return described;
    }

    private static JsonObject Describe(CommandDef cmd)
    {
        // Match Clap's schema reflection: nested commands expose only their own arguments
        // (global flags remain supported by the parser/help), and boolean flags emit
        // uppercase value_name plus ["true", "false"] possible_values.
        var argsArr = new JsonArray();
        foreach (ArgDef a in cmd.Arguments)
        {
            var possible = new JsonArray();
            if (a.IsFlag)
            {
                possible.Add("true");
                possible.Add("false");
            }
            else if (a.PossibleValues is not null)
            {
                foreach (string pv in a.PossibleValues)
                {
                    possible.Add(pv);
                }
            }

            argsArr.Add(new JsonObject
            {
                ["name"] = a.Long is not null ? $"--{a.Long}" : a.Id,
                ["short"] = a.Short is char sc ? $"-{sc}" : null,
                ["positional"] = a.Long is null,
                ["value_name"] = a.IsFlag ? a.Id.ToUpperInvariant() : (a.ValueName ?? a.Id.ToUpperInvariant()),
                ["required"] = a.Required,
                ["possible_values"] = possible,
                ["help"] = a.Help,
            });
        }

        var subsArr = new JsonArray();
        foreach (CommandDef sub in cmd.Subcommands)
        {
            subsArr.Add(new JsonObject
            {
                ["name"] = sub.Name,
                ["about"] = sub.About,
                ["takes_arguments"] = sub.Arguments.Count > 0,
            });
        }

        return new JsonObject
        {
            ["name"] = cmd.Name,
            ["about"] = cmd.About,
            ["arguments"] = argsArr,
            ["subcommands"] = subsArr,
        };
    }
}
