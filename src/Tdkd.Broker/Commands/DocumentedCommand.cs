using System.CommandLine;
using System.CommandLine.Help;
using System.CommandLine.Invocation;

namespace Tdkd.Broker.Commands;

/// <summary>
/// A command with a longer explanation and examples. Its own help shows them at the end; lists of commands show only the
/// one-line description.
/// </summary>
/// <param name="details">Paragraphs, which are wrapped, and indented lines, which are shown as they are.</param>
internal sealed class DocumentedCommand(string name, string description, string details) : Command(name, description)
{
    /// <summary>PowerShell continues a command in the next line after another character than the shells of Linux and macOS.</summary>
    public string Details { get; } =
        OperatingSystem.IsWindows() ? details.ReplaceLineEndings("\n").Replace(" \\\n", " `\n", StringComparison.Ordinal) : details;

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
                foreach (var line in Layout(command.Details))
                {
                    output.WriteLine(line.Length == 0 ? "" : $"  {line}");
                }

            }

            return exitCode;
        }

        private static IEnumerable<string> Layout(string details)
        {
            var paragraph = new List<string>();
            foreach (var line in details.ReplaceLineEndings("\n").Split('\n').Append(""))
            {
                if (line.Length > 0 && line[0] != ' ')
                {
                    paragraph.Add(line);
                    continue;
                }

                if (paragraph.Count > 0)
                {
                    foreach (var wrapped in WrappedText.Lines(string.Join(' ', paragraph)))
                    {
                        yield return wrapped;
                    }

                    paragraph.Clear();
                }

                yield return line;
            }
        }
    }
}
