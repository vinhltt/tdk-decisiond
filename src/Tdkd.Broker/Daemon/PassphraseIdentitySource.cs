using System.Security.Cryptography;
using Tdkd.Broker.Terminal;
using Tdkd.Vault;

namespace Tdkd.Broker.Daemon;

/// <summary>Opens the vault with the passphrase the user types at the terminal.</summary>
internal sealed class PassphraseIdentitySource(ISecretPrompt prompt) : IIdentitySource
{
    public const string Prompt =
        "Vault passphrase: ";

    public IVaultSession OpenVault(IVaultStore store)
    {
        var typed = prompt.ReadSecret(Prompt);
        try
        {
            return store.Open(typed);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(typed);
        }
    }
}
