using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport.Sockets;

namespace Tdkd.E2E.Tests.Windows;

/// <summary>
/// An agent ends the broker, takes the name of its pipe and waits for the user to unlock again. Windows gives nobody a way to
/// take the name back, so unlock has to say what is wrong, and must give nothing away.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PipeTakeoverTests
{
    public PipeTakeoverTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

    [Theory]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\n{}")]
    [InlineData(null)]
    public async Task Unlock_names_the_problem_and_gives_no_secret_away(string? answer)
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await BrokerSandbox.KillAsync(await user.UnlockAsync());

        using (var listener = RecordingListener.Start(user.Address, _ => answer))
        {
            var refused = await user.TryUnlockAsync([]);
            var locked = await user.RunBrokerWithoutTerminalAsync("lock");

            Assert.Equal(ExitCodes.InternalError, refused.ExitCode);
            Assert.Contains("End that program, then unlock again", refused.StandardError);
            Assert.Equal(ExitCodes.InternalError, locked.ExitCode);
            await listener.StopAsync();
            Assert.Contains("GET /status HTTP/1.1", listener.ReceivedText);
            Assert.False(
                LeakScan.IsIn(key, listener.Received) || LeakScan.IsIn(user.Passphrase, listener.Received), "A secret was sent");
        }

        Assert.NotEqual(0, await user.UnlockAsync());
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        Assert.Equal($"Bearer {key.Value}", Assert.Single(upstream.Requests).Headers["Authorization"]);
    }

    /// <summary>
    /// What a broker that runs as the user cannot prevent: Windows sees no difference between it and another program of that
    /// user, so that one can serve further instances of the same pipe. Some clients then reach it instead of the broker, and
    /// it only has to answer like one to get a question. It never gets a key.
    /// </summary>
    [Fact]
    public async Task A_program_that_joins_the_pipe_gets_questions_and_no_secret()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        var key = await user.SetUpWithEndpointAsync(upstream.Origin);
        await user.UnlockAsync();
        using var broker = user.Connect();
        var status = JsonSerializer.Serialize(await broker.GetStatusAsync(), ContractsJsonContext.Default.BrokerStatus);

        // The connection stays open, or the client would ask its question on a new one, which the broker gets.
        var statusResponse = $"HTTP/1.1 200 OK\r\n{BrokerProtocol.VersionHeader}: {BrokerProtocol.Version}\r\n"
            + $"Content-Length: {Encoding.UTF8.GetByteCount(status)}\r\n\r\n{status}";
        using (var listener = RecordingListener.Start(
            user.Address,
            head => head.StartsWith("GET ", StringComparison.Ordinal) ? statusResponse : RecordingListener.Response("500 Sample", "{}")))
        {
            for (var attempt = 0; attempt < 100 && !listener.ReceivedText.Contains("POST /forward", StringComparison.Ordinal); attempt++)
            {
                await user.AskAsync();
            }

            await listener.StopAsync();
            Assert.Contains("POST /forward", listener.ReceivedText);
            Assert.Contains("Is this a sample?", listener.ReceivedText);
            Assert.False(
                LeakScan.IsIn(key, listener.Received) || LeakScan.IsIn(user.Passphrase, listener.Received), "A secret was sent");
        }

        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        Assert.Equal($"Bearer {key.Value}", upstream.Requests[^1].Headers["Authorization"]);
    }
}
