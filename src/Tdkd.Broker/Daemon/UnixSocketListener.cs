using System.Net.Sockets;
using System.Runtime.Versioning;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Tdkd.Broker.Daemon;

/// <summary>Serves a Unix socket and admits callers by the user id that the kernel recorded for them.</summary>
/// <param name="socket">Bound by <see cref="BrokerSocket"/> and not listening yet.</param>
/// <param name="admits">
/// Decides which account may use the broker, in the form of <see cref="BrokerPeer.Account"/>. The permissions of the socket keep most others out already; this holds even if those are
/// changed later.
/// </param>
[UnsupportedOSPlatform("windows")]
internal sealed class UnixSocketListener(Socket socket, string path, Func<string, bool> admits) : IBrokerListener
{
    private bool _isHandedOver;

    public void AddTo(IWebHostBuilder server, Action<ListenOptions> configure) => server.ConfigureKestrel(
        options => options.ListenHandle((ulong)socket.SafeHandle.DangerousGetHandle(), configure));

    public void HandOver()
    {
        socket.SafeHandle.SetHandleAsInvalid();
        _isHandedOver = true;
    }

    public BrokerPeer? Admit(ConnectionContext connection) =>
        connection.Features.Get<IConnectionSocketFeature>()?.Socket is { } connected
        && SocketPeer.Of(connected) is { } peer
        && admits(peer.Account)
            ? peer.ToBrokerPeer()
            : null;

    public void Release()
    {
        if (BrokerSocket.BelongsToThisProcess(path))
        {
            File.Delete(path);
        }
    }

    public void Dispose()
    {
        // A socket without its handle must not be disposed: it would wait forever for the handle to be released.
        if (!_isHandedOver)
        {
            socket.Dispose();
        }
    }
}
