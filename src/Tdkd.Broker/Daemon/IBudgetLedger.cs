using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Daemon;

/// <summary>Identifies one budget: a binding inside a profile.</summary>
internal readonly record struct BudgetKey(string Profile, string Binding);

/// <summary>What one binding used during one UTC day.</summary>
/// <param name="InputTokens">Includes what is booked for requests that have no answer yet.</param>
internal sealed record BudgetUsage(DateOnly Day, long Requests, long InputTokens);

/// <summary>A request that was counted.</summary>
/// <param name="Day">The UTC day it counts for, also when its answer arrives on the next one.</param>
/// <param name="BookedTokens">Input tokens that were counted with it in advance.</param>
internal sealed record CountedRequest(BudgetKey Key, DateOnly Day, long BookedTokens);

/// <summary>The used budget cannot be read or stored. The message is shown to the administrator.</summary>
internal sealed class BudgetLedgerException(string message, Exception? innerException = null)
    : Exception(message, innerException);

/// <summary>
/// Counts requests and input tokens per binding and UTC day. Counting starts again at 00:00 UTC. Implementations are safe to
/// call from several requests at once.
/// </summary>
internal interface IBudgetLedger
{
    /// <summary>
    /// Counts one request together with the input tokens it will probably use, or returns null without counting when either
    /// limit is already reached. The check and the count are one atomic step, so parallel requests cannot overrun a limit
    /// together. Only the request that reaches the token limit may go beyond it.
    /// </summary>
    /// <exception cref="BudgetLedgerException">The count cannot be stored, so the request must not be sent.</exception>
    CountedRequest? TryCountRequest(BudgetKey key, BudgetLimit limit, long expectedTokens);

    /// <summary>
    /// Replaces the tokens that were booked for a request by those it used. Call it at most once for each request; without a
    /// call, the booked number stays, also after a restart. It changes nothing once the day of the request is over. This
    /// never fails, because the request is paid for already: a count that cannot be stored now is kept, and no further
    /// request is counted before it is stored.
    /// </summary>
    void SetInputTokens(CountedRequest request, long tokens);

    BudgetUsage GetUsage(BudgetKey key);

    /// <summary>Takes over the usage of an earlier broker. Usage of a past day is ignored.</summary>
    void Restore(BudgetKey key, BudgetUsage usage);
}
