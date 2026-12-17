using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class EndpointRemoveCommand
{
    public static Command Create()
    {
        var name = new Argument<string>("name")
        {
            Description = "Endpoint to remove",
        };
        var profile = new Option<string>("--profile")
        {
            Description = "Profile that holds the endpoint",
            HelpName = "name",
            Required = true,
        };

        var command = new Command("rm", "Remove a declared endpoint and its key")
        {
            name,
            profile,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
