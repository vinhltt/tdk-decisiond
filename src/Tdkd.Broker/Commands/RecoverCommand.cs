using System.CommandLine;
using System.Security.Cryptography;
using Tdkd.Contracts;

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
            var typed = terminal.ReadSecret("Recovery key: ");
            try
            {
                using var session = OpenVault.RefuseRollback(store.OpenWithRecovery(typed.AsSpan().Trim((byte)' ')));
                VaultChangePassphraseCommand.Change(session, terminal);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(typed);
            }

            parsed.InvocationConfiguration.Output.WriteLine(
                "The vault has a new passphrase. The recovery key stays valid, so keep it.");
            return ExitCodes.Success;
        });
        return command;
    }
}
