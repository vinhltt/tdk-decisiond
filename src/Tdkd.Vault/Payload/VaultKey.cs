using Tdkd.Contracts.Protocol;

namespace Tdkd.Vault.Payload;

/// <summary>Where a binding's key comes from at unlock.</summary>
public abstract class VaultKey : IDisposable
{
    public abstract KeySourceKind Source { get; }

    public virtual void Dispose()
    {
    }
}

/// <summary>A key stored in the vault itself.</summary>
/// <param name="value">The key as ASCII bytes. This object takes ownership and zeroes it.</param>
/// <param name="hint">Public prefix and last four characters, such as <c>sk-sample-…a1b2</c>, or <c>…</c> for a short key.</param>
public sealed class StoredKey(byte[] value, string hint) : VaultKey
{
    public override KeySourceKind Source => KeySourceKind.LocalVault;

    public ReadOnlyMemory<byte> Value => value;

    public string Hint { get; } = hint;

    public override void Dispose() => SecretBytes.Zero(value);
}

/// <summary>A key that a secret manager puts into the broker's environment at unlock.</summary>
/// <param name="variable">The only variable this binding accepts; the command line has to name it as well.</param>
public sealed class EnvironmentKey(string variable) : VaultKey
{
    public override KeySourceKind Source => KeySourceKind.Env;

    public string Variable { get; } = variable;
}

/// <summary>A key printed by a helper program that the broker runs directly, without a shell.</summary>
public sealed class HelperKey : VaultKey
{
    public override KeySourceKind Source => KeySourceKind.Exec;

    /// <summary>Absolute path of the helper.</summary>
    public required string FileName { get; init; }

    /// <summary>Lower-case hex SHA-256 of the helper, checked before every run.</summary>
    public required string Sha256 { get; init; }

    public required IReadOnlyList<string> Arguments { get; init; }

    /// <summary>Names of the only environment variables passed on to the helper.</summary>
    public required IReadOnlyList<string> PassedVariables { get; init; }
}
