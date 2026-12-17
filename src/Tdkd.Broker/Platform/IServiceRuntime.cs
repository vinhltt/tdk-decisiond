using Tdkd.Broker.Commands;
using Tdkd.Broker.Daemon;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Broker.Platform;

/// <summary>
/// What the broker needs from the operating system while it runs as the service. Each system has one implementation; see
/// <see cref="ServicePlatform"/>. None of it depends on a setting that a user of the service could change.
/// </summary>
internal interface IServiceRuntime
{
    ServicePaths Paths { get; }

    /// <summary>Opens the vault with the identity that the system unwrapped for this process.</summary>
    IIdentitySource Identity { get; }

    /// <exception cref="CommandException">The system did not start this process as the service.</exception>
    void RequireServiceProcess();

    /// <summary>Takes the address of the service and admits only the users an administrator named.</summary>
    /// <exception cref="CommandException">The list of users or the address cannot be used.</exception>
    IBrokerListener Listen();

    /// <summary>Tells the service manager that requests are served now.</summary>
    /// <param name="stop">
    /// Ends the broker in order. For a system that asks a service to stop by a call; signals are handled without it.
    /// </param>
    void ReportServing(Action stop);
}
