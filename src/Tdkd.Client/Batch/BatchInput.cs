using Tdkd.Client.Decisions;
using Tdkd.Contracts;

namespace Tdkd.Client.Batch;

/// <summary>Reads the questions of a batch and refuses all of them when one is wrong, before any of them costs something.</summary>
internal static class BatchInput
{
    public const int MaxQuestions = 500;

    private const int MaxIdLength = 64;

    /// <param name="text">JSON Lines. A line without text is left out.</param>
    /// <returns>At least one question.</returns>
    /// <exception cref="ClientException">The input is invalid; the message names the line of the first problem.</exception>
    public static IReadOnlyList<BatchEntry> Parse(string text)
    {
        var entries = new List<BatchEntry>();
        var lineOfId = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (index, line) in text.Split('\n').Index())
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var entry = new BatchEntry(index + 1, ParseLine(index + 1, line));
            if (!lineOfId.TryAdd(entry.Request.Id, entry.Line))
            {
                throw Invalid(
                    entry.Line,
                    $"the id {entry.Request.Id} is already used in line {lineOfId[entry.Request.Id]}, but every question needs its own");
            }

            if (entries.Count == MaxQuestions)
            {
                throw Invalid(entry.Line, $"a batch has at most {MaxQuestions} questions");
            }

            if (entries.Count > 0)
            {
                RequireSameModel(entries[0], entry);
            }

            entries.Add(entry);
        }

        return entries.Count > 0
            ? entries
            : throw new ClientException(
                ExitCodes.InvalidUsage, "the batch has no question. Write each one as a JSON object on a line of its own");
    }

    /// <summary>Says in which line of the input a request is that turned out to be wrong.</summary>
    public static ClientException InLine(int line, ClientException problem) =>
        new(problem.ExitCode, $"line {line}: {problem.Problem}", problem) { Kind = problem.Kind, Advice = problem.Advice };

    private static BatchRequest ParseLine(int line, string json)
    {
        try
        {
            var request = RequestInput.Parse(json, DecisionJsonContext.Default.BatchRequest);
            RequireId(request.Id);
            DecisionRequestValidator.Validate(request);
            return request;
        }
        catch (ClientException problem)
        {
            throw InLine(line, problem);
        }
    }

    private static void RequireId(string id)
    {
        if (id.Length is 0 or > MaxIdLength || !id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
        {
            throw new ClientException(
                ExitCodes.InvalidUsage,
                $"the request is invalid: an id has 1 to {MaxIdLength} letters, digits, dots, underscores or dashes");
        }
    }

    /// <summary>The answers of a batch can be compared with each other, so one model gives all of them.</summary>
    private static void RequireSameModel(BatchEntry first, BatchEntry entry)
    {
        if (entry.Request.Model != first.Request.Model)
        {
            throw Invalid(
                entry.Line,
                $"the request names {NameOf(entry.Request.Model)}, but the one in line {first.Line} names {NameOf(first.Request.Model)}. "
                + "All questions of a batch go to one model, so name the same one in each of them or none at all");
        }
    }

    private static string NameOf(string? model) => model is null ? "no model" : $"the model {SafeText.OneLine(model)}";

    private static ClientException Invalid(int line, string problem) =>
        InLine(line, new ClientException(ExitCodes.InvalidUsage, problem));
}
