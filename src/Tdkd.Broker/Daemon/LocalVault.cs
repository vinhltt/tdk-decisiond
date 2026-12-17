using Tdkd.Contracts.Configuration;
using Tdkd.Vault;

namespace Tdkd.Broker.Daemon;

/// <summary>The vault of the user who runs the broker.</summary>
internal static class LocalVault
{
    /// <summary>Returns the store for the vault files in the user's data directory. Nothing is read or created yet.</summary>
    public static IVaultStore Open(TdkdPaths paths) => new VaultStore(paths.DataDirectory, paths.StateDirectory);
}
