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

    /// <summary>Called once the server has started. From then on the server closes what it listens on.</summary>
    void HandOver();

    /// <summary>
    /// Returns who is at the other end when they may use the broker, and null otherwise. The daemon drops a connection that
    /// is not admitted before it reads a byte of it.
    /// </summary>
    BrokerPeer? Admit(ConnectionContext connection);

    /// <summary>
    /// Gives the address up while the server still answers on it, so that a broker that takes over sees a free address only
    /// when this one will not touch it any more. An address that a newer broker already uses is left alone.
    /// </summary>
    void Release();
}
