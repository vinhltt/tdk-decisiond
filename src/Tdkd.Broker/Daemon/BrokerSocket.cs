using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text;

namespace Tdkd.Broker.Daemon;

/// <summary>Creates the Unix socket the broker listens on. It starts out reachable by its owner only.</summary>
[UnsupportedOSPlatform("windows")]
internal static class BrokerSocket
{
    // sun_path holds 108 bytes on Linux and 104 on macOS, including the terminating zero.
    private static readonly int MaxPathBytes = OperatingSystem.IsMacOS() ? 103 : 107;

    private const UnixFileMode OwnerDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private const UnixFileMode OwnerSocket = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    /// <summary>
    /// Binds a socket at <paramref name="path"/> without listening yet. The directory is made private first and the socket
    /// file second, so at no moment can another user connect.
    /// </summary>
    /// <remarks>Whatever was at the path is removed; the caller has made sure no broker of its own listens there.</remarks>
    /// <exception cref="BrokerChannelException">The directory or the socket cannot be made private.</exception>
    public static Socket Bind(string path) => Bind(path, MakePrivate);

    /// <summary>
    /// The same in a directory that others may enter, which the system has made for this process. The socket starts out
    /// reachable by its owner only, and the caller lets others in.
    /// </summary>
    /// <exception cref="BrokerChannelException">The socket cannot be created.</exception>
    public static Socket BindInSharedDirectory(string path) => Bind(path, _ => { });

    /// <summary>Lets every user connect, so that only the check of each connection decides.</summary>
    public static void OpenToEveryone(string path) => File.SetUnixFileMode(
        path, OwnerSocket | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite);

    /// <summary>Makes sure that the directory of a socket exists and that only its owner can enter it.</summary>
    /// <returns>The directory.</returns>
    /// <exception cref="BrokerChannelException">The directory cannot be made private.</exception>
    public static string PrepareDirectory(string path)
    {
        var directory = DirectoryOf(path);
        try
        {
            MakePrivate(directory);
            return directory;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BrokerChannelException($"The socket directory cannot be used: {directory}", exception);
        }
    }

    /// <summary>Why no program can ever listen at this path, or null when one can.</summary>
    public static string? ProblemWith(string path) => Encoding.UTF8.GetByteCount(path) > MaxPathBytes
        ? $"The socket path is longer than {MaxPathBytes} bytes, which the system does not allow: {path}"
        : null;

    private static Socket Bind(string path, Action<string> prepareDirectory)
    {
        if (ProblemWith(path) is { } problem)
        {
            throw new BrokerChannelException(problem);
        }

        var directory = DirectoryOf(path);
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            prepareDirectory(directory);
            File.Delete(path);
            socket.Bind(new UnixDomainSocketEndPoint(path));
            File.SetUnixFileMode(path, OwnerSocket);
            return WithoutItsFile(socket);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SocketException)
        {
            socket.Dispose();
            throw new BrokerChannelException($"The broker socket cannot be created at {path}", exception);
        }
    }

    /// <summary>
    /// The runtime deletes the file at the path when it closes a socket that it has bound, also when another broker has put its
    /// own there since. It knows nothing of a file for a socket that it got as a handle.
    /// </summary>
    private static Socket WithoutItsFile(Socket bound)
    {
        var handle = bound.SafeHandle.DangerousGetHandle();
        bound.SafeHandle.SetHandleAsInvalid();

        // Neither now nor by the garbage collection: without its handle it would wait forever for that to be released.
        GC.SuppressFinalize(bound);
        return new Socket(new SafeSocketHandle(handle, ownsHandle: true));
    }

    private static string DirectoryOf(string path) => Path.GetDirectoryName(path)
        ?? throw new BrokerChannelException($"The socket path has no directory: {path}");

    private static void MakePrivate(string directory)
    {
        // A link would let whoever owns it move the socket somewhere else.
        if (new DirectoryInfo(directory).LinkTarget is not null)
        {
            throw new BrokerChannelException($"The socket directory is a link and is not used: {directory}");
        }

        Directory.CreateDirectory(directory, OwnerDirectory);

        // Changing the mode works only for the owner, so this also refuses a directory that belongs to someone else.
        File.SetUnixFileMode(directory, OwnerDirectory);
    }
}
