using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class SetupCommand
{
    public static Command Create()
    {
        var command = new Command("setup", "Create the vault, choose its passphrase and optionally a recovery key");
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
