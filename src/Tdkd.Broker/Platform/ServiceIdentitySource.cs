using System.Security.Cryptography;
using Tdkd.Broker.Daemon;
using Tdkd.Vault;

namespace Tdkd.Broker.Platform;

/// <summary>Opens the service's vault with its identity and needs nobody at a terminal.</summary>
/// <param name="readIdentity">Returns the text of the identity in a buffer that is zeroed here.</param>
internal sealed class ServiceIdentitySource(Func<byte[]> readIdentity) : IIdentitySource
{
    public IVaultSession OpenVault(IVaultStore store)
    {
        var identity = readIdentity();
        try
        {
            return store.OpenWithIdentity(identity);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(identity);
        }
    }
}
