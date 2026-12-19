using System.Runtime.Versioning;
using Tdkd.Contracts;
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
}
