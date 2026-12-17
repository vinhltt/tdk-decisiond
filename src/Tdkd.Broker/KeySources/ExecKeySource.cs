using Tdkd.Contracts.Protocol;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.KeySources;

/// <summary>Runs a helper program and reads the key from its standard output. Not implemented yet, so every use is refused.</summary>
internal sealed class ExecKeySource : IKeySource
{
    public KeySourceKind Kind => KeySourceKind.Exec;

    public byte[] Resolve(VaultBinding binding) =>
        throw new KeySourceException($"{binding.Name}: keys from helper programs are not implemented yet");
}
