using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using Tdkd.Contracts;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Transport;

/// <summary>The broker's named pipe on Windows.</summary>
/// <remarks>
/// The owner of the pipe decides whether its listener is the broker; see <see cref="BrokerPipe"/>.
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

    private const int WaitTimedOut = 121; // ERROR_SEM_TIMEOUT

    public static NamedPipeTransport ForThisUser() =>
        new(BrokerPipe.OwnAccount, BrokerPipe.AccountOfService(BrokerAddress.WindowsServiceName));

    public async Task<ConnectResult> ConnectAsync(BrokerAddress address, CancellationToken cancellationToken)
    {
        var waiting = Stopwatch.StartNew();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (BrokerPipe.TryOpen(address.Location, out var error) is { } connection)
            {
                return new ConnectResult(AcceptTrusted(address, connection), null);
            }

            switch (error)
            {
                case BrokerPipe.NotFound:
                    return ConnectResult.NothingListens;
                case BrokerPipe.AccessDenied:
                    return new ConnectResult(null, $"this user may not use the pipe {SafeText.OneLine(address.Location)}");
                case BrokerPipe.Busy when waiting.Elapsed < BusyTimeout:
                    await Task.Run(() => WaitNamedPipeW(BrokerPipe.PathOf(address.Location), (uint)BusyTimeout.TotalMilliseconds), cancellationToken);
                    break;
                case BrokerPipe.Busy or WaitTimedOut:
                    return new ConnectResult(null, $"the pipe {SafeText.OneLine(address.Location)} accepts no more clients");
                default:
                    return new ConnectResult(
                        null, $"the pipe {SafeText.OneLine(address.Location)} cannot be used: {new Win32Exception(error).Message}");
            }
        }
    }

    /// <summary>Closes the connection when the pipe belongs to another account. Nothing was sent then.</summary>
    private NamedPipeClientStream AcceptTrusted(BrokerAddress address, NamedPipeClientStream stream)
    {
        var isAccepted = false;
        try
        {
            var (expected, description) = address.Level == ProtectionLevel.L1
                ? (user, "your own user")
                : (service, $"the service {BrokerAddress.WindowsServiceName}");
            if (BrokerPipe.OwnerOf(stream) != expected)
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

    [LibraryImport("kernel32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial int WaitNamedPipeW(string name, uint milliseconds);
}
