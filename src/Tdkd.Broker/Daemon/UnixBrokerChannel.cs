using System.Net.Sockets;
using System.Runtime.Versioning;

namespace Tdkd.Broker.Daemon;

/// <summary>A Unix socket in a directory that belongs to the user alone.</summary>
[UnsupportedOSPlatform("windows")]
internal sealed class UnixBrokerChannel(string socketPath) : IBrokerChannel
{
    public bool CanReplaceListener => true;

    public async ValueTask<Stream?> ConnectAsync(CancellationToken cancellationToken)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken);
            return SocketPeer.Of(socket) is { IsThisUser: true }
                ? new NetworkStream(socket, ownsSocket: true)
                : throw new UntrustedListenerException();
        }
        catch (SocketException)
        {
            socket.Dispose();
            return null;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public IBrokerListener Listen() =>
        new UnixSocketListener(BrokerSocket.Bind(socketPath), socketPath, account => account == SocketPeer.OwnAccount);
}
