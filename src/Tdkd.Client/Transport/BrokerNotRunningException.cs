using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;

namespace Tdkd.Client.Transport;

/// <summary>No broker answers, which is also the state after a lock: a locked broker has ended.</summary>
internal sealed class BrokerNotRunningException : ClientException
{
    /// <param name="detail">What was seen instead, starting with its own punctuation; may be empty.</param>
    public BrokerNotRunningException(string detail)
        : this($"locked or not running{detail}", Guidance.Unlock)
    {
    }

    private BrokerNotRunningException(string state, string guidance)
        : base(ExitCodes.BrokerLocked, $"the broker is {state}")
    {
        Kind = FailureKind.BrokerUnusable;
        Advice = guidance;
        State = $"{state}. {guidance}";
    }

    /// <summary>The message without its subject, for a line that already names the broker.</summary>
    public string State { get; }

    /// <summary>For a machine with the broker service, which should answer at any time. To unlock a broker would not bring it back.</summary>
    /// <param name="detail">Like for the other failure.</param>
    public static BrokerNotRunningException ForService(string detail, OsFamily os) => new(
        $"not answering, although the broker service is installed{detail}", Guidance.RestartService(os));
}
