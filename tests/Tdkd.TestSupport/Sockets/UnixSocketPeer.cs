using System.Buffers.Binary;
using System.Net.Sockets;

namespace Tdkd.TestSupport.Sockets;

/// <summary>Asks the Linux kernel which process listens on a Unix socket.</summary>
public static class UnixSocketPeer
{
    private const int SocketLevel = 1; // SOL_SOCKET
    private const int PeerCredentials = 17; // SO_PEERCRED, filled with struct ucred { pid, uid, gid }

    /// <exception cref="SocketException">Nothing listens there.</exception>
    public static int ProcessIdOf(string socketPath)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Connect(new UnixDomainSocketEndPoint(socketPath));
        Span<byte> credentials = stackalloc byte[12];
        socket.GetRawSocketOption(SocketLevel, PeerCredentials, credentials);
        return BinaryPrimitives.ReadInt32LittleEndian(credentials);
    }
}
