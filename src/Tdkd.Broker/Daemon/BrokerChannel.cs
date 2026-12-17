using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Daemon;

/// <summary>Picks the channel of the system this program runs on.</summary>
internal static class BrokerChannel
{
    /// <summary>The address of the broker that this user unlocks.</summary>
    public static IBrokerChannel ForUser(UserEnvironment user) => OperatingSystem.IsWindows()
        ? new MissingChannel()
        : new UnixBrokerChannel(BrokerAddress.ForUser(user).Location);

    /// <summary>This build cannot unlock on Windows, so no broker of the user runs there.</summary>
    private sealed class MissingChannel : IBrokerChannel
    {
        public bool CanReplaceListener => false;

        public ValueTask<Stream?> ConnectAsync(CancellationToken cancellationToken) => ValueTask.FromResult<Stream?>(null);

        public IBrokerListener Listen() => throw new BrokerChannelException("This build cannot unlock on Windows yet");
    }
}
