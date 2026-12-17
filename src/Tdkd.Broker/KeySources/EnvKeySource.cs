using Tdkd.Contracts.Protocol;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.KeySources;

/// <summary>Reads the key from an environment variable. Not implemented yet, so every use is refused.</summary>
internal sealed class EnvKeySource(KeySourceOptions options) : IKeySource
{
    /// <summary>The only variables a binding may name.</summary>
    public IReadOnlyList<string> AllowedVariables { get; } = options.AllowedVariables;

    public KeySourceKind Kind => KeySourceKind.Env;

    public byte[] Resolve(VaultBinding binding) =>
        throw new KeySourceException($"{binding.Name}: keys from environment variables are not implemented yet");
}
