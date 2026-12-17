using Tdkd.Broker.Daemon;
using Tdkd.Broker.Terminal;
using Tdkd.Contracts.Configuration;
using Tdkd.Contracts.Protocol;
using Tdkd.Vault;

namespace Tdkd.Broker.Commands;

/// <summary>Whose files a user command works on and how it reaches the user. Tests replace both.</summary>
internal sealed record CommandEnvironment
{
    public required UserEnvironment User { get; init; }

    public required Func<IUserTerminal> OpenTerminal { get; init; }

    public TdkdPaths Paths => TdkdPaths.For(User);

    /// <summary>Where a broker that this user unlocked listens.</summary>
    public string SocketPath => BrokerAddress.ForUser(User).Location;

    public IVaultStore OpenStore() => LocalVault.Open(Paths);

    public static CommandEnvironment ForProcess() => new()
    {
        User = UserEnvironment.Current,
        OpenTerminal = UserTerminal.Open,
    };
}
