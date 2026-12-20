using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>Taking the address over from whatever listens there, also on a system that does not let go of an address.</summary>
/// <remarks>The second kind is only imitated here. The real one is checked on Windows, with the pipe itself.</remarks>
[UnsupportedOSPlatform("windows")]
public sealed class BrokerChannelTests : IAsyncDisposable
{
    private readonly BrokerWorld _world = new();
    private readonly TemporaryDirectory _directory = new();

    public BrokerChannelTests() => Assert.SkipWhen(OperatingSystem.IsWindows(), "These tests replace a socket; the pipe of Windows has its own");

    public async ValueTask DisposeAsync()
    {
        await _world.DisposeAsync();
        _directory.Dispose();
    }

    [Fact]
    public async Task Nothing_listens_at_a_free_address_and_the_next_listener_is_reached()
    {
        var channel = new UnixBrokerChannel(_directory.PathOf("run", "broker.sock"));
        Assert.Null(await channel.ConnectAsync(TestContext.Current.CancellationToken));
        Assert.Equal(ListenerKind.None, (await RunningBroker.FindAsync(channel, TimeSpan.FromSeconds(5))).Kind);

        var broker = await _world.UnlockAsync(
            _world.Vault(_world.ProfileFor("http://127.0.0.1:9")),
            adjust: environment => environment with { OpenChannel = _ => channel });

        await using var connection = await channel.ConnectAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(connection);
        Assert.True(channel.CanReplaceListener);
        Assert.False(broker.Run.IsCompleted);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_stranger_that_keeps_the_address_stops_unlock(bool hasOtherAccount)
    {
        using var stranger = new Responder(_directory.PathOf("stranger.sock"), _ => "sample");
        var channel = new HeldChannel(stranger.Path) { RefusesListener = hasOtherAccount };

        var refused = await Assert.ThrowsAsync<UnlockRefusedException>(() => UnlockAsync(channel));

        Assert.Equal(ExitCodes.InternalError, refused.ExitCode);
        Assert.Contains("End that program", refused.Message);
        Assert.False(channel.WasTaken);
        Assert.False(_world.Passphrase.IsIn(stranger.Heard) || _world.Key.IsIn(stranger.Heard), "A secret was sent");
        Assert.Equal(hasOtherAccount, stranger.Heard.Length == 0);
    }

    [Fact]
    public async Task A_broker_that_does_not_stop_and_keeps_the_address_stops_unlock()
    {
        using var broker = new Responder(_directory.PathOf("old.sock"), AnswerStatusOnly);
        var channel = new HeldChannel(broker.Path);

        var refused = await Assert.ThrowsAsync<UnlockRefusedException>(() => UnlockAsync(channel));

        Assert.Equal(ExitCodes.InternalError, refused.ExitCode);
        Assert.Contains("did not stop when asked", refused.Message);
        Assert.Contains("POST /lock", broker.Heard);
        Assert.False(channel.WasTaken);
    }

    [Fact]
    public async Task A_broker_that_does_not_stop_is_replaced_where_the_system_allows_it()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_world.Address)!);
        using var old = new Responder(_world.Address, AnswerStatusOnly);

        var broker = await _world.UnlockAsync(_world.Vault(_world.ProfileFor("http://127.0.0.1:9")));

        Assert.Contains(broker.Terminal.Shown, line => line.Contains("did not stop when asked. Its socket is replaced"));
        Assert.Equal(BrokerWorld.Profile, Assert.Single((await broker.StatusAsync()).Profiles).Name);
    }

    [Fact]
    public async Task A_broker_that_stops_when_asked_frees_the_address_for_the_next_one()
    {
        var channel = new HeldChannel(_world.Address);
        var first = await _world.UnlockAsync(_world.Vault(_world.ProfileFor("http://127.0.0.1:9")));

        var second = await _world.UnlockAsync(
            _world.Vault(_world.ProfileFor("http://127.0.0.1:9")),
            adjust: environment => environment with { OpenChannel = _ => channel });

        Assert.Equal(ExitCodes.Success, await first.Run);
        Assert.True(channel.WasTaken);
        Assert.Single((await second.StatusAsync()).Profiles);
    }

    /// <remarks>
    /// Everything that listens in these tests answers at once, so the usual time to wait costs nothing. A short one would make
    /// a broker on a busy machine look like a program that does not answer.
    /// </remarks>
    private Task<RunningTestBroker> UnlockAsync(IBrokerChannel channel) => _world.UnlockAsync(
        _world.Vault(_world.ProfileFor("http://127.0.0.1:9")), adjust: environment => environment with { OpenChannel = _ => channel });

    private static string AnswerStatusOnly(string request)
    {
        if (!request.StartsWith("GET /status", StringComparison.Ordinal))
        {
            return $"HTTP/1.1 500 Sample\r\n{BrokerProtocol.VersionHeader}: {BrokerProtocol.Version}\r\n"
                + "Content-Length: 0\r\nConnection: close\r\n\r\n";
        }

        var status = JsonSerializer.Serialize(
            new BrokerStatus { Version = "0.0.0", Protection = ProtectionLevel.L1, Profiles = [] },
            ContractsJsonContext.Default.BrokerStatus);
        return $"HTTP/1.1 200 OK\r\n{BrokerProtocol.VersionHeader}: {BrokerProtocol.Version}\r\n"
            + $"Content-Length: {Encoding.UTF8.GetByteCount(status)}\r\nConnection: close\r\n\r\n{status}";
    }

    /// <summary>An address that stays with its listener until that one ends, as a pipe of Windows does.</summary>
    private sealed class HeldChannel(string path) : IBrokerChannel
    {
        private readonly UnixBrokerChannel _socket = new(path);

        /// <summary>Acts as if the listener ran under another account.</summary>
        public bool RefusesListener { get; init; }

        public bool WasTaken { get; private set; }

        public bool CanReplaceListener => false;

        public ValueTask<Stream?> ConnectAsync(CancellationToken cancellationToken) =>
            RefusesListener ? throw new UntrustedListenerException() : _socket.ConnectAsync(cancellationToken);

        public IBrokerListener Listen()
        {
            WasTaken = true;
            return _socket.Listen();
        }
    }

    /// <summary>Answers every request on a socket with a prepared text.</summary>
    private sealed class Responder : IDisposable
    {
        private readonly Socket _socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        private readonly StringBuilder _heard = new();
        private readonly Func<string, string> _answer;

        public Responder(string path, Func<string, string> answer)
        {
            Path = path;
            _answer = answer;
            _socket.Bind(new UnixDomainSocketEndPoint(path));
            _socket.Listen();
            _ = Task.Run(ServeAsync);
        }

        public string Path { get; }

        public string Heard
        {
            get
            {
                lock (_heard)
                {
                    return _heard.ToString();
                }
            }
        }

        public void Dispose() => _socket.Dispose();

        private async Task ServeAsync()
        {
            var buffer = new byte[8192];
            try
            {
                while (true)
                {
                    using var connection = await _socket.AcceptAsync();
                    var request = Encoding.ASCII.GetString(buffer, 0, await connection.ReceiveAsync(buffer));
                    lock (_heard)
                    {
                        _heard.Append(request);
                    }

                    if (request.Length > 0)
                    {
                        await connection.SendAsync(Encoding.UTF8.GetBytes(_answer(request)));
                    }
                }
            }
            catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
            {
                // The test is over, or a caller left early.
            }
        }
    }
}
