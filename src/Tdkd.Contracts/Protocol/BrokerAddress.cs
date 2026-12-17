using Tdkd.Contracts.Configuration;

namespace Tdkd.Contracts.Protocol;

public enum BrokerTransport
{
    UnixSocket,
    NamedPipe,
}

/// <summary>Where a broker listens. <paramref name="Location"/> is a socket path or a pipe name.</summary>
public sealed record BrokerAddress(ProtectionLevel Level, BrokerTransport Transport, string Location)
{
    /// <summary>System account that the broker service runs as on Linux and macOS.</summary>
    public const string ServiceAccount = "_tdkd";

    /// <summary>Name of the broker service on Windows. The system derives the account that it runs as from this name.</summary>
    public const string WindowsServiceName = "tdkd-broker";

    private const string SocketName = "broker.sock";

    /// <summary>Addresses the client tries in order: the service first, then the broker the user unlocked.</summary>
    public static IReadOnlyList<BrokerAddress> Candidates(UserEnvironment user) => [ForService(user.Os), ForUser(user)];

    /// <summary>Address of the broker that runs as the current user.</summary>
    public static BrokerAddress ForUser(UserEnvironment user) => user.Os == OsFamily.Windows
        ? new(ProtectionLevel.L1, BrokerTransport.NamedPipe, $"tdkd-broker-{user.UserName}")
        : new(ProtectionLevel.L1, BrokerTransport.UnixSocket, $"{TdkdPaths.For(user).RuntimeDirectory}/{SocketName}");

    /// <summary>Address of the broker that runs as a service under its own account.</summary>
    public static BrokerAddress ForService(OsFamily os) => os switch
    {
        OsFamily.Windows => new(ProtectionLevel.L2, BrokerTransport.NamedPipe, "tdkd-broker"),
        OsFamily.MacOS => new(ProtectionLevel.L2, BrokerTransport.UnixSocket, $"/var/run/tdkd/{SocketName}"),
        _ => new(ProtectionLevel.L2, BrokerTransport.UnixSocket, $"/run/tdkd/{SocketName}"),
    };
}
