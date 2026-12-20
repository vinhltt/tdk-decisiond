using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport;
using Tdkd.TestSupport.Sockets;
using Tdkd.TestSupport.Upstream;

namespace Tdkd.Broker.Tests.Daemon.Windows;

/// <summary>The pipe of a broker: who gets its name, who is let in, and what happens when somebody else has it.</summary>
[SupportedOSPlatform("windows")]
public sealed class PipeBrokerChannelTests : IAsyncDisposable
{
    private static readonly SecurityIdentifier SomebodyElse = new("S-1-5-21-1-2-3-1001");

    private readonly BrokerWorld _world = new();

    public PipeBrokerChannelTests() => Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only");

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static SecurityIdentifier Administrators => new(WellKnownSidType.BuiltinAdministratorsSid, null);

    public ValueTask DisposeAsync() => _world.DisposeAsync();

    [Fact]
    public async Task Nothing_listens_at_a_free_name_and_the_next_broker_is_reached()
    {
        var channel = BrokerChannel.ForUser(_world.User);
        Assert.Null(await channel.ConnectAsync(Cancellation));
        Assert.Equal(ListenerKind.None, (await RunningBroker.FindAsync(channel, TimeSpan.FromSeconds(5))).Kind);

        await UnlockAsync();

        await using var connection = await channel.ConnectAsync(Cancellation);
        Assert.NotNull(connection);
        Assert.False(channel.CanReplaceListener);
        Assert.Equal(ListenerKind.Broker, (await RunningBroker.FindAsync(channel, TimeSpan.FromSeconds(5))).Kind);
    }

    /// <summary>The right to create an instance would let a client answer others on a pipe that shows the broker as its owner.</summary>
    [Fact]
    public async Task The_pipe_belongs_to_the_broker_and_gives_a_client_no_more_than_read_and_write()
    {
        using var listener = PipeListener.Claim(_world.Address, [SomebodyElse]);
        await using var client = BrokerPipe.TryOpen(_world.Address, out _);

        var security = client!.GetAccessControl();
        var rules = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier))
            .Cast<PipeAccessRule>()
            .ToDictionary(rule => (SecurityIdentifier)rule.IdentityReference);

        Assert.Equal(BrokerPipe.OwnAccount, security.GetOwner(typeof(SecurityIdentifier)));
        Assert.Equal(new HashSet<SecurityIdentifier> { BrokerPipe.OwnAccount, SomebodyElse }, rules.Keys.ToHashSet());
        Assert.All(rules.Values, rule => Assert.Equal(AccessControlType.Allow, rule.AccessControlType));
        Assert.Equal(PipeAccessRights.ReadWrite | PipeAccessRights.Synchronize, rules[SomebodyElse].PipeAccessRights);
        Assert.False(rules[SomebodyElse].PipeAccessRights.HasFlag(PipeAccessRights.CreateNewInstance));
    }

    [Fact]
    public async Task A_client_on_another_computer_cannot_connect()
    {
        var other = $"{_world.Address}-open";
        await using var open = new NamedPipeServerStream(other, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var listener = PipeListener.Claim(_world.Address, [BrokerPipe.OwnAccount]);

        // The name of this computer instead of a dot takes the way over the network, which a pipe without the refusal allows.
        await using var throughNetwork = Open(other);
        Assert.True(throughNetwork.IsConnected, "Nothing was shown: this computer does not serve pipes to the network");
        Assert.ThrowsAny<Exception>(() => Open(_world.Address));
        await using var local = BrokerPipe.TryOpen(_world.Address, out _);
        Assert.NotNull(local);

        static NamedPipeClientStream Open(string name)
        {
            var client = new NamedPipeClientStream(
                "127.0.0.1", name, PipeDirection.InOut, PipeOptions.None, TokenImpersonationLevel.Identification);
            try
            {
                client.Connect(TimeSpan.FromSeconds(5));
                return client;
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
    }

    [Fact]
    public async Task Somebody_who_hides_who_they_are_gets_no_answer()
    {
        var broker = await UnlockAsync();

        Assert.Equal(0, await AskAsync(TokenImpersonationLevel.Anonymous));
        Assert.NotEqual(0, await AskAsync(TokenImpersonationLevel.Identification));
        Assert.Single((await broker.StatusAsync()).Profiles);

        async Task<int> AskAsync(TokenImpersonationLevel level)
        {
            await using var client = new NamedPipeClientStream(
                ".", _world.Address, PipeDirection.InOut, PipeOptions.Asynchronous, level);
            await client.ConnectAsync(TimeSpan.FromSeconds(5), Cancellation);
            try
            {
                await client.WriteAsync("GET /status HTTP/1.1\r\nHost: sample\r\n\r\n"u8.ToArray(), Cancellation);
                return await client.ReadAsync(new byte[1024], Cancellation);
            }
            catch (IOException)
            {
                return 0;
            }
        }
    }

    [Theory]
    [InlineData("sample")]
    [InlineData(null)]
    public async Task Another_program_at_the_name_stops_unlock_and_learns_no_secret(string? answer)
    {
        using var stranger = _world.Occupy(_ => answer);

        var refused = await Assert.ThrowsAsync<UnlockRefusedException>(UnlockAsync);

        Assert.Equal(ExitCodes.InternalError, refused.ExitCode);
        Assert.Contains("End that program, then unlock again", refused.Message);
        await stranger.StopAsync();
        Assert.StartsWith("GET /status HTTP/1.1", stranger.ReceivedText);
        Assert.DoesNotContain("POST", stranger.ReceivedText);
        Assert.False(_world.Passphrase.IsIn(stranger.Received) || _world.Key.IsIn(stranger.Received), "A secret was sent");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_pipe_that_is_not_for_this_user_stops_unlock_and_is_asked_nothing(bool hasOtherOwner)
    {
        Assert.SkipWhen(
            hasOtherOwner && !Environment.IsPrivilegedProcess, "Only an administrator can give a pipe to another account");
        var security = new PipeSecurity();
        security.SetOwner(hasOtherOwner ? Administrators : BrokerPipe.OwnAccount);
        security.AddAccessRule(new PipeAccessRule(
            hasOtherOwner ? BrokerPipe.OwnAccount : SomebodyElse, PipeAccessRights.FullControl, AccessControlType.Allow));
        await using var stranger = NamedPipeServerStreamAcl.Create(
            _world.Address, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
        var received = hasOtherOwner ? ReadOnceAsync(stranger) : Task.FromResult(0);

        var refused = await Assert.ThrowsAsync<UnlockRefusedException>(UnlockAsync);

        Assert.Contains("End that program, then unlock again", refused.Message);
        Assert.Equal(0, await received);

        static async Task<int> ReadOnceAsync(NamedPipeServerStream pipe)
        {
            await pipe.WaitForConnectionAsync(Cancellation);
            return await pipe.ReadAsync(new byte[1024], Cancellation);
        }
    }

    [Fact]
    public async Task The_owner_of_a_closed_connection_is_not_known()
    {
        await using var listener = CreateOwnPipe();
        await using var connection = BrokerPipe.TryOpen(_world.Address, out _);
        listener.WaitForConnection();
        Assert.Equal(BrokerPipe.OwnAccount, BrokerPipe.OwnerOf(connection!));

        listener.Disconnect();

        Assert.Throws<IOException>(() => BrokerPipe.OwnerOf(connection!));
    }

    /// <summary>
    /// A broker that is stopping does this to whoever asks whether it has stopped. It is neither a failure nor another program.
    /// </summary>
    [Fact]
    public async Task A_connection_that_the_listener_closes_at_once_is_made_again()
    {
        const int rounds = 200;
        var listener = CreateOwnPipe();
        var closing = Task.Run(() =>
        {
            for (var round = 0; round < rounds; round++)
            {
                listener.WaitForConnection();
                listener.Disconnect();
            }

            listener.Dispose();
        }, Cancellation);

        var channel = BrokerChannel.ForUser(_world.User);
        while (await channel.ConnectAsync(Cancellation) is { } connection)
        {
            await using (connection)
            {
                Assert.Equal(-1, connection.ReadByte());
            }
        }

        await closing;
    }

    /// <summary>Between the question who listens and the moment the broker starts, somebody else can be faster.</summary>
    [Fact]
    public void A_name_that_was_taken_in_the_last_moment_is_explained()
    {
        using var stranger = _world.Occupy(_ => null);

        var refused = Assert.Throws<BrokerChannelException>(BrokerChannel.ForUser(_world.User).Listen);

        Assert.Contains($"Another program already serves the pipe {_world.Address}", refused.Message);
    }

    /// <summary>
    /// The name is free only after the last request has ended. So the request is ended with the keys, and the provider, which
    /// here answers much later than any timeout, does not hold up the new broker.
    /// </summary>
    [Fact]
    public async Task A_second_unlock_ends_the_request_that_still_runs_and_gets_the_name()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => new FakeResponse(200, "{}") { Delay = TimeSpan.FromMinutes(5) };
        var vault = _world.Vault(() => [_world.ProfileFor(upstream.Origin)]);
        var first = await _world.UnlockAsync(vault);
        var running = first.ForwardAsync();
        while (upstream.Requests.Count == 0)
        {
            await Task.Delay(10, Cancellation);
        }

        var second = await _world.UnlockAsync(
            vault, adjust: environment => environment with { HandoverTimeout = TimeSpan.FromSeconds(2) });

        // Without an answer, so that the client asks again and finds the new broker.
        await Assert.ThrowsAsync<HttpRequestException>(() => running);
        Assert.Equal(ExitCodes.Success, await first.Run);
        Assert.Single((await second.StatusAsync()).Profiles);

        // At no time do two brokers sign requests: the first one sent its only request before the second one had the name.
        Assert.Single(upstream.Requests);
        upstream.Respond = _ => new FakeResponse(200, "{}");
        Assert.Equal(200, (await second.ForwardAsync()).Status);
        Assert.Equal(2, upstream.Requests.Count);
    }

    /// <summary>A broker that takes over asks again and again whether the name is free, also while the old one closes it.</summary>
    [Fact]
    public async Task The_name_is_free_after_the_stop_even_when_clients_come_and_go_meanwhile()
    {
        for (var round = 0; round < 25; round++)
        {
            var broker = await UnlockAsync();
            using var done = new CancellationTokenSource();
            var visitors = Enumerable.Range(0, 3).Select(_ => OwnThread.RunAsync(() =>
            {
                while (!done.IsCancellationRequested)
                {
                    BrokerPipe.TryOpen(_world.Address, out var _)?.Dispose();
                }
            })).ToArray();

            broker.Daemon.RequestStop("test");
            await broker.Run;
            await done.CancelAsync();
            await Task.WhenAll(visitors);

            Assert.False(_world.IsAddressTaken, $"Something still has the name after round {round}");
        }
    }

    private NamedPipeServerStream CreateOwnPipe()
    {
        var security = new PipeSecurity();
        security.SetOwner(BrokerPipe.OwnAccount);
        security.AddAccessRule(new PipeAccessRule(BrokerPipe.OwnAccount, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            _world.Address, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.None, 0, 0, security);
    }

    private Task<RunningTestBroker> UnlockAsync() => _world.UnlockAsync(
        _world.Vault(_world.ProfileFor("http://127.0.0.1:9")),
        adjust: environment => environment with { HandoverTimeout = TimeSpan.FromSeconds(1) });
}
