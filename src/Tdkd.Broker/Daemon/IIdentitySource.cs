using Tdkd.Vault;

namespace Tdkd.Broker.Daemon;

/// <summary>
/// Opens the vault for the daemon. The broker a user unlocks asks for the passphrase at the terminal; a service unwraps the
/// identity with an OS facility and needs nobody at a terminal.
/// </summary>
internal interface IIdentitySource
{
    /// <exception cref="VaultException">The vault cannot be opened.</exception>
    /// <exception cref="Terminal.NoTerminalException">The source has to ask the user and there is no terminal.</exception>
    IVaultSession OpenVault(IVaultStore store);
}
