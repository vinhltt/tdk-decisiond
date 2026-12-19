using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Daemon;

/// <summary>Picks the channel of the system this program runs on.</summary>
internal static class BrokerChannel
{
    /// <summary>The address of the broker that this user unlocks.</summary>
    public static IBrokerChannel ForUser(UserEnvironment user)
    {
        var address = BrokerAddress.ForUser(user).Location;
        return OperatingSystem.IsWindows() ? new PipeBrokerChannel(address) : new UnixBrokerChannel(address);
    }
}
