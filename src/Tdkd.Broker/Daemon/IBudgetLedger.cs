using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Daemon;

/// <summary>Identifies one budget: a binding inside a profile.</summary>
internal readonly record struct BudgetKey(string Profile, string Binding);

/// <summary>What one binding used during one UTC day.</summary>
internal sealed record BudgetUsage(DateOnly Day, long Requests, long InputTokens);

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
    /// Counts one request and returns true, or returns false without counting when either limit is already reached. The
    /// check and the count are one atomic step, so parallel requests cannot overrun the request limit.
    /// </summary>
    /// <exception cref="BudgetLedgerException">The count cannot be stored, so the request must not be sent.</exception>
    bool TryCountRequest(BudgetKey key, BudgetLimit limit);

    /// <summary>
    /// Adds tokens the upstream reported. They are known only after the request, so the last one may pass the limit. This
    /// never fails, because the request is paid for already: a count that cannot be stored now is kept, and no further
    /// request is counted before it is stored.
    /// </summary>
    void AddInputTokens(BudgetKey key, long tokens);

    BudgetUsage GetUsage(BudgetKey key);

    /// <summary>Takes over the usage of an earlier broker. Usage of a past day is ignored.</summary>
    void Restore(BudgetKey key, BudgetUsage usage);
}
