using Tdkd.Broker.Daemon;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Tests.Daemon;

public class InMemoryBudgetLedgerTests
{
    private static readonly BudgetKey Key = new("sample-dev", "openrouter");
    private static readonly DateTimeOffset Evening = new(2026, 12, 17, 23, 59, 0, TimeSpan.Zero);

    [Fact]
    public void Requests_are_counted_up_to_the_limit_and_not_beyond()
    {
        var ledger = new InMemoryBudgetLedger(new ManualClock(Evening));
        var limit = new BudgetLimit(2, null);

        Assert.True(ledger.TryCountRequest(Key, limit));
        Assert.True(ledger.TryCountRequest(Key, limit));
        Assert.False(ledger.TryCountRequest(Key, limit));

        Assert.Equal(2, ledger.GetUsage(Key).Requests);
        Assert.True(ledger.TryCountRequest(new BudgetKey("sample-work", "openrouter"), limit));
        Assert.True(ledger.TryCountRequest(new BudgetKey("sample-dev", "openai"), limit));
    }

    [Fact]
    public void Many_threads_together_get_exactly_the_limit()
    {
        var ledger = new InMemoryBudgetLedger(new ManualClock(Evening));
        var limit = new BudgetLimit(100, null);
        var granted = 0;

        Parallel.For(0, 2000, _ =>
        {
            if (ledger.TryCountRequest(Key, limit))
            {
                Interlocked.Increment(ref granted);
            }
        });

        Assert.Equal((100, 100), (granted, ledger.GetUsage(Key).Requests));
    }

    [Fact]
    public void Tokens_close_the_binding_once_the_limit_is_reached()
    {
        var ledger = new InMemoryBudgetLedger(new ManualClock(Evening));
        var limit = new BudgetLimit(null, 10);

        Assert.True(ledger.TryCountRequest(Key, limit));
        ledger.AddInputTokens(Key, 9);
        Assert.True(ledger.TryCountRequest(Key, limit));
        ledger.AddInputTokens(Key, 1);

        Assert.False(ledger.TryCountRequest(Key, limit));
        Assert.Equal((2, 10), (ledger.GetUsage(Key).Requests, ledger.GetUsage(Key).InputTokens));
    }

    [Fact]
    public void A_token_count_too_large_to_add_keeps_the_binding_closed()
    {
        var ledger = new InMemoryBudgetLedger(new ManualClock(Evening));

        ledger.AddInputTokens(Key, long.MaxValue - 1);
        ledger.AddInputTokens(Key, 5);

        Assert.Equal(long.MaxValue, ledger.GetUsage(Key).InputTokens);
        Assert.False(ledger.TryCountRequest(Key, new BudgetLimit(null, long.MaxValue)));
        Assert.Throws<ArgumentOutOfRangeException>(() => ledger.AddInputTokens(Key, -1));
    }

    [Fact]
    public void Counting_starts_again_at_midnight_utc()
    {
        var clock = new ManualClock(Evening);
        var ledger = new InMemoryBudgetLedger(clock);
        var limit = new BudgetLimit(1, null);
        Assert.True(ledger.TryCountRequest(Key, limit));
        Assert.False(ledger.TryCountRequest(Key, limit));

        clock.Advance(TimeSpan.FromMinutes(1));

        Assert.Equal(new BudgetUsage(new DateOnly(2026, 12, 18), 0, 0), ledger.GetUsage(Key));
        Assert.True(ledger.TryCountRequest(Key, limit));
    }

    [Fact]
    public void Usage_taken_over_from_another_broker_counts_only_for_today_and_never_lowers_a_count()
    {
        var ledger = new InMemoryBudgetLedger(new ManualClock(Evening));
        var today = new DateOnly(2026, 12, 17);
        ledger.AddInputTokens(Key, 50);

        ledger.Restore(Key, new BudgetUsage(today, 3, 20));
        ledger.Restore(Key, new BudgetUsage(today.AddDays(-1), 9, 900));
        ledger.Restore(Key, new BudgetUsage(today, -5, -5));

        Assert.Equal(new BudgetUsage(today, 3, 50), ledger.GetUsage(Key));
        Assert.False(ledger.TryCountRequest(Key, new BudgetLimit(3, null)));
    }

    [Fact]
    public void Booked_tokens_count_until_the_real_number_replaces_them()
    {
        var ledger = new InMemoryBudgetLedger(new ManualClock(Evening));
        var limit = new BudgetLimit(null, 100);

        var first = ledger.TryCountRequest(Key, limit, 60)!;
        var second = ledger.TryCountRequest(Key, limit, 60)!;
        Assert.Null(ledger.TryCountRequest(Key, limit, 60));
        Assert.Equal((2, 120), (ledger.GetUsage(Key).Requests, ledger.GetUsage(Key).InputTokens));

        ledger.SetInputTokens(first, 15);
        Assert.Equal(75, ledger.GetUsage(Key).InputTokens);
        ledger.SetInputTokens(second, 0);
        Assert.Equal(15, ledger.GetUsage(Key).InputTokens);

        Assert.NotNull(ledger.TryCountRequest(Key, limit, 60));
    }

    [Fact]
    public void Many_threads_together_get_only_as_many_requests_as_their_booked_tokens_allow()
    {
        var ledger = new InMemoryBudgetLedger(new ManualClock(Evening));
        var granted = 0;

        Parallel.For(0, 2000, _ =>
        {
            if (ledger.TryCountRequest(Key, new BudgetLimit(null, 1000), 30) is not null)
            {
                Interlocked.Increment(ref granted);
            }
        });

        // The 34th request starts at 990 and reaches the limit.
        Assert.Equal((34, 1020), (granted, ledger.GetUsage(Key).InputTokens));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(500)]
    public void A_number_that_arrives_on_the_next_day_changes_neither_day(long tokens)
    {
        var clock = new ManualClock(Evening);
        var ledger = new InMemoryBudgetLedger(clock);
        var yesterday = ledger.TryCountRequest(Key, BudgetLimit.None, 60)!;
        clock.Advance(TimeSpan.FromMinutes(1));
        ledger.TryCountRequest(Key, BudgetLimit.None, 20);

        ledger.SetInputTokens(yesterday, tokens);

        Assert.Equal(new BudgetUsage(new DateOnly(2026, 12, 18), 1, 20), ledger.GetUsage(Key));
    }

    [Fact]
    public void A_clock_that_is_set_back_never_makes_the_count_negative()
    {
        var clock = new ManualClock(Evening);
        var ledger = new InMemoryBudgetLedger(clock);
        var request = ledger.TryCountRequest(Key, BudgetLimit.None, 60)!;
        clock.Advance(TimeSpan.FromMinutes(1));
        ledger.TryCountRequest(Key, BudgetLimit.None, 20);
        clock.Advance(TimeSpan.FromMinutes(-1));

        ledger.SetInputTokens(request, 5);

        Assert.Equal(new BudgetUsage(new DateOnly(2026, 12, 17), 0, 5), ledger.GetUsage(Key));
    }

    [Fact]
    public void A_count_too_large_to_add_stays_so_when_the_real_number_is_small()
    {
        var ledger = new InMemoryBudgetLedger(new ManualClock(Evening));
        ledger.AddInputTokens(Key, long.MaxValue - 1);
        var request = ledger.TryCountRequest(Key, BudgetLimit.None, 5)!;

        ledger.SetInputTokens(request, 0);

        Assert.Equal(long.MaxValue, ledger.GetUsage(Key).InputTokens);
        Assert.Throws<ArgumentOutOfRangeException>(() => ledger.TryCountRequest(Key, BudgetLimit.None, -1));
    }
}
