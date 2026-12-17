using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class LockCommand
{
    public static Command Create()
    {
        var command = new Command("lock", "Wipe the keys and stop the running broker");
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
