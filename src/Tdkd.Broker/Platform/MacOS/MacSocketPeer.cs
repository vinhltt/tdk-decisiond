using System.Buffers.Binary;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Tdkd.Broker.Daemon;

namespace Tdkd.Broker.Platform.MacOS;

/// <summary>How macOS tells who is at the other end of a Unix socket.</summary>
[SupportedOSPlatform("macos")]
internal static partial class MacSocketPeer
{
    private const int LocalLevel = 0; // SOL_LOCAL
    private const int PeerCredentials = 1; // LOCAL_PEERCRED, filled with struct xucred { version, uid, ... }
    private const int PeerProcess = 2; // LOCAL_PEERPID
    private const int CredentialsSize = 76;
    private const uint CredentialsVersion = 0; // XUCRED_VERSION

    private const int WorkingDirectoryInfo = 9; // PROC_PIDVNODEPATHINFO
    private const int WorkingDirectoryInfoSize = 2352; // struct proc_vnodepathinfo
    private const int PathOffset = 152; // pvi_cdir.vip_path
    private const int MaxPathBytes = 1024;

    /// <summary>
    /// The user id is the one that the other end had when it connected. The process id is that of the process that used the
    /// other end last, which a program can influence, so it is fit for the log and not for a decision.
    /// </summary>
    /// <returns>Null when the answer has another form than expected.</returns>
    /// <exception cref="SocketException">The other end is gone.</exception>
    public static SocketPeer? Of(Socket socket)
    {
        Span<byte> credentials = stackalloc byte[CredentialsSize];
        Span<byte> process = stackalloc byte[sizeof(int)];
        return socket.GetRawSocketOption(LocalLevel, PeerCredentials, credentials) == CredentialsSize
            && BinaryPrimitives.ReadUInt32LittleEndian(credentials) == CredentialsVersion
            && socket.GetRawSocketOption(LocalLevel, PeerProcess, process) == sizeof(int)
                ? new SocketPeer(
                    BinaryPrimitives.ReadInt32LittleEndian(process),
                    BinaryPrimitives.ReadUInt32LittleEndian(credentials[sizeof(uint)..]))
                : null;
    }

    /// <returns>Null when it cannot be read, for example for a process of another user.</returns>
    public static string? WorkingDirectoryOf(int processId)
    {
        var info = new byte[WorkingDirectoryInfoSize];
        if (proc_pidinfo(processId, WorkingDirectoryInfo, 0, ref info[0], info.Length) != info.Length)
        {
            return null;
        }

        var path = info.AsSpan(PathOffset, MaxPathBytes);
        var length = path.IndexOf((byte)0);
        return length > 0 ? Encoding.UTF8.GetString(path[..length]) : null;
    }

    [LibraryImport("libc")]
    private static partial int proc_pidinfo(int process, int flavor, ulong argument, ref byte buffer, int size);
}
