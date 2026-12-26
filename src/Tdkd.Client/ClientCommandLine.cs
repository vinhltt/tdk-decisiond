using System.CommandLine;
using System.CommandLine.Parsing;
using Tdkd.Client.Commands;
using Tdkd.Client.Skill;
using Tdkd.Contracts;

namespace Tdkd.Client;

/// <summary>The <c>tdkd</c> command tree and the rules that turn its outcome into an exit code.</summary>
internal static class ClientCommandLine
{
    // Without this, an argument that starts with "@", such as a question, would be read as the name of a file of arguments.
    private static readonly ParserConfiguration Parser = new() { ResponseFileTokenReplacer = null };

    public static RootCommand CreateRoot() => CreateRoot(ClientContext.ForThisProcess());

    public static RootCommand CreateRoot(ClientContext context) =>
        new("Ask decision models for typed judgments. The broker holds the keys; this program never sees them.")
        {
            StatusCommand.Create(context),
            ModelsCommand.Create(context),
            DecideCommand.Create(context),
            DecideBatchCommand.Create(context),
            IsCommand.Create(context),
            ChooseCommand.Create(context),
            ScoreCommand.Create(context),
            new Command("skill", "Install or print the agent skill that matches this version")
            {
                SkillInstallCommand.Create(context),
                SkillPrintCommand.Create(),
            },
        };

    /// <param name="context">Replaces the surroundings of the program in a test.</param>
    public static int Run(
        IReadOnlyList<string> args, TextWriter output, TextWriter error, ClientContext? context = null)
    {
        try
        {
            var parsed = CreateRoot(context ?? ClientContext.ForThisProcess()).Parse(args, Parser);
            if (parsed.Errors.Count > 0)
            {
                return ReportUsage(parsed, error);
            }

            return parsed.Invoke(new InvocationConfiguration
            {
                Output = output,
                Error = error,
                EnableDefaultExceptionHandler = false,

                // The library would cancel the command on a signal, and then nothing tells a signal from a failure.
                ProcessTerminationTimeout = null,
            });
        }
        catch (Exception exception)
        {
            var (exitCode, message) = ClientFailure.Describe(exception);
            error.WriteLine($"tdkd: {message}");
            return exitCode;
        }
    }

    private static int ReportUsage(ParseResult parsed, TextWriter error)
    {
        foreach (var problem in parsed.Errors)
        {
            error.WriteLine($"tdkd: {problem.Message}");
        }

        error.WriteLine("Run 'tdkd --help' to see the commands.");
        return ExitCodes.InvalidUsage;
    }
}
