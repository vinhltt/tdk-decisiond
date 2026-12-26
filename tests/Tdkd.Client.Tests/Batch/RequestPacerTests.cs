using Tdkd.Client.Batch;
using Tdkd.Client.Profiles;
using Tdkd.Client.Transport;

namespace Tdkd.Client.Tests.Batch;

/// <summary>When the next request of a batch may start.</summary>
public class RequestPacerTests
{
    private readonly ManualClock _clock = new();

    [Fact]
    public void Only_as_many_requests_run_as_the_limit_allows()
    {
        var pacer = Create(maxParallel: 2);

        Assert.Equal((true, null), Start(pacer, running: 0));
        Assert.Equal((true, null), Start(pacer, running: 1));
        Assert.Equal((false, null), Start(pacer, running: 2));
    }

    [Fact]
    public void Any_minute_has_only_as_many_starts_as_the_limit_allows()
    {
        var pacer = Create(requestsPerMinute: 2);

        Assert.True(Start(pacer).IsStarted);
        Advance(50);
        Assert.True(Start(pacer).IsStarted);
        Assert.Equal((false, 10), Start(pacer));
        Advance(10);
        Assert.True(Start(pacer).IsStarted);

        // The first one is out of the minute now, and the second one is not.
        Assert.Equal((false, 50), Start(pacer));
    }

    [Fact]
    public void After_a_pause_one_request_goes_first_and_its_answer_lets_the_others_go_on()
    {
        var pacer = Create();
        pacer.TryStart(0, out var limited, out _);
        Assert.True(pacer.TryPause(limited, TimeSpan.FromSeconds(20)));

        Assert.Equal((false, 20), Start(pacer));
        Advance(20);
        Assert.True(pacer.TryStart(0, out var probe, out _));
        Assert.Equal((false, null), Start(pacer, running: 1));
        pacer.Finish(probe, isAnswered: true);

        Assert.True(Start(pacer, running: 0).IsStarted);
        Assert.True(Start(pacer, running: 1).IsStarted);
    }

    [Fact]
    public void A_first_request_that_is_limited_again_starts_the_next_pause()
    {
        var pacer = Create();
        pacer.TryStart(0, out var limited, out _);
        pacer.TryPause(limited, asked: null);
        Advance(5);
        pacer.TryStart(0, out var probe, out _);

        Assert.True(pacer.TryPause(probe, TimeSpan.Zero));

        Assert.Equal((false, 15), Start(pacer));
    }

    /// <summary>A failure of the question proves nothing about the limit, so the next one goes alone as well.</summary>
    [Fact]
    public void A_first_request_that_fails_otherwise_is_followed_by_another_single_one()
    {
        var pacer = Create();
        pacer.TryStart(0, out var limited, out _);
        pacer.TryPause(limited, asked: null);
        Advance(5);
        pacer.TryStart(0, out var probe, out _);
        pacer.Finish(probe, isAnswered: false);

        Assert.True(Start(pacer, running: 0).IsStarted);
        Assert.Equal((false, null), Start(pacer, running: 1));
    }

    [Fact]
    public void What_was_sent_before_a_pause_neither_lengthens_nor_ends_it()
    {
        var pacer = Create();
        pacer.TryStart(0, out var first, out _);
        pacer.TryStart(1, out var second, out _);
        pacer.TryStart(2, out var third, out _);
        pacer.TryPause(first, TimeSpan.FromSeconds(20));

        Advance(5);
        Assert.True(pacer.TryPause(second, TimeSpan.FromSeconds(3600)));
        pacer.Finish(third, isAnswered: true);
        Assert.Equal((false, 15), Start(pacer));

        Advance(15);
        Assert.True(Start(pacer, running: 0).IsStarted);
        Assert.Equal((false, null), Start(pacer, running: 1));
    }

    [Theory]
    [InlineData(1, 5)]
    [InlineData(5, 5)]
    [InlineData(6, 6)]
    public void The_provider_can_lengthen_a_pause_and_not_shorten_it(int asked, int pause)
    {
        var pacer = Create();
        pacer.TryStart(0, out var limited, out _);
        pacer.TryPause(limited, TimeSpan.FromSeconds(asked));

        Assert.Equal((false, pause), Start(pacer));
    }

    /// <summary>The oldest start of the last minute is longer ago than a minute, so there is nothing to wait for but no time either.</summary>
    [Fact]
    public async Task A_request_that_wants_to_start_again_after_the_end_gets_no_turn()
    {
        var pacer = Create(requestsPerMinute: 1);
        pacer.TryStart(0, out _, out _);
        Advance(481);

        Assert.False(await pacer.StartAgainAsync(
            (wait, _) => throw new InvalidOperationException($"It waits for {wait}"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void A_pause_has_to_end_while_a_request_may_still_be_sent()
    {
        var pacer = Create();
        Advance(400);
        pacer.TryStart(0, out var ticket, out _);

        Assert.False(pacer.TryPause(ticket, TimeSpan.FromSeconds(81)));
        Assert.True(pacer.TryPause(ticket, TimeSpan.FromSeconds(80)));
    }

    [Fact]
    public void Every_pause_is_a_little_longer_than_asked()
    {
        var pacer = Create(jitter: TimeSpan.FromSeconds(0.5));
        pacer.TryStart(0, out var ticket, out _);
        pacer.TryPause(ticket, TimeSpan.FromSeconds(20));

        Assert.Equal((false, 20.5), Start(pacer));
    }

    private (bool IsStarted, double? Wait) Start(RequestPacer pacer, int running = 0)
    {
        var isStarted = pacer.TryStart(running, out _, out var wait);
        return (isStarted, wait?.TotalSeconds);
    }

    private void Advance(double seconds) => _clock.Advance(TimeSpan.FromSeconds(seconds));

    private RequestPacer Create(int maxParallel = 8, int requestsPerMinute = 0, TimeSpan jitter = default) => new(
        new BatchLimits(new BatchLimit(maxParallel, "root"), new BatchLimit(requestsPerMinute, "root")),
        new SendWindow(_clock, SendWindow.BatchLength),
        _clock,
        () => jitter);
}
