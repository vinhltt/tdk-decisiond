using System.ComponentModel;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Tdkd.TestSupport.Windows;

namespace Tdkd.TestSupport.Sockets;

/// <summary>The address of a broker: the path of a Unix socket, or the name of a pipe on Windows.</summary>
public static class LocalAddress
{
    private const string PipeFolder = @"\\.\pipe\";

    private static readonly TimeSpan PipeTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Whether something has the address, without connecting to it.</summary>
    /// <remarks>
    /// On Windows this asks for the one name. A list of all pipes can miss one, while other programs create and close theirs.
    /// </remarks>
    public static bool IsTaken(string address)
    {
        const int notFound = 2; // ERROR_FILE_NOT_FOUND
        return OperatingSystem.IsWindows()
            ? WindowsCalls.WaitNamedPipeW(PipeFolder + address, 1) != 0 || Marshal.GetLastPInvokeError() != notFound
            : File.Exists(address);
    }

    /// <summary>Connects as an ordinary client does. The server may learn who that is.</summary>
    /// <exception cref="IOException">Nothing listens there.</exception>
    /// <exception cref="SocketException">Nothing listens there.</exception>
    public static async Task<Stream> ConnectAsync(string address, CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsWindows())
        {
            return await ConnectToPipeAsync(address, cancellationToken);
        }

        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(address), cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Asks the system which process listens there.</summary>
    public static int ServerProcessOf(string address)
    {
        if (!OperatingSystem.IsWindows())
        {
            return UnixSocketPeer.ProcessIdOf(address);
        }

        using var pipe = ConnectToPipeAsync(address, CancellationToken.None).GetAwaiter().GetResult();
        return WindowsCalls.GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var process) != 0
            ? (int)process
            : throw new Win32Exception(Marshal.GetLastPInvokeError());
    }

    /// <summary>A client that sends every request to this address, whatever the request names as its host.</summary>
    public static HttpClient CreateClient(string address) => new(new SocketsHttpHandler
    {
        UseProxy = false,
        ConnectCallback = async (_, cancellationToken) => await ConnectAsync(address, cancellationToken),
    })
    {
        BaseAddress = new Uri("http://tdkd-broker"),
    };

    private static async Task<NamedPipeClientStream> ConnectToPipeAsync(string name, CancellationToken cancellationToken)
    {
        // The class below waits for a pipe that does not exist yet, as if it were only busy.
        if (!IsTaken(name))
        {
            throw new IOException($"No pipe has the name {name}");
        }

        var pipe = new NamedPipeClientStream(
            ".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        try
        {
            await pipe.ConnectAsync(PipeTimeout, cancellationToken);
            return pipe;
        }
        catch
        {
            await pipe.DisposeAsync();
            throw;
        }
    }
}
