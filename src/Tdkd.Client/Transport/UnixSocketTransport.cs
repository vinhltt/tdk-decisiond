using System.Net.Sockets;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Transport;

/// <summary>The broker's Unix socket on Linux and macOS.</summary>
internal sealed class UnixSocketTransport(BrokerTrust trust) : IBrokerTransport
{
    public async Task<ConnectResult> ConnectAsync(BrokerAddress address, CancellationToken cancellationToken)
    {
        var isAccepted = false;
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(address.Location), cancellationToken);
            RequireTrustedListener(address, socket);
            isAccepted = true;
            return new ConnectResult(new NetworkStream(socket, ownsSocket: true), null);
        }
        catch (SocketException exception) when (exception.SocketErrorCode == SocketError.AccessDenied)
        {
            return new ConnectResult(null, $"this user may not use the socket {SafeText.OneLine(address.Location)}");
        }
        catch (SocketException)
        {
            return ConnectResult.NothingListens;
        }
        catch (ArgumentException)
        {
            return new ConnectResult(
                null, $"the socket path {SafeText.OneLine(address.Location)} is longer than the system allows");
        }
        finally
        {
            if (!isAccepted)
            {
                socket.Dispose();
            }
        }
    }

    private void RequireTrustedListener(BrokerAddress address, Socket socket)
    {
        if (!trust.Accepts(address.Level, SocketPeer.UserIdOf(socket), out var expected))
        {
            throw new ClientException(
                ExitCodes.BrokerLocked,
                $"refused the socket {SafeText.OneLine(address.Location)}: it is not served by {expected}, so it is not your "
                + "broker. Nothing was sent. Tell the user about it");
        }
    }
}
