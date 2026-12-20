using System.CommandLine;
using Tdkd.Broker.Commands;
using Tdkd.Broker.Platform;
using Tdkd.Contracts;

namespace Tdkd.Broker.Tests.Commands;

/// <summary>Help is the manual of these commands, so it has to be complete and its examples have to work.</summary>
public sealed class HelpTests
{
    private const int MaxWidth = 80;

    /// <summary>Commands that start, stop, install or update the broker. They have their own tests and need no details.</summary>
    private static readonly string[] OtherGroups = ["unlock", "lock", "provision", "update", "service"];

    public static TheoryData<string> Documented { get; } =
    [
        .. Leaves(BrokerCommandLine.CreateRoot(), "").Where(leaf => leaf.Command is DocumentedCommand).Select(leaf => leaf.Name),
    ];

    [Fact]
    public void Every_command_for_the_vault_and_the_config_has_details_in_its_help()
    {
        Assert.All(
            Leaves(BrokerCommandLine.CreateRoot(), "").Where(leaf => !OtherGroups.Contains(leaf.Name.Split(' ')[0])),
            leaf => Assert.True(leaf.Command is DocumentedCommand, leaf.Name));
    }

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

        var administrator = ServicePlatform.AdministratorCommand("");
        var examples = documented.Details.ReplaceLineEndings("\n")
            .Replace(OperatingSystem.IsWindows() ? "`\n" : "\\\n", " ", StringComparison.Ordinal).Split('\n')
            .Select(line => line.Trim())
            .Select(line => line.StartsWith(administrator, StringComparison.Ordinal) ? $"tdkd-broker {line[administrator.Length..]}" : line)
            .Where(line => line.StartsWith("tdkd-broker ", StringComparison.Ordinal));

        Assert.All(examples, example => Assert.Empty(
            root.Parse(example.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1..]).Errors));
    }

    private static IEnumerable<(string Name, Command Command)> Leaves(Command command, string path) =>
        command.Subcommands.SelectMany(child =>
            child.Subcommands.Count > 0 ? Leaves(child, $"{path}{child.Name} ") : [(path + child.Name, child)]);
}
