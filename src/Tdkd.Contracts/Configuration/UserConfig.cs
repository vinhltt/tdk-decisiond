using System.Text.Json.Serialization;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Contracts.Configuration;

/// <summary>
/// <c>config.json</c>: the broker writes project mappings and lists of models, the client reads all of it. It is plain text that an agent can
/// edit, so it never holds a secret, a key binding or the origin of an endpoint that has a key.
/// </summary>
/// <remarks>The properties with defaults have setters because the source generator overwrites init-only defaults.</remarks>
public sealed record UserConfig
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>Used when nothing more specific selects a profile.</summary>
    public string? DefaultProfile { get; set; }

    /// <summary>Directory to profile mappings. The longest path that contains the working directory wins.</summary>
    public IReadOnlyList<ProjectMapping> Projects { get; set; } = [];

    /// <summary>Endpoints without a key on a loopback address. The client calls them directly, without the broker.</summary>
    public IReadOnlyList<LocalEndpoint> LocalEndpoints { get; set; } = [];

    /// <summary>
    /// The models that a profile asks one after the other, at most one list for each profile. Older clients ignore it.
    /// </summary>
    public IReadOnlyList<ModelOrder> ModelOrder { get; set; } = [];
}

/// <param name="Path">Absolute directory path.</param>
public sealed record ProjectMapping(
    [property: JsonRequired] string Path,
    [property: JsonRequired] string Profile);

/// <param name="Models">
/// The first one is asked first, and each of the others only when those before it gave no answer. It has 1 to
/// <see cref="MaxModels"/> entries.
/// </param>
public sealed record ModelOrder(
    [property: JsonRequired] string Profile,
    [property: JsonRequired] IReadOnlyList<ModelChoice> Models)
{
    /// <summary>Every model may cost a request, and a person or an agent waits for all of them.</summary>
    public const int MaxModels = 4;
}

/// <param name="Provider">A provider or a declared endpoint of the profile.</param>
/// <param name="Model">Null stands for the model that the provider uses when a request names none.</param>
public sealed record ModelChoice(
    [property: JsonRequired] string Provider,
    string? Model = null);

/// <param name="Origin">Must parse as a loopback <see cref="UpstreamOrigin"/>.</param>
public sealed record LocalEndpoint(
    [property: JsonRequired] string Name,
    [property: JsonRequired] string Origin,
    [property: JsonRequired] WireFormat Format,
    string? Model = null);
