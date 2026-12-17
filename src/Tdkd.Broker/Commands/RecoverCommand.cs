using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class RecoverCommand
{
    public static Command Create()
    {
        var command = new Command("recover", "Open the vault with the recovery key and set a new passphrase");
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
