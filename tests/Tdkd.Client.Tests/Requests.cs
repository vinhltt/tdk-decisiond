using System.Text.Json;
using Tdkd.Client.Decisions;

namespace Tdkd.Client.Tests;

/// <summary>Short ways to write a request in a test.</summary>
internal static class Requests
{
    public static DecisionRequest Noul(string question = "Sample?", string state = "sample", string? model = null) =>
        Create(DecisionKind.Noul, question, state, null, model);

    public static DecisionRequest Choice(string question, string state, params DecisionOption[] options) =>
        Create(DecisionKind.Choice, question, state, options, null);

    public static DecisionRequest Score(string question, string state, params DecisionOption[] levels) =>
        Create(DecisionKind.Score, question, state, levels, null);

    public static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static DecisionRequest Create(
        DecisionKind kind, string question, string state, IReadOnlyList<DecisionOption>? options, string? model) => new()
        {
            Kind = kind,
            Question = question,
            State = RequestInput.TextState(state),
            Options = options,
            Model = model,
        };
}
