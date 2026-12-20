using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Tdkd.Contracts.Protocol;

/// <summary>What the client and the broker have in common when they connect to a broker on Windows.</summary>
/// <remarks>
/// Any program can create a pipe with any name, so the name alone does not make a listener the broker. The owner of the pipe
/// does: Windows records it when the pipe is created, and only an administrator can enter an account that is not their own.
/// </remarks>
[SupportedOSPlatform("windows")]
public static partial class BrokerPipe
{
    /// <summary>No program serves a pipe of that name.</summary>
    public const int NotFound = 2; // ERROR_FILE_NOT_FOUND

    /// <summary>The pipe is there, and this user may not use it.</summary>
    public const int AccessDenied = 5; // ERROR_ACCESS_DENIED

    /// <summary>The pipe is there, and nobody waits for a client at this moment.</summary>
    public const int Busy = 231; // ERROR_PIPE_BUSY

    /// <summary>The account of this process.</summary>
    public static SecurityIdentifier OwnAccount
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return identity.User!;
        }
    }

    /// <summary>
    /// The account that Windows gives to a service of this name. It follows from the name alone, so it is known without
    /// asking whether the service is installed.
    /// </summary>
    public static SecurityIdentifier AccountOfService(string name)
    {
        // Windows defines the account by this hash. It is an identifier here and protects nothing.
        var hash = SHA1.HashData(Encoding.Unicode.GetBytes(name.ToUpperInvariant()));
        var parts = Enumerable.Range(0, 5).Select(index => BitConverter.ToUInt32(hash, index * sizeof(uint)));
        return new SecurityIdentifier($"S-1-5-80-{string.Join('-', parts)}");
    }

    /// <summary>Connects without waiting. The caller compares <see cref="OwnerOf"/> before it sends a byte.</summary>
    /// <remarks>
    /// It asks for exactly the rights that a client needs. The usual right to write contains the one to create another instance
    /// of the pipe. A broker that had to grant it would let strangers answer on a pipe that still shows the broker as its owner.
    /// </remarks>
    /// <param name="error">The error of Windows when this returns null.</param>
    public static NamedPipeClientStream? TryOpen(string name, out int error)
    {
        const uint readAndWrite = 0x1 | 0x2; // FILE_READ_DATA, FILE_WRITE_DATA
        const uint attributes = 0x80 | 0x100; // FILE_READ_ATTRIBUTES, FILE_WRITE_ATTRIBUTES
        const uint readOwnerAndWait = 0x20000 | 0x100000; // READ_CONTROL, SYNCHRONIZE
        const uint openExisting = 3;
        const uint overlapped = 0x40000000;

        // The server may learn who the client is, but not act in its name.
        const uint identificationOnly = 0x100000 | 0x10000; // SECURITY_SQOS_PRESENT, SECURITY_IDENTIFICATION
        var handle = CreateFileW(
            PathOf(name), readAndWrite | attributes | readOwnerAndWait, 0, 0, openExisting, overlapped | identificationOnly, 0);
        error = handle.IsInvalid ? Marshal.GetLastPInvokeError() : 0;
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return null;
        }

        return new NamedPipeClientStream(PipeDirection.InOut, isAsync: true, isConnected: true, handle);
    }

    public static string PathOf(string name) => $@"\\.\pipe\{name}";

    /// <summary>The account that created the pipe.</summary>
    /// <exception cref="IOException">The listener has closed the connection, and Windows does not tell any more.</exception>
    public static SecurityIdentifier? OwnerOf(NamedPipeClientStream connection)
    {
        try
        {
            return (SecurityIdentifier?)connection.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
        }
        catch (InvalidOperationException exception)
        {
            throw new IOException("The listener has closed the pipe", exception);
        }
    }

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafePipeHandle CreateFileW(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);
}
