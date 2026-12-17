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

    public static RootCommand CreateRoot() =>
        new("Ask decision models for typed judgments. The broker holds the keys; this program never sees them.")
        {
            StatusCommand.Create(),
            ModelsCommand.Create(),
            DecideCommand.Create(),
            IsCommand.Create(),
            ChooseCommand.Create(),
            ScoreCommand.Create(),
            new Command("skill", "Install or print the agent skill that matches this version")
            {
                SkillInstallCommand.Create(),
                SkillPrintCommand.Create(),
            },
        };

    public static int Run(IReadOnlyList<string> args, TextWriter output, TextWriter error)
    {
        try
        {
            var parsed = CreateRoot().Parse(args, Parser);
            if (parsed.Errors.Count > 0)
            {
                return ReportUsage(parsed, error);
            }

            return parsed.Invoke(new InvocationConfiguration
            {
                Output = output,
                Error = error,
                EnableDefaultExceptionHandler = false,
            });
        }
        catch (Exception exception)
        {
            error.WriteLine($"tdkd: internal error: {exception.GetType().Name}: {exception.Message}");
            return ExitCodes.InternalError;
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
