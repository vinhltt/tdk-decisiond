using System.CommandLine;
using System.Security.Cryptography;
using Tdkd.Broker.Terminal;
using Tdkd.Contracts;
using Tdkd.Vault;

namespace Tdkd.Broker.Commands;

internal static class VaultChangePassphraseCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var command = new DocumentedCommand(
            "change-passphrase",
            "Replace the passphrase of the vault",
            """
            Asks for the current passphrase and then for the new one. Your keys, profiles and limits stay as they
            are, and a recovery key stays valid. A running broker keeps running.

            The old passphrase still opens older copies of the vault, such as backups. If somebody may know it,
            replace the keys at their providers as well.

            If you forgot the passphrase, use 'tdkd-broker recover'.
            """);
        command.SetAction(parsed =>
        {
            var surroundings = environment();
            using (var terminal = surroundings.OpenTerminal())
            {
                using var session = OpenVault.Unlock(surroundings, terminal);
                Change(session, terminal);
            }

            parsed.InvocationConfiguration.Output.WriteLine("The vault has a new passphrase.");
            return ExitCodes.Success;
        });
        return command;
    }

    /// <summary>Agrees on a new passphrase and encrypts the vault again. Until then the old one stays in force.</summary>
    public static void Change(IVaultSession session, IUserTerminal terminal)
    {
        var passphrase = NewPassphrase.Agree(terminal);
        try
        {
            session.ChangePassphrase(passphrase);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passphrase);
        }
    }
}
