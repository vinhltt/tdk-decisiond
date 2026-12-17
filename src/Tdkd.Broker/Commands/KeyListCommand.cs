using System.CommandLine;

namespace Tdkd.Broker.Commands;

internal static class KeyListCommand
{
    public static Command Create()
    {
        var profile = new Option<string>("--profile")
        {
            Description = "Show only this profile",
            HelpName = "name",
        };

        var command = new Command("list", "List keys by name, source and hint; never their values")
        {
            profile,
        };
        command.SetAction(PendingCommand.Run);
        return command;
    }
}
