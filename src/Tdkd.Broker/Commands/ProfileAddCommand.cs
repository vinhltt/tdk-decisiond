using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class ProfileAddCommand
{
    public static Command Create()
    {
        var name = new Argument<string>("name")
        {
            Description = "Name of the new profile",
        };

        var command = new Command("add", "Create an empty profile")
        {
            name,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
