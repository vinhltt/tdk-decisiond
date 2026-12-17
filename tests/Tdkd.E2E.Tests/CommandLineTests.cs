using Tdkd.Contracts;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests;

public class CommandLineTests
{
    [Fact]
    public async Task Both_programs_print_the_same_bare_version()
    {
        var client = await ProcessRunner.RunAsync(PublishedBinaries.Client, ["--version"]);
        var broker = await ProcessRunner.RunAsync(PublishedBinaries.Broker, ["--version"]);

        Assert.Equal((ExitCodes.Success, ""), (client.ExitCode, client.StandardError));
        Assert.Matches(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?\r?\n$", client.StandardOutput);
        Assert.Equal(client, broker);
    }

    [Fact]
    public async Task Help_lists_the_commands()
    {
        var client = await ProcessRunner.RunAsync(PublishedBinaries.Client, ["--help"]);
        var broker = await ProcessRunner.RunAsync(PublishedBinaries.Broker, ["--help"]);

        Assert.Equal((ExitCodes.Success, ExitCodes.Success), (client.ExitCode, broker.ExitCode));
        Assert.All(["status", "decide", "is", "choose", "score", "skill"],
            command => Assert.Contains($"  {command} ", client.StandardOutput));
        Assert.All(["setup", "unlock", "lock", "key", "recover", "update", "service"],
            command => Assert.Contains($"  {command} ", broker.StandardOutput));
    }

    [Fact]
    public async Task Wrong_usage_is_reported_without_repeating_what_was_typed_to_the_broker()
    {
        var sentinel = SentinelKey.Create();

        var client = await ProcessRunner.RunAsync(PublishedBinaries.Client, ["sample"]);
        var broker = await ProcessRunner.RunAsync(
            PublishedBinaries.Broker, ["key", "add", "--profile", "sample", "--provider", "openrouter", sentinel.Value]);

        Assert.Equal((ExitCodes.InvalidUsage, ExitCodes.InvalidUsage), (client.ExitCode, broker.ExitCode));
        Assert.False(sentinel.IsIn(broker.StandardOutput + broker.StandardError), "The argument was repeated");
    }
}
