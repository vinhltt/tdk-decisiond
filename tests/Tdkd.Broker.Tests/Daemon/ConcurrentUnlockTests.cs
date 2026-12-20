using System.Runtime.Versioning;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>
/// Two unlock commands that run at the same time. The clock stands still, so no broker finds out by itself that it was
/// replaced.
/// </summary>
public sealed class ConcurrentUnlockTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    public ConcurrentUnlockTests() => BrokerWorld.RequireSystem();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>The slow one stands for an unlock that waits for a helper program or for its user.</summary>
    [Fact]
    public async Task A_broker_that_was_unlocked_meanwhile_is_stopped_by_the_slower_unlock()
    {
        await using var world = new BrokerWorld();
        RunningTestBroker? quick = null;

        var slow = await world.UnlockAsync(
            world.Vault(() => [world.ProfileFor("https://sample.example", name: "sample-slow")]),
            adjust: environment => environment with
            {
                Clock = StoppedClock(),
                SystemRoots = () =>
                {
                    quick = UnlockAsync(world).GetAwaiter().GetResult();
                    return [];
                },
            });

        Assert.Equal(ExitCodes.Success, await quick!.Run.WaitAsync(Patience, Token));
        Assert.Contains(world.AuditEntries, entry => entry.TryGetProperty("error", out var reason) && reason.GetString() == "lock");
        Assert.Equal(["sample-slow"], (await slow.StatusAsync()).Profiles.Select(profile => profile.Name));
        Assert.Contains(slow.Terminal.Shown, line => line.StartsWith("Another unlock finished", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Unlocks_at_the_same_moment_leave_one_broker()
    {
        Assert.SkipWhen(
            OperatingSystem.IsWindows(), "Only one program can create a pipe, so of two that try at once, one is refused");
        for (var round = 0; round < 10; round++)
        {
            await using var world = new BrokerWorld();

            var brokers = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => UnlockAsync(world)));

            var waiting = System.Diagnostics.Stopwatch.StartNew();
            while (brokers.Count(broker => !broker.Run.IsCompleted) > 1)
            {
                Assert.True(waiting.Elapsed < Patience, "More than one broker still holds keys");
                await Task.Delay(10, Token);
            }

            var last = brokers.Single(broker => !broker.Run.IsCompleted);
            Assert.Single((await last.StatusAsync()).Profiles);
        }
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task An_unlock_waits_for_the_other_one_that_is_taking_the_address_but_not_forever()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Only one program can create a pipe, so nothing is reserved");
        await using var world = new BrokerWorld();
        var channel = new UnixBrokerChannel(world.Address);
        Task<RunningTestBroker> patient;
        using (await channel.ReserveAsync(Token))
        {
            var refused = await Assert.ThrowsAsync<UnlockRefusedException>(() => UnlockAsync(world, TimeSpan.FromMilliseconds(100)));
            patient = UnlockAsync(world);
            await Task.Delay(200, Token);

            Assert.Equal(ExitCodes.InternalError, refused.ExitCode);
            Assert.Contains("Another 'tdkd-broker unlock'", refused.Message);
            Assert.False(patient.IsCompleted);
            Assert.False(world.IsAddressTaken);
        }

        Assert.Single((await (await patient.WaitAsync(Patience, Token)).StatusAsync()).Profiles);
        Assert.Equal(["broker.sock"], Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(world.Address)!).Select(Path.GetFileName));
    }

    private static ManualClock StoppedClock() => new(new DateTimeOffset(2026, 12, 17, 8, 0, 0, TimeSpan.Zero));

    private static Task<RunningTestBroker> UnlockAsync(BrokerWorld world, TimeSpan? reservationTimeout = null) =>
        world.UnlockAsync(
            world.Vault(() => [world.ProfileFor("http://127.0.0.1:9")]),
            adjust: environment => environment with
            {
                Clock = StoppedClock(), ReservationTimeout = reservationTimeout ?? environment.ReservationTimeout,
            });
}
