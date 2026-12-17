using System.Buffers.Binary;
using System.Net.Sockets;

namespace Tdkd.Client.Transport;

/// <summary>Asks the kernel who is at the other end of a Unix socket.</summary>
internal static class SocketPeer
{
    private const int SocketLevelLinux = 1; // SOL_SOCKET
    private const int PeerCredentialsLinux = 17; // SO_PEERCRED, filled with struct ucred { pid, uid, gid }
    private const int CredentialsSizeLinux = 12;

    private const int LocalLevelMac = 0; // SOL_LOCAL
    private const int PeerCredentialsMac = 1; // LOCAL_PEERCRED, filled with struct xucred { version, uid, ... }
    private const int CredentialsSizeMac = 76;

    // The user id is the second 32-bit field of both structures, and both systems run only on little-endian machines here.
    private const int UserIdOffset = 4;

    /// <summary>
    /// Returns the user id of the process that listens on the socket. The kernel recorded it when that process started to
    /// listen, so unlike the owner of the socket file it cannot be changed or replaced in between.
    /// </summary>
    public static uint UserIdOf(Socket connected)
    {
        var (level, option, size) = OperatingSystem.IsMacOS()
            ? (LocalLevelMac, PeerCredentialsMac, CredentialsSizeMac)
            : (SocketLevelLinux, PeerCredentialsLinux, CredentialsSizeLinux);
        Span<byte> credentials = stackalloc byte[size];
        var written = connected.GetRawSocketOption(level, option, credentials);
        return written == size
            ? BinaryPrimitives.ReadUInt32LittleEndian(credentials[UserIdOffset..])
            : throw new InvalidOperationException("The kernel returned no credentials for the socket");
    }
}
