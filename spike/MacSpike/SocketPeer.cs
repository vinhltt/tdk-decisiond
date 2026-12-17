using System.Buffers.Binary;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace Tdkd.Broker.Daemon;

/// <summary>Candidate for the macOS side of the product type with the same name and members.</summary>
internal readonly partial record struct SocketPeer(int ProcessId, uint UserId)
{
    private const int LocalLevel = 0; // SOL_LOCAL
    private const int PeerCredentials = 1; // LOCAL_PEERCRED: struct xucred
    private const int PeerProcess = 2; // LOCAL_PEERPID: pid_t
    private const int CredentialsSize = 76;
    private const int UserIdOffset = 4;

    private const int WorkingDirectoryFlavor = 9; // PROC_PIDVNODEPATHINFO
    private const int PathInfoSize = 2352; // struct proc_vnodepathinfo
    private const int PathOffset = 152; // pvi_cdir.vip_path
    private const int MaxPath = 1024;

    public static SocketPeer? Of(Socket socket)
    {
        Span<byte> credentials = stackalloc byte[CredentialsSize];
        Span<byte> process = stackalloc byte[sizeof(int)];
        try
        {
            if (socket.GetRawSocketOption(LocalLevel, PeerCredentials, credentials) != CredentialsSize
                || BinaryPrimitives.ReadUInt32LittleEndian(credentials) != 0
                || socket.GetRawSocketOption(LocalLevel, PeerProcess, process) != sizeof(int))
            {
                return null;
            }
        }
        catch (SocketException exception)
        {
            Console.Error.WriteLine($"peer: {exception.SocketErrorCode} ({exception.NativeErrorCode})");
            return null;
        }

        return new SocketPeer(
            BinaryPrimitives.ReadInt32LittleEndian(process),
            BinaryPrimitives.ReadUInt32LittleEndian(credentials[UserIdOffset..]));
    }

    public string? WorkingDirectory()
    {
        var info = new byte[PathInfoSize];
        if (proc_pidinfo(ProcessId, WorkingDirectoryFlavor, 0, ref info[0], info.Length) != info.Length)
        {
            return null;
        }

        var path = info.AsSpan(PathOffset, MaxPath);
        return Encoding.UTF8.GetString(path[..path.IndexOf((byte)0)]);
    }

    public static (int Result, uint User, uint Group) PeerByFunction(Socket socket)
    {
        var result = getpeereid((int)socket.Handle, out var user, out var group);
        return (result, user, group);
    }

    [LibraryImport("libc", SetLastError = true)]
    private static partial int proc_pidinfo(int process, int flavor, ulong argument, ref byte buffer, int size);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int getpeereid(int socket, out uint user, out uint group);
}
