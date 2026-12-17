using System.Text.Json.Serialization;
using Tdkd.Contracts.Upstream;

namespace Tdkd.Contracts.Protocol;

/// <summary>Where the broker runs relative to the agent.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<ProtectionLevel>))]
public enum ProtectionLevel
{
    /// <summary>Same OS user as the agent; keys are protected by process hardening and the vault passphrase.</summary>
    L1,

    /// <summary>A service under its own OS account.</summary>
    L2,
}

/// <summary>Where a binding's key comes from at unlock.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<KeySourceKind>))]
public enum KeySourceKind
{
    [JsonStringEnumMemberName("local-vault")]
    LocalVault,

    [JsonStringEnumMemberName("env")]
    Env,

    [JsonStringEnumMemberName("exec")]
    Exec,
}

[JsonConverter(typeof(JsonStringEnumConverter<BindingKind>))]
public enum BindingKind
{
    [JsonStringEnumMemberName("provider")]
    Provider,

    [JsonStringEnumMemberName("endpoint")]
    Endpoint,
}

/// <summary>
/// Response of <c>GET /status</c>. Any local process can read it, so it never holds a key, value hint, recipient or account id.
/// </summary>
public sealed record BrokerStatus
{
    public required string Version { get; init; }

    public required ProtectionLevel Protection { get; init; }

    /// <summary>When the broker wipes its keys and exits; absent when it has no time limit.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    public required IReadOnlyList<UnlockedProfile> Profiles { get; init; }
}

public sealed record UnlockedProfile
{
    public required string Name { get; init; }

    /// <summary>Binding used when the caller names no provider.</summary>
    public string? DefaultBinding { get; init; }

    public required IReadOnlyList<BindingStatus> Bindings { get; init; }
}

public sealed record BindingStatus
{
    /// <summary>Provider or endpoint name, as sent in <see cref="BrokerProtocol.BindingHeader"/>.</summary>
    public required string Name { get; init; }

    public required BindingKind Kind { get; init; }

    public required string Origin { get; init; }

    /// <summary>Tells the client which adapter speaks to a declared endpoint.</summary>
    public required WireFormat Format { get; init; }

    /// <summary>Absent for an endpoint that needs no key.</summary>
    public KeySourceKind? KeySource { get; init; }

    /// <summary>Absent when any model is allowed; an empty list allows none.</summary>
    public IReadOnlyList<string>? AllowedModels { get; init; }

    public required BudgetStatus Budget { get; init; }
}

/// <summary>Usage of one binding during one UTC day. A missing limit means the dimension is not limited.</summary>
public sealed record BudgetStatus
{
    public required DateOnly Day { get; init; }

    public required long RequestsUsed { get; init; }

    public long? RequestsLimit { get; init; }

    public required long InputTokensUsed { get; init; }

    public long? InputTokensLimit { get; init; }
}
