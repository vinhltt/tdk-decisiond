using System.Buffers.Binary;
using System.Net.Sockets;

namespace Tdkd.TestSupport.Sockets;

/// <summary>Asks the kernel which process listens on a Unix socket.</summary>
public static class UnixSocketPeer
{
    private const int SocketLevelLinux = 1; // SOL_SOCKET
    private const int PeerCredentialsLinux = 17; // SO_PEERCRED, filled with struct ucred { pid, uid, gid }
    private const int CredentialsSizeLinux = 12;

    private const int LocalLevelMac = 0; // SOL_LOCAL
    private const int PeerProcessMac = 2; // LOCAL_PEERPID

    /// <exception cref="SocketException">Nothing listens there.</exception>
    public static int ProcessIdOf(string socketPath)
    {
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Connect(new UnixDomainSocketEndPoint(socketPath));
        var (level, option, size) = OperatingSystem.IsMacOS()
            ? (LocalLevelMac, PeerProcessMac, sizeof(int))
            : (SocketLevelLinux, PeerCredentialsLinux, CredentialsSizeLinux);
        Span<byte> answer = stackalloc byte[size];
        socket.GetRawSocketOption(level, option, answer);
        return BinaryPrimitives.ReadInt32LittleEndian(answer);
    }
}
