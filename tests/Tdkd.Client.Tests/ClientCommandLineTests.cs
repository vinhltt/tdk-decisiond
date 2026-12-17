using System.CommandLine;
using Tdkd.Contracts;

namespace Tdkd.Client.Tests;

public class ClientCommandLineTests
{
    [Fact]
    public void Every_command_is_registered()
    {
        Assert.Equal(
            ["choose", "decide", "is", "models", "score", "skill install", "skill print", "status"],
            LeafCommands(ClientCommandLine.CreateRoot()).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("status --profile sample-dev", "tdkd status")]
    [InlineData("models --provider openrouter", "tdkd models")]
    [InlineData("decide --request-file sample.json --provider openrouter --profile sample-dev", "tdkd decide")]
    [InlineData("is --question sample --state-file state.md --model sample", "tdkd is")]
    [InlineData("choose --question sample --option a --option b", "tdkd choose")]
    [InlineData("score --question sample --option low --option high", "tdkd score")]
    [InlineData("skill install --agent claude --global --force", "tdkd skill install")]
    [InlineData("skill print", "tdkd skill print")]
    public void A_command_without_behavior_says_so(string commandLine, string path)
    {
        var (exitCode, output, error) = Run(commandLine.Split(' '));

        Assert.Equal(ExitCodes.InternalError, exitCode);
        Assert.Empty(output);
        Assert.Equal($"{path}: not implemented yet", error.Trim());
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
        var parsed = Run("is", "--question", "@sample is this fine?");

        Assert.Contains("not implemented yet", parsed.Error);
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
