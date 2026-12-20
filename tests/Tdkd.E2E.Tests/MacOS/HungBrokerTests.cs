using System.Runtime.Versioning;
using Tdkd.Contracts;
using Tdkd.E2E.Tests.Support;
using Tdkd.TestSupport.Sockets;

namespace Tdkd.E2E.Tests.MacOS;

/// <summary>
/// The limit of lock on macOS, written down as a test: when enough callers wait for a broker that hangs, the system answers as
/// if nobody listened. The command cannot find the broker then, so it says how to make sure.
/// </summary>
[SupportedOSPlatform("macos")]
public sealed class HungBrokerTests
{
    public HungBrokerTests() => MacRequirements.System();

    [Fact]
    public async Task Lock_does_not_take_a_broker_that_hangs_for_one_that_has_ended()
    {
        await using var user = new BrokerSandbox();
        await user.SetUpWithEndpointAsync("http://127.0.0.1:9");
        var daemon = await user.UnlockAsync();
        await BrokerSandbox.SendSignalAsync("STOP", daemon);
        try
        {
            using var waiting = await WaitingCallers.FillQueueAsync(user.Address, TestContext.Current.CancellationToken);

            var locked = await user.RunBrokerWithoutTerminalAsync("lock");

            Assert.True(BrokerSandbox.IsRunning(daemon), "The broker did not hang, it has ended");
            Assert.Equal((ExitCodes.Success, ""), (locked.ExitCode, locked.StandardError));
            Assert.StartsWith($"No broker answers at {user.Address}, so nothing was locked.", locked.StandardOutput);
            Assert.EndsWith("pkill -KILL -u \"$USER\" -x tdkd-broker", locked.StandardOutput.Trim());
        }
        finally
        {
            await BrokerSandbox.KillAsync(daemon);
        }
    }
}
