using Tdkd.Contracts.Protocol;

namespace Tdkd.Client.Transport;

/// <summary>
/// Which accounts may serve a broker socket. Any program can listen on a path that it can write to, so a path alone does not
/// make a listener the broker.
/// </summary>
/// <param name="serviceUser">User id of <see cref="ServiceAccount"/>; null when this machine has no such account.</param>
/// <remarks>
/// On the socket of the current user this stops other users, not a program that runs as the same user. Such a program can
/// answer with false judgments, but it gets no key, because keys never cross the socket.
/// </remarks>
internal sealed class BrokerTrust(uint currentUser, uint? serviceUser)
{
    /// <summary>System account that the broker service runs as.</summary>
    public const string ServiceAccount = "_tdkd";

    private const uint Root = 0;

    /// <param name="expected">The accounts that would be accepted, worded for an error message.</param>
    public bool Accepts(ProtectionLevel level, uint listener, out string expected)
    {
        if (level == ProtectionLevel.L1)
        {
            expected = "your own user";
            return listener == currentUser;
        }

        // Root is the listener when the init system opened the socket on behalf of the service.
        expected = $"root or the account {ServiceAccount}";
        return listener == Root || listener == serviceUser;
    }
}
