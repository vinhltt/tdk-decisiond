using System.Runtime.Versioning;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>When a broker stops using its keys by itself. Nothing here waits for the next check unless the test says so.</summary>
public sealed class EndOfKeyUseTests
{
    /// <summary>A broker that does not notice would serve for hours, and the test would wait with it.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task No_key_is_used_after_the_announced_time_although_the_computer_slept()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var clock = new TimeOfDay();
        var broker = await UnlockAsync(world, clock, upstream.Origin);

        clock.Ahead = UnlockEnvironment.DefaultLifetime - TimeSpan.FromSeconds(1);
        Assert.Equal(200, (await broker.ForwardAsync()).Status);
        clock.Ahead = UnlockEnvironment.DefaultLifetime;

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => broker.ForwardAsync());
        Assert.Equal(ExitCodes.Success, await broker.Run.WaitAsync(Patience, Token));
        Assert.Single(upstream.Requests);
        Assert.Equal("expired", world.AuditEntries[^1].GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_broker_that_nobody_asks_anything_ends_soon_after_the_computer_woke_up()
    {
        await using var world = new BrokerWorld();
        var clock = new TimeOfDay();
        var broker = await UnlockAsync(world, clock);

        clock.Ahead = UnlockEnvironment.DefaultLifetime;
        clock.Running.Advance(DaemonPolicy.UserReachabilityCheck);

        Assert.Equal(ExitCodes.Success, await broker.Run.WaitAsync(Patience, Token));
        Assert.Equal("expired", world.AuditEntries[^1].GetProperty("error").GetString());
    }

    [Fact]
    public async Task A_clock_that_is_set_back_gives_the_keys_no_more_time()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var clock = new TimeOfDay();
        var broker = await UnlockAsync(world, clock, upstream.Origin);

        clock.Ahead = -TimeSpan.FromDays(2);
        clock.Running.Advance(UnlockEnvironment.DefaultLifetime - TimeSpan.FromSeconds(1));
        Assert.Equal(200, (await broker.ForwardAsync()).Status);
        clock.Running.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(ExitCodes.Success, await broker.Run.WaitAsync(Patience, Token));
        Assert.Equal("expired", world.AuditEntries[^1].GetProperty("error").GetString());
    }

    /// <summary>
    /// The clock is set back by six hours, and the computer is awake for eight hours and asleep for four. Neither clock alone
    /// shows that twelve hours have passed.
    /// </summary>
    [Fact]
    public async Task Sleep_and_a_clock_that_is_set_back_together_give_the_keys_no_more_time()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var clock = new TimeOfDay();
        var broker = await UnlockAsync(world, clock, upstream.Origin);

        clock.Ahead = -TimeSpan.FromHours(6);
        clock.Running.Advance(TimeSpan.FromHours(8));
        clock.Ahead += TimeSpan.FromHours(4) - TimeSpan.FromSeconds(1);
        Assert.Equal(200, (await broker.ForwardAsync()).Status);
        clock.Ahead += TimeSpan.FromSeconds(1);

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => broker.ForwardAsync());
        Assert.Equal(ExitCodes.Success, await broker.Run.WaitAsync(Patience, Token));
        Assert.Single(upstream.Requests);
        Assert.Equal("expired", world.AuditEntries[^1].GetProperty("error").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [UnsupportedOSPlatform("windows")]
    public async Task A_request_that_comes_through_a_moved_socket_gets_no_key(bool isReplaced)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A pipe stays with the program that created it, so it cannot get lost");
        await using var upstream = await FakeUpstream.StartAsync();
        await using var world = new BrokerWorld();
        var broker = await UnlockAsync(world, new TimeOfDay(), upstream.Origin);
        var moved = world.Address + "2";
        File.Move(world.Address, moved);
        using var other = isReplaced ? BrokerSocket.Bind(world.Address) : null;

        var throughMoved = new RunningTestBroker(broker.Daemon, broker.Run, broker.Terminal, moved);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => throughMoved.ForwardAsync());

        Assert.Equal(ExitCodes.Success, await broker.Run.WaitAsync(Patience, Token));
        Assert.Empty(upstream.Requests);
        Assert.Equal("unreachable", world.AuditEntries[^1].GetProperty("error").GetString());
        Assert.Equal(isReplaced, File.Exists(world.Address));
    }

    /// <summary>The provider takes longer than the test waits, so only the lock can end the request.</summary>
    [Fact]
    public async Task Lock_ends_the_requests_that_are_on_their_way_and_with_them_the_broker()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => new FakeResponse(200, "{}") { Delay = TimeSpan.FromMinutes(1) };
        await using var world = new BrokerWorld();
        var broker = await UnlockAsync(world, new TimeOfDay(), upstream.Origin, TimeSpan.FromMinutes(1));
        var forward = broker.ForwardAsync();
        while (upstream.Requests.Count == 0)
        {
            await Task.Delay(10, Token);
        }

        Assert.True(await broker.LockAsync() is null or { Status: 204 });

        Assert.Equal(ExitCodes.Success, await broker.Run.WaitAsync(BrokerDaemon.DrainTime / 2, Token));
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => forward);
        Assert.Equal("lock", world.AuditEntries[^1].GetProperty("error").GetString());
    }

    private static Task<RunningTestBroker> UnlockAsync(
        BrokerWorld world, TimeOfDay clock, string origin = "http://127.0.0.1:9", TimeSpan? upstreamTimeout = null) =>
        world.UnlockAsync(
            world.Vault(() => [world.ProfileFor(origin)]),
            adjust: environment => environment with
            {
                Clock = clock,
                Limits = environment.Limits with { UpstreamTimeout = upstreamTimeout ?? environment.Limits.UpstreamTimeout },
            });

    /// <summary>
    /// The time of day can move while the timers stand still: the computer sleeps, or somebody sets its clock.
    /// </summary>
    private sealed class TimeOfDay : TimeProvider
    {
        /// <summary>The time that timers count, which is the time the computer was awake.</summary>
        public ManualClock Running { get; } = new(new DateTimeOffset(2026, 12, 17, 8, 0, 0, TimeSpan.Zero));

        public TimeSpan Ahead { get; set; }

        public override long TimestampFrequency => Running.TimestampFrequency;

        public override DateTimeOffset GetUtcNow() => Running.GetUtcNow() + Ahead;

        public override long GetTimestamp() => Running.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            Running.CreateTimer(callback, state, dueTime, period);
    }
}
