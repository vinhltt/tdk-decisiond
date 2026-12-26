using Tdkd.Client.Decisions;
using Tdkd.Client.Transport;
using Tdkd.Contracts;

namespace Tdkd.Client.Batch;

/// <summary>One question that is ready to be sent.</summary>
/// <param name="SendAsync">Sends it once.</param>
/// <param name="ReadError">Words a response without a successful status.</param>
/// <param name="ReadAnswer">Reads a response with a successful status.</param>
/// <param name="Connection">Closed as soon as the question is settled.</param>
internal sealed record BatchQuestion(
    Func<CancellationToken, Task<UpstreamResponse>> SendAsync,
    Func<UpstreamResponse, ClientException> ReadError,
    Func<UpstreamResponse, DecisionAnswer> ReadAnswer,
    IDisposable? Connection);

/// <summary>
/// Asks the questions of a batch, as many at a time as the pacer lets through. A question that meets a rate limit is asked again.
/// Every other failure is final, because the provider may have charged the question.
/// </summary>
/// <remarks>Everything but the requests themselves happens in one loop, so that no two of its steps run at the same time.</remarks>
/// <param name="window">No question is sent after its end.</param>
/// <param name="end">Canceled when the command has to end, whether every response has arrived or not.</param>
internal sealed class BatchRun(
    IReadOnlyList<BatchQuestion> questions,
    RequestPacer pacer,
    SendWindow window,
    Func<TimeSpan, CancellationToken, Task> delay,
    BatchReport report,
    CancellationToken end)
{
    /// <summary>When the command ends. An agent that waits ten minutes for it still gets everything.</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromSeconds(540);

    // An earlier question that has to be asked again goes before the later ones.
    private readonly SortedSet<int> _open = [.. Enumerable.Range(0, questions.Count)];
    private readonly List<RunningQuestion> _running = [];

    /// <summary>Set once the batch sends nothing any more: what a question gets that is open then.</summary>
    private BatchError? _ending;

    /// <summary>
    /// For a question whose broker ended before it passed on the answer, when it is too late to ask again. Another broker may be
    /// running by then, so nobody has to unlock one.
    /// </summary>
    public static ClientException LostWithoutTimeLeft() => OutOfTime(
        "the broker ended before it passed on an answer, and there was no time left to ask again");

    /// <summary>Returns when every question is settled.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, end);
        while (_open.Count > 0 || _running.Count > 0)
        {
            TimeSpan? wait = null;
            if (_open.Count > 0)
            {
                if (window.IsOpen && pacer.TryStart(_running.Count, out var ticket, out wait))
                {
                    var next = _open.Min;
                    _open.Remove(next);
                    _running.Add(new RunningQuestion(next, ticket, AskAsync(questions[next], stop.Token)));
                    continue;
                }

                if (!window.IsOpenAfter(wait ?? TimeSpan.Zero))
                {
                    EndOutOfTime();
                    continue;
                }
            }

            await WaitForResponseAsync(wait, cancellationToken);
            foreach (var finished in _running.Where(question => question.Outcome.IsCompleted).ToList())
            {
                _running.Remove(finished);
                Settle(finished, await finished.Outcome);
            }
        }
    }

    /// <param name="atMost">Null waits for a response however long it takes.</param>
    private async Task WaitForResponseAsync(TimeSpan? atMost, CancellationToken cancellationToken)
    {
        var responses = _running.Select(question => (Task)question.Outcome);
        if (atMost is not { } time)
        {
            await Task.WhenAny(responses);
            return;
        }

        using var responseCame = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await Task.WhenAny(responses.Append(delay(time, responseCame.Token)));
        await responseCame.CancelAsync();
        cancellationToken.ThrowIfCancellationRequested();
    }

    private async Task<Outcome> AskAsync(BatchQuestion question, CancellationToken stop)
    {
        try
        {
            var response = await question.SendAsync(stop);
            return response.Status is >= 200 and < 300
                ? new Outcome(question.ReadAnswer(response), null)
                : new Outcome(null, question.ReadError(response), response.RetryAfter);
        }
        catch (BrokerNotRunningException) when (!window.IsOpen)
        {
            return new Outcome(null, LostWithoutTimeLeft());
        }
        catch (ClientException failure)
        {
            return new Outcome(null, failure);
        }
        catch (OperationCanceledException) when (end.IsCancellationRequested)
        {
            return new Outcome(null, OutOfTime(
                $"no answer came until the batch had to end, {MaxDuration.TotalSeconds} seconds after its start"));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The answers to the other questions are paid for, so they are still waited for and printed.
            var (exitCode, message) = ClientFailure.Describe(exception);
            return new Outcome(null, new ClientException(exitCode, message, exception));
        }
    }

    private static ClientException OutOfTime(string problem) =>
        new(ExitCodes.UpstreamFailed, $"{problem}. The question may still cost money") { Kind = FailureKind.OutOfTime };

    private void Settle(RunningQuestion question, Outcome outcome)
    {
        if (outcome.Answer is { } answer)
        {
            pacer.Finish(question.Ticket, isAnswered: true);
            report.Answer(question.Index, answer);
            Close(question.Index);
            return;
        }

        var failure = outcome.Failure!;
        if (UpstreamCall.IsBusy(failure))
        {
            if (_ending is null && !pacer.TryPause(question.Ticket, outcome.Pause))
            {
                EndOnRateLimit(failure, outcome.Pause);
            }

            if (_ending is null)
            {
                _open.Add(question.Index);
            }
            else
            {
                Fail(question.Index, _ending);
            }

            return;
        }

        pacer.Finish(question.Ticket, isAnswered: false);
        Fail(question.Index, BatchError.Of(failure));
        if (_ending is null && BatchReason.StopsBatch(failure))
        {
            End(BatchError.NotSent(report.IdOf(question.Index), failure), failure.Message);
        }
    }

    private void EndOnRateLimit(ClientException failure, TimeSpan? asked)
    {
        var pause = asked is { } wanted && wanted > TimeSpan.Zero
            ? $" and asks for a pause of {Math.Ceiling(wanted.TotalSeconds)} seconds"
            : "";
        End(
            new BatchError(
                failure.ExitCode,
                Fallback.FallbackReason.RateLimited,
                $"the provider limits the rate{pause}, and the batch stopped waiting for it. Try again later"),
            $"the batch stopped waiting for the rate limit: {failure.Message}");
    }

    private void EndOutOfTime()
    {
        var message = $"the batch sends no question later than {SendWindow.BatchLength.TotalSeconds} seconds after its start";
        End(new BatchError(ExitCodes.UpstreamFailed, BatchReason.OutOfTime, $"{message}, so there is no answer"), message);
    }

    /// <param name="ending">What every open question gets.</param>
    private void End(BatchError ending, string explanation)
    {
        _ending = ending;
        report.Explain(explanation);
        foreach (var question in _open)
        {
            Fail(question, ending);
        }

        _open.Clear();
    }

    private void Fail(int question, BatchError failure)
    {
        report.Fail(question, failure);
        Close(question);
    }

    private void Close(int question) => questions[question].Connection?.Dispose();

    private sealed record RunningQuestion(int Index, int Ticket, Task<Outcome> Outcome);

    /// <param name="Pause">How long the provider asks to wait; null when it does not say.</param>
    private sealed record Outcome(DecisionAnswer? Answer, ClientException? Failure, TimeSpan? Pause = null);
}
