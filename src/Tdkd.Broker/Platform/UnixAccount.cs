using System.Globalization;
using Tdkd.Broker.Daemon;

namespace Tdkd.Broker.Platform;

/// <summary>A user of a Linux or macOS machine, with the group that new files of this user belong to.</summary>
internal sealed record UnixAccount(string Name, uint UserId, uint GroupId)
{
    /// <summary>The user id in the form of <see cref="BrokerPeer.Account"/>.</summary>
    public string Account => UserId.ToString(CultureInfo.InvariantCulture);
}
