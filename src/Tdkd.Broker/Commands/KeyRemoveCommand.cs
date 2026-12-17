using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class KeyRemoveCommand
{
    public static Command Create()
    {
        var name = new Argument<string>("name")
        {
            Description = "Provider or endpoint whose key is removed",
        };
        var profile = new Option<string>("--profile")
        {
            Description = "Profile that holds the key",
            HelpName = "name",
            Required = true,
        };

        var command = new Command("rm", "Remove a key from a profile")
        {
            name,
            profile,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
