using System.Net.Sockets;
using System.Runtime.Versioning;

namespace Tdkd.Broker.Daemon;

/// <summary>A Unix socket in a directory that belongs to the user alone.</summary>
[UnsupportedOSPlatform("windows")]
internal sealed class UnixBrokerChannel(string socketPath) : IBrokerChannel
{
    private static readonly TimeSpan BusyPause = TimeSpan.FromMilliseconds(20);

    public bool CanReplaceListener => true;

    public string? Problem { get; } = BrokerSocket.ProblemWith(socketPath);

    /// <remarks>
    /// macOS refuses a connection in the same way when nobody listens any more and when a program that hangs has a full queue of
    /// callers. A broker that was killed leaves the file of its socket behind as well, so the file proves nothing. Without it,
    /// nobody is there.
    /// </remarks>
    public bool MayHideBroker => OperatingSystem.IsMacOS() && File.Exists(socketPath);

    public async ValueTask<Stream?> ConnectAsync(CancellationToken cancellationToken)
    {
        if (Problem is not null)
        {
            return null;
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancellationToken);
                return SocketPeer.Of(socket) is { IsThisUser: true }
                    ? new NetworkStream(socket, ownsSocket: true)
                    : throw new UntrustedListenerException();
            }
            catch (SocketException exception) when (MeansNobodyListens(exception))
            {
                socket.Dispose();
                return null;
            }
            catch (SocketException exception) when (exception.SocketErrorCode == SocketError.WouldBlock)
            {
                // More callers wait than the listener has room for. One that hangs never gets to them.
                socket.Dispose();
            }
            catch (SocketException exception)
            {
                socket.Dispose();

                // The runtime has no word of its own for a path that leads through a file or in a circle.
                throw new BrokerChannelException(
                    exception.SocketErrorCode == SocketError.SocketError ? "The path cannot be followed" : exception.Message,
                    exception);
            }
            catch
            {
                socket.Dispose();
                throw;
            }

            await Task.Delay(BusyPause, cancellationToken);
        }
    }

    public async ValueTask<IDisposable?> ReserveAsync(CancellationToken cancellationToken)
    {
        var directory = BrokerSocket.PrepareDirectory(socketPath);
        while (true)
        {
            try
            {
                if (DirectoryLock.TryTake(directory) is { } reservation)
                {
                    return reservation;
                }
            }
            catch (IOException exception)
            {
                throw new BrokerChannelException($"The socket directory cannot be used: {directory}", exception);
            }

            await Task.Delay(BusyPause, cancellationToken);
        }
    }

    public IBrokerListener Listen() =>
        new UnixSocketListener(BrokerSocket.Bind(socketPath), socketPath, account => account == SocketPeer.OwnAccount);

    /// <summary>
    /// True for the two answers by which the system says that nobody is there: there is no such file (ENOENT), or no program
    /// listens on it (ECONNREFUSED). After any other one, a broker may well be there.
    /// </summary>
    /// <remarks>
    /// On macOS the second one leaves a doubt; see <see cref="MayHideBroker"/>. A broker that was replaced for that reason wipes
    /// its keys as soon as it runs again; see <see cref="KeyUse"/>.
    /// </remarks>
    private static bool MeansNobodyListens(SocketException exception) =>
        exception.SocketErrorCode is SocketError.AddressNotAvailable or SocketError.ConnectionRefused;
}
