using System.Net.Sockets;
using System.Runtime.Versioning;
using Tdkd.Broker.Commands;
using Tdkd.Contracts;

namespace Tdkd.Broker.Platform.Linux;

/// <summary>Tells systemd that the service is ready, as a unit of the type "notify" has to.</summary>
[SupportedOSPlatform("linux")]
internal static class SystemdNotification
{
    /// <summary>
    /// The only variable the service reads. systemd sets it for this process alone, and the address in it is nothing but the
    /// receiver of one word.
    /// </summary>
    private const string AddressVariable = "NOTIFY_SOCKET";

    /// <exception cref="CommandException">systemd cannot be told, so it would stop the service after a while.</exception>
    public static void Ready() => Ready(Environment.GetEnvironmentVariable(AddressVariable));

    internal static void Ready(string? address)
    {
        // An address that starts with "@" is a name that has no file; the kernel wants a zero byte there.
        if (address is not { Length: > 1 } || address[0] is not ('/' or '@'))
        {
            throw new CommandException("systemd did not say where it waits for the service", ExitCodes.InternalError);
        }

        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Dgram, ProtocolType.Unspecified);
            socket.SendTo("READY=1"u8, new UnixDomainSocketEndPoint(address[0] == '@' ? $"\0{address[1..]}" : address));
        }
        catch (SocketException exception)
        {
            throw new CommandException(
                $"systemd could not be told that the service is ready ({exception.SocketErrorCode})", ExitCodes.InternalError);
        }
    }
}
