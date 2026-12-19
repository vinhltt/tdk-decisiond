using Tdkd.Broker.Daemon;
using Tdkd.Broker.Platform;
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

    /// <summary>Reaches a broker that this user unlocked.</summary>
    public IBrokerChannel Channel => BrokerChannel.ForUser(User);

    /// <summary>Called only by a command that has to do with the broker service.</summary>
    /// <remarks>Throws a <see cref="CommandException"/> on a system that has no support for the service.</remarks>
    public Func<IServiceManager> Service { get; init; } = ServicePlatform.Manager;

    /// <summary>The broker program that runs the command.</summary>
    public string Program { get; init; } = Environment.ProcessPath ?? "";

    /// <summary>Refuses a program that somebody other than an administrator can replace, before it uses their rights.</summary>
    public Action<string> RequireProtectedProgram { get; init; } = ServicePlatform.RequireProtectedProgram;

    public IVaultStore OpenStore() => LocalVault.Open(Paths);

    public IVaultStore OpenServiceStore(ServicePaths paths) => LocalVault.ForService(paths);

    public static CommandEnvironment ForProcess() => new()
    {
        User = UserEnvironment.Current,
        OpenTerminal = UserTerminal.Open,
    };
}
