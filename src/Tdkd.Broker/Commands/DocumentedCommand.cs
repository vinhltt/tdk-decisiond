using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;

namespace Tdkd.Broker.Commands;

/// <summary>
/// A command with a longer explanation and examples. Its own help shows them at the end; lists of commands show only the
/// one-line description.
/// </summary>
internal sealed class DocumentedCommand(string name, string description, string details) : Command(name, description)
{
    public string Details { get; } = details;

    /// <summary>Adds the section to the help of every command below <paramref name="root"/>.</summary>
    public static void ShowDetailsInHelp(RootCommand root)
    {
        var help = root.Options.OfType<HelpOption>().Single();
        help.Action = new HelpWithDetails((HelpAction)help.Action!);
    }

    private sealed class HelpWithDetails(HelpAction help) : SynchronousCommandLineAction
    {
        /// <summary>Someone who asks for help has not typed the required options yet.</summary>
        public override bool ClearsParseErrors => true;

        public override int Invoke(ParseResult parseResult)
        {
            var exitCode = help.Invoke(parseResult);
            if (parseResult.CommandResult.Command is DocumentedCommand command)
            {
                var output = parseResult.InvocationConfiguration.Output;
                output.WriteLine("Details:");
                foreach (var line in command.Details.ReplaceLineEndings("\n").Split('\n'))
                {
                    output.WriteLine(line.Length == 0 ? "" : $"  {line}");
                }

                output.WriteLine();
            }

            return exitCode;
        }
    }
}
