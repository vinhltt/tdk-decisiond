using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tdkd.Client.Decisions;

/// <summary>The kinds of judgment every provider is mapped to.</summary>
[JsonConverter(typeof(DecisionKindConverter))]
internal enum DecisionKind
{
    /// <summary>How likely a statement is true.</summary>
    [JsonStringEnumMemberName("noul")]
    Noul,

    /// <summary>Which of the named options fits best.</summary>
    [JsonStringEnumMemberName("choice")]
    Choice,

    /// <summary>Where the content falls on an ordered scale.</summary>
    [JsonStringEnumMemberName("score")]
    Score,
}

/// <summary>Accepts only the names. The plain converter also reads numbers, even those that stand for no kind.</summary>
internal sealed class DecisionKindConverter() : JsonStringEnumConverter<DecisionKind>(namingPolicy: null, allowIntegerValues: false);

/// <summary>The request JSON of <c>tdkd decide</c>: one judgment, independent of any provider.</summary>
internal sealed record DecisionRequest
{
    public required DecisionKind Kind { get; init; }

    public required string Question { get; init; }

    /// <summary>The content to judge: a JSON string, object or array.</summary>
    public required JsonElement State { get; init; }

    /// <summary>
    /// For a choice, the options in any order. For a score, the levels from lowest to highest; the first level is 0. A noul
    /// has none.
    /// </summary>
    public IReadOnlyList<DecisionOption>? Options { get; init; }

    /// <summary>Null lets the adapter use its pinned default model.</summary>
    public string? Model { get; init; }
}

/// <param name="Name">Names the option by its content; a choice returns this text as its answer.</param>
/// <param name="Description">When the option applies.</param>
internal sealed record DecisionOption([property: JsonRequired] string Name, string? Description = null);
