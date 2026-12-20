using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Daemon;

/// <summary>
/// The budget ledger of a broker the user unlocked. It lives in memory only, so it starts empty with every broker; a new
/// broker takes over the numbers of the one it replaces.
/// </summary>
internal sealed class InMemoryBudgetLedger(TimeProvider clock) : IBudgetLedger
{
    private readonly Dictionary<BudgetKey, BudgetUsage> _usage = [];
    private readonly Lock _gate = new();

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public CountedRequest? TryCountRequest(BudgetKey key, BudgetLimit limit, long expectedTokens)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(expectedTokens);
        lock (_gate)
        {
            var usage = Current(key);
            if (usage.Requests >= limit.RequestsPerDay || usage.InputTokens >= limit.InputTokensPerDay)
            {
                return null;
            }

            _usage[key] = usage with { Requests = usage.Requests + 1, InputTokens = Sum(usage.InputTokens, expectedTokens) };
            return new CountedRequest(key, usage.Day, expectedTokens);
        }
    }

    public void SetInputTokens(CountedRequest request, long tokens)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tokens);
        lock (_gate)
        {
            // What was booked is part of the count of its own day only. Taking it off another day would open that one further.
            var usage = Current(request.Key);
            if (usage.Day == request.Day && usage.InputTokens != long.MaxValue)
            {
                // A clock that was set back starts the same day again, without what was booked before.
                var others = Math.Max(0, usage.InputTokens - request.BookedTokens);
                _usage[request.Key] = usage with { InputTokens = Sum(others, tokens) };
            }
        }
    }

    public BudgetUsage GetUsage(BudgetKey key)
    {
        lock (_gate)
        {
            return Current(key);
        }
    }

    public void Restore(BudgetKey key, BudgetUsage usage)
    {
        lock (_gate)
        {
            if (usage.Day != Today || usage.Requests < 0 || usage.InputTokens < 0)
            {
                return;
            }

            // Never lowers a count: the other broker's numbers come over a socket anyone of this user can answer on.
            var current = Current(key);
            _usage[key] = new BudgetUsage(
                usage.Day, Math.Max(current.Requests, usage.Requests), Math.Max(current.InputTokens, usage.InputTokens));
        }
    }

    /// <summary>Everything that was used today.</summary>
    public IReadOnlyList<(BudgetKey Key, BudgetUsage Usage)> Snapshot()
    {
        lock (_gate)
        {
            var today = Today;
            return [.. _usage.Where(entry => entry.Value.Day == today).Select(entry => (entry.Key, entry.Value))];
        }
    }

    /// <summary>
    /// A sum that no longer fits is treated as the largest count, which keeps the binding closed for the day.
    /// </summary>
    private static long Sum(long used, long tokens) => long.MaxValue - used < tokens ? long.MaxValue : used + tokens;

    /// <summary>The usage of today; counting starts again when the UTC day changes.</summary>
    private BudgetUsage Current(BudgetKey key)
    {
        var today = Today;
        return _usage.TryGetValue(key, out var usage) && usage.Day == today ? usage : new BudgetUsage(today, 0, 0);
    }
}
