using System.CommandLine;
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
            """);
        command.SetAction(parsed =>
        {
            var output = parsed.InvocationConfiguration.Output;
            var surroundings = environment();
            using var terminal = surroundings.OpenTerminal();
            using var session = OpenVault.Unlock(surroundings, terminal, acceptOlder: true);
            var check = session.CheckRollback();
            if (!check.IsRollback)
            {
                output.WriteLine($"There is nothing to accept. The vault has number {check.Generation}, the highest one seen here.");
                return ExitCodes.Success;
            }

            terminal.WriteLine(
                $"The vault has number {check.Generation}, but this machine has already seen number {check.HighestSeen}.");
            terminal.WriteParagraph(
                "It is an older copy. Keys and endpoints you removed since then are back, and limits you set may be gone.");
            terminal.RequireConsent("Did you restore this copy yourself, and do you want to use it?");
            session.AcceptRollback();
            output.WriteLine($"Accepted the vault with number {check.Generation}.");
            return ExitCodes.Success;
        });
        return command;
    }
}
