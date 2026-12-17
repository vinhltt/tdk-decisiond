using System.Text.Json.Serialization;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Contracts.Configuration;

/// <summary>
/// <c>config.json</c>: the broker writes project mappings, the client reads all of it. It is plain text that an agent can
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
}

/// <param name="Path">Absolute directory path.</param>
public sealed record ProjectMapping(
    [property: JsonRequired] string Path,
    [property: JsonRequired] string Profile);

/// <param name="Origin">Must parse as a loopback <see cref="UpstreamOrigin"/>.</param>
public sealed record LocalEndpoint(
    [property: JsonRequired] string Name,
    [property: JsonRequired] string Origin,
    [property: JsonRequired] WireFormat Format,
    string? Model = null);
