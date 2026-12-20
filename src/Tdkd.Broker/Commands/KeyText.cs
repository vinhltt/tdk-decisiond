using Tdkd.Broker.KeySources;
using Tdkd.Vault.Payload;

namespace Tdkd.Broker.Commands;

/// <summary>How keys are described to the user: by source and hint, never by value.</summary>
internal static class KeyText
{
    public const string LocalVaultSource = "local-vault";
    public const string EnvironmentSource = "env";
    public const string HelperSource = "exec";

    public const string RemovalDoesNotRevoke =
        "This only removes it from the vault. A key keeps working until you revoke it at its provider.";

    /// <summary>The source as <c>key add --source</c> names it, with the variable or the program it stands for.</summary>
    public static string SourceOf(VaultKey key) => key switch
    {
        StoredKey => LocalVaultSource,
        EnvironmentKey environment => VariableName.MayBeShown(environment.Variable)
            ? $"{EnvironmentSource} {environment.Variable}"
            : $"{EnvironmentSource}, name not shown",
        HelperKey helper => $"{HelperSource} {VisibleText.Of(helper.FileName)}",
        _ => throw new ArgumentOutOfRangeException(nameof(key), key.Source, "Unknown key source"),
    };

    /// <summary>A short name for one key, for example in a question.</summary>
    public static string Describe(VaultKey key) => key is StoredKey stored ? stored.Hint : SourceOf(key);
}
