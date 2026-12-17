using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class ProfileListCommand
{
    public static Command Create()
    {
        var command = new Command("list", "List the profiles in the vault");
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
