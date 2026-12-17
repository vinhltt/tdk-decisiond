using Tdkd.Contracts;

namespace Tdkd.Client.Transport;

/// <summary>No broker answers, which is also the state after a lock: a locked broker has ended.</summary>
/// <param name="detail">What was seen instead, starting with its own punctuation; may be empty.</param>
internal sealed class BrokerNotRunningException(string detail)
    : ClientException(ExitCodes.BrokerLocked, $"the broker is {Describe(detail)}")
{
    /// <summary>The message without its subject, for a line that already names the broker.</summary>
    public string State { get; } = Describe(detail);

    private static string Describe(string detail) => $"locked or not running{detail}. {Guidance.Unlock}";
}
