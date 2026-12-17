using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class VaultAcceptRollbackCommand
{
    public static Command Create()
    {
        var command = new Command("accept-rollback", "Accept a vault that is older than the last one seen on this machine");
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
