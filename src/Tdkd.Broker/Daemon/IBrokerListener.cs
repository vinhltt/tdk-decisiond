using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Tdkd.Broker.Daemon;

/// <summary>
/// The address a daemon serves, and the only judge of who may use it. Linux and macOS use a Unix socket; a system with
/// another transport implements this interface and leaves the daemon as it is.
/// </summary>
internal interface IBrokerListener : IDisposable
{
    /// <summary>Adds the address to a server that is being built.</summary>
    /// <param name="configure">Sets up the protocol and the check of every connection. It must run before anything is read.</param>
    void AddTo(IWebHostBuilder server, Action<ListenOptions> configure);

    /// <summary>
    /// Returns who is at the other end when they may use the broker, and null otherwise. The daemon drops a connection that
    /// is not admitted before it reads a byte of it.
    /// </summary>
    BrokerPeer? Admit(ConnectionContext connection);

    /// <summary>
    /// False once the address no longer leads to this listener, so that no new caller can get to it. The file of a Unix
    /// socket can be removed or replaced while the socket is open. An address that stays with the process that took it, such
    /// as a pipe of Windows, is never lost, so a listener does not have to say anything.
    /// </summary>
    /// <remarks>Called from a timer, so it must not throw.</remarks>
    bool IsReachable => true;

    /// <summary>
    /// Gives the address up. The daemon calls this last, because others take a free address as the sign that it has stopped.
    /// Until then they can connect, and get no answer. An address that a newer broker already uses is left alone.
    /// </summary>
    void Release();
}
