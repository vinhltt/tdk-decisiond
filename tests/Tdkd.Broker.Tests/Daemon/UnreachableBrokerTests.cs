using System.Net.Sockets;
using System.Runtime.Versioning;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>
/// A broker that nobody can reach can be neither used nor locked. It looks for its own socket from time to time, so that it
/// does not keep its keys until its time is up.
/// </summary>
[UnsupportedOSPlatform("windows")]
public sealed class UnreachableBrokerTests
{
    /// <summary>A broker that does not notice would serve for hours, and the test would wait with it.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan Check = DaemonPolicy.UserReachabilityCheck;

    public UnreachableBrokerTests()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A pipe stays with the program that created it, so it cannot get lost");
        BrokerWorld.RequireSystem();
    }

    public enum Loss
    {
        Socket,
        Folder,
        SocketReplacedByFile,
        FolderReplacedByFile,
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(Loss.Socket)]
    [InlineData(Loss.Folder)]
    [InlineData(Loss.SocketReplacedByFile)]
    [InlineData(Loss.FolderReplacedByFile)]
    public async Task A_broker_that_lost_its_socket_stops_at_the_next_check(Loss loss)
    {
        await using var world = new BrokerWorld();
        var clock = CreateClock();
        var broker = await UnlockAsync(world, clock);
        var folder = Path.GetDirectoryName(world.Address)!;

        File.Delete(world.Address);
        if (loss is Loss.Folder or Loss.FolderReplacedByFile)
        {
            Directory.Delete(folder);
        }

        var replaced = loss switch
        {
            Loss.SocketReplacedByFile => world.Address,
            Loss.FolderReplacedByFile => folder,
            _ => null,
        };
        if (replaced is not null)
        {
            File.WriteAllText(replaced, "sample");
        }

        clock.Advance(Check);

        Assert.Equal(ExitCodes.Success, await broker.Run.WaitAsync(Patience, Token));
        Assert.Equal(["started", "stopped: unreachable"], Events(world));
        Assert.True(replaced is null || File.ReadAllText(replaced) == "sample", "The broker changed a file of somebody else");
    }

    [Fact]
    public async Task A_broker_whose_socket_was_replaced_leaves_the_new_one_alone()
    {
        await using var world = new BrokerWorld();
        var clock = CreateClock();
        var broker = await UnlockAsync(world, clock);
        using var other = BrokerSocket.Bind(world.Address);
        other.Listen();

        clock.Advance(Check);

        Assert.Equal(ExitCodes.Success, await broker.Run.WaitAsync(Patience, Token));
        Assert.Equal(["started", "stopped: unreachable"], Events(world));
        using var caller = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await caller.ConnectAsync(new UnixDomainSocketEndPoint(world.Address), Token);
    }

    [Fact]
    public async Task A_broker_that_can_be_reached_serves_through_many_checks()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var clock = CreateClock();
        var broker = await UnlockAsync(world, clock, upstream.Origin);

        for (var check = 0; check < 1000; check++)
        {
            clock.Advance(Check);
        }

        Assert.Equal(200, (await broker.ForwardAsync()).Status);
        Assert.False(broker.Run.IsCompleted);
        Assert.Equal(["started", "forward"], Events(world));
    }

    /// <summary>
    /// The old broker removes its socket while it stops, and the new one puts another in its place. The check of the old
    /// broker runs all the time meanwhile, far more often than it would.
    /// </summary>
    [Fact]
    public async Task A_second_unlock_is_no_lost_socket_for_either_broker()
    {
        await using var world = new BrokerWorld();
        var (firstClock, secondClock) = (CreateClock(), CreateClock());
        var first = await UnlockAsync(world, firstClock);

        var unlock = UnlockAsync(world, secondClock);
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Token);
        patience.CancelAfter(Patience);
        while (!first.Run.IsCompleted)
        {
            firstClock.Advance(Check);
            await Task.Delay(1, patience.Token);
        }

        var second = await unlock.WaitAsync(Patience, Token);
        secondClock.Advance(Check);
        secondClock.Advance(Check);

        // The old broker writes its last line after it gave the address up, so the new one may write its first line before that.
        Assert.Equal(["started", "started", "stopped: lock"], Events(world).Order());
        Assert.Single((await second.StatusAsync()).Profiles);
        Assert.False(second.Run.IsCompleted);
    }

    private static ManualClock CreateClock() => new(new DateTimeOffset(2026, 12, 17, 8, 0, 0, TimeSpan.Zero));

    private static Task<RunningTestBroker> UnlockAsync(
        BrokerWorld world, ManualClock clock, string origin = "http://127.0.0.1:9") => world.UnlockAsync(
            world.Vault(() => [world.ProfileFor(origin)]),
            adjust: environment => environment with { Clock = clock, Lifetime = TimeSpan.FromDays(365) });

    private static IEnumerable<string> Events(BrokerWorld world) => world.AuditEntries.Select(entry =>
        entry.TryGetProperty("error", out var reason) ? $"{entry.GetProperty("event")}: {reason}" : $"{entry.GetProperty("event")}");
}
