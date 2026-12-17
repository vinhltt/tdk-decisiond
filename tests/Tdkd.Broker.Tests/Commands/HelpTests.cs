using System.CommandLine;
using Tdkd.Broker.Commands;
using Tdkd.Contracts;

namespace Tdkd.Broker.Tests.Commands;

/// <summary>Help is the manual of these commands, so it has to be complete and its examples have to work.</summary>
public sealed class HelpTests
{
    private const int MaxWidth = 120;

    public static TheoryData<string> Documented { get; } = [.. Leaves(BrokerCommandLine.CreateRoot(), "")];

    [Theory]
    [MemberData(nameof(Documented))]
    public void Help_explains_the_command_and_exits_with_success(string command)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = BrokerCommandLine.Run(
            [.. command.Split(' '), "--help"], output, error, () => throw new InvalidOperationException("Help ran the command"));

        Assert.Equal((ExitCodes.Success, ""), (exitCode, error.ToString()));
        var help = output.ToString();
        Assert.Matches($@"Usage:\r?\n  \S+ {command}\b", help);
        var details = help[help.IndexOf("Details:", StringComparison.Ordinal)..];
        Assert.All(details.Split('\n'), line => Assert.True(line.TrimEnd().Length <= MaxWidth, line));
    }

    [Theory]
    [MemberData(nameof(Documented))]
    public void Every_example_in_the_help_is_a_valid_command_line(string command)
    {
        var root = BrokerCommandLine.CreateRoot();
        var documented = (DocumentedCommand)command.Split(' ').Aggregate(
            (Command)root, (parent, name) => parent.Subcommands.Single(child => child.Name == name));

        var examples = documented.Details.ReplaceLineEndings("\n").Replace("\\\n", " ", StringComparison.Ordinal).Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("tdkd-broker ", StringComparison.Ordinal));

        Assert.All(examples, example => Assert.Empty(
            root.Parse(example.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..]).Errors));
    }

    private static IEnumerable<string> Leaves(Command command, string path) => command.Subcommands.SelectMany(child =>
        child.Subcommands.Count > 0 ? Leaves(child, $"{path}{child.Name} ")
        : child is DocumentedCommand ? [path + child.Name]
        : Enumerable.Empty<string>());
}
