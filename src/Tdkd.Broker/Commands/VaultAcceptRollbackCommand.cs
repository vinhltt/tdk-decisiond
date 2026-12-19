using System.CommandLine;
using Tdkd.Broker.Terminal;
using Tdkd.Contracts;

namespace Tdkd.Broker.Commands;

internal static class VaultAcceptRollbackCommand
{
    public static Command Create(Func<CommandEnvironment> environment)
    {
        var command = new DocumentedCommand(
            "accept-rollback",
            "Accept a vault that is older than the last one seen on this machine",
            """
            Every save gives the vault a higher number, and this machine remembers the highest one. When the vault
            has a lower number, it was replaced by an older copy, and every other command refuses to use it.

            Run this only if you restored an older copy yourself. Keys, endpoints and limits are then those of the
            older copy. Check them with 'key list', 'endpoint list' and 'model list'.
            """)
        {
            new ServiceOption(),
        };
        command.SetAction(parsed =>
        {
            var output = parsed.InvocationConfiguration.Output;
            var surroundings = environment();
            using var terminal = surroundings.OpenTerminal();
            var choice = ServiceOption.IsSetIn(parsed) ? VaultChoice.Services : VaultChoice.Users;
            if (Accept(surroundings, terminal, choice, output) && choice == VaultChoice.Services)
            {
                OpenVault.RestartService(surroundings.Service(), output);
            }

            return ExitCodes.Success;
        });
        return command;
    }

    /// <returns>False when there was nothing to accept.</returns>
    private static bool Accept(CommandEnvironment environment, IUserTerminal terminal, VaultChoice choice, TextWriter output)
    {
        using var access = VaultAccess.Open(environment, terminal, choice, acceptOlder: true);
        var check = access.Session.CheckRollback();
        if (!check.IsRollback)
        {
            output.WriteLine($"There is nothing to accept. The vault has number {check.Generation}, the highest one seen here.");
            return false;
        }

        terminal.WriteLine(
            $"The vault has number {check.Generation}, but this machine has already seen number {check.HighestSeen}.");
        terminal.WriteParagraph(
            "It is an older copy. Keys and endpoints you removed since then are back, and limits you set may be gone.");
        terminal.RequireConsent("Did you restore this copy yourself, and do you want to use it?");
        access.Session.AcceptRollback();
        output.WriteLine($"Accepted the vault with number {check.Generation}.");
        return true;
    }
}
