using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class EndpointListCommand
{
    public static Command Create()
    {
        var profile = new Option<string>("--profile")
        {
            Description = "Show only this profile",
            HelpName = "name",
        };

        var command = new Command("list", "List declared endpoints by name, origin and format")
        {
            profile,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
