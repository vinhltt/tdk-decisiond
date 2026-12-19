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
            if (BrokerPipe.TryOpen(pipeName, out var error) is { } connection)
            {
                if (BrokerPipe.OwnerOf(connection) == BrokerPipe.OwnAccount)
                {
                    return connection;
                }

                await connection.DisposeAsync();
                throw new UntrustedListenerException();
            }

            switch (error)
            {
                case BrokerPipe.NotFound:
                    return null;

                case BrokerPipe.AccessDenied:
                    // A broker of this user lets this user in.
                    throw new UntrustedListenerException();

                default:
                    // Something has the name. A broker that is stopping keeps it until its last request has ended.
                    await Task.Delay(BusyPause, cancellationToken);
                    break;
            }
        }
    }

    public IBrokerListener Listen() => PipeListener.Claim(pipeName, [BrokerPipe.OwnAccount]);
}
