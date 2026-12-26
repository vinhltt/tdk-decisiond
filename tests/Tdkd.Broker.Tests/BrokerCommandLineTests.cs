using System.CommandLine;
using Tdkd.Contracts;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests;

public class BrokerCommandLineTests
{
    [Fact]
    public void Every_command_is_registered()
    {
        string[] expected =
        [
            "setup", "unlock", "lock", "provision", "recover", "update",
            "service install", "service uninstall", "service status", "service run",
            "key add", "key rm", "key list", "key compare",
            "endpoint add", "endpoint rm", "endpoint list",
            "model allow", "model rm", "model list",
            "budget set",
            "rate-limit set", "rate-limit rm",
            "profile add", "profile rm", "profile list", "profile bind", "profile set-default", "profile set-provider",
            "profile set-models",
            "vault change-passphrase", "vault accept-rollback",
        ];

        Assert.Equal(expected.Order(), LeafCommands(BrokerCommandLine.CreateRoot()).Order());
    }

    [Fact]
    public void The_command_of_the_service_manager_is_in_no_list_of_commands()
    {
        var (exitCode, output, _) = Run("service", "--help");

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Contains("uninstall", output);
        Assert.DoesNotContain("service manager", output);
    }

    [Theory]
    [InlineData("")]
    [InlineData("sample")]
    [InlineData("key")]
    [InlineData("key add")]
    [InlineData("key add --profile sample-dev --provider openrouter --source sample")]
    [InlineData("endpoint add sample-gw --profile sample-dev --origin https://sample.example --format sample --auth-header x-api-key")]
    [InlineData("budget set --profile sample-dev --provider openrouter --requests-per-day many")]
    [InlineData("rate-limit set --max-parallel 0")]
    [InlineData("rate-limit set --max-parallel 65")]
    [InlineData("rate-limit set --max-parallel 2.5")]
    [InlineData("rate-limit set --requests-per-minute -1")]
    [InlineData("rate-limit set --requests-per-minute 100001")]
    [InlineData("rate-limit set --requests-per-minute none")]
    public void Wrong_usage_has_its_own_exit_code(string commandLine)
    {
        var (exitCode, output, error) = Run(commandLine.Split(' ', StringSplitOptions.RemoveEmptyEntries));

        Assert.Equal(ExitCodes.InvalidUsage, exitCode);
        Assert.Empty(output);
        Assert.Contains("tdkd-broker --help", error);
    }

    [Theory]
    [InlineData("{0}")]
    [InlineData("--{0}")]
    [InlineData("key add --profile sample-dev --provider openrouter {0}")]
    [InlineData("key add --profile sample-dev --provider openrouter --source {0}")]
    [InlineData("key add --profile sample-dev --provider openrouter --source {0} {0}")]
    [InlineData("key add --profile sample-dev --provider openrouter --sample={0}")]
    [InlineData("key compare openrouter {0} --profile sample-dev")]
    [InlineData("key list {0}")]
    [InlineData("budget set --profile sample-dev --provider openrouter --requests-per-day {0}")]
    [InlineData("rate-limit set --max-parallel {0}")]
    [InlineData("rate-limit set --max-parallel 2 --requests-per-minute {0}")]
    [InlineData("rate-limit set {0} --max-parallel 2")]
    [InlineData("rate-limit rm {0}")]
    public void A_key_passed_as_an_argument_is_refused_and_not_repeated(string template)
    {
        var sentinel = SentinelKey.Create();

        var (exitCode, output, error) = Run(string.Format(template, sentinel.Value).Split(' '));

        Assert.Equal(ExitCodes.InvalidUsage, exitCode);
        Assert.False(sentinel.IsIn(output + error), "The argument was repeated");
    }

    [Fact]
    public void Help_goes_to_standard_output()
    {
        var (exitCode, output, error) = Run("--help");

        Assert.Equal(ExitCodes.Success, exitCode);
        Assert.Contains("unlock", output);
        Assert.Empty(error);
    }

    private static (int ExitCode, string Output, string Error) Run(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = BrokerCommandLine.Run(args, output, error);
        return (exitCode, output.ToString(), error.ToString());
    }

    private static IEnumerable<string> LeafCommands(Command command) => command.Subcommands.SelectMany(child =>
        child.Subcommands.Count == 0 ? [child.Name] : LeafCommands(child).Select(name => $"{child.Name} {name}"));
}
