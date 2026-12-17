using System.Text.Json.Serialization;

namespace Tdkd.Client.Decisions;

/// <summary>The answer JSON printed by <c>decide</c>, <c>is</c>, <c>choose</c> and <c>score</c>.</summary>
/// <remarks>Probabilities of different models cannot be compared, so every answer names its provider and model.</remarks>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(NoulAnswer), "noul")]
[JsonDerivedType(typeof(ChoiceAnswer), "choice")]
[JsonDerivedType(typeof(ScoreAnswer), "score")]
internal abstract record DecisionAnswer
{
    public const int CurrentSchemaVersion = 1;

    [JsonPropertyOrder(-3)]
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>
    /// Probability from 0 to 1. Noul: that the statement is true. Choice: of the chosen option. Score: of the most likely
    /// level. Absent when the provider does not report it.
    /// </summary>
    [JsonPropertyOrder(-1)]
    public double? P { get; init; }

    /// <summary>Probability of each option by name, or of each level by its number, when the provider reports them.</summary>
    public IReadOnlyDictionary<string, double>? Probabilities { get; init; }

    /// <summary>
    /// Concrete model id the provider reports, not the alias that was asked for. It is the requested id only when the
    /// response names no model.
    /// </summary>
    public required string Model { get; init; }

    /// <summary>Binding that answered: a built-in provider or a declared endpoint.</summary>
    public required string Provider { get; init; }

    public required string Profile { get; init; }

    /// <summary>Absent when the provider reports no usage.</summary>
    public TokenUsage? Usage { get; init; }
}

internal sealed record NoulAnswer : DecisionAnswer
{
    /// <summary>True when the probability of yes is at least one half.</summary>
    [JsonPropertyOrder(-2)]
    public required bool Answer { get; init; }
}

internal sealed record ChoiceAnswer : DecisionAnswer
{
    /// <summary>Name of the option with the highest probability.</summary>
    [JsonPropertyOrder(-2)]
    public required string Answer { get; init; }
}

internal sealed record ScoreAnswer : DecisionAnswer
{
    /// <summary>Expected level, counted from 0; it may fall between two levels.</summary>
    [JsonPropertyOrder(-2)]
    public required double Answer { get; init; }
}

internal sealed record TokenUsage
{
    public required long InputTokens { get; init; }

    public long? OutputTokens { get; init; }
}
