using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using WinKit.App;
using WinKit.Cli;
using WinKit.Core;
using WinKit.Output;

[assembly: SupportedOSPlatform("windows")]

namespace WinKit;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            Console.InputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }
        catch
        {
            // Ignore encoding changes when attached to a non-standard handle.
        }

        return Run(args);
    }

    internal static int Run(
        string[] args,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        TextReader? stdin = null,
        bool? stdoutTty = null,
        bool? stderrTty = null,
        bool? stdinTty = null)
    {
        TextWriter outWriter = stdout ?? Console.Out;
        TextWriter errWriter = stderr ?? Console.Error;
        TextReader inReader = stdin ?? Console.In;
        bool outIsTty = stdoutTty ?? OutputRenderer.StdoutIsTty();
        bool errIsTty = stderrTty ?? OutputRenderer.StderrIsTty();
        bool inIsTty = stdinTty ?? !Console.IsInputRedirected;

        CliParseResult parsed = CliParser.Parse(args);
        switch (parsed.Outcome)
        {
            case CliParseOutcome.Help:
            case CliParseOutcome.Version:
                outWriter.WriteLine(parsed.Text);
                outWriter.Flush();
                return 0;
            case CliParseOutcome.NoArgsHelp:
            case CliParseOutcome.Error:
                errWriter.WriteLine(parsed.Text);
                errWriter.Flush();
                return 2;
            case CliParseOutcome.Ok:
                break;
        }

        ParsedCli cli = parsed.Cli!;
        bool jsonMode = cli.Format switch
        {
            OutputFormat.Json => true,
            OutputFormat.Table => false,
            OutputFormat.Auto => cli.Json || !outIsTty,
            _ => true,
        };

        var sw = Stopwatch.StartNew();
        var ctx = new ExecContext(
            DryRun: cli.DryRun,
            AssumeYes: cli.AssumeYes,
            TweaksPath: cli.TweaksPath,
            Stdin: inReader,
            StdinIsTty: inIsTty);

        try
        {
            JsonNode data = CommandDispatcher.Dispatch(cli, ctx);
            var meta = new Meta(sw.ElapsedMilliseconds, WinUtil.IsElevated(), cli.DryRun, cli.Quiet);
            OutputRenderer.EmitOk(cli.Label, data, meta, jsonMode, outWriter, errWriter, outIsTty);
            return 0;
        }
        catch (WinException ex)
        {
            var meta = new Meta(sw.ElapsedMilliseconds, WinUtil.IsElevated(), cli.DryRun, cli.Quiet);
            OutputRenderer.EmitErr(cli.Label, ex.Error, meta, jsonMode, outWriter, errWriter, errIsTty);
            return ex.Error.ExitCode;
        }
        catch (Exception ex)
        {
            var err = WinError.Io(ex.Message);
            var meta = new Meta(sw.ElapsedMilliseconds, WinUtil.IsElevated(), cli.DryRun, cli.Quiet);
            OutputRenderer.EmitErr(cli.Label, err, meta, jsonMode, outWriter, errWriter, errIsTty);
            return err.ExitCode;
        }
    }
}
