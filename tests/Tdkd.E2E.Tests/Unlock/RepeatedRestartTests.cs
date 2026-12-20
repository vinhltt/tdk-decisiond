using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.E2E.Tests.Unlock;

/// <summary>A provider may charge every question that reaches it, also one whose answer nobody gets because the broker has ended.</summary>
public class RepeatedRestartTests
{
    private const int Restarts = 3;

    [Fact]
    public async Task However_often_the_user_unlocks_again_a_question_is_sent_twice_at_most()
    {
        await using var upstream = await StartSlowUpstreamAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.UnlockAsync();

        var result = await AskDuringRestartsAsync(upstream, () => user.AskAsync(), () => user.UnlockAsync());

        Assert.Equal(2, upstream.Requests.Count);
        Assert.Equal(ExitCodes.BrokerLocked, result.ExitCode);
    }

    /// <summary>No broker of the test lives long enough for an answer, except for the one after the last restart.</summary>
    internal static async Task<FakeUpstream> StartSlowUpstreamAsync()
    {
        var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => upstream.Requests.Count > Restarts
            ? SystemOne.Noul()
            : SystemOne.Noul() with { Delay = TimeSpan.FromMinutes(5) };
        return upstream;
    }

    /// <summary>Starts the broker again each time the question has reached the provider, or once the client has given up.</summary>
    internal static async Task<ProcessResult> AskDuringRestartsAsync(
        FakeUpstream upstream, Func<Task<ProcessResult>> askAsync, Func<Task> restartAsync)
    {
        var waiting = askAsync();
        for (var restart = 1; restart <= Restarts; restart++)
        {
            while (upstream.Requests.Count < restart && !waiting.IsCompleted)
            {
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }

            await restartAsync();
        }

        return await waiting;
    }
}
