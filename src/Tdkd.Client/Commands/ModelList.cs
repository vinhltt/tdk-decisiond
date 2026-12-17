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
