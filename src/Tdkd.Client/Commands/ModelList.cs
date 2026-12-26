using System.Text.Json.Serialization;

namespace Tdkd.Client.Commands;

/// <summary>The JSON printed by <c>models</c>.</summary>
internal sealed record ModelList
{
    public const int CurrentSchemaVersion = 1;

    [JsonPropertyOrder(-1)]
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>Absent for a local endpoint when no profile is selected.</summary>
    public string? Profile { get; init; }

    public required IReadOnlyList<ProviderModels> Providers { get; init; }

    /// <summary>
    /// The models that a request without a provider and a model asks one after the other. Absent when the profile has no list
    /// or one provider was asked for.
    /// </summary>
    public IReadOnlyList<ListedModel>? ModelOrder { get; init; }
}

internal sealed record ListedModel
{
    public required string Provider { get; init; }

    /// <summary>
    /// With the default of the provider where the entry names no model. Absent when that is not known, because the provider is
    /// not available.
    /// </summary>
    public string? Model { get; init; }

    /// <summary>Why the entry is skipped: <c>provider_not_available</c> or <c>model_not_allowed</c>. Absent when it is asked.</summary>
    public string? Problem { get; init; }
}

internal sealed record ProviderModels
{
    /// <summary>Value for <c>--provider</c>: a built-in provider or a declared endpoint.</summary>
    public required string Provider { get; init; }

    /// <summary>Used when the request names no model. Absent when no model is allowed.</summary>
    public string? DefaultModel { get; init; }

    /// <summary>Absent when any model is allowed; an empty list allows none.</summary>
    public IReadOnlyList<string>? AllowedModels { get; init; }
}
