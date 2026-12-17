using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class ProfileRemoveCommand
{
    public static Command Create()
    {
        var name = new Argument<string>("name")
        {
            Description = "Profile to remove",
        };

        var command = new Command("rm", "Remove a profile with its keys and endpoints")
        {
            name,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
