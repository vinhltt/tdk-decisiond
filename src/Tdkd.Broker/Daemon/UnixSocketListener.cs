using System.Net.Sockets;
using System.Runtime.Versioning;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Tdkd.Broker.Update;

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
    // The file as it was right after the socket was bound. Null when it was gone by then, and so this socket is too.
    private readonly (ulong Device, ulong Inode)? _file = UnixFile.IdentityOf(path);

    private bool _isHandedOver;

    /// <summary>
    /// A client follows the path in the same way, so whatever keeps this process from finding the file keeps it out as well.
    /// </summary>
    public bool IsReachable => _file is not null && UnixFile.IdentityOf(path) == _file;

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
        if (IsReachable)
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
