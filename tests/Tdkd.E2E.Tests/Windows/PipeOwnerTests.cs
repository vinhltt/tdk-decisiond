using System.Runtime.Versioning;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;

namespace Tdkd.E2E.Tests.Windows;

/// <summary>Any program can create a pipe with the name of the broker service before the service does.</summary>
[Collection(UsesBrokerPipes.Name)]
[SupportedOSPlatform("windows")]
public sealed class PipeOwnerTests
{
    public PipeOwnerTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

    [Fact]
    public async Task The_client_sends_nothing_to_a_pipe_that_only_has_the_name_of_the_service()
    {
        await using var user = new BrokerSandbox(neverUnlocks: true);
        await using var squatter = new PipeServer(BrokerAddress.ForService(OsFamily.Windows).Location);

        var result = await user.AskAsync();

        Assert.Equal(ExitCodes.BrokerLocked, result.ExitCode);
        Assert.Contains("is not served by the service tdkd-broker", result.StandardError);
        Assert.Equal(0, await squatter.ReceivedBytes.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));
    }

    /// <summary>The same server on the pipe of the user gets the question, so the zero above is a refusal.</summary>
    [Fact]
    public async Task The_client_does_send_its_question_to_the_pipe_of_the_user()
    {
        await using var user = new BrokerSandbox(neverUnlocks: true);
        await using var server = new PipeServer(BrokerAddress.ForUser(UserEnvironment.Current).Location);

        var asking = user.AskAsync();
        await server.FirstBytes.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        server.HangUp();

        Assert.NotEqual(0, await server.ReceivedBytes);
        Assert.NotEqual(ExitCodes.Success, (await asking).ExitCode);
    }
}

/// <summary>The names of the pipes are the same for the whole computer, so these tests run one after the other.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class UsesBrokerPipes
{
    public const string Name = "Uses broker pipes";
}
