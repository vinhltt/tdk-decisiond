using System.IO.Pipes;
using System.Runtime.Versioning;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Daemon;

/// <summary>A named pipe of Windows that belongs to the current user.</summary>
[SupportedOSPlatform("windows")]
internal sealed class PipeBrokerChannel(string pipeName) : IBrokerChannel
{
    private static readonly TimeSpan BusyPause = TimeSpan.FromMilliseconds(20);

    public bool CanReplaceListener => false;

    public async ValueTask<Stream?> ConnectAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (TryConnect(out var isFree) is { } connection)
                {
                    return connection;
                }

                if (isFree)
                {
                    return null;
                }
            }
            catch (IOException)
            {
                // A broker that is stopping closes a connection as soon as it is made. Nobody can tell whose pipe it was.
            }

            // Something has the name. A broker that is stopping keeps it until its last request has ended.
            await Task.Delay(BusyPause, cancellationToken);
        }
    }

    public IBrokerListener Listen() => PipeListener.Claim(pipeName, [BrokerPipe.OwnAccount]);

    /// <param name="isFree">Whether no program has the name.</param>
    /// <returns>Null when no connection is possible at this moment.</returns>
    /// <exception cref="IOException">The listener has closed the connection already.</exception>
    private NamedPipeClientStream? TryConnect(out bool isFree)
    {
        var connection = BrokerPipe.TryOpen(pipeName, out var error);
        isFree = error == BrokerPipe.NotFound;
        if (connection is null)
        {
            // A broker of this user lets this user in.
            return error == BrokerPipe.AccessDenied ? throw new UntrustedListenerException() : null;
        }

        var isTrusted = false;
        try
        {
            isTrusted = BrokerPipe.OwnerOf(connection) == BrokerPipe.OwnAccount;
            return isTrusted ? connection : throw new UntrustedListenerException();
        }
        finally
        {
            if (!isTrusted)
            {
                connection.Dispose();
            }
        }
    }
}
