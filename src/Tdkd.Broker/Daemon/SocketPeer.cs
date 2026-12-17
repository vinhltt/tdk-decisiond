using System.Buffers.Binary;
using System.Net.Sockets;
using Tdkd.Broker.Hardening;

namespace Tdkd.Broker.Daemon;

/// <summary>Who is at the other end of a Unix socket connection, as the kernel recorded it.</summary>
internal readonly record struct SocketPeer(int ProcessId, uint UserId)
{
    private const int SocketLevel = 1; // SOL_SOCKET
    private const int PeerOption = 17; // SO_PEERCRED
    private const int PeerSize = 12; // struct ucred: pid, uid, gid

    /// <summary>True when the process at the other end runs as the same user as this one.</summary>
    public bool IsThisUser => OperatingSystem.IsLinux() && UserId == LinuxProcess.EffectiveUserId;

    /// <summary>Returns null where the kernel cannot be asked; callers treat that as a stranger.</summary>
    public static SocketPeer? Of(Socket socket)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        Span<byte> peer = stackalloc byte[PeerSize];
        try
        {
            if (socket.GetRawSocketOption(SocketLevel, PeerOption, peer) != PeerSize)
            {
                return null;
            }
        }
        catch (SocketException)
        {
            return null;
        }

        return new SocketPeer(
            BinaryPrimitives.ReadInt32LittleEndian(peer), BinaryPrimitives.ReadUInt32LittleEndian(peer[4..]));
    }

    /// <summary>The directory the peer works in, or null when it cannot be read, for example after the peer ended.</summary>
    public string? WorkingDirectory()
    {
        try
        {
            return new FileInfo($"/proc/{ProcessId}/cwd").LinkTarget;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
