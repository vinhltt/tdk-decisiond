using Tdkd.Contracts.Protocol;
using Tdkd.Vault;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.KeySources;

/// <summary>Copies the key that is stored in the vault itself.</summary>
internal sealed class LocalVaultKeySource : IKeySource
{
    public KeySourceKind Kind => KeySourceKind.LocalVault;

    public byte[] Resolve(VaultBinding binding) => binding.Key is StoredKey key
        ? SecretBytes.Copy(key.Value.Span)
        : throw new KeySourceException($"The vault holds no key for {binding.Name}");
}
