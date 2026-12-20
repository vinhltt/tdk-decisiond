using System.Buffers.Binary;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.Versioning;
using Tdkd.Broker.Platform.MacOS;
using Tdkd.Broker.Update;

namespace Tdkd.Broker.Daemon;

/// <summary>Who is at the other end of a Unix socket connection, as the kernel recorded it.</summary>
[UnsupportedOSPlatform("windows")]
internal readonly record struct SocketPeer(int ProcessId, uint UserId)
{
    private const int SocketLevel = 1; // SOL_SOCKET
    private const int PeerOption = 17; // SO_PEERCRED
    private const int PeerSize = 12; // struct ucred: pid, uid, gid

    /// <summary>The account of this process, in the form of <see cref="Account"/>.</summary>
    public static string OwnAccount => Text(UnixFile.CurrentUser);

    /// <summary>The user id in the form of <see cref="BrokerPeer.Account"/>.</summary>
    public string Account => Text(UserId);

    /// <summary>True when the process at the other end runs as the same user as this one.</summary>
    public bool IsThisUser => Account == OwnAccount;

    /// <summary>The same in the form that every system has in common.</summary>
    public BrokerPeer ToBrokerPeer() => new(ProcessId, Account, WorkingDirectory());

    /// <summary>Returns null where the kernel cannot be asked; callers treat that as a stranger.</summary>
    public static SocketPeer? Of(Socket socket)
    {
        Span<byte> peer = stackalloc byte[PeerSize];
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                return MacSocketPeer.Of(socket);
            }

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

    private static string Text(uint userId) => userId.ToString(CultureInfo.InvariantCulture);

    /// <summary>Null when it cannot be read, for example after the peer ended.</summary>
    private string? WorkingDirectory()
    {
        if (OperatingSystem.IsMacOS())
        {
            return MacSocketPeer.WorkingDirectoryOf(ProcessId);
        }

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
