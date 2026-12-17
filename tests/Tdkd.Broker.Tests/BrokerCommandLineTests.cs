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
            "service install", "service uninstall", "service status",
            "key add", "key rm", "key list", "key compare",
            "endpoint add", "endpoint rm", "endpoint list",
            "model allow", "model rm", "model list",
            "budget set",
            "profile add", "profile rm", "profile list", "profile bind",
            "vault accept-rollback",
        ];

        Assert.Equal(expected.Order(), LeafCommands(BrokerCommandLine.CreateRoot()).Order());
    }

    [Theory]
    [InlineData("setup")]
    [InlineData("unlock --profile sample-dev --profile sample-work --key-env SAMPLE_KEY")]
    [InlineData("unlock --all")]
    [InlineData("lock")]
    [InlineData("provision")]
    [InlineData("recover")]
    [InlineData("update --version 1.0.0 --force")]
    [InlineData("service install")]
    [InlineData("service uninstall")]
    [InlineData("service status")]
    [InlineData("key add --profile sample-dev --provider openrouter")]
    [InlineData("key add --profile sample-dev --provider cloudflare --account-id 0123abcd")]
    [InlineData("key add --profile sample-dev --provider openrouter --source env --key-env SAMPLE_KEY")]
    [InlineData("key add --profile sample-dev --provider openrouter --source exec --pass-env HOME -- /usr/bin/sample read --raw x")]
    [InlineData("key rm openrouter --profile sample-dev")]
    [InlineData("key list")]
    [InlineData("key compare openrouter --profile sample-dev")]
    [InlineData("endpoint add sample-gw --profile sample-dev --origin https://sample.example --format systemone --auth-header x-api-key --ca-file ca.pem")]
    [InlineData("endpoint rm sample-gw --profile sample-dev")]
    [InlineData("endpoint list --profile sample-dev")]
    [InlineData("model allow sample-1 sample-2 --profile sample-dev --provider openrouter")]
    [InlineData("model rm sample-1 --profile sample-dev --provider openrouter")]
    [InlineData("model list")]
    [InlineData("budget set --profile sample-dev --provider openrouter --requests-per-day 10 --input-tokens-per-day 1000")]
    [InlineData("profile add sample-dev")]
    [InlineData("profile rm sample-dev")]
    [InlineData("profile list")]
    [InlineData("profile bind /home/sample/work sample-dev")]
    [InlineData("vault accept-rollback")]
    public void A_command_without_behavior_says_so(string commandLine)
    {
        var (exitCode, output, error) = Run(commandLine.Split(' '));

        Assert.Equal(ExitCodes.InternalError, exitCode);
        Assert.Empty(output);
        Assert.Matches("^tdkd-broker [a-z -]+: not implemented yet$", error.Trim());
    }

    [Theory]
    [InlineData("")]
    [InlineData("sample")]
    [InlineData("key")]
    [InlineData("key add")]
    [InlineData("key add --profile sample-dev --provider openrouter --source sample")]
    [InlineData("endpoint add sample-gw --profile sample-dev --origin https://sample.example --format sample --auth-header x-api-key")]
    [InlineData("budget set --profile sample-dev --provider openrouter --requests-per-day many")]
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
