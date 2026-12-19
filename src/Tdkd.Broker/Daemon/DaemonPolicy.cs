using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.Daemon;

/// <summary>What differs between the broker a user unlocked and the broker that runs as a service.</summary>
/// <param name="Protection">Reported by the status call.</param>
/// <param name="CanBeLocked">Whether a client may ask the broker to wipe its keys and stop.</param>
/// <param name="Lifetime">After this time the broker wipes its keys and stops; null means no limit.</param>
internal sealed record DaemonPolicy(ProtectionLevel Protection, bool CanBeLocked, TimeSpan? Lifetime)
{
    /// <summary>
    /// A service has nobody who could unlock it again. It starts again by itself, and it is stopped by an administrator and
    /// not by its clients, because an agent that runs as one of its users must not be able to turn it off.
    /// </summary>
    public static DaemonPolicy ForService { get; } = new(ProtectionLevel.L2, CanBeLocked: false, Lifetime: null);

    public static DaemonPolicy ForUser(TimeSpan lifetime) => new(ProtectionLevel.L1, CanBeLocked: true, lifetime);
}
