using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Daemon;

/// <summary>What differs between the broker a user unlocked and the broker that runs as a service.</summary>
/// <param name="Protection">Reported by the status call.</param>
/// <param name="CanBeLocked">Whether a client may ask the broker to wipe its keys and stop.</param>
/// <param name="Lifetime">After this time the broker wipes its keys and stops; null means no limit.</param>
/// <param name="ReachabilityCheck">
/// How often the broker looks whether its address still leads to it. When it does not, the broker wipes its keys and stops;
/// null means that it never looks.
/// </param>
internal sealed record DaemonPolicy(
    ProtectionLevel Protection, bool CanBeLocked, TimeSpan? Lifetime, TimeSpan? ReachabilityCheck)
{
    /// <summary>With the time that running requests get to end, the keys and the process are gone well within 30 seconds.</summary>
    public static readonly TimeSpan UserReachabilityCheck = TimeSpan.FromSeconds(5);

    /// <summary>
    /// A service has nobody who could unlock it again. It starts again by itself, and it is stopped by an administrator and
    /// not by its clients, because an agent that runs as one of its users must not be able to turn it off. Its address is in a
    /// folder that the system keeps for as long as the service runs.
    /// </summary>
    public static DaemonPolicy ForService { get; } =
        new(ProtectionLevel.L2, CanBeLocked: false, Lifetime: null, ReachabilityCheck: null);

    /// <summary>
    /// The folder of the socket belongs to the user or to their login session, so it can go away before the broker does.
    /// Nobody could use or lock that broker any more, and its keys would stay in memory until its time is up.
    /// </summary>
    public static DaemonPolicy ForUser(TimeSpan lifetime) =>
        new(ProtectionLevel.L1, CanBeLocked: true, lifetime, UserReachabilityCheck);
}
