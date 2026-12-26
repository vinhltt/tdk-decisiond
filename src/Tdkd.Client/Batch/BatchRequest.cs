using Tdkd.Client.Decisions;

namespace Tdkd.Client.Batch;

/// <summary>One line of the input of <c>tdkd decide-batch</c>: the request of <c>tdkd decide</c> with a name for its answer.</summary>
internal sealed record BatchRequest : DecisionRequest
{
    /// <summary>Unique in the batch. It is repeated in the line with the answer.</summary>
    public required string Id { get; init; }
}

/// <param name="Line">Where the request stands in the input, counted from 1.</param>
internal sealed record BatchEntry(int Line, BatchRequest Request);
