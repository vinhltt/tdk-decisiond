using Tdkd.Contracts.Protocol;

namespace Tdkd.Broker.KeySources;

/// <summary>What the user's unlock command line allows key sources to use.</summary>
/// <param name="AllowedVariables">
/// Names given with <c>--key-env</c>. A binding may read its key only from these, and a helper program may be given only
/// these and the variables the broker keeps for itself.
/// </param>
internal sealed record KeySourceOptions(IReadOnlyList<string> AllowedVariables);

internal static class KeySourceFactory
{
    public static IKeySource Create(KeySourceKind kind, KeySourceOptions options) => kind switch
    {
        KeySourceKind.LocalVault => new LocalVaultKeySource(),
        KeySourceKind.Env => new EnvKeySource(options),
        KeySourceKind.Exec => new ExecKeySource(options),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown key source"),
    };
}
