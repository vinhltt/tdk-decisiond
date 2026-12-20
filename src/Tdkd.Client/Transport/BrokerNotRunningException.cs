using Tdkd.Contracts;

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
        : base(ExitCodes.BrokerLocked, $"the broker is {state}. {guidance}") => State = $"{state}. {guidance}";

    /// <summary>The message without its subject, for a line that already names the broker.</summary>
    public string State { get; }

    /// <summary>For a machine with the broker service, which should answer at any time. To unlock a broker would not bring it back.</summary>
    /// <param name="detail">Like for the other failure.</param>
    /// <param name="restartCommand">What an administrator types to start the service again.</param>
    public static BrokerNotRunningException ForService(string detail, string restartCommand) => new(
        $"not answering, although the broker service is installed{detail}", Guidance.RestartService(restartCommand));
}
