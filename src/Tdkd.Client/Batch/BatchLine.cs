using Tdkd.Client.Decisions;

namespace Tdkd.Client.Batch;

/// <summary>One line of the output: a question with its answer or with the reason why it has none.</summary>
internal sealed record BatchLine
{
    public required string Id { get; init; }

    /// <summary>What <c>tdkd decide</c> prints for the question.</summary>
    public DecisionAnswer? Answer { get; init; }

    public BatchError? Error { get; init; }
}

/// <param name="ExitCode">What <c>tdkd decide</c> would have ended with.</param>
/// <param name="Reason">One of the words of <see cref="BatchReason"/>.</param>
internal sealed record BatchError(int ExitCode, string Reason, string Message)
{
    public static BatchError Of(ClientException failure) => new(failure.ExitCode, BatchReason.Of(failure), failure.Message);

    /// <param name="id">The question whose failure ended the batch.</param>
    public static BatchError NotSent(string id, ClientException failure) => new(
        failure.ExitCode,
        BatchReason.NotSent,
        $"there is no answer, because the batch stopped at the question {id} with exit code {failure.ExitCode}");
}
