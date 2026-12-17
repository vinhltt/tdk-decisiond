using System.CommandLine;
using System.Security.Cryptography;
using Tdkd.Contracts;
using Tdkd.Vault;

namespace Tdkd.Broker.Commands;

internal static class RecoverCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var command = new DocumentedCommand(
            "recover",
            "Open the vault with the recovery key and set a new passphrase",
            """
            Use this when you forgot the passphrase. Type or paste the recovery key that 'tdkd-broker setup' showed
            you. It starts with AGE-SECRET-KEY-1.

            Your keys, profiles and limits stay as they are, and the recovery key stays valid. The old passphrase no
            longer opens the vault, but it still opens older copies of it.

            If you still know the passphrase, use 'tdkd-broker vault change-passphrase'.
            """);
        command.SetAction(parsed =>
        {
            var surroundings = environment();
            using var terminal = surroundings.OpenTerminal();
            var store = OpenVault.FindStore(surroundings);
            using (var session = Open(store, terminal.ReadSecret("Recovery key: ")))
            {
                VaultChangePassphraseCommand.Change(session, terminal);
            }

            parsed.InvocationConfiguration.Output.WriteLine(
                "The vault has a new passphrase. The recovery key stays valid, so keep it.");
            return ExitCodes.Success;
        });
        return command;
    }

    /// <param name="recoveryKey">Wiped before this returns.</param>
    private static IVaultSession Open(IVaultStore store, byte[] recoveryKey)
    {
        try
        {
            // Spaces come along easily when it is pasted.
            return OpenVault.RefuseRollback(
                store.OpenWithRecovery(recoveryKey.AsSpan().Trim((byte)' ')), "tdkd-broker vault accept-rollback");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(recoveryKey);
        }
    }
}
