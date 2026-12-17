using Tdkd.Contracts.Upstream;

namespace Tdkd.Vault.Payload;

/// <summary>Everything inside <c>vault.age</c>. Disposing it zeroes the keys and the recovery recipient.</summary>
/// <remarks>
/// These are mutable classes, not records, on purpose: a record would print its fields in <c>ToString</c> and copy
/// references to secret buffers in <c>with</c> expressions.
/// </remarks>
public sealed class VaultPayload : IDisposable
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>Grows by one on every save. <see cref="IVaultSession.Save"/> sets it.</summary>
    public long Generation { get; set; }

    /// <summary>
    /// The recovery recipient, or null when recovery is off. Confidential: with it, anyone could forge a vault.
    /// </summary>
    public byte[]? RecoveryRecipient { get; set; }

    public List<VaultProfile> Profiles { get; } = [];

    public VaultProfile? FindProfile(string name) => Profiles.Find(profile => profile.Name == name);

    public void Dispose()
    {
        SecretBytes.Zero(RecoveryRecipient);
        foreach (var binding in Profiles.SelectMany(profile => profile.Bindings))
        {
            binding.Key?.Dispose();
        }
    }
}

public sealed class VaultProfile
{
    public required string Name { get; init; }

    /// <summary>Binding used when the caller names no provider.</summary>
    public string? DefaultBinding { get; set; }

    public List<VaultBinding> Bindings { get; } = [];

    public VaultBinding? FindBinding(string name) => Bindings.Find(binding => binding.Name == name);
}

/// <summary>Ties one key to one upstream inside one profile.</summary>
public sealed class VaultBinding
{
    /// <summary>A built-in provider name, or the endpoint's own name when <see cref="Endpoint"/> is set.</summary>
    public required string Name { get; init; }

    /// <summary>The upstream of a declared endpoint; null for a built-in provider, whose origin is compiled in.</summary>
    public VaultEndpoint? Endpoint { get; init; }

    /// <summary>Null only for a declared endpoint that needs no key.</summary>
    public VaultKey? Key { get; set; }

    /// <summary>Fills the account placeholder of a built-in route; see <see cref="RouteTemplate.ResolvePath"/>.</summary>
    public string? AccountId { get; set; }

    /// <summary>Null allows any model; an empty list allows none, so removing the last entry never opens the binding.</summary>
    public List<string>? AllowedModels { get; set; }

    public BudgetLimit Budget { get; set; } = BudgetLimit.None;
}

/// <summary>Upstream of a declared endpoint. It lives in the vault so that nobody can point the key at another host.</summary>
public sealed class VaultEndpoint
{
    public required UpstreamOrigin Origin { get; init; }

    public required WireFormat Format { get; init; }

    public required AuthHeader Auth { get; init; }

    /// <summary>Contents of a private CA certificate, not its path, because an agent could replace the file.</summary>
    public string? CaCertificatePem { get; init; }
}

/// <summary>Limits per UTC day. Null means the dimension is not limited.</summary>
public sealed record BudgetLimit(long? RequestsPerDay, long? InputTokensPerDay)
{
    public static BudgetLimit None { get; } = new(null, null);
}
