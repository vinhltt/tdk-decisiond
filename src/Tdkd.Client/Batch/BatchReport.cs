using System.Text.Json;
using Tdkd.Client.Decisions;
using Tdkd.Contracts;

namespace Tdkd.Client.Batch;

/// <summary>Prints one line for each question as soon as it is settled, and says at the end how the batch went.</summary>
/// <param name="ids">The ids of the questions in the order of the input.</param>
/// <param name="output">Gets the lines. Each one is flushed, so that it survives when the command is stopped later.</param>
/// <param name="error">Gets why the batch ended early, and the summary.</param>
internal sealed class BatchReport(IReadOnlyList<string> ids, TextWriter output, TextWriter error)
{
    private readonly BatchError?[] _errors = new BatchError?[ids.Count];
    private int _answered;

    public string IdOf(int question) => ids[question];

    public void Answer(int question, DecisionAnswer answer)
    {
        _answered++;
        Print(new BatchLine { Id = ids[question], Answer = answer });
    }

    public void Fail(int question, BatchError failure)
    {
        _errors[question] = failure;
        Print(new BatchLine { Id = ids[question], Error = failure });
    }

    /// <summary>Says why the batch sends nothing any more.</summary>
    public void Explain(string message) => error.WriteLine($"tdkd: {message}");

    /// <summary>For a failure that comes before the first question can be sent. It counts as the one of that question.</summary>
    public void FailAll(ClientException failure)
    {
        Explain(failure.Message);
        Fail(0, BatchError.Of(failure));
        for (var question = 1; question < ids.Count; question++)
        {
            Fail(question, BatchError.NotSent(ids[0], failure));
        }
    }

    /// <summary>Prints the summary. Every question has its line by then.</summary>
    /// <returns>The exit code of the command.</returns>
    public int Finish()
    {
        var reasons = _errors.OfType<BatchError>().CountBy(failure => failure.Reason)
            .OrderByDescending(reason => reason.Value).ThenBy(reason => reason.Key, StringComparer.Ordinal)
            .Select(reason => $"{reason.Value} {reason.Key}")
            .ToList();
        Explain($"{_answered} of {ids.Count} questions were answered"
            + (reasons.Count == 0 ? "" : $". Without an answer: {string.Join(", ", reasons)}"));
        return _answered == ids.Count ? ExitCodes.Success
            : _answered > 0 ? ExitCodes.BatchIncomplete
            : _errors.OfType<BatchError>().First(failure => failure.Reason != BatchReason.NotSent).ExitCode;
    }

    private void Print(BatchLine line)
    {
        output.WriteLine(JsonSerializer.Serialize(line, DecisionJsonContext.Default.BatchLine));
        output.Flush();
    }
}
