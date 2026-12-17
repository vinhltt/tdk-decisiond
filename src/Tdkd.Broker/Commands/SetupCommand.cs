using System.CommandLine;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Tdkd.Broker.Terminal;
using Tdkd.Contracts;
using Tdkd.Contracts.Configuration;
using Tdkd.Vault;

namespace Tdkd.Broker.Commands;

/// <summary>Creates the vault. Nothing is written before the user has proven to have the passphrase.</summary>
internal static class SetupCommand
{
    private const int ConfirmedCharacters = 6;

    public static Command Create(Func<CommandEnvironment> environment)
    {
        var command = new DocumentedCommand(
            "setup",
            "Create the vault, choose its passphrase and optionally a recovery key",
            """
            The vault is one encrypted file for all your provider keys. You type its passphrase at every unlock.

            This command asks whether to generate a strong passphrase or to take one of yours, and whether to create
            a recovery key. The recovery key opens the vault when you forget the passphrase. Both are shown once, so
            have your password manager or a pen ready.

            After this:
              tdkd-broker profile add sample-dev
              tdkd-broker key add --profile sample-dev --provider openrouter
              tdkd-broker unlock
            """);
        command.SetAction(parsed => Run(environment(), parsed.InvocationConfiguration.Output));
        return command;
    }

    private static int Run(CommandEnvironment environment, TextWriter output)
    {
        using var terminal = environment.OpenTerminal();
        var files = new VaultFileNames(environment.Paths);
        files.RequireNone();

        terminal.WriteLine("This creates the encrypted vault for your provider keys:");
        terminal.WriteLine($"  {environment.Paths.DataDirectory}");
        terminal.WriteLine("One passphrase opens it. You type it at every unlock, and nobody can look it up.");
        terminal.WriteLine("");
        var passphrase = NewPassphrase.Agree(terminal);
        try
        {
            terminal.WriteLine("");
            terminal.WriteParagraph(
                "A recovery key opens the vault if you forget the passphrase. Without one, you would have to enter every "
                + "key again.");
            var withRecovery = terminal.Ask("Create a recovery key?", onEnter: true);

            using var created = environment.OpenStore().Create(passphrase, withRecovery);
            if (created.RecoveryKey is { } recoveryKey)
            {
                HandOver(recoveryKey, files, terminal);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passphrase);
        }

        terminal.WriteLine("");
        output.WriteLine("The vault is ready.");
        output.WriteLine("If a passphrase or a recovery key is still on the screen, clear the screen now.");
        output.WriteLine("Next:");
        output.WriteLine("  tdkd-broker profile add <name>");
        output.WriteLine("  tdkd-broker key add --profile <name> --provider <provider>");
        output.WriteLine("  tdkd-broker unlock");
        return ExitCodes.Success;
    }

    /// <summary>
    /// Shows the recovery key and checks that the user has it. The key exists only since the vault does, so when the user
    /// stops here, the new and still empty vault is removed again. Otherwise it would have a recovery key nobody saved,
    /// and setup would refuse to run once more.
    /// </summary>
    private static void HandOver(byte[] recoveryKey, VaultFileNames files, IUserTerminal terminal)
    {
        PosixSignalRegistration[] registrations =
        [
            .. new[] { PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP, PosixSignal.SIGQUIT }

                // The handler leaves the default action in place, so the process still ends.
                .Select(signal => PosixSignalRegistration.Create(signal, _ => files.Delete())),
        ];
        try
        {
            terminal.WriteLine("");
            terminal.WriteLine("Your recovery key:");
            terminal.WriteLine("");
            terminal.WriteSecretLine(recoveryKey);
            terminal.WriteLine("");
            terminal.WriteParagraph(
                "Save it apart from this computer, for example on paper. It is not shown again. Whoever has it can open "
                + "every copy of the vault.");
            NewPassphrase.ConfirmSaved(
                terminal,
                $"Type its last {ConfirmedCharacters} characters to confirm that you saved it: ",
                "Those are not the last characters of the recovery key above.",
                typed => Ascii.EqualsIgnoreCase(typed, recoveryKey.AsSpan(^ConfirmedCharacters..)));
        }
        catch
        {
            files.Delete();
            throw;
        }
        finally
        {
            Array.ForEach(registrations, registration => registration.Dispose());
        }
    }

    /// <summary>The two files of the vault, as <see cref="IVaultStore"/> names them.</summary>
    private sealed class VaultFileNames(TdkdPaths paths)
    {
        private readonly string _vault = Path.Combine(paths.DataDirectory, "vault.age");
        private readonly string _identity = Path.Combine(paths.DataDirectory, "identity.age");

        /// <summary>Asked before the first question. The store checks again when it creates the files.</summary>
        public void RequireNone()
        {
            if (File.Exists(_vault))
            {
                throw new CommandException(
                    $"There is already a vault: {_vault}. To change its passphrase, run 'tdkd-broker vault "
                    + "change-passphrase'.");
            }

            if (File.Exists(_identity))
            {
                throw new CommandException(
                    $"{_identity} exists, but its vault does not. Restore vault.age from a backup, or delete this file if "
                    + "you want a new vault.");
            }
        }

        /// <summary>The vault goes first, because it is what makes the location count as in use.</summary>
        public void Delete()
        {
            File.Delete(_vault);
            File.Delete(_identity);
        }
    }
}
