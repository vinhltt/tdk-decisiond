using Tdkd.Client.Batch;
using Tdkd.Client.Decisions;
using Tdkd.Client.Profiles;
using Tdkd.Client.Transport;
using Tdkd.Contracts;

namespace Tdkd.Client.Tests.Batch;

/// <summary>What a batch does while requests are still running, with responses that arrive when the test says so.</summary>
public sealed class BatchRunTests : IDisposable
{
    private readonly ManualClock _clock = new();
    private readonly LineWriter _output = new();
    private readonly StringWriter _error = new();

    // The batch runs on another thread than the test, so the requests exist before the first one is sent.
    private readonly TaskCompletionSource<UpstreamResponse>[] _requests =
        [.. Enumerable.Range(0, 4).Select(_ => new TaskCompletionSource<UpstreamResponse>(TaskCreationOptions.RunContinuationsAsynchronously))];

    private int _sent;

    private int Sent => Volatile.Read(ref _sent);

    public void Dispose()
    {
        _output.Dispose();
        _error.Dispose();
    }

    [Fact]
    public async Task A_line_is_printed_as_soon_as_its_question_is_settled()
    {
        var (run, report) = Start(questions: 3, maxParallel: 3);

        _requests[1].SetResult(new UpstreamResponse(200, []));
        await WaitForAsync(() => _output.Text.Contains("\"id\":\"q2\"", StringComparison.Ordinal));
        Assert.DoesNotContain("q1", _output.Text);

        _requests[0].SetResult(new UpstreamResponse(200, []));
        _requests[2].SetResult(new UpstreamResponse(200, []));
        await run;
        Assert.Equal(ExitCodes.Success, report.Finish());
    }

    [Fact]
    public async Task The_next_question_starts_only_when_another_one_is_settled()
    {
        var (run, _) = Start(questions: 4, maxParallel: 2);
        Assert.Equal(2, Sent);

        _requests[0].SetResult(new UpstreamResponse(200, []));
        await WaitForAsync(() => Sent == 3);

        _requests[1].SetResult(new UpstreamResponse(200, []));
        await WaitForAsync(() => Sent == 4);
        _requests[2].SetResult(new UpstreamResponse(200, []));
        _requests[3].SetResult(new UpstreamResponse(200, []));
        await run;
    }

    [Fact]
    public async Task What_runs_already_when_the_batch_stops_is_waited_for()
    {
        var (run, report) = Start(questions: 4, maxParallel: 3);

        _requests[0].SetException(new ClientException(ExitCodes.UpstreamAuthRejected, "sample")
        {
            Kind = FailureKind.UpstreamStatus,
            Status = 401,
        });
        await WaitForAsync(() => _output.Text.Contains("not_sent", StringComparison.Ordinal));
        Assert.False(run.IsCompleted, "The answers that are on their way were thrown away");

        _requests[1].SetResult(new UpstreamResponse(200, []));
        _requests[2].SetResult(new UpstreamResponse(429, []));
        await run;

        // The last one met a rate limit, but the batch asks nothing again after it stopped.
        Assert.Equal(3, Sent);
        Assert.Contains("\"id\":\"q2\",\"answer\"", _output.Text);
        Assert.Equal(2, _output.Text.Split("not_sent").Length - 1);
        Assert.Equal(ExitCodes.BatchIncomplete, report.Finish());
    }

    /// <summary>A mistake in this program must not lose the answers that are paid for.</summary>
    [Fact]
    public async Task An_unexpected_failure_stops_the_batch_and_keeps_the_other_answers()
    {
        var (run, _) = Start(questions: 3, maxParallel: 2);

        _requests[0].SetException(new InvalidOperationException("sample"));
        await WaitForAsync(() => _output.Text.Contains("not_sent", StringComparison.Ordinal));
        _requests[1].SetResult(new UpstreamResponse(200, []));
        await run;

        Assert.Contains("{\"exit_code\":70,\"reason\":\"internal_error\"", _output.Text);
        Assert.Contains("\"id\":\"q2\",\"answer\"", _output.Text);
    }

    [Fact]
    public async Task A_batch_that_is_canceled_ends_at_once()
    {
        using var cancel = new CancellationTokenSource();
        var (run, _) = Start(questions: 1, maxParallel: 1, cancel.Token);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        Assert.Equal("", _output.Text);
    }

    private static async Task WaitForAsync(Func<bool> condition)
    {
        while (!condition())
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    private (Task Run, BatchReport Report) Start(int questions, int maxParallel, CancellationToken? cancellationToken = null)
    {
        var window = new SendWindow(_clock, SendWindow.BatchLength);
        var pacer = new RequestPacer(
            new BatchLimits(new BatchLimit(maxParallel, "root"), new BatchLimit(0, "root")), window, _clock, () => TimeSpan.Zero);
        var report = new BatchReport([.. Enumerable.Range(1, questions).Select(number => $"q{number}")], _output, _error);
        var question = new BatchQuestion(
            stop =>
            {
                var response = _requests[Interlocked.Increment(ref _sent) - 1];
                stop.Register(() => response.TrySetCanceled(stop));
                return response.Task;
            },
            response => new ClientException(ExitCodes.UpstreamFailed, "sample")
            {
                Kind = FailureKind.UpstreamStatus,
                Status = response.Status,
            },
            _ => new NoulAnswer { Answer = true, Model = "sample-model-1", Provider = "sample-gw", Profile = "sample-dev" },
            null);
        var run = new BatchRun(
            [.. Enumerable.Repeat(question, questions)],
            pacer,
            window,
            (_, _) => throw new InvalidOperationException("Nothing here has to wait"),
            report,
            CancellationToken.None);
        return (run.RunAsync(cancellationToken ?? TestContext.Current.CancellationToken), report);
    }

    /// <summary>Shows only what was flushed, and can be read while the batch writes.</summary>
    private sealed class LineWriter : StringWriter
    {
        private volatile string _text = "";

        public string Text => _text;

        public override void Flush() => _text = ToString();
    }
}
