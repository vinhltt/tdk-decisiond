using Tdkd.Contracts.Configuration;
using Tdkd.Vault;

namespace Tdkd.Broker.Daemon;

/// <summary>Where the vaults on this machine are.</summary>
internal static class LocalVault
{
    /// <summary>Returns the store for the vault files in the user's data directory. Nothing is read or created yet.</summary>
    public static IVaultStore Open(TdkdPaths paths) => new VaultStore(paths.DataDirectory, paths.StateDirectory);

    /// <summary>Returns the store for the vault of the broker service, which only its account can read.</summary>
    public static IVaultStore ForService(ServicePaths paths) => new VaultStore(paths.DataDirectory, paths.DataDirectory);
}
