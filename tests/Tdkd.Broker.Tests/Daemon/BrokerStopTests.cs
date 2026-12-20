using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport.Sockets;
using Tdkd.TestSupport.Upstream;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>
/// Whoever asks a broker to stop takes a free address as the sign that it has. So the address gets free last, and by then
/// nobody waits for the broker any more.
/// </summary>
public sealed class BrokerStopTests : IAsyncDisposable
{
    private const int AnswerSize = 4 * 1024 * 1024;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    /// <summary>What a process needs at the most for its last steps. A client that does not read would take all of the drain time.</summary>
    private static readonly TimeSpan AtOnce = BrokerDaemon.DrainTime / 5;

    private readonly BrokerWorld _world = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private IBrokerChannel Address => BrokerChannel.ForUser(_world.User);

    public ValueTask DisposeAsync() => _world.DisposeAsync();

    [Fact]
    public async Task A_broker_has_stopped_when_lock_says_so_although_a_client_does_not_read_its_answer()
    {
        await using var upstream = await StartUpstreamAsync();
        var broker = await UnlockAsync(upstream.Origin);
        await using var client = await AskWithoutReadingAsync();
        var locking = Stopwatch.StartNew();

        Assert.Equal(StopOutcome.Stopped, await RunningBroker.StopAsync(Address, TimeSpan.FromSeconds(5)));

        await broker.Run.WaitAsync(AtOnce, Token);
        Assert.True(locking.Elapsed < BrokerDaemon.DrainTime, $"The broker needed {locking.Elapsed} to stop");
    }

    [Fact]
    public async Task A_second_unlock_takes_over_although_a_client_does_not_read_its_answer()
    {
        await using var upstream = await StartUpstreamAsync();
        var first = await UnlockAsync(upstream.Origin);
        await using var client = await AskWithoutReadingAsync();

        var second = await UnlockAsync(upstream.Origin);

        await first.Run.WaitAsync(AtOnce, Token);
        Assert.DoesNotContain("did not stop", second.Terminal.Screen);
        Assert.Equal(1, Assert.Single(Assert.Single((await second.StatusAsync()).Profiles).Bindings).Budget.RequestsUsed);
    }

    /// <summary>It must not wait for an answer that nobody will give.</summary>
    [Fact]
    public async Task Who_connects_while_a_broker_stops_is_turned_away()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "A pipe takes no connection that nobody is there to serve");
        await using var upstream = await StartUpstreamAsync();
        var broker = await UnlockAsync(upstream.Origin);
        await using var lingering = await AskWithoutReadingAsync();
        broker.Daemon.RequestStop("test");
        await Task.Delay(200, Token);
        Assert.False(broker.Run.IsCompleted, "The broker did not wait for the client that does not read");

        await using var late = await LocalAddress.ConnectAsync(_world.Address, Token);
        await late.WriteAsync(Request("GET", BrokerProtocol.StatusPath), Token);

        Assert.Equal(0, await ReadOrBreakAsync(late).WaitAsync(BrokerDaemon.DrainTime, Token));
    }

    /// <summary>The socket is looked for under another name, because the broker removes its file.</summary>
    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task Nothing_listens_any_more_once_a_broker_has_stopped()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The name of a pipe is free only when nothing listens on it");
        var broker = await UnlockAsync();
        var moved = _world.Address + "2";
        File.Move(_world.Address, moved);

        broker.Daemon.RequestStop("test");
        await broker.Run.WaitAsync(Patience, Token);

        var refused = await Assert.ThrowsAsync<SocketException>(() => LocalAddress.ConnectAsync(moved, Token));
        Assert.Equal(SocketError.ConnectionRefused, refused.SocketErrorCode);
    }

    /// <summary>
    /// The number of a closed socket goes to the next file that is opened. Who closes it a second time closes that file.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [UnsupportedOSPlatform("windows")]
    public async Task A_broker_that_cannot_start_closes_its_socket_exactly_once(bool isServerFailing)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has a pipe instead");
        var moved = _world.Address + "2";
        for (var round = 0; round < 10; round++)
        {
            await StartInVainAsync(isServerFailing, moved);
            var opened = Enumerable.Range(0, 20).Select(_ => File.OpenRead("/dev/null")).ToList();
            GC.Collect();
            GC.WaitForPendingFinalizers();

            Assert.All(opened, file => Assert.Equal(-1, file.ReadByte()));
            opened.ForEach(file => file.Dispose());
            await Assert.ThrowsAsync<SocketException>(() => LocalAddress.ConnectAsync(moved, Token));
            File.Delete(moved);
        }
    }

    /// <summary>The broker that takes over has asked for the numbers already when the last question is counted.</summary>
    [Fact]
    public async Task A_question_that_comes_while_another_broker_takes_over_is_counted()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        var first = await UnlockAsync(upstream.Origin);
        Assert.Equal(200, (await first.ForwardAsync()).Status);
        var connections = 0;
        var channel = new ObservedChannel(Address, async () =>
        {
            // Two of them ask for the status, and the third one tells the broker to stop.
            if (++connections == 3)
            {
                Assert.Equal(200, (await first.ForwardAsync()).Status);
            }
        });

        var second = await UnlockAsync(upstream.Origin, channel);

        Assert.True(connections > 2);
        Assert.Equal(2, Assert.Single(Assert.Single((await second.StatusAsync()).Profiles).Bindings).Budget.RequestsUsed);
    }

    /// <summary>It was canceled, and its estimate stays. So the count is complete only after it has ended.</summary>
    [Fact]
    public async Task What_the_last_status_counts_includes_the_questions_that_were_canceled()
    {
        await using var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => new FakeResponse(200, "{}") { Delay = TimeSpan.FromMinutes(1) };
        var broker = await UnlockAsync(upstream.Origin);
        var waiting = Enumerable.Range(0, 20).Select(_ => broker.ForwardAsync()).ToList();
        while (upstream.Requests.Count < waiting.Count)
        {
            await Task.Delay(10, Token);
        }

        var (outcome, last) = await RunningBroker.TakeOverAsync(Address, Patience);

        Assert.Equal(StopOutcome.Stopped, outcome);
        var budget = Assert.Single(Assert.Single(last!.Profiles).Bindings).Budget;
        Assert.Equal((waiting.Count, waiting.Count * """{"model":"sample-1"}""".Length), (budget.RequestsUsed, budget.InputTokensUsed));
        foreach (var question in waiting)
        {
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => question);
        }
    }

    /// <summary>An older broker does not know that it is asked for more, and an older unlock does not ask.</summary>
    [Fact]
    public async Task Brokers_that_know_nothing_of_a_last_status_still_stop()
    {
        using (_world.OccupyUntilLock())
        {
            Assert.Null((await RunningBroker.TakeOverAsync(Address, Patience)).LastStatus);
        }

        var broker = await UnlockAsync();
        var answer = await broker.LockAsync();

        Assert.True(answer is null or { Status: 204, Body: "" });
        Assert.Equal(ExitCodes.Success, await broker.Run.WaitAsync(Patience, Token));
    }

    private static async Task<FakeUpstream> StartUpstreamAsync()
    {
        var upstream = await FakeUpstream.StartAsync();
        upstream.Respond = _ => new FakeResponse(200, new string('s', AnswerSize));
        return upstream;
    }

    private Task<RunningTestBroker> UnlockAsync(string origin = "http://127.0.0.1:9", IBrokerChannel? channel = null) =>
        _world.UnlockAsync(
            _world.Vault(() => [_world.ProfileFor(origin, budget: new BudgetLimit(null, long.MaxValue))]),
            adjust: environment => environment with
            {
                OpenChannel = user => channel ?? BrokerChannel.ForUser(user),
                Limits = environment.Limits with { MaxResponseBytes = 2 * AnswerSize, UpstreamTimeout = TimeSpan.FromMinutes(2) },
            });

    /// <summary>Returns once the broker has the answer and cannot get rid of it.</summary>
    private async Task<Stream> AskWithoutReadingAsync()
    {
        var connection = await LocalAddress.ConnectAsync(_world.Address, Token);
        await connection.WriteAsync(
            Request(
                "POST", BrokerProtocol.ForwardPath, """{"model":"sample-1"}""",
                $"{BrokerProtocol.ProfileHeader}: {BrokerWorld.Profile}", $"{BrokerProtocol.BindingHeader}: {BrokerWorld.Endpoint}",
                $"{BrokerProtocol.UpstreamMethodHeader}: POST", $"{BrokerProtocol.UpstreamPathHeader}: {BrokerWorld.Path}"),
            Token);
        while (!_world.AuditText.Contains("\"forward\"", StringComparison.Ordinal))
        {
            await Task.Delay(10, Token);
        }

        return connection;
    }

    private static byte[] Request(string method, string path, string body = "", params string[] headers) =>
        Encoding.ASCII.GetBytes(string.Join("\r\n", [
            $"{method} {path} HTTP/1.1", "Host: sample", $"{BrokerProtocol.VersionHeader}: {BrokerProtocol.Version}",
            $"Content-Length: {body.Length}", .. headers, "", body]));

    /// <returns>Zero when the connection was closed, in whatever way.</returns>
    private static async Task<int> ReadOrBreakAsync(Stream connection)
    {
        try
        {
            return await connection.ReadAsync(new byte[1024], Token);
        }
        catch (IOException)
        {
            return 0;
        }
    }

    [UnsupportedOSPlatform("windows")]
    private async Task StartInVainAsync(bool isServerFailing, string moved)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_world.Address)!);
        using var payload = new VaultPayload();
        var routes = RouteTable.Freeze(payload, []);
        using var keys = new KeyStore();
        using var clients = new UpstreamClients(routes, () => [], ForwardLimits.Default);
        using var listener = new UnixSocketListener(BrokerSocket.Bind(_world.Address), _world.Address, _ => true);
        File.Move(_world.Address, moved);
        var parts = new DaemonParts(
            routes, keys, clients, new InMemoryBudgetLedger(TimeProvider.System), new FullDisk(), ForwardLimits.Default,
            TimeProvider.System);

        await Assert.ThrowsAnyAsync<Exception>(() => BrokerDaemon.StartAsync(
            parts, isServerFailing ? new BrokenListener(listener, _world.Address) : listener, DaemonPolicy.ForService));
    }

    private sealed class FullDisk : IAuditLog
    {
        public void Write(AuditEntry entry) => throw new IOException("sample");
    }

    /// <summary>Has a second address that cannot be used, which the server finds out after it took the first one.</summary>
    private sealed class BrokenListener(IBrokerListener listener, string path) : IBrokerListener
    {
        public void AddTo(IWebHostBuilder server, Action<ListenOptions> configure)
        {
            listener.AddTo(server, configure);
            server.ConfigureKestrel(options => options.ListenUnixSocket(Path.Combine(path, "sample")));
        }

        public BrokerPeer? Admit(ConnectionContext connection) => listener.Admit(connection);

        public void Release() => listener.Release();

        public void Dispose()
        {
        }
    }

    /// <summary>The address of a broker, and a moment before every connection to it.</summary>
    private sealed class ObservedChannel(IBrokerChannel address, Func<Task> connecting) : IBrokerChannel
    {
        public bool CanReplaceListener => address.CanReplaceListener;

        public async ValueTask<Stream?> ConnectAsync(CancellationToken cancellationToken)
        {
            await connecting();
            return await address.ConnectAsync(cancellationToken);
        }

        public ValueTask<IDisposable?> ReserveAsync(CancellationToken cancellationToken) => address.ReserveAsync(cancellationToken);

        public IBrokerListener Listen() => address.Listen();
    }
}
