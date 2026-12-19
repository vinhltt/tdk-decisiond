using System.Net.Sockets;
using System.Runtime.Versioning;
using Tdkd.Broker.Daemon;
using Tdkd.Broker.Update;
using Tdkd.TestSupport;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>What the kernel says about the other end of a socket. Here this process has both ends.</summary>
[UnsupportedOSPlatform("windows")]
public sealed class SocketPeerTests : IDisposable
{
    private readonly TemporaryDirectory _directory = new();

    public SocketPeerTests() => Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows has pipes, which have their own tests");

    public void Dispose() => _directory.Dispose();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Both_ends_learn_the_user_the_process_and_where_it_runs(bool isServer)
    {
        using var listener = Listen();
        using var client = Connect();
        using var server = listener.Accept();

        var peer = SocketPeer.Of(isServer ? server : client);

        Assert.Equal(new SocketPeer(Environment.ProcessId, UnixFile.CurrentUser), peer);
        Assert.True(peer!.Value.IsThisUser);
        Assert.Equal(
            new BrokerPeer(Environment.ProcessId, SocketPeer.OwnAccount, Environment.CurrentDirectory), peer.Value.ToBrokerPeer());
    }

    /// <summary>The broker asks who listens before it sends anything, so the answer must not wait for the other side.</summary>
    [Fact]
    public void The_listener_is_known_before_it_accepts()
    {
        using var listener = Listen();
        using var client = Connect();

        Assert.Equal(Environment.ProcessId, SocketPeer.Of(client)?.ProcessId);
    }

    [Fact]
    public void A_socket_without_another_end_has_no_peer_of_this_user()
    {
        using var unconnected = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);

        Assert.NotEqual(true, SocketPeer.Of(unconnected)?.IsThisUser);
    }

    [Fact]
    public void Where_a_process_runs_is_unknown_once_it_has_ended()
    {
        // Larger than any process id that the systems give out.
        Assert.Null(new SocketPeer(int.MaxValue, UnixFile.CurrentUser).ToBrokerPeer().WorkingDirectory);
    }

    private Socket Listen()
    {
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(_directory.PathOf("sample.sock")));
        listener.Listen();
        return listener;
    }

    private Socket Connect()
    {
        var client = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        client.Connect(new UnixDomainSocketEndPoint(_directory.PathOf("sample.sock")));
        return client;
    }
}
