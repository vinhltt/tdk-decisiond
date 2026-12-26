using System.CommandLine;
using Tdkd.Contracts;

namespace Tdkd.Client.Tests;

public class ClientCommandLineTests
{
    [Fact]
    public void Every_command_is_registered()
    {
        Assert.Equal(
            ["choose", "decide", "decide-batch", "is", "models", "score", "skill install", "skill print", "status"],
            LeafCommands(ClientCommandLine.CreateRoot()).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("")]
    [InlineData("sample")]
    [InlineData("skill")]
    [InlineData("is")]
    [InlineData("status --sample")]
    [InlineData("skill install --agent sample")]
    public void Wrong_usage_has_its_own_exit_code(string commandLine)
    {
        var (exitCode, output, error) = Run(commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(ExitCodes.InvalidUsage, exitCode);
        Assert.Empty(output);
        Assert.Contains("tdkd --help", error);
    }

    [Fact]
    public void An_argument_that_starts_with_an_at_sign_is_not_a_file_name()
    {
        using var client = new ClientHarness();

        var result = client.Run("is", "--question", "@sample is this fine?");

        Assert.Equal(ExitCodes.BrokerLocked, result.ExitCode);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("decide --help")]
    public void Help_goes_to_standard_output(string commandLine)
    {
        var (exitCode, output, error) = Run(commandLine.Split(' '));

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Contains("Usage:", output);
        Assert.Empty(error);
    }

    private static (int ExitCode, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = ClientCommandLine.Run(args, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    private static IEnumerable<string> LeafCommands(Command command) => command.Subcommands.SelectMany(child =>
        child.Subcommands.Count == 0 ? [child.Name] : LeafCommands(child).Select(name => $"{child.Name} {name}"));
}
