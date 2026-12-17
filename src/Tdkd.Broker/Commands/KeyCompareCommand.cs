using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class KeyCompareCommand
{
    public static Command Create()
    {
        var name = new Argument<string>("name")
        {
            Description = "Provider or endpoint whose key is compared",
        };
        var profile = new Option<string>("--profile")
        {
            Description = "Profile that holds the key",
            HelpName = "name",
            Required = true,
        };

        var command = new Command("compare", "Check whether a key typed at a prompt equals the stored one")
        {
            name,
            profile,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
