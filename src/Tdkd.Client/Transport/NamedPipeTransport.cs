using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Transport;

/// <summary>The broker's named pipe on Windows.</summary>
/// <remarks>
/// Any program can create a pipe with any name, so the name alone does not make a listener the broker. The owner of the pipe
/// does: Windows records it when the pipe is created, and only an administrator can enter an account that is not their own.
/// The pipe of the current user is therefore safe from other users, and not from another program of the same user. That
/// program gets no key, because keys never cross the pipe.
/// </remarks>
/// <param name="user">The account that may serve the broker of the current user.</param>
/// <param name="service">The account that may serve the broker service.</param>
[SupportedOSPlatform("windows")]
internal sealed partial class NamedPipeTransport(SecurityIdentifier user, SecurityIdentifier service) : IBrokerTransport
{
    /// <summary>How long a broker whose pipe is busy gets to accept one more client.</summary>
    private static readonly TimeSpan BusyTimeout = TimeSpan.FromSeconds(2);

    private const int FileNotFound = 2;
    private const int AccessDenied = 5;
    private const int WaitTimedOut = 121; // ERROR_SEM_TIMEOUT
    private const int PipeBusy = 231;

    public static NamedPipeTransport ForThisUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new NamedPipeTransport(identity.User!, AccountOfService(BrokerAddress.WindowsServiceName));
    }

    /// <summary>
    /// The account that Windows gives to a service of this name. It follows from the name alone, so it is known without
    /// asking whether the service is installed.
    /// </summary>
    internal static SecurityIdentifier AccountOfService(string name)
    {
        // Windows defines the account by this hash. It is an identifier here and protects nothing.
        var hash = SHA1.HashData(Encoding.Unicode.GetBytes(name.ToUpperInvariant()));
        var parts = Enumerable.Range(0, 5).Select(index => BitConverter.ToUInt32(hash, index * sizeof(uint)));
        return new SecurityIdentifier($"S-1-5-80-{string.Join('-', parts)}");
    }

    public async Task<ConnectResult> ConnectAsync(BrokerAddress address, CancellationToken cancellationToken)
    {
        var pipe = $@"\\.\pipe\{address.Location}";
        var waiting = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var handle = Open(pipe);
            if (!handle.IsInvalid)
            {
                return new ConnectResult(AcceptTrusted(address, handle), null);
            }

            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            switch (error)
            {
                case FileNotFound:
                    return ConnectResult.NothingListens;
                case AccessDenied:
                    return new ConnectResult(null, $"this user may not use the pipe {SafeText.OneLine(address.Location)}");
                case PipeBusy when waiting.Elapsed < BusyTimeout:
                    await Task.Run(() => WaitNamedPipeW(pipe, (uint)BusyTimeout.TotalMilliseconds), cancellationToken);
                    break;
                case PipeBusy or WaitTimedOut:
                    return new ConnectResult(null, $"the pipe {SafeText.OneLine(address.Location)} accepts no more clients");
                default:
                    return new ConnectResult(
                        null, $"the pipe {SafeText.OneLine(address.Location)} cannot be used: {new Win32Exception(error).Message}");
            }
        }
    }

    /// <summary>Closes the connection when the pipe belongs to another account. Nothing was sent then.</summary>
    private NamedPipeClientStream AcceptTrusted(BrokerAddress address, SafePipeHandle handle)
    {
        var isAccepted = false;
        var stream = new NamedPipeClientStream(PipeDirection.InOut, isAsync: true, isConnected: true, handle);
        try
        {
            var (expected, description) = address.Level == ProtectionLevel.L1
                ? (user, "your own user")
                : (service, $"the service {BrokerAddress.WindowsServiceName}");
            if (!expected.Equals(stream.GetAccessControl().GetOwner(typeof(SecurityIdentifier))))
            {
                throw new ClientException(
                    ExitCodes.BrokerLocked,
                    $"refused the pipe {SafeText.OneLine(address.Location)}: it is not served by {description}, so it is not your "
                    + "broker. Nothing was sent. Tell the user about it");
            }

            isAccepted = true;
            return stream;
        }
        finally
        {
            if (!isAccepted)
            {
                stream.Dispose();
            }
        }
    }

    /// <summary>
    /// Asks for exactly the rights that a client needs. The usual right to write contains the one to create another instance of
    /// the pipe. A broker that had to grant it would let strangers answer on a pipe that still shows the broker as its owner.
    /// </summary>
    private static SafePipeHandle Open(string pipe)
    {
        const uint readAndWrite = 0x1 | 0x2; // FILE_READ_DATA, FILE_WRITE_DATA
        const uint attributes = 0x80 | 0x100; // FILE_READ_ATTRIBUTES, FILE_WRITE_ATTRIBUTES
        const uint readOwnerAndWait = 0x20000 | 0x100000; // READ_CONTROL, SYNCHRONIZE
        const uint openExisting = 3;
        const uint overlapped = 0x40000000;

        // The server may learn who the client is, but not act in its name.
        const uint identificationOnly = 0x100000 | 0x10000; // SECURITY_SQOS_PRESENT, SECURITY_IDENTIFICATION
        return CreateFileW(
            pipe, readAndWrite | attributes | readOwnerAndWait, 0, 0, openExisting, overlapped | identificationOnly, 0);
    }

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafePipeHandle CreateFileW(
        string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int WaitNamedPipeW(string name, uint milliseconds);
}
