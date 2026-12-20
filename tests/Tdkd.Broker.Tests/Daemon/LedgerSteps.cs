using Tdkd.Broker.Daemon;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Daemon;

/// <summary>Single steps for tests that are not about booking tokens in advance.</summary>
internal static class LedgerSteps
{
    public static bool TryCountRequest(this IBudgetLedger ledger, BudgetKey key, BudgetLimit limit) =>
        ledger.TryCountRequest(key, limit, expectedTokens: 0) is not null;

    /// <summary>Reports the tokens of a request of today for which nothing was booked.</summary>
    public static void AddInputTokens(this IBudgetLedger ledger, BudgetKey key, long tokens) =>
        ledger.SetInputTokens(new CountedRequest(key, ledger.GetUsage(key).Day, BookedTokens: 0), tokens);
}
