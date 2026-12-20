using Tdkd.Contracts;
using Tdkd.E2E.Tests.Unlock;

namespace Tdkd.E2E.Tests.Service;

/// <summary>Every change of the keys and limits of the service starts it again, whatever its users are doing.</summary>
[Collection(ServiceTests.Name)]
public class ServiceRestartTests
{
    [Fact]
    public async Task However_often_the_service_starts_again_a_question_is_sent_twice_at_most()
    {
        await using var upstream = await RepeatedRestartTests.StartSlowUpstreamAsync();
        var (machine, _) = await ServiceMachine.StartWithEndpointAsync(upstream.Origin);
        await using var cleanup = machine;

        var result = await RepeatedRestartTests.AskDuringRestartsAsync(
            upstream, machine.AskAsync, async () => Assert.True(await ServiceMachine.Host.RestartAsync(machine)));

        // One where the system waits longer than the client before it starts the service again.
        Assert.InRange(upstream.Requests.Count, 1, 2);
        Assert.Equal(ExitCodes.BrokerLocked, result.ExitCode);
    }
}
