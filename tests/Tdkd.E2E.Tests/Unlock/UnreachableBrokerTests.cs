using System.Diagnostics;
using System.Text.Json;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport.Sockets;

namespace Tdkd.E2E.Tests.Unlock;

/// <summary>
/// The folder of the socket can disappear while the broker runs: the system removes it when a user has logged out, and the
/// broker can belong to the session of somebody else. Nobody can use or lock such a broker any more, so it has to end by itself.
/// </summary>
public sealed class UnreachableBrokerTests
{
    /// <summary>How long a broker may keep its keys after nobody can reach it any more.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    /// <summary>Long enough for a broker to look for its socket several times.</summary>
    private static readonly TimeSpan SeveralChecks = TimeSpan.FromSeconds(18);

    public UnreachableBrokerTests() => Assert.SkipWhen(
        OperatingSystem.IsWindows(), "A pipe stays with the program that created it, so it cannot get lost");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_broker_whose_socket_is_gone_ends_and_says_why(bool withItsFolder)
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        var daemon = await user.UnlockAsync();

        File.Delete(user.Address);
        if (withItsFolder)
        {
            Directory.Delete(Path.GetDirectoryName(user.Address)!);
        }

        await WaitForEndAsync(daemon);
        Assert.Equal(["started", "stopped: unreachable"], Events(user));
    }

    /// <summary>A broker that hangs gives its address up to the next one without being asked to lock.</summary>
    [Fact]
    public async Task A_broker_that_was_replaced_while_it_hung_ends_and_leaves_the_new_one_alone()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        var first = await user.UnlockAsync();
        await BrokerSandbox.SendSignalAsync("STOP", first);
        var second = await user.UnlockAsync();

        await BrokerSandbox.SendSignalAsync("CONT", first);

        await WaitForEndAsync(first);
        Assert.Equal(["started", "started", "stopped: unreachable"], Events(user));
        Assert.NotEqual(first, second);
        Assert.Equal(second, LocalAddress.ServerProcessOf(user.Address));
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
    }

    [Fact]
    public async Task A_broker_that_can_be_reached_goes_on()
    {
        await using var upstream = await SystemOne.StartAsync();
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync(upstream.Origin);
        var daemon = await user.UnlockAsync();

        await Task.Delay(SeveralChecks, TestContext.Current.CancellationToken);

        Assert.Equal(daemon, LocalAddress.ServerProcessOf(user.Address));
        Assert.Equal(ExitCodes.Success, (await user.AskAsync()).ExitCode);
        Assert.Equal(["started", "forward"], Events(user));
    }

    private static async Task WaitForEndAsync(int daemon)
    {
        var waiting = Stopwatch.StartNew();
        while (BrokerSandbox.IsRunning(daemon))
        {
            Assert.True(waiting.Elapsed < Limit, "The broker still runs and keeps its keys");
            await Task.Delay(50);
        }
    }

    private static IEnumerable<string> Events(BrokerSandbox user) => File.ReadLines(user.AuditLog)
        .Select(line => JsonDocument.Parse(line).RootElement)
        .Select(entry => entry.TryGetProperty("error", out var reason)
            ? $"{entry.GetProperty("event")}: {reason}"
            : $"{entry.GetProperty("event")}");
}
