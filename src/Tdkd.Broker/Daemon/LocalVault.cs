using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Vault;

namespace Tdkd.Broker.Daemon;

/// <summary>The vault of the user who runs the broker.</summary>
internal static class LocalVault
{
    /// <summary>Returns the store for the vault files in the user's data directory.</summary>
    /// <exception cref="UnlockRefusedException">
    /// Always, for now: the vault file format is not part of this program yet, so there is nothing that could open a
    /// vault. No option or variable changes that.
    /// </exception>
    public static IVaultStore Open(TdkdPaths paths) => throw new UnlockRefusedException(
        ExitCodes.InternalError, $"This build cannot read a vault yet; nothing was opened in {paths.DataDirectory}");
}
