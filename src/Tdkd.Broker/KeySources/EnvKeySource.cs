using Tdkd.Broker.Hardening;
using Tdkd.Contracts.Protocol;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.KeySources;

/// <summary>
/// Reads the key from an environment variable that a secret manager sets for this one start of the broker. The vault names
/// the variable, and the user has to name it again with <c>--key-env</c>; either one alone loads nothing.
/// </summary>
internal sealed class EnvKeySource(KeySourceOptions options) : IKeySource
{
    /// <summary>The only variables a binding may name.</summary>
    public IReadOnlyList<string> AllowedVariables { get; } = options.AllowedVariables;

    public KeySourceKind Kind => KeySourceKind.Env;

    public byte[] Resolve(VaultBinding binding)
    {
        if (binding.Key is not EnvironmentKey key)
        {
            throw new KeySourceException($"The vault names no environment variable for {binding.Name}");
        }

        if (OperatingSystem.IsWindows())
        {
            throw new KeySourceException(
                $"{binding.Name}: keys from environment variables are not supported on this system. Replace it with "
                + "'tdkd-broker key add'.");
        }

        var variable = VariableName.Describe(key.Variable);
        if (!AllowedVariables.Contains(key.Variable, StringComparer.Ordinal))
        {
            throw new KeySourceException(VariableName.MayBeShown(key.Variable)
                ? $"The key of {binding.Name} comes from {variable}, which no --key-env option names. Set the variable and "
                    + "add the option to unlock this profile."
                : $"The key of {binding.Name} comes from {variable}. {VariableName.AdviceOnHidden}");
        }

        if (EnvironmentPolicy.AllowedNames.Contains(key.Variable, StringComparer.Ordinal))
        {
            throw new KeySourceException(
                $"The key of {binding.Name} comes from {variable}, which stays in the environment of the broker. Use another "
                + "variable for it.");
        }

        // An empty variable is what a secret manager leaves behind when it did not find the secret.
        return EnvironBlock.Read(key.Variable) is { Length: > 0 } value
            ? value
            : throw new KeySourceException($"The key of {binding.Name} comes from {variable}, which is not set");
    }
}
